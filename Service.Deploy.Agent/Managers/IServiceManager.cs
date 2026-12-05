namespace Service.Deploy.Agent.Managers;

using Service.Deploy.Agent.Settings;

public interface IServiceManager
{
    ValueTask<ServiceOperationResult> StartAsync(ServiceEntry entry, CancellationToken cancel);

    ValueTask<ServiceOperationResult> StopAsync(ServiceEntry entry, CancellationToken cancel);
}
