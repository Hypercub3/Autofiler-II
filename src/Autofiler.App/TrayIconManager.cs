using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Autofiler.Core.Models;
using Autofiler.Core.Services;

namespace Autofiler.App;

public sealed class TrayIconManager : IDisposable
{
    private readonly QueueOrchestrator _orchestrator;
    private readonly Action _onOpenQueue;
    private readonly Action _onOpenHistory;
    private readonly Action _onExit;
    private readonly Action<Action> _dispatchUi;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly Icon _icon;
    private bool _lastBalloonOpensHistory;
    private bool _disposed;

    public TrayIconManager(
        QueueOrchestrator orchestrator,
        Action onOpenQueue,
        Action onOpenHistory,
        Action onExit,
        Action<Action> dispatchUi)
    {
        _orchestrator = orchestrator;
        _onOpenQueue = onOpenQueue;
        _onOpenHistory = onOpenHistory;
        _onExit = onExit;
        _dispatchUi = dispatchUi;

        _icon = CreateTrayIcon();
        _menu = new ContextMenuStrip();
        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "Autofiler II — File Organization Queue",
            Visible = true,
            ContextMenuStrip = _menu
        };

        _notifyIcon.DoubleClick += (_, _) => _onOpenQueue();
        _notifyIcon.BalloonTipClicked += (_, _) =>
        {
            if (_lastBalloonOpensHistory)
                _onOpenHistory();
            else
                _onOpenQueue();
        };
        _menu.Opening += (_, _) => RebuildMenu();

        _orchestrator.MonitoredFoldersChanged += OnStateChanged;
        _orchestrator.QueueChanged += OnStateChanged;
        _orchestrator.MonitoredItemQueued += OnMonitoredItemQueued;
        _orchestrator.MonitoredItemAutoFiled += OnMonitoredItemAutoFiled;

