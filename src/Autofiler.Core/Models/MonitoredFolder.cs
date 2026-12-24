namespace Autofiler.Core.Models;

public sealed class MonitoredFolder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string RootPath { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public ProfileOverride? ProfileOverride { get; set; }
    public DepthMode MonitoringDepthMode { get; set; } = DepthMode.RootOnly;
    public int MonitoringDepthLevels { get; set; } = 1;
    public bool IsPaused { get; set; }
    public bool ReviewExistingOnSetup { get; set; } = true;
    public bool AutoFileEnabled { get; set; }
    public double AutoFileMinScore { get; set; } = 0.75;
    public bool AutoFileRenameWithSuggestion { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastScanAt { get; set; }

    public bool HasProfileOverrides => ProfileOverride?.HasOverrides == true;

    public FilingProfile ResolveEffectiveProfile(FilingProfile baseProfile)
        => ProfileOverride is { HasOverrides: true } ov ? ov.ApplyTo(baseProfile) : baseProfile;

    public string MonitoringDepthDisplay => MonitoringDepthMode.ToDisplayString(MonitoringDepthLevels);
    public string StateDisplay => IsPaused ? "Paused" : "Running";
    public int AutoFileMinScorePercent => (int)Math.Round(Math.Clamp(AutoFileMinScore, 0.0, 1.0) * 100);
    public string AutoFileDisplay => AutoFileEnabled
        ? $"Auto-file (≥{AutoFileMinScorePercent}%, {(AutoFileRenameWithSuggestion ? "rename" : "keep name")})"
        : "Queue for review";
}
