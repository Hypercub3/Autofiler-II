namespace Autofiler.Core.Models;

public sealed class AppSettings
{
    public const int DefaultMaxCandidateFoldersForAi = 80;
    public const int MinCandidateFoldersForAi = 10;
    public const int MaxAllowedCandidateFoldersForAi = 5000;

    public string? ActiveProfileId { get; set; }
    public ProfileOverride? ActiveProfileOverride { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ExplorerContextMenuEnabled { get; set; }
    public bool StartWithWindows { get; set; }
    public bool ShowTrayNotifications { get; set; } = true;
    public bool ShowAutoFileNotifications { get; set; } = true;

    // Cloud AI destination folder context limit (0 or UnlimitedCandidateFoldersForAi = send all discovered folders)
    public int MaxCandidateFoldersForAi { get; set; } = DefaultMaxCandidateFoldersForAi;
    public bool UnlimitedCandidateFoldersForAi { get; set; }

    public int GetEffectiveMaxCandidateFoldersForAi()
    {
        if (UnlimitedCandidateFoldersForAi || MaxCandidateFoldersForAi <= 0)
            return int.MaxValue;

        return Math.Clamp(MaxCandidateFoldersForAi, MinCandidateFoldersForAi, MaxAllowedCandidateFoldersForAi);
    }

    // Persisted window geometry & pane splitter widths
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public double? QueueLeftColumnWidth { get; set; }
    public double? HistoryLeftColumnWidth { get; set; }
}
