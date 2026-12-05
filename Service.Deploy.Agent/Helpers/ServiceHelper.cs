#pragma warning disable CA1416
namespace Service.Deploy.Agent.Helpers;

using System.ComponentModel;
using System.Runtime.InteropServices;

using Windows.Win32;
using Windows.Win32.System.Services;

public static class ServiceHelper
{
    private const uint ScManagerConnect = 1;

    public static bool CreateService(string serviceName, string displayName, string binPath)
    {
        using var scManager = PInvoke.OpenSCManager(null, null, PInvoke.SC_MANAGER_CREATE_SERVICE);
        if (scManager.IsInvalid)
        {
            return false;
        }

        using var service = PInvoke.CreateService(
            scManager,
            serviceName,
            displayName,
            PInvoke.SERVICE_ALL_ACCESS,
            ENUM_SERVICE_TYPE.SERVICE_WIN32_OWN_PROCESS,
            SERVICE_START_TYPE.SERVICE_AUTO_START,
            SERVICE_ERROR.SERVICE_ERROR_IGNORE,
            binPath,
            null,
            out _);
        if (service.IsInvalid)
        {
            return false;
        }

        return true;
    }

    public static bool DeleteService(string serviceName)
    {
        using var scManager = PInvoke.OpenSCManager(null, null, PInvoke.SC_MANAGER_CREATE_SERVICE);
        if (scManager.IsInvalid)
        {
            return false;
        }

        using var service = PInvoke.OpenService(scManager, serviceName, PInvoke.SERVICE_ALL_ACCESS);
        if (service.IsInvalid)
        {
            return false;
        }

        return PInvoke.DeleteService(service);
    }

    internal static ServiceCommandResult StartService(string serviceName)
    {
        using var scManager = PInvoke.OpenSCManager(null, null, ScManagerConnect);
        if (scManager.IsInvalid)
        {
            return ServiceCommandResult.FromLastError();
        }

        using var service = PInvoke.OpenService(scManager, serviceName, PInvoke.SERVICE_START);
        if (service.IsInvalid)
        {
            return ServiceCommandResult.FromLastError();
        }

        unsafe
        {
            var hService = new SC_HANDLE(service.DangerousGetHandle());
            return PInvoke.StartService(hService, 0, null)
                ? ServiceCommandResult.Success
                : ServiceCommandResult.FromLastError();
        }
    }

    internal static ServiceCommandResult StopService(string serviceName)
    {
        using var scManager = PInvoke.OpenSCManager(null, null, ScManagerConnect);
        if (scManager.IsInvalid)
        {
            return ServiceCommandResult.FromLastError();
        }

        using var service = PInvoke.OpenService(scManager, serviceName, PInvoke.SERVICE_STOP | PInvoke.SERVICE_QUERY_STATUS);
        if (service.IsInvalid)
        {
            return ServiceCommandResult.FromLastError();
        }

        return PInvoke.ControlService(service, PInvoke.SERVICE_CONTROL_STOP, out _)
            ? ServiceCommandResult.Success
            : ServiceCommandResult.FromLastError();
    }

    internal static ServiceStatusResult QueryStatus(string serviceName)
    {
        using var scManager = PInvoke.OpenSCManager(null, null, ScManagerConnect);
        if (scManager.IsInvalid)
        {
            return ServiceStatusResult.FromLastError();
        }

        using var service = PInvoke.OpenService(scManager, serviceName, PInvoke.SERVICE_QUERY_STATUS);
        if (service.IsInvalid)
        {
            return ServiceStatusResult.FromLastError();
        }

        return PInvoke.QueryServiceStatus(service, out var status)
            ? ServiceStatusResult.Success(
                status.dwCurrentState,
                status.dwWin32ExitCode,
                status.dwServiceSpecificExitCode)
            : ServiceStatusResult.FromLastError();
    }

    internal readonly record struct ServiceCommandResult(bool Succeeded, int ErrorCode)
    {
        public static ServiceCommandResult Success => new(true, 0);

        public string Error => new Win32Exception(ErrorCode).Message;

        public static ServiceCommandResult FromLastError() => new(false, Marshal.GetLastPInvokeError());
    }

    internal readonly record struct ServiceStatusResult(
        bool Succeeded,
        SERVICE_STATUS_CURRENT_STATE State,
        uint Win32ExitCode,
        uint ServiceSpecificExitCode,
        int ErrorCode)
    {
        public static ServiceStatusResult Success(
            SERVICE_STATUS_CURRENT_STATE state,
            uint win32ExitCode,
            uint serviceSpecificExitCode) =>
            new(true, state, win32ExitCode, serviceSpecificExitCode, 0);

        public string Error => new Win32Exception(ErrorCode).Message;

        public static ServiceStatusResult FromLastError() => new(
            false,
            default,
            0,
            0,
            Marshal.GetLastPInvokeError());
    }
}
