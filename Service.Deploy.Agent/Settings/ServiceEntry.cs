namespace Service.Deploy.Agent.Settings;

public sealed class ServiceEntry
{
    public string Name { get; set; } = default!;

    public string? Display { get; set; }

    public string? Token { get; set; }

    public string Directory { get; set; } = default!;

    public string BinPath { get; set; } = default!;

    public int StartTimeoutSeconds { get; set; } = 30;

    public int StopTimeoutSeconds { get; set; } = 30;

    public int StartStabilizationSeconds { get; set; } = 2;
}
