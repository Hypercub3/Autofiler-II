namespace Autofiler.Core.Models;

public sealed class AppSettings
{
    public string? ActiveProfileId { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ExplorerContextMenuEnabled { get; set; }
    public bool StartWithWindows { get; set; }
    public bool ShowTrayNotifications { get; set; } = true;
    public bool ShowAutoFileNotifications { get; set; } = true;

    // Persisted window geometry & pane splitter widths
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public double? QueueLeftColumnWidth { get; set; }
    public double? HistoryLeftColumnWidth { get; set; }
}
