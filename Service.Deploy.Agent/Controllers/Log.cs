namespace Service.Deploy.Agent.Controllers;

#pragma warning disable SYSLIB1006
public static partial class Log
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Deploy update request. name=[{name}]")]
    public static partial void InfoDeployUpdateRequest(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deploy update success. name=[{name}]")]
    public static partial void InfoDeployUpdateSuccess(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deploy entry not found. name=[{name}]")]
    public static partial void WarnDeployEntryNotFound(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deploy token is invalid. name=[{name}]")]
    public static partial void WarnDeployTokenIsInvalid(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delete directory failed. name=[{name}], directory=[{directory}]")]
    public static partial void WarnDeleteDirectoryFailed(this ILogger logger, string name, string directory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deploy entry is invalid. name=[{name}]")]
    public static partial void WarnDeployEntryIsInvalid(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stop service failed. name=[{name}], error=[{error}]")]
    public static partial void WarnStopServiceFailed(this ILogger logger, string name, string? error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Deploy failed. name=[{name}]")]
    public static partial void ErrorDeployFailed(this ILogger logger, string name, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Deploy recovery failed. name=[{name}], error=[{error}]")]
    public static partial void ErrorDeployRecoveryFailed(this ILogger logger, string name, string? error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deploy recovery success. name=[{name}]")]
    public static partial void InfoDeployRecoverySuccess(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Staged executable not found. name=[{name}], binPath=[{binPath}]")]
    public static partial void WarnStagedExecutableNotFound(this ILogger logger, string name, string binPath);

    [LoggerMessage(Level = LogLevel.Error, Message = "Archive extraction failed. name=[{name}]")]
    public static partial void ErrorArchiveExtractionFailed(this ILogger logger, string name, Exception exception);
}
#pragma warning restore SYSLIB1006
