namespace Service.Deploy.Agent.Managers;

using System.Diagnostics;

using Service.Deploy.Agent.Helpers;
using Service.Deploy.Agent.Settings;

using Windows.Win32.System.Services;

public sealed class WindowsServiceManager : IServiceManager
{
    private const int ServiceDatabaseLocked = 1061;

    private const int ServiceNotActive = 1062;

    private const int ServiceAlreadyRunning = 1056;

    private const int ServiceCannotAcceptControl = 1052;

    private const int ServiceRequestTimeout = 1053;

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public async ValueTask<ServiceOperationResult> StartAsync(ServiceEntry entry, CancellationToken cancel)
    {
        var timeout = Stopwatch.StartNew();
        DateTimeOffset? stabilization = null;
        var startIssued = false;
        var stabilizationDuration = TimeSpan.FromSeconds(Math.Max(0, entry.StartStabilizationSeconds));
        var timeoutDuration = TimeSpan.FromSeconds(Math.Max(1, entry.StartTimeoutSeconds));

        while (timeout.Elapsed < timeoutDuration)
        {
            cancel.ThrowIfCancellationRequested();

            var status = ServiceHelper.QueryStatus(entry.Name);
            if (!status.Succeeded)
            {
                return ServiceOperationResult.Failure($"Query service status failed ({status.ErrorCode}): {status.Error}");
            }

            switch (status.State)
            {
                case SERVICE_STATUS_CURRENT_STATE.SERVICE_RUNNING:
                    stabilization ??= DateTimeOffset.UtcNow;
                    if ((DateTimeOffset.UtcNow - stabilization.Value) >= stabilizationDuration)
                    {
                        return ServiceOperationResult.Success;
                    }
                    break;

                case SERVICE_STATUS_CURRENT_STATE.SERVICE_STOPPED:
                    stabilization = null;
                    if (startIssued)
                    {
                        return ServiceOperationResult.Failure(
                            $"Service stopped after start. Win32 exit code={status.Win32ExitCode}, service-specific exit code={status.ServiceSpecificExitCode}.");
                    }

                    var start = ServiceHelper.StartService(entry.Name);
                    if (!start.Succeeded &&
                        (start.ErrorCode != ServiceAlreadyRunning) &&
                        (start.ErrorCode != ServiceRequestTimeout))
                    {
                        return ServiceOperationResult.Failure($"Start service failed ({start.ErrorCode}): {start.Error}");
                    }

                    startIssued = true;
                    break;

                case SERVICE_STATUS_CURRENT_STATE.SERVICE_START_PENDING:
                case SERVICE_STATUS_CURRENT_STATE.SERVICE_STOP_PENDING:
                    stabilization = null;
                    break;

                default:
                    return ServiceOperationResult.Failure($"Service is in unsupported state: {status.State}.");
            }

            await Task.Delay(PollInterval, cancel);
        }

        return ServiceOperationResult.Failure($"Service did not enter RUNNING state within {timeoutDuration.TotalSeconds:0} seconds.");
    }

    public async ValueTask<ServiceOperationResult> StopAsync(ServiceEntry entry, CancellationToken cancel)
    {
        var timeout = Stopwatch.StartNew();
        var timeoutDuration = TimeSpan.FromSeconds(Math.Max(1, entry.StopTimeoutSeconds));

        while (timeout.Elapsed < timeoutDuration)
        {
            cancel.ThrowIfCancellationRequested();

            var status = ServiceHelper.QueryStatus(entry.Name);
            if (!status.Succeeded)
            {
                return ServiceOperationResult.Failure($"Query service status failed ({status.ErrorCode}): {status.Error}");
            }

            switch (status.State)
            {
                case SERVICE_STATUS_CURRENT_STATE.SERVICE_STOPPED:
                    return ServiceOperationResult.Success;

                case SERVICE_STATUS_CURRENT_STATE.SERVICE_RUNNING:
                case SERVICE_STATUS_CURRENT_STATE.SERVICE_PAUSED:
                    var stop = ServiceHelper.StopService(entry.Name);
                    if (!stop.Succeeded &&
                        (stop.ErrorCode != ServiceNotActive) &&
                        (stop.ErrorCode != ServiceCannotAcceptControl) &&
                        (stop.ErrorCode != ServiceRequestTimeout) &&
                        (stop.ErrorCode != ServiceDatabaseLocked))
                    {
                        return ServiceOperationResult.Failure($"Stop service failed ({stop.ErrorCode}): {stop.Error}");
                    }
                    break;

                case SERVICE_STATUS_CURRENT_STATE.SERVICE_START_PENDING:
                case SERVICE_STATUS_CURRENT_STATE.SERVICE_STOP_PENDING:
                case SERVICE_STATUS_CURRENT_STATE.SERVICE_PAUSE_PENDING:
                case SERVICE_STATUS_CURRENT_STATE.SERVICE_CONTINUE_PENDING:
                    break;

                default:
                    return ServiceOperationResult.Failure($"Service is in unsupported state: {status.State}.");
            }

            await Task.Delay(PollInterval, cancel);
        }

        return ServiceOperationResult.Failure($"Service did not enter STOPPED state within {timeoutDuration.TotalSeconds:0} seconds.");
    }
}
