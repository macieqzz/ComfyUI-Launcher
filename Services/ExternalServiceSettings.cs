namespace ComfyLauncher.Services;

public sealed class ExternalServiceSettings
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Executable { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string HealthUrl { get; set; } = string.Empty;
    public bool AutoStart { get; set; }
}

public enum ExternalServiceState
{
    Stopped,
    Starting,
    Running,
    Error
}
