namespace Service.Deploy.Agent.Tests;

using System.IO.Compression;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Service.Deploy.Agent.Controllers;
using Service.Deploy.Agent.Managers;
using Service.Deploy.Agent.Settings;

using Xunit;

public sealed class DeployControllerTest
{
    [Fact]
    public async Task UpdatesFilesAndCleansBackup()
    {
        using var directory = new TestDirectory();
        var entry = CreateEntry(directory.Path);
        Directory.CreateDirectory(entry.Directory);
        var testCancel = TestContext.Current.CancellationToken;
        await System.IO.File.WriteAllTextAsync(entry.BinPath, "old", testCancel);
        var manager = new TestServiceManager
        {
            StartHandler = async (_, cancel) =>
            {
                Assert.Equal(
                    "new",
                    await System.IO.File.ReadAllTextAsync(entry.BinPath, cancel).ConfigureAwait(false));
                return ServiceOperationResult.Success;
            }
        };

        var result = await CreateController(entry, manager).Update(
            entry.Name,
            CreateArchive("new"),
            entry.Token,
            testCancel);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal("new", await System.IO.File.ReadAllTextAsync(entry.BinPath, testCancel));
        Assert.Empty(GetArtifactDirectories(directory.Path));
    }

    [Fact]
    public async Task RestoresPreviousFilesWhenStartFails()
    {
        using var directory = new TestDirectory();
        var entry = CreateEntry(directory.Path);
        Directory.CreateDirectory(entry.Directory);
        var testCancel = TestContext.Current.CancellationToken;
        await System.IO.File.WriteAllTextAsync(entry.BinPath, "old", testCancel);
        var starts = 0;
        var manager = new TestServiceManager
        {
            StartHandler = (_, _) =>
            {
                starts++;
                return ValueTask.FromResult((starts == 1)
                    ? ServiceOperationResult.Failure("Start failed")
                    : ServiceOperationResult.Success);
            }
        };

        var result = await CreateController(entry, manager).Update(
            entry.Name,
            CreateArchive("new"),
            entry.Token,
            testCancel);

        Assert.IsType<ObjectResult>(result);
        Assert.Equal("old", await System.IO.File.ReadAllTextAsync(entry.BinPath, testCancel));
        Assert.Equal(2, starts);
        Assert.Empty(GetDeployDirectories(directory.Path));
        Assert.Single(GetFailedDirectories(directory.Path));
    }

    [Fact]
    public async Task LeavesFilesUntouchedWhenStopFails()
    {
        using var directory = new TestDirectory();
        var entry = CreateEntry(directory.Path);
        Directory.CreateDirectory(entry.Directory);
        var testCancel = TestContext.Current.CancellationToken;
        await System.IO.File.WriteAllTextAsync(entry.BinPath, "old", testCancel);
        var manager = new TestServiceManager
        {
            StopHandler = (_, _) => ValueTask.FromResult(ServiceOperationResult.Failure("Stop failed"))
        };

        var result = await CreateController(entry, manager).Update(
            entry.Name,
            CreateArchive("new"),
            entry.Token,
            testCancel);

        Assert.IsType<ObjectResult>(result);
        Assert.Equal("old", await System.IO.File.ReadAllTextAsync(entry.BinPath, testCancel));
        Assert.Equal(0, manager.StartCount);
        Assert.Empty(GetArtifactDirectories(directory.Path));
    }

    [Fact]
    public async Task LeavesServiceRunningWhenArchiveIsInvalid()
    {
        using var directory = new TestDirectory();
        var entry = CreateEntry(directory.Path);
        Directory.CreateDirectory(entry.Directory);
        var testCancel = TestContext.Current.CancellationToken;
        await System.IO.File.WriteAllTextAsync(entry.BinPath, "old", testCancel);
        var manager = new TestServiceManager();
        var archiveStream = new MemoryStream([1, 2, 3]);

        var result = await CreateController(entry, manager).Update(
            entry.Name,
            new FormFile(archiveStream, 0, archiveStream.Length, "archive", "archive.zip"),
            entry.Token,
            testCancel);

        Assert.IsType<ObjectResult>(result);
        Assert.Equal("old", await System.IO.File.ReadAllTextAsync(entry.BinPath, testCancel));
        Assert.Equal(0, manager.StopCount);
        Assert.Empty(GetArtifactDirectories(directory.Path));
    }

