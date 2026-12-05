namespace Service.Deploy.Agent.Controllers;

using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Service.Deploy.Agent.Managers;
using Service.Deploy.Agent.Settings;

[ApiController]
[Route("[controller]/[action]")]
public sealed class DeployController : ControllerBase
{
    private const int FileOperationRetryCount = 15;

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DeploymentLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan FileOperationRetryInterval = TimeSpan.FromSeconds(1);

    private readonly ILogger<DeployController> log;

    private readonly IOptionsSnapshot<ServiceSetting> serviceSetting;

    private readonly IServiceManager serviceManager;

    public DeployController(
        ILogger<DeployController> log,
        IOptionsSnapshot<ServiceSetting> serviceSetting,
        IServiceManager serviceManager)
    {
        this.log = log;
        this.serviceSetting = serviceSetting;
        this.serviceManager = serviceManager;
    }

    [HttpPost("{name}")]
    public async ValueTask<IActionResult> Update(
        string name,
        IFormFile archive,
        [FromHeader(Name = "X-Deploy-Token")] string? token,
        CancellationToken cancel)
    {
        log.InfoDeployUpdateRequest(name);

        var entry = serviceSetting.Value.Entry.FirstOrDefault(x => x.Name == name);
        if (entry is null)
        {
            log.WarnDeployEntryNotFound(name);
            return NotFound();
        }

        if (!IsValidToken(entry.Token, token))
        {
            log.WarnDeployTokenIsInvalid(name);
            return BadRequest();
        }

        if (!IsServiceEntryValid(entry))
        {
            log.WarnDeployEntryIsInvalid(name);
            return Problem("Service entry is not configured correctly.");
        }

        var deploymentLock = DeploymentLocks.GetOrAdd(entry.Name, static _ => new SemaphoreSlim(1, 1));
        await deploymentLock.WaitAsync(cancel);
        try
        {
            return await DeployAsync(entry, archive, cancel);
        }
        finally
        {
            deploymentLock.Release();
        }
    }

