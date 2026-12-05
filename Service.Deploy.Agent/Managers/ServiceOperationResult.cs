namespace Service.Deploy.Agent.Managers;

public readonly record struct ServiceOperationResult(bool Succeeded, string? Error)
{
    public static ServiceOperationResult Success { get; } = new(true, null);

    public static ServiceOperationResult Failure(string error) => new(false, error);
}
