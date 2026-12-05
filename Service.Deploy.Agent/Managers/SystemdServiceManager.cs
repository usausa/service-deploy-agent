namespace Service.Deploy.Agent.Managers;

using System.Diagnostics;

using Service.Deploy.Agent.Settings;

public sealed class SystemdServiceManager : IServiceManager
{
    public async ValueTask<ServiceOperationResult> StartAsync(ServiceEntry entry, CancellationToken cancel)
    {
        using var chmod = new Process();
        chmod.StartInfo = new ProcessStartInfo
        {
            FileName = "/usr/bin/chmod",
            ArgumentList = { "+x", entry.BinPath }
        };
        chmod.Start();
        await chmod.WaitForExitAsync(cancel);
        if (chmod.ExitCode != 0)
        {
            return ServiceOperationResult.Failure($"chmod failed with exit code {chmod.ExitCode}.");
        }

        using var service = new Process();
        service.StartInfo = new ProcessStartInfo
        {
            FileName = "/usr/bin/systemctl",
            ArgumentList = { "start", entry.Name }
        };
        service.Start();
        await service.WaitForExitAsync(cancel);
        return (service.ExitCode == 0)
            ? ServiceOperationResult.Success
            : ServiceOperationResult.Failure($"systemctl start failed with exit code {service.ExitCode}.");
    }

    public async ValueTask<ServiceOperationResult> StopAsync(ServiceEntry entry, CancellationToken cancel)
    {
        using var service = new Process();
        service.StartInfo = new ProcessStartInfo
        {
            FileName = "/usr/bin/systemctl",
            ArgumentList = { "stop", entry.Name }
        };
        service.Start();
        await service.WaitForExitAsync(cancel);
        return (service.ExitCode == 0)
            ? ServiceOperationResult.Success
            : ServiceOperationResult.Failure($"systemctl stop failed with exit code {service.ExitCode}.");
    }
}