    [Fact]
    public async Task LeavesServiceRunningWhenRequestIsCanceledBeforeStop()
    {
        using var directory = new TestDirectory();
        var entry = CreateEntry(directory.Path);
        Directory.CreateDirectory(entry.Directory);
        var testCancel = TestContext.Current.CancellationToken;
        await System.IO.File.WriteAllTextAsync(entry.BinPath, "old", testCancel);
        var manager = new TestServiceManager();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(testCancel);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateController(entry, manager).Update(
                entry.Name,
                CreateArchive("new"),
                entry.Token,
                cancel.Token).AsTask()).ConfigureAwait(true);

        Assert.Equal("old", await System.IO.File.ReadAllTextAsync(entry.BinPath, testCancel));
        Assert.Equal(0, manager.StopCount);
        Assert.Empty(GetArtifactDirectories(directory.Path));
    }

    [Fact]
    public async Task SerializesConcurrentDeployments()
    {
        using var directory = new TestDirectory();
        var entry = CreateEntry(directory.Path);
        Directory.CreateDirectory(entry.Directory);
        var testCancel = TestContext.Current.CancellationToken;
        await System.IO.File.WriteAllTextAsync(entry.BinPath, "old", testCancel);
        var manager = new TestServiceManager
        {
            StartHandler = async (_, cancel) =>
            {
                await Task.Delay(100, cancel).ConfigureAwait(false);
                return ServiceOperationResult.Success;
            }
        };

        var controller = CreateController(entry, manager);
        var first = controller.Update(
            entry.Name,
            CreateArchive("first"),
            entry.Token,
            testCancel).AsTask();
        var second = controller.Update(
            entry.Name,
            CreateArchive("second"),
            entry.Token,
            testCancel).AsTask();

        var results = await Task.WhenAll(first, second);

        Assert.Equal(1, manager.MaxConcurrentDeployments);
        Assert.IsType<OkObjectResult>(results[0]);
        Assert.IsType<OkObjectResult>(results[1]);
    }

    private static DeployController CreateController(ServiceEntry entry, IServiceManager manager)
    {
        var options = new TestOptionsSnapshot<ServiceSetting>
        {
            Value = new ServiceSetting { Entry = [entry] }
        };
        return new DeployController(NullLogger<DeployController>.Instance, options, manager);
    }

    private static ServiceEntry CreateEntry(string root) =>
        new()
        {
            Name = $"Test-{Guid.NewGuid():N}",
            Token = "token",
            Directory = Path.Combine(root, "app"),
            BinPath = Path.Combine(root, "app", "service.exe"),
            StartTimeoutSeconds = 1,
            StopTimeoutSeconds = 1,
            StartStabilizationSeconds = 0
        };

    private static FormFile CreateArchive(string content)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            var file = archive.CreateEntry("service.exe");
            using var writer = new StreamWriter(file.Open());
            writer.Write(content);
        }

        stream.Position = 0;
        return new FormFile(stream, 0, stream.Length, "archive", "archive.zip");
    }

    private static string[] GetArtifactDirectories(string root) =>
        Directory.GetDirectories(root, ".app.*");

    private static string[] GetDeployDirectories(string root) =>
        Directory.GetDirectories(root, ".app.deploy-*");

    private static string[] GetFailedDirectories(string root) =>
        Directory.GetDirectories(root, ".app.failed-*");

    private sealed class TestDirectory : IDisposable
    {
        public TestDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, true);
        }
    }

    private sealed class TestOptionsSnapshot<T> : IOptionsSnapshot<T>
        where T : class
    {
        public required T Value { get; init; }

        public T Get(string? name) => Value;
    }

    private sealed class TestServiceManager : IServiceManager
    {
        private int activeDeployments;

        public Func<ServiceEntry, CancellationToken, ValueTask<ServiceOperationResult>> StartHandler { get; init; } =
            static (_, _) => ValueTask.FromResult(ServiceOperationResult.Success);

        public Func<ServiceEntry, CancellationToken, ValueTask<ServiceOperationResult>> StopHandler { get; init; } =
            static (_, _) => ValueTask.FromResult(ServiceOperationResult.Success);

        public int MaxConcurrentDeployments { get; private set; }

        public int StartCount { get; private set; }

        public int StopCount { get; private set; }

        public async ValueTask<ServiceOperationResult> StartAsync(ServiceEntry entry, CancellationToken cancel)
        {
            StartCount++;
            try
            {
                return await StartHandler(entry, cancel).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref activeDeployments);
            }
        }

        public ValueTask<ServiceOperationResult> StopAsync(ServiceEntry entry, CancellationToken cancel)
        {
            StopCount++;
            var active = Interlocked.Increment(ref activeDeployments);
            MaxConcurrentDeployments = Math.Max(MaxConcurrentDeployments, active);
            return StopHandler(entry, cancel);
        }
    }
}
