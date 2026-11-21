namespace Autofiler.Core.Models;

public sealed class MonitoredFolder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string RootPath { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public DepthMode MonitoringDepthMode { get; set; } = DepthMode.RootOnly;
    public int MonitoringDepthLevels { get; set; } = 1;
    public bool IsPaused { get; set; }
    public bool ReviewExistingOnSetup { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastScanAt { get; set; }

    public string MonitoringDepthDisplay => MonitoringDepthMode.ToDisplayString(MonitoringDepthLevels);
    public string StateDisplay => IsPaused ? "Paused" : "Running";
}