        UpdateTooltip();
        RebuildMenu();
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _dispatchUi(UpdateTooltip);
    }

    private void OnMonitoredItemAutoFiled(object? sender, MonitoredItemAutoFiledEventArgs e)
    {
        if (_disposed) return;

        var settings = _orchestrator.Database.GetSettings();
        if (!settings.ShowAutoFileNotifications)
            return;

        var fileName = Path.GetFileName(e.Outcome.DestinationPath ?? e.Outcome.SourcePath);
        var destDir = Path.GetDirectoryName(e.Outcome.DestinationPath ?? string.Empty);
        var destLeaf = string.IsNullOrWhiteSpace(destDir) ? string.Empty : Path.GetFileName(destDir);
        if (string.IsNullOrWhiteSpace(destLeaf))
            destLeaf = destDir ?? string.Empty;

        var message = $"\"{fileName}\" -> {destLeaf} ({e.ConfidencePercent}% confidence). Click to view in History.";

        _dispatchUi(() =>
        {
            if (_disposed) return;
            _lastBalloonOpensHistory = true;
            UpdateTooltip();
            _notifyIcon.ShowBalloonTip(4000, "Autofiler II — Auto-Filed", message, ToolTipIcon.Info);
        });
    }

    private void OnMonitoredItemQueued(object? sender, MonitoredItemQueuedEventArgs e)
    {
        if (_disposed) return;

        bool isAutoFileConflict = e.Item.HasAutoFileConflictError;
        bool shouldNotify = e.Item.Status == QueueItemStatus.NeedsDecision
            || (e.MonitoredFolder.AutoFileEnabled && (isAutoFileConflict || e.Item.Status is QueueItemStatus.Error or QueueItemStatus.Ready));

        if (!shouldNotify)
            return;

        var settings = _orchestrator.Database.GetSettings();
        if (!settings.ShowTrayNotifications)
            return;

        var queue = _orchestrator.GetQueueItems();
        int needsDecisionCount = queue.Count(i => i.Status == QueueItemStatus.NeedsDecision);
        var folderName = Path.GetFileName(e.MonitoredFolder.RootPath);
        if (string.IsNullOrWhiteSpace(folderName))
            folderName = e.MonitoredFolder.RootPath;

        string title;
        string message;
        ToolTipIcon icon;

        if (isAutoFileConflict)
        {
            title = "Autofiler II — Auto-File Conflict";
            message = $"\"{e.Item.OriginalFileName}\" in {folderName} was kept in the Filing Queue because a file with the same name already exists at the destination.";
            icon = ToolTipIcon.Warning;
        }
        else if (e.MonitoredFolder.AutoFileEnabled && e.Item.Status == QueueItemStatus.Ready)
        {
            title = "Autofiler II — Below Auto-File Threshold";
            message = $"\"{e.Item.OriginalFileName}\" in {folderName} was queued for review ({e.Item.StatusMessage}).";
            icon = ToolTipIcon.Info;
        }
        else
        {
            title = "Autofiler II — Decision Needed";
            message = needsDecisionCount <= 1
                ? $"\"{e.Item.OriginalFileName}\" in {folderName} needs your decision."
                : $"\"{e.Item.OriginalFileName}\" in {folderName} needs your decision ({needsDecisionCount} waiting in queue).";
            icon = ToolTipIcon.Info;
        }

        _dispatchUi(() =>
        {
            if (_disposed) return;
            _lastBalloonOpensHistory = false;
            UpdateTooltip();
            _notifyIcon.ShowBalloonTip(5000, title, message, icon);
        });
    }

    private void UpdateTooltip()
    {
        if (_disposed) return;

        var folders = _orchestrator.GetMonitoredFolders();
        var queue = _orchestrator.GetQueueItems();
        int running = folders.Count(f => !f.IsPaused);
        int queued = queue.Count;
        int needsDecision = queue.Count(i => i.Status == QueueItemStatus.NeedsDecision);

        string appLabel = _orchestrator.Database.IsPortableMode ? "Autofiler II (Portable)" : "Autofiler II";
        string tip = queued > 0
            ? (needsDecision > 0
                ? $"{appLabel} — {queued} queued ({needsDecision} need decision)"
                : $"{appLabel} — {queued} queued • {running} watching")
            : $"{appLabel} ({running} watching, {folders.Count - running} paused)";

        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    private void RebuildMenu()
    {
        _menu.Items.Clear();

        var queue = _orchestrator.GetQueueItems();
        int queuedCount = queue.Count;
        int needsDecisionCount = queue.Count(i => i.Status == QueueItemStatus.NeedsDecision);

        var openLabel = queuedCount == 0
            ? "Open Filing Queue"
            : needsDecisionCount > 0
                ? $"Open Filing Queue ({queuedCount} queued, {needsDecisionCount} need decision)"
                : $"Open Filing Queue ({queuedCount} queued)";

        var openItem = new ToolStripMenuItem(openLabel)
        {
            Font = new Font(_menu.Font, FontStyle.Bold)
        };
        openItem.Click += (_, _) => _onOpenQueue();
        _menu.Items.Add(openItem);

        _menu.Items.Add(new ToolStripSeparator());

        var folders = _orchestrator.GetMonitoredFolders();
        if (folders.Count == 0)
        {
            var none = new ToolStripMenuItem("No monitored folders") { Enabled = false };
            _menu.Items.Add(none);
        }
        else
        {
            bool anyRunning = folders.Any(f => !f.IsPaused);
            bool anyPaused = folders.Any(f => f.IsPaused);

            if (anyRunning)
            {
                var pauseAllItem = new ToolStripMenuItem("Pause All Monitored Folders");
                pauseAllItem.Click += (_, _) => _orchestrator.SetAllMonitoredFoldersPaused(true);
                _menu.Items.Add(pauseAllItem);
            }
            if (anyPaused)
            {
                var resumeAllItem = new ToolStripMenuItem("Resume All Monitored Folders");
                resumeAllItem.Click += (_, _) => _orchestrator.SetAllMonitoredFoldersPaused(false);
                _menu.Items.Add(resumeAllItem);
            }

            _menu.Items.Add(new ToolStripSeparator());

            var header = new ToolStripMenuItem("Monitored Folders (click to pause/resume)") { Enabled = false };
            _menu.Items.Add(header);

            foreach (var folder in folders)
            {
                var leaf = Path.GetFileName(folder.RootPath);
                if (string.IsNullOrWhiteSpace(leaf)) leaf = folder.RootPath;

                var autoSuffix = folder.AutoFileEnabled ? " • Auto" : string.Empty;
                var label = folder.IsPaused
                    ? $"[Paused{autoSuffix}] Resume \"{leaf}\""
                    : $"[Running{autoSuffix}] Pause \"{leaf}\"";

                var folderId = folder.Id;
                var nextPaused = !folder.IsPaused;

                var item = new ToolStripMenuItem(label)
                {
                    ToolTipText = folder.AutoFileEnabled
                        ? $"{folder.RootPath} ({folder.AutoFileDisplay})"
                        : folder.RootPath
                };
                item.Click += (_, _) => _orchestrator.SetMonitoredFolderPaused(folderId, nextPaused);
                _menu.Items.Add(item);
            }
        }

        _menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Exit Autofiler II");
        exitItem.Click += (_, _) => _onExit();
        _menu.Items.Add(exitItem);
    }

    private static Icon CreateTrayIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/autofiler.ico", UriKind.Absolute);
            var streamInfo = System.Windows.Application.GetResourceStream(uri);
            if (streamInfo?.Stream is not null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream, new Size(32, 32));
            }
        }
        catch
        {
            // Fall through to executable icon / drawn fallback
        }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                var associated = Icon.ExtractAssociatedIcon(exePath);
                if (associated is not null)
                    return associated;
            }
        }
        catch
        {
            // Fall through to drawn fallback
        }

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(29, 78, 216));
            g.FillRectangle(bg, 2, 6, 28, 22);
            using var tab = new SolidBrush(Color.FromArgb(59, 130, 246));
            g.FillRectangle(tab, 2, 3, 12, 5);
            using var white = new SolidBrush(Color.White);
            using var font = new Font("Segoe UI", 11, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString("AF", font, white, 5, 10);
        }
        var hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _orchestrator.MonitoredFoldersChanged -= OnStateChanged;
        _orchestrator.QueueChanged -= OnStateChanged;
        _orchestrator.MonitoredItemQueued -= OnMonitoredItemQueued;
        _orchestrator.MonitoredItemAutoFiled -= OnMonitoredItemAutoFiled;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