    private async ValueTask<IActionResult> DeployAsync(
        ServiceEntry entry,
        IFormFile archive,
        CancellationToken cancel)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(entry.Directory))!;
        var directoryName = Path.GetFileName(Path.TrimEndingDirectorySeparator(entry.Directory));
        var id = Guid.NewGuid().ToString("N");
        var stagedDirectory = Path.Combine(parent, $".{directoryName}.deploy-{id}");
        var backupDirectory = Path.Combine(parent, $".{directoryName}.backup-{id}");
        var failedDirectory = Path.Combine(parent, $".{directoryName}.failed-{id}");

        Directory.CreateDirectory(parent);
        if (!await ExtractArchiveAsync(entry, archive, stagedDirectory, cancel))
        {
            if (!await DeleteDirectoryAsync(stagedDirectory, CancellationToken.None))
            {
                log.WarnDeleteDirectoryFailed(entry.Name, stagedDirectory);
            }

            return Problem("Archive extraction failed.");
        }

        try
        {
            cancel.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            await DeleteStagedDirectoryAsync(entry.Name, stagedDirectory);
            throw;
        }

        var recovery = CancellationToken.None;
        var stop = await serviceManager.StopAsync(entry, recovery);
        if (!stop.Succeeded)
        {
            log.WarnStopServiceFailed(entry.Name, stop.Error);
            await DeleteStagedDirectoryAsync(entry.Name, stagedDirectory);
            return Problem($"Stop service failed: {stop.Error}");
        }

        var originalMoved = false;
        var replacementMoved = false;
        try
        {
            if (Directory.Exists(entry.Directory))
            {
                if (!await MoveDirectoryAsync(entry.Directory, backupDirectory, recovery))
                {
                    throw new IOException($"Move original directory failed: {entry.Directory}");
                }

                originalMoved = true;
            }

            if (!await MoveDirectoryAsync(stagedDirectory, entry.Directory, recovery))
            {
                throw new IOException($"Move staged directory failed: {stagedDirectory}");
            }

            replacementMoved = true;

            var start = await serviceManager.StartAsync(entry, recovery);
            if (!start.Succeeded)
            {
                throw new InvalidOperationException($"Start updated service failed: {start.Error}");
            }

            if (originalMoved && !await DeleteDirectoryAsync(backupDirectory, recovery))
            {
                log.WarnDeleteDirectoryFailed(entry.Name, backupDirectory);
            }

            log.InfoDeployUpdateSuccess(entry.Name);
            return Ok("Update success.");
        }
        catch (Exception exception) when (exception is IOException
                                          or UnauthorizedAccessException
                                          or InvalidOperationException
                                          or Win32Exception)
        {
            log.ErrorDeployFailed(entry.Name, exception);
            var restore = await RecoverAsync(
                entry,
                originalMoved,
                replacementMoved,
                backupDirectory,
                failedDirectory);
            if (!restore.Succeeded)
            {
                log.ErrorDeployRecoveryFailed(entry.Name, restore.Error);
                return Problem($"Deploy failed and recovery was unsuccessful: {restore.Error}");
            }

            log.InfoDeployRecoverySuccess(entry.Name);
            return Problem($"Deploy failed; previous version was restored: {exception.Message}");
        }
        finally
        {
            await DeleteStagedDirectoryAsync(entry.Name, stagedDirectory);
        }
    }

    private async ValueTask<bool> ExtractArchiveAsync(
        ServiceEntry entry,
        IFormFile archive,
        string stagedDirectory,
        CancellationToken cancel)
    {
        try
        {
            Directory.CreateDirectory(stagedDirectory);
            await using var stream = archive.OpenReadStream();
            await using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            await zip.ExtractToDirectoryAsync(stagedDirectory, cancel);

            var stagedBinPath = GetStagedBinPath(entry.Directory, entry.BinPath, stagedDirectory);
            if (String.IsNullOrEmpty(stagedBinPath) || !System.IO.File.Exists(stagedBinPath))
            {
                log.WarnStagedExecutableNotFound(entry.Name, entry.BinPath);
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            await DeleteStagedDirectoryAsync(entry.Name, stagedDirectory);
            throw;
        }
        catch (Exception exception) when (exception is IOException
                                          or UnauthorizedAccessException
                                          or SecurityException
                                          or InvalidDataException
                                          or ArgumentException)
        {
            log.ErrorArchiveExtractionFailed(entry.Name, exception);
            return false;
        }
    }

    private async ValueTask<ServiceOperationResult> RecoverAsync(
        ServiceEntry entry,
        bool originalMoved,
        bool replacementMoved,
        string backupDirectory,
        string failedDirectory)
    {
        var errors = new List<string>();
        var stop = await serviceManager.StopAsync(entry, CancellationToken.None);
        if (!stop.Succeeded)
        {
            errors.Add($"Stop updated service: {stop.Error}");
        }

        if (replacementMoved)
        {
            if (!await MoveDirectoryAsync(entry.Directory, failedDirectory, CancellationToken.None))
            {
                errors.Add($"Move failed deployment to {failedDirectory}");
            }
        }

        if (originalMoved)
        {
            if (!await MoveDirectoryAsync(backupDirectory, entry.Directory, CancellationToken.None))
            {
                errors.Add($"Restore previous version from {backupDirectory}");
            }
        }

        var start = await serviceManager.StartAsync(entry, CancellationToken.None);
        if (!start.Succeeded)
        {
            errors.Add($"Start restored service: {start.Error}");
        }

        if ((errors.Count == 0) && !await DeleteDirectoryAsync(failedDirectory, CancellationToken.None))
        {
            log.WarnDeleteDirectoryFailed(entry.Name, failedDirectory);
        }

        return (errors.Count == 0)
            ? ServiceOperationResult.Success
            : ServiceOperationResult.Failure(String.Join("; ", errors));
    }

    private async ValueTask DeleteStagedDirectoryAsync(string name, string stagedDirectory)
    {
        if (!await DeleteDirectoryAsync(stagedDirectory, CancellationToken.None))
        {
            log.WarnDeleteDirectoryFailed(name, stagedDirectory);
        }
    }

    private static bool IsServiceEntryValid(ServiceEntry entry)
    {
        if (!IsDeployableDirectory(entry.Directory) || !Path.IsPathFullyQualified(entry.BinPath))
        {
            return false;
        }

        var relative = Path.GetRelativePath(entry.Directory, entry.BinPath);
        return !Path.IsPathRooted(relative) &&
               !String.Equals(relative, ".", StringComparison.Ordinal) &&
               !relative.Equals("..", StringComparison.Ordinal) &&
               !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static string? GetStagedBinPath(string directory, string binPath, string stagedDirectory)
    {
        var relative = Path.GetRelativePath(directory, binPath);
        if (Path.IsPathRooted(relative) || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            return null;
        }

        return Path.Combine(stagedDirectory, relative);
    }

    private static bool IsDeployableDirectory(string? path)
    {
        if (String.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var pathRoot = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full) ?? String.Empty);
            return !String.Equals(full, pathRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsValidToken(string? expected, string? actual)
    {
        if (String.IsNullOrEmpty(expected) || String.IsNullOrEmpty(actual))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));
    }

    private static async ValueTask<bool> MoveDirectoryAsync(
        string source,
        string destination,
        CancellationToken cancel)
    {
        for (var i = 0; i < FileOperationRetryCount; i++)
        {
            if (i > 0)
            {
                await Task.Delay(FileOperationRetryInterval, cancel);
            }

            try
            {
                Directory.Move(source, destination);
                return true;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return false;
    }

    private static async ValueTask<bool> DeleteDirectoryAsync(string path, CancellationToken cancel)
    {
        for (var i = 0; i < FileOperationRetryCount; i++)
        {
            if (i > 0)
            {
                await Task.Delay(FileOperationRetryInterval, cancel);
            }

            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }

                return true;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return false;
    }
}
