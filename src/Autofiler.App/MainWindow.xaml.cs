using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autofiler.App.Dialogs;
using Autofiler.Core.Models;
using Autofiler.Core.Services;
using Autofiler.Core.Storage;
using WinForms = System.Windows.Forms;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDragDropEffects = System.Windows.DragDropEffects;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Autofiler.App;

public partial class MainWindow : Window
{
    private readonly QueueOrchestrator _orchestrator;
    private readonly Action _requestExit;
    private readonly StorageLocationInfo? _storageLocation;
    private readonly ExplorerContextMenuService _explorerService = new();
    private readonly StartupRegistrationService _startupService = new();
    private bool _pendingRestoreMaximized;
    private string? _selectedQueueItemId;
    private HashSet<string> _selectedQueueItemIds = new(StringComparer.Ordinal);
    private string? _lastInspectorFingerprint;
    private string? _selectedHistoryId;
    private string? _selectedProfileId;
    private string? _selectedMonitoredId;
    private ProfileOverride? _editingMonitoredOverride;
    private bool _suppressEvents;
    private List<string> _allModelsForProvider = new();
    private ListCollectionView? _modelsView;
    private string _activeModelFilterQuery = string.Empty;
    private bool _isUpdatingModelCombo;
    private bool _isFilteringByTyping;
    private CancellationTokenSource? _modelLoadCts;
    private int _queueRefreshPending;
    private bool _deferredRefreshOnMenuClose;
    private bool _isConsolidatingFolders;

    public MainWindow(QueueOrchestrator orchestrator, Action requestExit, StorageLocationInfo? storageLocation = null)
    {
        InitializeComponent();
        _orchestrator = orchestrator;
        _requestExit = requestExit;
        _storageLocation = storageLocation;

        if (_orchestrator.Database.IsPortableMode)
            Title = "Autofiler II (Portable)";

        RestoreWindowLayout();

        QueueContextMenu.Closed += (_, _) =>
        {
            if (_deferredRefreshOnMenuClose)
            {
                _deferredRefreshOnMenuClose = false;
                RefreshQueue();
            }
        };

        _orchestrator.QueueChanged += (_, _) => ScheduleRefreshQueue();
        _orchestrator.HistoryChanged += (_, _) => RunOnUi(RefreshHistory);
        _orchestrator.MonitoredFoldersChanged += (_, _) => RunOnUi(RefreshMonitoredFolders);
        _orchestrator.ActiveProfileChanged += (_, _) => RunOnUi(OnActiveProfileChanged);
        _orchestrator.MonitoredItemAutoFiled += (_, e) => RunOnUi(() =>
        {
            var fileName = Path.GetFileName(e.Outcome.DestinationPath ?? e.Outcome.SourcePath);
            var destDir = Path.GetDirectoryName(e.Outcome.DestinationPath ?? string.Empty);
            var destLeaf = string.IsNullOrWhiteSpace(destDir) ? string.Empty : Path.GetFileName(destDir);
            SetStatus($"Auto-filed \"{fileName}\" -> {(string.IsNullOrWhiteSpace(destLeaf) ? destDir : destLeaf)} ({e.ConfidencePercent}%).");
        });
        _orchestrator.AnalysisProgressChanged += (_, e) => RunOnUi(() =>
        {
            if (!e.IsCompleted)
            {
                var counter = e.TotalCount > 1 ? $" ({e.CurrentIndex}/{e.TotalCount})" : string.Empty;
                SetStatus($"Analyzing{counter}: {e.FileName}...");
            }
        });

        Loaded += (_, _) =>
        {
            if (_pendingRestoreMaximized)
            {
                _pendingRestoreMaximized = false;
                WindowState = WindowState.Maximized;
            }
            RefreshAll();
        };
    }

    private void RunOnUi(Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        if (Dispatcher.CheckAccess())
            action();
        else
            _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, action);
    }

    private void ScheduleRefreshQueue()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        if (Dispatcher.CheckAccess())
        {
            Interlocked.Exchange(ref _queueRefreshPending, 0);
            _deferredRefreshOnMenuClose = false;
            RefreshQueue();
            return;
        }

        if (Interlocked.Exchange(ref _queueRefreshPending, 1) == 0)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, () =>
            {
                Interlocked.Exchange(ref _queueRefreshPending, 0);
                if (!IsLoaded)
                    return;

                if (QueueContextMenu.IsOpen)
                {
                    _deferredRefreshOnMenuClose = true;
                    return;
                }

                RefreshQueue();
            });
        }
    }

    public void SelectQueueTab()
    {
        MainTabs.SelectedIndex = 0;
    }

    public void SelectHistoryTab()
    {
        MainTabs.SelectedIndex = 2;
    }

    private void RestoreWindowLayout()
    {
        var settings = _orchestrator.Database.GetSettings();

        if (settings.WindowWidth is >= 1040 and <= 10000)
            Width = settings.WindowWidth.Value;
        if (settings.WindowHeight is >= 680 and <= 10000)
            Height = settings.WindowHeight.Value;

        if (settings.WindowLeft.HasValue && settings.WindowTop.HasValue)
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vRight = vLeft + SystemParameters.VirtualScreenWidth;
            double vBottom = vTop + SystemParameters.VirtualScreenHeight;

            double savedLeft = settings.WindowLeft.Value;
            double savedTop = settings.WindowTop.Value;

            if (savedLeft + Width > vLeft + 80 && savedLeft < vRight - 80 &&
                savedTop + Height > vTop + 80 && savedTop < vBottom - 80)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = savedLeft;
                Top = savedTop;
            }
        }

        _pendingRestoreMaximized = settings.WindowMaximized;

        if (settings.QueueLeftColumnWidth is >= 360 and <= 5000)
            QueueLeftCol.Width = new GridLength(settings.QueueLeftColumnWidth.Value, GridUnitType.Pixel);

        if (settings.HistoryLeftColumnWidth is >= 360 and <= 5000)
            HistoryLeftCol.Width = new GridLength(settings.HistoryLeftColumnWidth.Value, GridUnitType.Pixel);
    }

    public void SaveWindowLayout()
    {
        try
        {
            var settings = _orchestrator.Database.GetSettings();
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            if (!bounds.IsEmpty && bounds.Width >= MinWidth && bounds.Height >= MinHeight)
            {
                settings.WindowLeft = bounds.Left;
                settings.WindowTop = bounds.Top;
                settings.WindowWidth = bounds.Width;
                settings.WindowHeight = bounds.Height;
            }

            settings.WindowMaximized = WindowState == WindowState.Maximized;

            if (QueueLeftCol.ActualWidth >= 360)
                settings.QueueLeftColumnWidth = QueueLeftCol.ActualWidth;
            if (HistoryLeftCol.ActualWidth >= 360)
                settings.HistoryLeftColumnWidth = HistoryLeftCol.ActualWidth;

            _orchestrator.Database.SaveSettings(settings);
        }
        catch
        {
            // Never block window close/exit on layout persistence
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        SaveWindowLayout();

        var app = (App)System.Windows.Application.Current;
        if (app.IsExplicitExit)
            return;

        var settings = _orchestrator.Database.GetSettings();
        if (settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            _requestExit();
        }
    }

    private void Window_PreviewDragOver(object sender, WpfDragEventArgs e)
    {
        if (e.Data.GetDataPresent(WpfDataFormats.FileDrop))
        {
            e.Effects = WpfDragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = WpfDragDropEffects.None;
        }
    }

    private async void Window_Drop(object sender, WpfDragEventArgs e)
    {
        if (!e.Data.GetDataPresent(WpfDataFormats.FileDrop))
            return;

        if (e.Data.GetData(WpfDataFormats.FileDrop) is not string[] paths || paths.Length == 0)
            return;

        e.Handled = true;
        SelectQueueTab();
        SetStatus($"Analyzing {paths.Length} dropped item(s)...");
        try
        {
            var queued = await _orchestrator.QueueDroppedPathsAsync(paths);
            SetStatus($"Queued {queued.Count} eligible file(s) from drag-and-drop.");
        }
        catch (Exception ex)
        {
            SetStatus($"Drop error: {ex.Message}");
            System.Windows.MessageBox.Show(this, ex.Message, "Could Not Queue Dropped Items",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        // Ctrl+F focuses search on Queue or History tab
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (MainTabs.SelectedIndex == 0)
            {
                QueueSearchBox.Focus();
                QueueSearchBox.SelectAll();
                e.Handled = true;
                return;
            }
            if (MainTabs.SelectedIndex == 2)
            {
                HistorySearchBox.Focus();
                HistorySearchBox.SelectAll();
                e.Handled = true;
                return;
            }
        }

        // Do not intercept shortcuts while user is typing in an editable input control
        if (IsEditingTextInput())
            return;

        // Filing Queue shortcuts
        if (MainTabs.SelectedIndex == 0)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                FileSelectedOrSingleShortcut();
                e.Handled = true;
                return;
            }

            if (Keyboard.Modifiers == ModifierKeys.None)
            {
                switch (e.Key)
                {
                    case Key.Delete:
                        RemoveQueueItemBtn_Click(this, new RoutedEventArgs());
                        e.Handled = true;
                        break;
                    case Key.D:
                        ToggleDeferBtn_Click(this, new RoutedEventArgs());
                        e.Handled = true;
                        break;
                    case Key.O:
                        OpenSelectedQueueFileBtn_Click(this, new RoutedEventArgs());
                        e.Handled = true;
                        break;
                    case Key.E:
                        RevealSelectedQueueFileBtn_Click(this, new RoutedEventArgs());
                        e.Handled = true;
                        break;
                    case Key.D1:
                    case Key.NumPad1:
                        SelectDestinationCandidateByIndex(0);
                        e.Handled = true;
                        break;
                    case Key.D2:
                    case Key.NumPad2:
                        SelectDestinationCandidateByIndex(1);
                        e.Handled = true;
                        break;
                    case Key.D3:
                    case Key.NumPad3:
                        SelectDestinationCandidateByIndex(2);
                        e.Handled = true;
                        break;
                }
            }
        }
        else if (MainTabs.SelectedIndex == 2 && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Delete)
        {
            RemoveHistoryBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private static bool IsEditingTextInput()
    {
        var focused = Keyboard.FocusedElement;
        if (focused is System.Windows.Controls.TextBox tb && !tb.IsReadOnly)
            return true;
        if (focused is PasswordBox)
            return true;
        if (focused is System.Windows.Controls.ComboBox combo && combo.IsEditable)
            return true;
        return false;
    }

    private void FileSelectedOrSingleShortcut()
    {
        var selected = QueueGrid.SelectedItems.Cast<QueueRowVm>().ToList();
        if (selected.Count == 0) return;

        if (selected.Count == 1)
        {
            if (selected[0].Item.IsReadyToFile)
                FileSingleItemBtn_Click(this, new RoutedEventArgs());
            return;
        }

        var readyIds = selected.Where(r => r.Item.IsReadyToFile).Select(r => r.Id).ToList();
        if (readyIds.Count == 0)
        {
            SetStatus("None of the selected items are ready to file yet.");
            return;
        }

        var result = _orchestrator.FileReadyItems(readyIds);
        HandleBatchFilingResult(result, "selected items");
    }

    private void HandleBatchFilingResult(BatchFilingResult result, string scopeLabel)
    {
        if (result.FailedCount == 0)
        {
            SetStatus($"Filed {result.SucceededCount} file(s) successfully.");
            return;
        }

        var missingIds = result.Outcomes
            .Where(o => !o.Succeeded && o.IsSourceMissing && !string.IsNullOrWhiteSpace(o.QueueItemId))
            .Select(o => o.QueueItemId)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var details = string.Join("\n", result.Outcomes.Select(o =>
            $"{(o.Succeeded ? "[OK]" : "[FAILED]")} {Path.GetFileName(o.SourcePath)}: {o.Message}"));
        SetStatus($"Batch completed: {result.SucceededCount} succeeded, {result.FailedCount} failed.");

        if (missingIds.Count > 0)
        {
            var prompt = $"Filing {scopeLabel} completed with partial results:\n\n{details}\n\n" +
                $"Remove the {missingIds.Count} missing file(s) from the Filing Queue?";
            var confirm = System.Windows.MessageBox.Show(
                this,
                prompt,
                "Batch Filing Report",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm == MessageBoxResult.Yes)
            {
                int removed = _orchestrator.RemoveQueueItems(missingIds);
                SetStatus($"Batch completed ({result.SucceededCount} filed). Removed {removed} missing item(s) from queue.");
            }
            return;
        }

        System.Windows.MessageBox.Show(this,
            $"Filing {scopeLabel} completed with partial results:\n\n{details}",
            "Batch Filing Report", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void SelectDestinationCandidateByIndex(int index)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        var item = _orchestrator.GetQueueItem(_selectedQueueItemId);
        if (item is null || index < 0 || index >= item.DestinationCandidates.Count)
            return;

        var candidate = item.DestinationCandidates[index];
        _orchestrator.SelectDestinationCandidate(item.Id, candidate.FolderPath);
        SetStatus($"Selected destination #{index + 1}: {candidate.RelativePath}");
    }

    private void OpenFileWithDefaultApp(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            SetStatus("File does not exist on disk.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open file: {ex.Message}");
            System.Windows.MessageBox.Show(this, $"Could not open file:\n{ex.Message}", "Open File",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RevealFileInExplorer(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        try
        {
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
            }
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                else
                    SetStatus("File and parent folder no longer exist on disk.");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open Explorer: {ex.Message}");
        }
    }

    private void OpenFolderInExplorer(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            SetStatus("Folder does not exist yet on disk.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folderPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open folder: {ex.Message}");
        }
    }

    private void RefreshAll()
    {
        RefreshHeaderSummary();
        RefreshQueue();
        RefreshMonitoredFolders();
        RefreshHistory();
        RefreshProfilesAndLibrary();
        RefreshSettingsTab();
    }

    private void OnActiveProfileChanged()
    {
        RefreshHeaderSummary();
        RefreshProfilesListActiveBadges();
        UpdateProfileActiveOverridesBanner();
    }

    private void RefreshHeaderSummary()
    {
        var active = _orchestrator.GetActiveProfile();
        var activeOverride = _orchestrator.GetActiveProfileOverride();
        var displayName = _orchestrator.GetActiveProfileDisplayName();
        bool hasKey = _orchestrator.Credentials.HasApiKey(active.AiProvider);
        var modeNote = hasKey ? "API key configured" : "Local evidence engine (no API key)";

        ActiveProfileSummaryText.Text = $"Active Profile: {displayName}  •  AI: {active.AiProvider} / {active.AiModel} ({modeNote})";
        if (activeOverride is { HasOverrides: true })
        {
            ActiveProfileSummaryText.ToolTip = $"Custom active overrides ({activeOverride.OverrideCount}): {string.Join(", ", activeOverride.GetOverriddenSettingNames())}";
            ResetActiveOverridesBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ActiveProfileSummaryText.ToolTip = null;
            ResetActiveOverridesBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void CustomizeActiveProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        var baseProfile = _orchestrator.GetActiveBaseProfile();
        var currentOverride = _orchestrator.GetActiveProfileOverride();

        var dlg = new ProfileOverrideDialog(
            _orchestrator,
            baseProfile,
            currentOverride,
            title: "Custom Overrides — Active Profile",
            subtitle: "Enable custom rules, exclusions, AI model, thresholds, or prompts for the active profile without modifying it or creating a new profile.",
            confirmButtonText: "Apply Active Overrides",
            showActivateCurrentOption: false)
        {
            Owner = this
        };

        if (dlg.ShowDialog() != true)
            return;

        var selectedBase = dlg.SelectedBaseProfile;
        _orchestrator.ActivateCustomProfile(selectedBase, dlg.ResultOverride);
        var displayName = _orchestrator.GetActiveProfileDisplayName();

        if (dlg.ResultOverride is { HasOverrides: true } ov)
            SetStatus($"Activated \"{displayName}\" ({ov.GetSummaryText()}).");
        else
            SetStatus($"Active profile \"{displayName}\" is using its saved settings (no overrides).");
    }

    private void ResetActiveOverridesBtn_Click(object sender, RoutedEventArgs e)
    {
        var baseProfile = _orchestrator.GetActiveBaseProfile();
        _orchestrator.SetActiveProfileOverride(null);
        SetStatus($"Cleared active profile overrides. Using saved settings for \"{baseProfile.Name}\".");
    }

    // ==================== TAB 1: FILING QUEUE ====================

    private void RefreshQueue()
    {
        var items = _orchestrator.GetQueueItems();
        var filtered = ApplyQueueFilters(items);
        var rows = filtered.Select(i => new QueueRowVm(i)).ToList();

        var gridScrollViewer = FindVisualChild<ScrollViewer>(QueueGrid);
        double savedVerticalOffset = gridScrollViewer?.VerticalOffset ?? 0;

        _suppressEvents = true;
        QueueGrid.ItemsSource = rows;

        int analyzingCount = items.Count(i => i.Status == QueueItemStatus.Analyzing);
        int readyCount = items.Count(i => i.IsReadyToFile);
        int needsDecision = items.Count(i => i.Status == QueueItemStatus.NeedsDecision);
        int deferred = items.Count(i => i.Status == QueueItemStatus.Deferred);
        int errors = items.Count(i => i.Status == QueueItemStatus.Error);
        int missingCount = CountMissingQueueItems(items);

        bool isFiltered = !string.IsNullOrWhiteSpace(QueueSearchBox.Text) || QueueStatusFilterCombo.SelectedIndex > 0;
        ClearQueueFilterBtn.Visibility = isFiltered ? Visibility.Visible : Visibility.Collapsed;

        var prefix = isFiltered ? $"Showing {rows.Count} of {items.Count}  •  " : string.Empty;
        QueueCountsText.Text = $"{prefix}{items.Count} queued"
            + (analyzingCount > 0 ? $"  •  {analyzingCount} analyzing" : string.Empty)
            + $"  •  {readyCount} ready  •  {needsDecision} need decision"
            + (deferred > 0 ? $"  •  {deferred} deferred" : string.Empty)
            + (errors > 0 ? $"  •  {errors} {(errors == 1 ? "error" : "errors")}" : string.Empty);

        FileReadyBtn.Content = readyCount == 1 ? "File 1 file" : $"File {readyCount} files";
        FileReadyBtn.IsEnabled = readyCount > 0;
        ClearQueueBtn.IsEnabled = items.Count > 0;
        RemoveMissingBtn.Visibility = missingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        RemoveMissingBtn.Content = missingCount == 1 ? "Remove Missing (1)" : $"Remove Missing ({missingCount})";

        // Re-select previous item(s) if still present
        var matchingRows = _selectedQueueItemIds.Count > 0
            ? rows.Where(r => _selectedQueueItemIds.Contains(r.Id)).ToList()
            : new List<QueueRowVm>();

        QueueRowVm? primarySelect = null;
        if (matchingRows.Count > 1)
        {
            QueueGrid.SelectedItems.Clear();
            foreach (var row in matchingRows)
                QueueGrid.SelectedItems.Add(row);

            primarySelect = matchingRows.FirstOrDefault(r => r.Id == _selectedQueueItemId) ?? matchingRows[0];
            _selectedQueueItemId = primarySelect.Id;
            _selectedQueueItemIds = matchingRows.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        }
        else
        {
            primarySelect = matchingRows.FirstOrDefault()
                ?? (!string.IsNullOrWhiteSpace(_selectedQueueItemId) ? rows.FirstOrDefault(r => r.Id == _selectedQueueItemId) : null)
                ?? rows.FirstOrDefault();

            if (primarySelect is not null)
            {
                QueueGrid.SelectedItem = primarySelect;
                _selectedQueueItemId = primarySelect.Id;
                _selectedQueueItemIds = new HashSet<string>(StringComparer.Ordinal) { primarySelect.Id };
            }
            else
            {
                _selectedQueueItemId = null;
                _selectedQueueItemIds.Clear();
            }
        }

        if (savedVerticalOffset > 0 && gridScrollViewer is not null)
        {
            QueueGrid.UpdateLayout();
            gridScrollViewer.ScrollToVerticalOffset(savedVerticalOffset);
        }
        _suppressEvents = false;

        UpdateConsolidateFoldersButtonState(items);
        RenderInspector(primarySelect?.Item);
    }

    private void UpdateConsolidateFoldersButtonState(IReadOnlyList<QueueItem>? preloadedItems = null)
    {
        if (_isConsolidatingFolders)
        {
            ConsolidateFoldersBtn.IsEnabled = false;
            return;
        }

        var items = preloadedItems ?? _orchestrator.GetQueueItems();
        var selectedFilter = _selectedQueueItemIds.Count >= 2 ? _selectedQueueItemIds : null;
        var targets = QueueOrchestrator.GetConsolidatableCohortItems(
            items,
            selectedFilter,
            scopeSingleSelectionToRoot: false);

        ConsolidateFoldersBtn.IsEnabled = targets.Count >= 2;
        ConsolidateFoldersBtn.ToolTip = selectedFilter is not null
            ? (targets.Count >= 2
                ? $"Consolidate proposed folders across {targets.Count} selected item(s) sharing a root folder"
                : "Select at least 2 items with proposed folders in the same root folder to consolidate")
            : (targets.Count >= 2
                ? $"Consolidate proposed folders across {targets.Count} pending item(s) in the queue"
                : "Requires at least 2 pending items with proposed folders in the same root folder");
    }

    private static int CountMissingQueueItems(IReadOnlyList<QueueItem> items)
    {
        bool checkDisk = items.Count <= 250;
        return items.Count(i =>
            i.HasMissingFileError ||
            (checkDisk && i.Status != QueueItemStatus.Analyzing && !File.Exists(i.CurrentFullPath)));
    }

    private List<QueueItem> ApplyQueueFilters(List<QueueItem> items)
    {
        IEnumerable<QueueItem> query = items;

        var statusTag = (QueueStatusFilterCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (!string.IsNullOrWhiteSpace(statusTag) && !string.Equals(statusTag, "All", StringComparison.OrdinalIgnoreCase) &&
            Enum.TryParse<QueueItemStatus>(statusTag, out var targetStatus))
        {
            query = query.Where(i => i.Status == targetStatus);
        }

        var search = QueueSearchBox.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(i =>
                i.OriginalFileName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.PlannedFileName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.PlannedDestinationDisplay.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.CurrentFolderPath.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        return query.ToList();
    }

    private void QueueFilter_Changed(object sender, EventArgs e)
    {
        if (_suppressEvents || !IsLoaded) return;
        RefreshQueue();
    }

    private void ClearQueueFilterBtn_Click(object sender, RoutedEventArgs e)
    {
        _suppressEvents = true;
        QueueSearchBox.Text = string.Empty;
        QueueStatusFilterCombo.SelectedIndex = 0;
        _suppressEvents = false;
        RefreshQueue();
    }

    private void QueueGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        var selectedRows = GetSelectedQueueRows();
        _selectedQueueItemIds = selectedRows.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var row = QueueGrid.SelectedItem as QueueRowVm ?? selectedRows.FirstOrDefault();
        _selectedQueueItemId = row?.Id;
        UpdateConsolidateFoldersButtonState();
        RenderInspector(row?.Item);
    }

    private List<QueueRowVm> GetSelectedQueueRows()
        => QueueGrid.SelectedItems.Cast<QueueRowVm>().ToList();

    private IReadOnlyList<QueueRowVm> GetVisibleQueueRows()
        => QueueGrid.ItemsSource as IReadOnlyList<QueueRowVm> ?? Array.Empty<QueueRowVm>();

    private static string EscapeMenuHeader(string text)
        => text.Replace("_", "__");

    private static T? FindVisualParent<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent is null)
            return null;

        int childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < childCount; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    private void QueueGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var row = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row is null)
            return;

        if (row.IsSelected)
        {
            // Keep existing multi-selection intact when right-clicking a selected row
            if (QueueGrid.SelectedItems.Count > 1)
            {
                if (!QueueGrid.IsKeyboardFocusWithin)
                    QueueGrid.Focus();
                e.Handled = true;
            }
            return;
        }

        // Right-clicking an unselected row selects it before opening the context menu
        QueueGrid.SelectedItems.Clear();
        row.IsSelected = true;
        QueueGrid.SelectedItem = row.Item;
        if (!QueueGrid.IsKeyboardFocusWithin)
            QueueGrid.Focus();
        e.Handled = true;
    }

    private void QueueGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var allVisible = GetVisibleQueueRows();
        if (allVisible.Count == 0)
        {
            e.Handled = true;
            return;
        }

        var selected = GetSelectedQueueRows();
        var selectedItems = selected.Select(r => r.Item).ToList();
        int count = selected.Count;

        // 1. Filing & Approval
        int readyCount = selectedItems.Count(i => i.IsReadyToFile);
        QueueCtxFileSelected.Header = count <= 1
            ? "File This Item (Ctrl+Enter)"
            : (readyCount == count
                ? $"File {readyCount} Selected (Ctrl+Enter)"
                : $"File {readyCount} Ready of {count} Selected (Ctrl+Enter)");
        QueueCtxFileSelected.IsEnabled = readyCount > 0;

        int acceptTopCount = selectedItems.Count(QueueOrchestrator.CanAcceptTopDestination);
        QueueCtxAcceptTopDest.Header = count <= 1
            ? "Accept Top Suggested Destination"
            : $"Accept Top Suggested Destination ({acceptTopCount})";
        QueueCtxAcceptTopDest.IsEnabled = acceptTopCount > 0;
        QueueCtxAcceptTopDest.Visibility = acceptTopCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        int proposedCount = selectedItems.Count(QueueOrchestrator.HasPendingProposedNewFolder);
        bool showProposedNew = QueueOrchestrator.ShouldShowAcceptProposedNewFolders(selectedItems);
        QueueCtxAcceptProposedNew.Header = proposedCount == 1
            ? "Accept Proposed New Folder"
            : $"Accept Proposed New Folders ({proposedCount})";
        QueueCtxAcceptProposedNew.IsEnabled = showProposedNew;
        QueueCtxAcceptProposedNew.Visibility = showProposedNew ? Visibility.Visible : Visibility.Collapsed;

        var allQueueItems = _orchestrator.GetQueueItems();
        var selectedIdSet = selected.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var consolidateTargets = QueueOrchestrator.GetConsolidatableCohortItems(
            allQueueItems,
            selectedIdSet,
            scopeSingleSelectionToRoot: count == 1);

        if (consolidateTargets.Count >= 2)
        {
            QueueCtxConsolidateProposed.Header = count >= 2
                ? $"Consolidate Proposed Folders ({consolidateTargets.Count})"
                : $"Consolidate Proposed Folders in Root ({consolidateTargets.Count})";
            QueueCtxConsolidateProposed.Visibility = Visibility.Visible;
            QueueCtxConsolidateProposed.IsEnabled = !_isConsolidatingFolders;
            QueueCtxConsolidateProposed.ToolTip = count >= 2
                ? "Group proposed folders across the selected items into fewer cohesive folders"
                : "Group proposed folders across all pending items sharing this root folder into fewer cohesive folders";
        }
        else
        {
            QueueCtxConsolidateProposed.Visibility = Visibility.Collapsed;
            QueueCtxConsolidateProposed.IsEnabled = false;
        }

        // 2. Destination & Filename Submenus
        QueueCtxSetDestinationMenu.Header = count <= 1
            ? "Set Destination"
            : $"Set Destination ({count} Selected)";
        QueueCtxSetDestinationMenu.IsEnabled = count > 0;
        PopulateSetDestinationSubmenu(selected);

        QueueCtxFilenameMenu.Header = count <= 1
            ? "Filename"
            : $"Filename ({count} Selected)";
        QueueCtxFilenameMenu.IsEnabled = count > 0;

        int applicableTopFilenames = selectedItems.Count(QueueOrchestrator.CanApplyTopSuggestedFilename);
        QueueCtxUseTopFilename.Header = count <= 1
            ? "Use Top Suggested Filename"
            : $"Use Top Suggested Filenames ({applicableTopFilenames})";
        QueueCtxUseTopFilename.IsEnabled = applicableTopFilenames > 0;

        QueueCtxKeepOriginalFilename.Header = count <= 1
            ? "Keep Original Filename"
            : $"Keep Original Filenames ({count})";
        QueueCtxKeepOriginalFilename.IsEnabled = count > 0;

        QueueCtxBatchRename.Header = count <= 1
            ? "Batch Rename..."
            : $"Batch Rename {count} Selected...";
        QueueCtxBatchRename.IsEnabled = count > 0;

        // 3. Status & Reprocessing
        int deferrable = selectedItems.Count(i =>
            !i.IsDeferred && i.Status is not (QueueItemStatus.Analyzing or QueueItemStatus.Filed));
        int undeferrable = selectedItems.Count(i =>
            i.IsDeferred && i.Status is not (QueueItemStatus.Analyzing or QueueItemStatus.Filed));

        QueueCtxDeferSelected.Header = count <= 1 ? "Defer (D)" : $"Defer {deferrable} Selected";
        QueueCtxDeferSelected.Visibility = (count == 0 || deferrable > 0) ? Visibility.Visible : Visibility.Collapsed;
        QueueCtxDeferSelected.IsEnabled = deferrable > 0;

        QueueCtxUndeferSelected.Header = count <= 1 ? "Undefer (D)" : $"Undefer {undeferrable} Selected";
        QueueCtxUndeferSelected.Visibility = undeferrable > 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueCtxUndeferSelected.IsEnabled = undeferrable > 0;

        var activeProfile = _orchestrator.GetActiveProfile();
        QueueCtxReprocessMenu.Header = count <= 1
            ? "Reprocess"
            : $"Reprocess ({count} Selected)";
        QueueCtxReprocessMenu.IsEnabled = count > 0;
        PopulateReprocessSubmenu(activeProfile, count);

        // 4. File / Explorer / Clipboard Utilities
        if (count == 1)
        {
            QueueCtxOpenFile.Visibility = Visibility.Visible;
            QueueCtxOpenFile.Header = "Open File (O)";
            QueueCtxOpenFile.IsEnabled = File.Exists(selectedItems[0].CurrentFullPath);

            QueueCtxRevealInExplorer.Header = "Reveal in Explorer (E)";
            QueueCtxRevealInExplorer.IsEnabled =
                File.Exists(selectedItems[0].CurrentFullPath) || Directory.Exists(selectedItems[0].CurrentFolderPath);
        }
        else if (count > 1)
        {
            QueueCtxOpenFile.Visibility = Visibility.Collapsed;
            QueueCtxOpenFile.IsEnabled = false;

            var uniqueCurrentFolders = GetDistinctExistingCurrentFolders(selectedItems);
            QueueCtxRevealInExplorer.Header = uniqueCurrentFolders.Count <= 1
                ? "Reveal Folder in Explorer (E)"
                : $"Reveal Folders in Explorer ({uniqueCurrentFolders.Count})";
            QueueCtxRevealInExplorer.IsEnabled = uniqueCurrentFolders.Count > 0;
        }
        else
        {
            QueueCtxOpenFile.Visibility = Visibility.Collapsed;
            QueueCtxOpenFile.IsEnabled = false;
            QueueCtxRevealInExplorer.Header = "Reveal in Explorer (E)";
            QueueCtxRevealInExplorer.IsEnabled = false;
        }

        var existingPlannedFolders = GetDistinctExistingPlannedDestinations(selectedItems);
        QueueCtxOpenPlannedDest.Visibility = existingPlannedFolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueCtxOpenPlannedDest.Header = existingPlannedFolders.Count <= 1
            ? "Open Planned Destination Folder"
            : $"Open Planned Destination Folders ({existingPlannedFolders.Count})";
        QueueCtxOpenPlannedDest.IsEnabled = existingPlannedFolders.Count > 0;

        QueueCtxCopyPaths.Header = count <= 1 ? "Copy File Path" : $"Copy {count} File Paths";
        QueueCtxCopyPaths.IsEnabled = count > 0;

        // 5. Selection & Remove
        PopulateQueueSelectSubmenu(allVisible, selected);

        QueueCtxRemove.Header = count <= 1
            ? "Remove from Queue (Del)"
            : $"Remove {count} Selected from Queue (Del)";
        QueueCtxRemove.IsEnabled = count > 0;

        int missingCount = CountMissingQueueItems(allQueueItems);
        QueueCtxRemoveMissing.Visibility = missingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueCtxRemoveMissing.Header = missingCount == 1
            ? "Remove Missing File (1)"
            : $"Remove Missing Files ({missingCount})";
    }

    private void PopulateSetDestinationSubmenu(IReadOnlyList<QueueRowVm> selected)
    {
        QueueCtxSetDestinationMenu.Items.Clear();

        var browseItem = new MenuItem { Header = "Browse Folder..." };
        browseItem.Click += BulkSetDestinationBtn_Click;
        QueueCtxSetDestinationMenu.Items.Add(browseItem);

        var enterPathItem = new MenuItem { Header = "Enter New Path..." };
        enterPathItem.Click += BulkEnterNewPathBtn_Click;
        QueueCtxSetDestinationMenu.Items.Add(enterPathItem);

        var keepInPlaceItem = new MenuItem
        {
            Header = selected.Count <= 1 ? "Keep in Place" : $"Keep {selected.Count} Selected in Place",
            IsEnabled = selected.Count > 0
        };
        keepInPlaceItem.Click += BulkKeepInPlaceBtn_Click;
        QueueCtxSetDestinationMenu.Items.Add(keepInPlaceItem);

        if (selected.Count == 0)
            return;

        QueueCtxSetDestinationMenu.Items.Add(new Separator());

        var common = QueueOrchestrator.FindCommonDestinationCandidates(selected.Select(r => r.Item), maxResults: 8);
        if (common.Count == 0)
        {
            QueueCtxSetDestinationMenu.Items.Add(new MenuItem
            {
                Header = "(No suggested folders available)",
                IsEnabled = false
            });
            return;
        }

        foreach (var opt in common)
        {
            var newTag = opt.IsProposedNewFolder ? " [New]" : string.Empty;
            var stats = selected.Count > 1
                ? $" ({opt.MatchCount}/{opt.TotalSelectedCount} files • {opt.AverageScorePercent}%)"
                : $" ({opt.AverageScorePercent}%)";

            var candidateMenu = new MenuItem
            {
                Header = EscapeMenuHeader($"{opt.RelativePath}{newTag}{stats}"),
                ToolTip = opt.FolderPath,
                Tag = opt.FolderPath
            };
            candidateMenu.Click += (_, _) =>
            {
                var ids = GetSelectedQueueRows().Select(r => r.Id).ToList();
                if (ids.Count == 0) return;
                int updated = _orchestrator.SetCustomDestinationFolderBulk(ids, opt.FolderPath);
                SetStatus($"Set destination to {opt.FolderPath} for {updated} item(s).");
            };
            QueueCtxSetDestinationMenu.Items.Add(candidateMenu);
        }
    }

    private void PopulateReprocessSubmenu(FilingProfile activeProfile, int selectedCount)
    {
        QueueCtxReprocessMenu.Items.Clear();

        var activeOverride = _orchestrator.GetActiveProfileOverride();
        var activeDisplayName = _orchestrator.GetActiveProfileDisplayName();
        var activeLabel = $"Active Profile ({activeDisplayName})";

        var activeItem = new MenuItem
        {
            Header = EscapeMenuHeader(activeLabel),
            FontWeight = FontWeights.SemiBold,
            ToolTip = activeOverride is { HasOverrides: true }
                ? $"Re-analyze using \"{activeDisplayName}\" ({activeProfile.AiProvider} / {activeProfile.AiModel}; {activeOverride.GetSummaryText()}) while preserving manual destination selections"
                : $"Re-analyze using \"{activeDisplayName}\" ({activeProfile.AiProvider} / {activeProfile.AiModel}) while preserving manual destination selections"
        };
        activeItem.Click += ReprocessQueueBtn_Click;
        QueueCtxReprocessMenu.Items.Add(activeItem);

        var resetItem = new MenuItem
        {
            Header = selectedCount <= 1
                ? "Reset Decisions & Reprocess"
                : $"Reset Decisions & Reprocess ({selectedCount})",
            ToolTip = $"Clear manual destination and filename selections and re-analyze using \"{activeDisplayName}\""
        };
        resetItem.Click += QueueCtxResetAndReprocess_Click;
        QueueCtxReprocessMenu.Items.Add(resetItem);

        var customItem = new MenuItem
        {
            Header = "Custom Rules & Prompts...",
            ToolTip = "Temporarily override any profile rules, AI model, or prompts for this reprocess without creating a new profile"
        };
        customItem.Click += QueueCtxReprocessCustom_Click;
        QueueCtxReprocessMenu.Items.Add(customItem);

        // When active overrides are enabled, also keep the unmodified saved base profile selectable below the separator
        bool hasActiveOverrides = activeOverride is { HasOverrides: true };
        var otherProfiles = _orchestrator.Database.GetProfiles()
            .Where(p => hasActiveOverrides || !string.Equals(p.Id, activeProfile.Id, StringComparison.Ordinal))
            .ToList();

        if (otherProfiles.Count > 0)
        {
            QueueCtxReprocessMenu.Items.Add(new Separator());
            foreach (var profile in otherProfiles)
            {
                var profileItem = new MenuItem
                {
                    Header = EscapeMenuHeader(profile.Name),
                    ToolTip = $"Reprocess selected items with {profile.Name} ({profile.AiProvider} / {profile.AiModel})"
                };
                var capturedProfile = profile;
                profileItem.Click += async (_, _) =>
                    await ReprocessSelectedWithProfileAsync(capturedProfile, preserveManualDestination: true);
                QueueCtxReprocessMenu.Items.Add(profileItem);
            }
        }
    }

    private void PopulateQueueSelectSubmenu(IReadOnlyList<QueueRowVm> allVisible, IReadOnlyList<QueueRowVm> selected)
    {
        QueueCtxSelectMenu.Items.Clear();

        var selectAll = new MenuItem { Header = $"Select All Visible ({allVisible.Count})" };
        selectAll.Click += (_, _) => SelectQueueRows(allVisible, $"Selected all {allVisible.Count} visible item(s).");
        QueueCtxSelectMenu.Items.Add(selectAll);

        QueueCtxSelectMenu.Items.Add(new Separator());

        AddStatusSelectMenuItem(allVisible, "All Ready", r => r.Item.IsReadyToFile);
        AddStatusSelectMenuItem(allVisible, "All Needs Decision", r => r.Item.Status == QueueItemStatus.NeedsDecision);
        AddStatusSelectMenuItem(allVisible, "All Deferred", r => r.Item.Status == QueueItemStatus.Deferred);
        AddStatusSelectMenuItem(allVisible, "All Errors", r => r.Item.Status == QueueItemStatus.Error);

        QueueCtxSelectMenu.Items.Add(new Separator());

        var primary = (QueueGrid.SelectedItem as QueueRowVm) ?? selected.FirstOrDefault();

        var sameFolderRows = primary is null
            ? new List<QueueRowVm>()
            : allVisible.Where(r => string.Equals(
                AutofilerDatabase.NormalizePath(r.Item.CurrentFolderPath),
                AutofilerDatabase.NormalizePath(primary.Item.CurrentFolderPath),
                StringComparison.OrdinalIgnoreCase)).ToList();

        var sameFolderMenu = new MenuItem
        {
            Header = $"Same Current Folder ({sameFolderRows.Count})",
            IsEnabled = sameFolderRows.Count > 0,
            ToolTip = primary?.Item.CurrentFolderPath
        };
        sameFolderMenu.Click += (_, _) =>
            SelectQueueRows(sameFolderRows, $"Selected {sameFolderRows.Count} item(s) in the same current folder.");
        QueueCtxSelectMenu.Items.Add(sameFolderMenu);

        var primaryDest = primary is null
            ? null
            : (primary.Item.IsKeepInPlace ? primary.Item.CurrentFolderPath : primary.Item.PlannedDestinationFolder);

        var sameDestRows = string.IsNullOrWhiteSpace(primaryDest)
            ? new List<QueueRowVm>()
            : allVisible.Where(r =>
            {
                var dest = r.Item.IsKeepInPlace ? r.Item.CurrentFolderPath : r.Item.PlannedDestinationFolder;
                return !string.IsNullOrWhiteSpace(dest) && string.Equals(
                    AutofilerDatabase.NormalizePath(dest),
                    AutofilerDatabase.NormalizePath(primaryDest),
                    StringComparison.OrdinalIgnoreCase);
            }).ToList();

        var sameDestMenu = new MenuItem
        {
            Header = $"Same Planned Destination ({sameDestRows.Count})",
            IsEnabled = sameDestRows.Count > 0,
            ToolTip = primaryDest
        };
        sameDestMenu.Click += (_, _) =>
            SelectQueueRows(sameDestRows, $"Selected {sameDestRows.Count} item(s) sharing the same planned destination.");
        QueueCtxSelectMenu.Items.Add(sameDestMenu);
    }

    private void AddStatusSelectMenuItem(
        IReadOnlyList<QueueRowVm> allVisible,
        string label,
        Func<QueueRowVm, bool> predicate)
    {
        var matches = allVisible.Where(predicate).ToList();
        var item = new MenuItem
        {
            Header = $"{label} ({matches.Count})",
            IsEnabled = matches.Count > 0
        };
        item.Click += (_, _) => SelectQueueRows(matches, $"Selected {matches.Count} item(s) ({label}).");
        QueueCtxSelectMenu.Items.Add(item);
    }

    private void SelectQueueRows(IReadOnlyList<QueueRowVm> targetRows, string statusMessage)
    {
        if (targetRows.Count == 0)
            return;

        _suppressEvents = true;
        QueueGrid.SelectedItems.Clear();
        foreach (var row in targetRows)
            QueueGrid.SelectedItems.Add(row);
        _selectedQueueItemIds = targetRows.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        _selectedQueueItemId = targetRows[0].Id;
        _suppressEvents = false;

        RenderInspector(targetRows[0].Item);
        SetStatus(statusMessage);
    }

    private static List<string> GetDistinctExistingCurrentFolders(IEnumerable<QueueItem> items)
    {
        return items
            .Select(i => i.CurrentFolderPath)
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> GetDistinctExistingPlannedDestinations(IEnumerable<QueueItem> items)
    {
        return items
            .Select(i => i.IsKeepInPlace ? i.CurrentFolderPath : i.PlannedDestinationFolder)
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Select(p => p!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void OpenFoldersInExplorerWithGuard(IReadOnlyList<string> folders, string contextLabel)
    {
        if (folders.Count == 0)
        {
            SetStatus("No existing folders to open.");
            return;
        }

        if (folders.Count > 3)
        {
            var confirm = System.Windows.MessageBox.Show(
                this,
                $"Open {folders.Count} separate File Explorer windows for {contextLabel}?",
                "Open Multiple Folders",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        foreach (var folder in folders)
            OpenFolderInExplorer(folder);
    }

    private void RenderInspector(QueueItem? item)
    {
        if (item is null)
        {
            _lastInspectorFingerprint = null;
            InspectorEmptyText.Visibility = Visibility.Visible;
            InspectorContent.Visibility = Visibility.Collapsed;
            return;
        }

        bool fileExists = File.Exists(item.CurrentFullPath);
        bool folderExists = Directory.Exists(item.CurrentFolderPath);
        var fingerprint = BuildInspectorFingerprint(item, fileExists, folderExists);
        if (string.Equals(_lastInspectorFingerprint, fingerprint, StringComparison.Ordinal))
            return;
        _lastInspectorFingerprint = fingerprint;

        InspectorEmptyText.Visibility = Visibility.Collapsed;
        InspectorContent.Visibility = Visibility.Visible;

        InspOriginalName.Text = item.OriginalFileName;
        InspCurrentFolder.Text = $"Current folder: {item.CurrentFolderPath}";
        InspOpenFileBtn.IsEnabled = fileExists;
        InspRevealBtn.IsEnabled = fileExists || folderExists;
        if (item.Status == QueueItemStatus.Analyzing)
        {
            bool activelyAnalyzing = QueueOrchestrator.IsActivelyAnalyzing(item);
            InspUnderstanding.Text = !string.IsNullOrWhiteSpace(item.FileUnderstandingSummary)
                ? item.FileUnderstandingSummary
                : (activelyAnalyzing
                    ? "Analyzing file and ranking candidate destinations..."
                    : "Queued for analysis — waiting for preceding files to finish...");
            InspAvailableEvidence.Text = !string.IsNullOrWhiteSpace(item.AvailableEvidenceSummary)
                ? $"Evidence used: {item.AvailableEvidenceSummary}"
                : (activelyAnalyzing
                    ? "Inspecting filename, metadata, and eligible content..."
                    : "Status: Queued for analysis");
        }
        else
        {
            InspUnderstanding.Text = string.IsNullOrWhiteSpace(item.FileUnderstandingSummary)
                ? "No summary available."
                : item.FileUnderstandingSummary;
            InspAvailableEvidence.Text = $"Evidence used: {item.AvailableEvidenceSummary}";
        }

        if (!string.IsNullOrWhiteSpace(item.AnalysisError))
        {
            InspErrorBanner.Visibility = Visibility.Visible;
            InspErrorText.Text = item.HasMissingFileError
                ? "File could not be found on disk. It may have been moved, renamed, or deleted outside Autofiler II."
                : item.AnalysisError;
        }
        else if (!fileExists && item.Status != QueueItemStatus.Analyzing)
        {
            InspErrorBanner.Visibility = Visibility.Visible;
            InspErrorText.Text = "File could not be found on disk. It may have been moved, renamed, or deleted outside Autofiler II.";
        }
        else
        {
            InspErrorBanner.Visibility = Visibility.Collapsed;
        }

        InspCurrentDestinationText.Text = $"Planned destination: {item.PlannedDestinationDisplay}";

        var destCards = item.DestinationCandidates.Select(c =>
        {
            bool isSelected = !item.IsKeepInPlace &&
                !string.IsNullOrWhiteSpace(item.PlannedDestinationFolder) &&
                string.Equals(
                    AutofilerDatabase.NormalizePath(item.PlannedDestinationFolder),
                    AutofilerDatabase.NormalizePath(c.FolderPath),
                    StringComparison.OrdinalIgnoreCase) &&
                (!c.IsProposedNewFolder || item.IsProposedNewFolderAccepted);

            return new DestinationCardVm(c, isSelected);
        }).ToList();
        DestinationCandidatesList.ItemsSource = destCards;

        InspOriginalNameReminder.Text = $"Original filename: {item.OriginalFileName}  (extension preserved automatically)";
        var nameCards = item.FilenameCandidates.Select(f =>
            new FilenameCardVm(f, string.Equals(f.SuggestedName, item.PlannedFileName, StringComparison.OrdinalIgnoreCase))
        ).ToList();
        FilenameCandidatesList.ItemsSource = nameCards;
        InspPlannedFilenameBox.Text = item.PlannedFileName;

        FileSingleItemBtn.IsEnabled = item.IsReadyToFile && fileExists;
        InspDeferBtn.Content = item.IsDeferred ? "Undefer" : "Defer";
    }

    private static string BuildInspectorFingerprint(QueueItem item, bool fileExists, bool folderExists)
    {
        var sb = new System.Text.StringBuilder(512);
        sb.Append(item.Id).Append('\u001f')
          .Append((int)item.Status).Append('\u001f')
          .Append(item.StatusMessage).Append('\u001f')
          .Append(fileExists).Append('\u001f')
          .Append(folderExists).Append('\u001f')
          .Append(item.OriginalFileName).Append('\u001f')
          .Append(item.CurrentFolderPath).Append('\u001f')
          .Append(item.FileUnderstandingSummary).Append('\u001f')
          .Append(item.AvailableEvidenceSummary).Append('\u001f')
          .Append(item.AnalysisError).Append('\u001f')
          .Append(item.PlannedDestinationDisplay).Append('\u001f')
          .Append(item.PlannedDestinationFolder).Append('\u001f')
          .Append(item.IsKeepInPlace).Append('\u001f')
          .Append(item.IsProposedNewFolderAccepted).Append('\u001f')
          .Append(item.PlannedFileName).Append('\u001f')
          .Append(item.IsReadyToFile).Append('\u001f')
          .Append(item.IsDeferred).Append('\u001e');

        foreach (var c in item.DestinationCandidates)
        {
            sb.Append(c.FolderPath).Append('\u001f')
              .Append(c.RelativePath).Append('\u001f')
              .Append(c.ScorePercent).Append('\u001f')
              .Append(c.IsProposedNewFolder).Append('\u001f')
              .Append(c.Reason).Append('\u001e');
        }

        sb.Append('\u001d');
        foreach (var f in item.FilenameCandidates)
        {
            sb.Append(f.SuggestedName).Append('\u001f')
              .Append(f.Reason).Append('\u001e');
        }

        return sb.ToString();
    }

    private async void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var profiles = _orchestrator.Database.GetProfiles();
        var activeBase = _orchestrator.GetActiveBaseProfile();
        var activeOverride = _orchestrator.GetActiveProfileOverride();
        var dlg = new FolderSetupDialog(
            FolderDialogMode.OneTimeOpen,
            _orchestrator,
            profiles,
            activeBase.Id,
            fixedFolderPath: null,
            initialOverride: activeOverride)
        { Owner = this };

        if (dlg.ShowDialog() != true)
            return;

        SelectQueueTab();
        SetStatus($"Scanning {dlg.SelectedFolderPath} ({dlg.ScanDepthMode.ToDisplayString(dlg.ScanDepthLevels)})...");
        try
        {
            var items = await _orchestrator.OpenOneTimeFolderScanAsync(
                dlg.SelectedFolderPath,
                dlg.EffectiveProfile,
                dlg.ScanDepthMode,
                dlg.ScanDepthLevels);

            SetStatus($"Queued {items.Count} file(s) from one-time scan of {dlg.SelectedFolderPath}.");
        }
        catch (Exception ex)
        {
            SetStatus($"Scan error: {ex.Message}");
            System.Windows.MessageBox.Show(this, ex.Message, "Scan Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void MonitorFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var profiles = _orchestrator.Database.GetProfiles();
        var activeBase = _orchestrator.GetActiveBaseProfile();
        var dlg = new FolderSetupDialog(
            FolderDialogMode.MonitorFolder,
            _orchestrator,
            profiles,
            activeBase.Id)
        { Owner = this };

        if (dlg.ShowDialog() != true)
            return;

        if (dlg.ReviewExistingFiles)
            SelectQueueTab();

        SetStatus($"Setting up monitored folder {dlg.SelectedFolderPath}...");
        try
        {
            var (folder, queued) = await _orchestrator.SetupMonitoredFolderAsync(
                dlg.SelectedFolderPath,
                dlg.SelectedProfileId,
                dlg.MonitoringDepthMode,
                dlg.MonitoringDepthLevels,
                dlg.ReviewExistingFiles,
                dlg.ScanDepthMode,
                dlg.ScanDepthLevels,
                dlg.AutoFileEnabled,
                dlg.AutoFileMinScore,
                dlg.AutoFileRenameWithSuggestion,
                dlg.SelectedProfileOverride);

            var modeSuffix = folder.AutoFileEnabled
                ? $" • {folder.AutoFileDisplay}"
                : string.Empty;
            var overrideSuffix = folder.HasProfileOverrides
                ? $" • Custom ({folder.ProfileOverride!.OverrideCount} override(s))"
                : string.Empty;

            if (dlg.ReviewExistingFiles)
            {
                SetStatus($"Monitoring {folder.RootPath} ({folder.MonitoringDepthDisplay}{modeSuffix}{overrideSuffix}). Queued {queued.Count} existing file(s) for review.");
            }
            else
            {
                SetStatus($"Monitoring {folder.RootPath} ({folder.MonitoringDepthDisplay}{modeSuffix}{overrideSuffix}) for future arrivals.");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Monitor setup error: {ex.Message}");
            System.Windows.MessageBox.Show(this, ex.Message, "Monitor Folder Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SelectDestinationCandidateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string folderPath)
        {
            _orchestrator.SelectDestinationCandidate(_selectedQueueItemId, folderPath);
            SetStatus($"Selected destination: {folderPath}");
        }
    }

    private void BrowseDestinationBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        var item = _orchestrator.GetQueueItem(_selectedQueueItemId);
        if (item is null) return;

        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = "Choose a destination folder",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(item.RootPath) ? item.RootPath : item.CurrentFolderPath
        };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
        {
            _orchestrator.SetCustomDestinationFolder(item.Id, dlg.SelectedPath);
            SetStatus($"Selected destination: {dlg.SelectedPath}");
        }
    }

    private void EnterNewPathBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        var item = _orchestrator.GetQueueItem(_selectedQueueItemId);
        if (item is null) return;

        var dlg = new TextInputDialog(
            "Enter New Folder Path",
            "Enter a full path or a subfolder relative to the root folder (folder will be created only when you file):",
            item.RootPath)
        { Owner = this };

        if (dlg.ShowDialog() == true)
        {
            var raw = dlg.InputText;
            var fullPath = Path.IsPathRooted(raw) ? raw : Path.Combine(item.RootPath, raw);
            _orchestrator.SetCustomDestinationFolder(item.Id, fullPath);
            SetStatus($"Set destination folder: {fullPath}");
        }
    }

    private void KeepInPlaceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        _orchestrator.SetKeepInPlace(_selectedQueueItemId);
        SetStatus("Marked item to keep in its current folder.");
    }

    private void SelectFilenameCandidateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string name)
        {
            _orchestrator.SetPlannedFilename(_selectedQueueItemId, name);
            SetStatus($"Selected filename: {name}");
        }
    }

    private void ApplyCustomFilenameBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        var text = InspPlannedFilenameBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(text))
        {
            var updated = _orchestrator.SetPlannedFilename(_selectedQueueItemId, text);
            if (updated is not null)
                SetStatus($"Updated planned filename to: {updated.PlannedFileName}");
        }
    }

    private void KeepOriginalFilenameBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        var updated = _orchestrator.KeepOriginalFilename(_selectedQueueItemId);
        if (updated is not null)
            SetStatus($"Keeping original filename: {updated.OriginalFileName}");
    }

    private void FileSingleItemBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        var outcome = _orchestrator.FileSingleItem(_selectedQueueItemId);
        SetStatus(outcome.Message);
        if (!outcome.Succeeded)
        {
            if (outcome.IsSourceMissing)
            {
                var confirm = System.Windows.MessageBox.Show(
                    this,
                    $"{outcome.Message}\n\nRemove this missing file from the Filing Queue?",
                    "File Not Found",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm == MessageBoxResult.Yes)
                {
                    _orchestrator.RemoveQueueItem(outcome.QueueItemId);
                    SetStatus("Removed missing file from the Filing Queue.");
                }
                return;
            }

            System.Windows.MessageBox.Show(this, outcome.Message, "Could Not File Item",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void FileReadyBtn_Click(object sender, RoutedEventArgs e)
    {
        var result = _orchestrator.FileReadyItems();
        HandleBatchFilingResult(result, "ready items");
    }

    private void InspPlannedFilenameBox_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyCustomFilenameBtn_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void OpenSelectedQueueFileBtn_Click(object sender, RoutedEventArgs e)
    {
        var item = (QueueGrid.SelectedItem as QueueRowVm)?.Item
            ?? (!string.IsNullOrWhiteSpace(_selectedQueueItemId) ? _orchestrator.GetQueueItem(_selectedQueueItemId) : null);
        if (item is null) return;
        OpenFileWithDefaultApp(item.CurrentFullPath);
    }

    private void RevealSelectedQueueFileBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows();
        if (selected.Count > 1)
        {
            var uniqueFolders = GetDistinctExistingCurrentFolders(selected.Select(r => r.Item));
            OpenFoldersInExplorerWithGuard(uniqueFolders, "selected items");
            return;
        }

        var item = selected.FirstOrDefault()?.Item
            ?? (QueueGrid.SelectedItem as QueueRowVm)?.Item
            ?? (!string.IsNullOrWhiteSpace(_selectedQueueItemId) ? _orchestrator.GetQueueItem(_selectedQueueItemId) : null);
        if (item is null) return;
        RevealFileInExplorer(item.CurrentFullPath);
    }

    private void OpenPlannedDestinationBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows();
        if (selected.Count > 1)
        {
            var uniqueFolders = GetDistinctExistingPlannedDestinations(selected.Select(r => r.Item));
            OpenFoldersInExplorerWithGuard(uniqueFolders, "planned destinations");
            return;
        }

        var item = selected.FirstOrDefault()?.Item
            ?? (QueueGrid.SelectedItem as QueueRowVm)?.Item
            ?? (!string.IsNullOrWhiteSpace(_selectedQueueItemId) ? _orchestrator.GetQueueItem(_selectedQueueItemId) : null);
        if (item is null) return;
        var folder = item.IsKeepInPlace ? item.CurrentFolderPath : item.PlannedDestinationFolder;
        OpenFolderInExplorer(folder);
    }

    private void QueueCtxFileSelected_Click(object sender, RoutedEventArgs e)
    {
        FileSelectedOrSingleShortcut();
    }

    private void QueueCtxAcceptTopDest_Click(object sender, RoutedEventArgs e)
    {
        var selectedIds = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selectedIds.Count == 0) return;

        int updated = _orchestrator.AcceptTopDestinationBulk(selectedIds);
        SetStatus(updated > 0
            ? $"Accepted top suggested destination for {updated} item(s)."
            : "No selected items needed a top destination accepted.");
    }

    private void QueueCtxAcceptProposedNew_Click(object sender, RoutedEventArgs e)
    {
        var selectedIds = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selectedIds.Count == 0) return;

        int updated = _orchestrator.AcceptProposedNewFoldersBulk(selectedIds);
        SetStatus(updated > 0
            ? $"Accepted proposed new folder for {updated} item(s). Folders will be created only when you click File."
            : "No selected items have a pending proposed new folder.");
    }

    private async void ConsolidateFoldersBtn_Click(object sender, RoutedEventArgs e)
    {
        var selectedIds = GetSelectedQueueRows().Select(r => r.Id).ToList();
        IReadOnlyCollection<string>? filter = selectedIds.Count >= 2 ? selectedIds : null;
        await RunManualCohortConsolidationAsync(filter, scopeSingleToRoot: false);
    }

    private async void QueueCtxConsolidateProposed_Click(object sender, RoutedEventArgs e)
    {
        var selectedIds = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selectedIds.Count == 0) return;
        await RunManualCohortConsolidationAsync(selectedIds, scopeSingleToRoot: selectedIds.Count == 1);
    }

    private async Task RunManualCohortConsolidationAsync(
        IReadOnlyCollection<string>? selectedIds,
        bool scopeSingleToRoot)
    {
        if (_isConsolidatingFolders)
            return;

        _isConsolidatingFolders = true;
        UpdateConsolidateFoldersButtonState();
        SetStatus("Consolidating proposed folders across cohort...");

        try
        {
            var result = await _orchestrator.ConsolidateProposedFoldersAsync(selectedIds, scopeSingleToRoot);
            SetStatus(result.SummaryMessage);
        }
        catch (Exception ex)
        {
            SetStatus($"Folder consolidation failed: {ex.Message}");
            System.Windows.MessageBox.Show(this, ex.Message, "Consolidate Folders Error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isConsolidatingFolders = false;
            UpdateConsolidateFoldersButtonState();
        }
    }

    private void BulkEnterNewPathBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows();
        if (selected.Count == 0) return;

        var first = selected[0].Item;
        var prompt = selected.Count == 1
            ? "Enter a full path or a subfolder relative to the root folder (folder will be created only when you file):"
            : $"Enter a full path or a subfolder relative to each item's root folder for {selected.Count} selected item(s) (folders will be created only when you file):";

        var dlg = new TextInputDialog("Enter Destination Folder Path", prompt, first.RootPath)
        {
            Owner = this
        };

        if (dlg.ShowDialog() != true)
            return;

        int updated = _orchestrator.SetDestinationPathBulk(selected.Select(r => r.Id), dlg.InputText);
        if (updated > 0)
            SetStatus($"Assigned destination path \"{dlg.InputText}\" to {updated} item(s).");
    }

    private void BulkSetDestinationBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows();
        if (selected.Count == 0) return;

        var first = selected[0].Item;
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = $"Choose a destination folder for {selected.Count} selected item(s)",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(first.RootPath) ? first.RootPath : first.CurrentFolderPath
        };
        if (dlg.ShowDialog() != WinForms.DialogResult.OK)
            return;

        int updated = _orchestrator.SetCustomDestinationFolderBulk(selected.Select(r => r.Id), dlg.SelectedPath);
        SetStatus($"Set destination to {dlg.SelectedPath} for {updated} item(s).");
    }

    private void BulkKeepInPlaceBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;
        int updated = _orchestrator.SetKeepInPlaceBulk(selected);
        SetStatus($"Marked {updated} item(s) to keep in place.");
    }

    private void BulkKeepOriginalNameBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;
        int updated = _orchestrator.KeepOriginalFilenameBulk(selected);
        SetStatus($"Reset planned filename to original name for {updated} item(s).");
    }

    private void QueueCtxUseTopFilename_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;
        int updated = _orchestrator.ApplyTopSuggestedFilenameBulk(selected);
        SetStatus(updated > 0
            ? $"Applied top suggested filename to {updated} item(s)."
            : "None of the selected items have filename suggestions available.");
    }

    private void QueueCtxBatchRename_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows();
        if (selected.Count == 0) return;

        var dlg = new BatchRenameDialog(selected.Select(r => r.Item).ToList()) { Owner = this };
        if (dlg.ShowDialog() != true)
            return;

        int updated = _orchestrator.ApplyBatchRenameBulk(
            selected.Select(r => r.Id),
            dlg.PrefixText,
            dlg.SuffixText,
            dlg.FindText,
            dlg.ReplaceText,
            caseSensitive: dlg.IsCaseSensitive,
            useOriginalNameAsBase: dlg.UseOriginalNameAsBase);

        SetStatus(updated > 0
            ? $"Updated planned filename for {updated} item(s)."
            : "No planned filenames were changed.");
    }

    private void QueueCtxDeferSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;
        int changed = _orchestrator.SetDeferredStateBulk(selected, deferred: true);
        SetStatus(changed > 0
            ? $"Deferred {changed} item(s)."
            : "Selected item(s) are already deferred.");
    }

    private void QueueCtxUndeferSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;
        int changed = _orchestrator.SetDeferredStateBulk(selected, deferred: false);
        SetStatus(changed > 0
            ? $"Undeferred {changed} item(s)."
            : "None of the selected items were deferred.");
    }

    private void QueueCtxCopyPaths_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows();
        if (selected.Count == 0) return;

        var text = string.Join(Environment.NewLine, selected.Select(r => r.Item.CurrentFullPath));
        try
        {
            System.Windows.Clipboard.SetText(text);
            SetStatus(selected.Count == 1
                ? "Copied file path to clipboard."
                : $"Copied {selected.Count} file paths to clipboard.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not copy to clipboard: {ex.Message}");
        }
    }

    private void ToggleDeferBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;

        int updated = _orchestrator.SetDeferredBulk(selected, toggle: true);
        SetStatus($"Updated deferred state for {updated} item(s).");
    }

    private void RemoveQueueItemBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selected.Count == 0 && !string.IsNullOrWhiteSpace(_selectedQueueItemId))
            selected.Add(_selectedQueueItemId);
        if (selected.Count == 0) return;

        int removed = _orchestrator.RemoveQueueItems(selected);
        SetStatus($"Removed {removed} item(s) from queue (files on disk untouched).");
    }

    private void RemoveSelectedInspectorItemBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        _orchestrator.RemoveQueueItem(_selectedQueueItemId);
        SetStatus("Removed item from queue (files on disk untouched).");
    }

    private void RemoveMissingQueueItemsBtn_Click(object sender, RoutedEventArgs e)
    {
        int removed = _orchestrator.RemoveMissingQueueItems();
        SetStatus(removed > 0
            ? $"Removed {removed} missing file(s) from the Filing Queue."
            : "No missing files found in the Filing Queue.");
    }

    private void ClearQueueBtn_Click(object sender, RoutedEventArgs e)
    {
        var total = _orchestrator.GetQueueItems().Count;
        if (total == 0) return;

        var confirm = System.Windows.MessageBox.Show(
            this,
            $"Remove all {total} item(s) from the Filing Queue?\n\nFiles on disk will not be moved or deleted.",
            "Clear Filing Queue",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        int cleared = _orchestrator.ClearQueue();
        SetStatus($"Cleared {cleared} item(s) from the Filing Queue (files on disk untouched).");
    }

    private async void ReprocessQueueBtn_Click(object sender, RoutedEventArgs e)
    {
        var active = _orchestrator.GetActiveProfile();
        await ReprocessSelectedWithProfileAsync(
            active,
            preserveManualDestination: true,
            displayNameOverride: _orchestrator.GetActiveProfileDisplayName());
    }

    private async void QueueCtxResetAndReprocess_Click(object sender, RoutedEventArgs e)
    {
        var active = _orchestrator.GetActiveProfile();
        await ReprocessSelectedWithProfileAsync(
            active,
            preserveManualDestination: false,
            displayNameOverride: _orchestrator.GetActiveProfileDisplayName());
    }

    private async void QueueCtxReprocessCustom_Click(object sender, RoutedEventArgs e)
    {
        var selectedRows = GetSelectedQueueRows();
        if (selectedRows.Count == 0) return;

        FilingProfile baseProfile;
        ProfileOverride? initialOverride;
        if (selectedRows.Count == 1 && selectedRows[0].Item.HasProfileOverrides)
        {
            baseProfile = (!string.IsNullOrWhiteSpace(selectedRows[0].Item.ProfileId)
                ? _orchestrator.Database.GetProfile(selectedRows[0].Item.ProfileId)
                : null) ?? _orchestrator.GetActiveBaseProfile();
            initialOverride = selectedRows[0].Item.ProfileOverride;
        }
        else
        {
            baseProfile = _orchestrator.GetActiveBaseProfile();
            initialOverride = _orchestrator.GetActiveProfileOverride();
        }

        var dlg = new ProfileOverrideDialog(
            _orchestrator,
            baseProfile,
            initialOverride,
            title: selectedRows.Count == 1
                ? "Reprocess with Custom Configuration"
                : $"Reprocess {selectedRows.Count} Items with Custom Configuration",
            subtitle: "Customize any rules, exclusions, AI model, or prompts for this reprocess without creating or modifying a profile.",
            confirmButtonText: "Reprocess Now",
            showResetDecisionsOption: true)
        {
            Owner = this
        };

        if (dlg.ShowDialog() != true)
            return;

        var customDisplayName = QueueOrchestrator.FormatProfileDisplayName(
            dlg.SelectedBaseProfile.Name,
            dlg.ResultOverride is { HasOverrides: true });
        await ReprocessSelectedWithProfileAsync(
            dlg.EffectiveProfile,
            preserveManualDestination: !dlg.ResetManualDecisions,
            displayNameOverride: customDisplayName);
    }

    private async Task ReprocessSelectedWithProfileAsync(
        FilingProfile profile,
        bool preserveManualDestination,
        string? displayNameOverride = null)
    {
        var selected = GetSelectedQueueRows().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;

        var label = string.IsNullOrWhiteSpace(displayNameOverride) ? profile.Name : displayNameOverride;
        var verb = preserveManualDestination ? "Reprocessing" : "Resetting decisions and reprocessing";
        SetStatus($"{verb} {selected.Count} item(s) with profile \"{label}\"...");
        try
        {
            await _orchestrator.ReprocessQueueItemsAsync(selected, profile, preserveManualDestination: preserveManualDestination);
            SetStatus(preserveManualDestination
                ? $"Reprocessed {selected.Count} item(s) with \"{label}\". Manual destination selections were preserved."
                : $"Reset decisions and reprocessed {selected.Count} item(s) with \"{label}\".");
        }
        catch (Exception ex)
        {
            SetStatus($"Reprocess error: {ex.Message}");
            System.Windows.MessageBox.Show(this, ex.Message, "Reprocess Error",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RetrySelectedAnalysisBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        var item = _orchestrator.GetQueueItem(_selectedQueueItemId);
        var profile = item is not null
            ? _orchestrator.ResolveProfileForQueueItem(item, _orchestrator.GetActiveProfile())
            : _orchestrator.GetActiveProfile();
        SetStatus("Reprocessing selected file...");
        await _orchestrator.ReprocessQueueItemsAsync(new[] { _selectedQueueItemId }, profile);
        SetStatus("Reprocessing complete.");
    }

    // ==================== TAB 2: MONITORED FOLDERS ====================

    private void RefreshMonitoredFolders()
    {
        var folders = _orchestrator.GetMonitoredFolders();
        var profiles = _orchestrator.Database.GetProfiles();
        var profileMap = profiles.ToDictionary(p => p.Id, p => p.Name);

        var rows = folders.Select(f => new MonitoredRowVm(f, profileMap.GetValueOrDefault(f.ProfileId, "(Default)"))).ToList();

        _suppressEvents = true;
        MonitoredGrid.ItemsSource = rows;
        EditMonProfileCombo.ItemsSource = profiles;

        var toSelect = rows.FirstOrDefault(r => r.Id == _selectedMonitoredId) ?? rows.FirstOrDefault();
        if (toSelect is not null)
        {
            MonitoredGrid.SelectedItem = toSelect;
            _selectedMonitoredId = toSelect.Id;
        }
        else
        {
            _selectedMonitoredId = null;
        }
        _suppressEvents = false;

        LoadMonitoredEditPanel(toSelect?.Folder);
    }

    private void MonitoredGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        var row = MonitoredGrid.SelectedItem as MonitoredRowVm;
        _selectedMonitoredId = row?.Id;
        LoadMonitoredEditPanel(row?.Folder);
    }

    private void LoadMonitoredEditPanel(MonitoredFolder? folder)
    {
        if (folder is null)
        {
            MonitoredEditCard.IsEnabled = false;
            _editingMonitoredOverride = null;
            UpdateMonitoredOverrideSummaryUi(hasUnsavedOverrideChanges: false);
            return;
        }

        _suppressEvents = true;
        try
        {
            MonitoredEditCard.IsEnabled = true;
            var profiles = EditMonProfileCombo.ItemsSource as List<FilingProfile>;
            EditMonProfileCombo.SelectedItem = profiles?.FirstOrDefault(p => p.Id == folder.ProfileId);
            _editingMonitoredOverride = folder.ProfileOverride is { HasOverrides: true } ov ? ov.Clone() : null;

            EditMonDepthCombo.SelectedIndex = folder.MonitoringDepthMode switch
            {
                DepthMode.RootOnly => 0,
                DepthMode.UpToLevels => 1,
                DepthMode.EntireTree => 2,
                _ => 0
            };
            EditMonLevelsBox.Text = folder.MonitoringDepthLevels.ToString();
            EditMonLevelsBox.Visibility = folder.MonitoringDepthMode == DepthMode.UpToLevels
                ? Visibility.Visible
                : Visibility.Collapsed;

            EditMonAutoFileCheck.IsChecked = folder.AutoFileEnabled;
            int pct = Math.Clamp(folder.AutoFileMinScorePercent, 50, 99);
            EditMonAutoFileSlider.Value = pct;
            EditMonAutoFileScoreText.Text = $"{pct}%";
            EditMonAutoFileRenameCheck.IsChecked = folder.AutoFileRenameWithSuggestion;
            EditMonAutoFileOptionsPanel.IsEnabled = folder.AutoFileEnabled;
            UpdateMonitoredOverrideSummaryUi(hasUnsavedOverrideChanges: false);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void UpdateMonitoredOverrideSummaryUi(bool hasUnsavedOverrideChanges)
    {
        if (EditMonOverridesSummaryText is null || ResetMonOverridesBtn is null)
            return;

        if (_editingMonitoredOverride is { HasOverrides: true })
        {
            var summary = _editingMonitoredOverride.GetSummaryText(maxVisibleNames: 4);
            EditMonOverridesSummaryText.Text = hasUnsavedOverrideChanges
                ? $"{summary} (click Save Folder Settings to apply)"
                : summary;
            EditMonOverridesSummaryText.Foreground = (WpfBrush)FindResource("PrimaryBrush");
            EditMonOverridesSummaryText.ToolTip = string.Join(", ", _editingMonitoredOverride.GetOverriddenSettingNames());
            ResetMonOverridesBtn.IsEnabled = true;
        }
        else
        {
            EditMonOverridesSummaryText.Text = hasUnsavedOverrideChanges
                ? "Overrides cleared (click Save Folder Settings to apply)"
                : "Using base profile settings";
            EditMonOverridesSummaryText.Foreground = (WpfBrush)FindResource("TextSecondaryBrush");
            EditMonOverridesSummaryText.ToolTip = null;
            ResetMonOverridesBtn.IsEnabled = false;
        }
    }

    private void EditMonProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (_editingMonitoredOverride is { HasOverrides: true })
        {
            _editingMonitoredOverride = null;
            UpdateMonitoredOverrideSummaryUi(hasUnsavedOverrideChanges: true);
        }
    }

    private void CustomizeMonOverridesBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedMonitoredId)) return;
        var baseProfile = EditMonProfileCombo.SelectedItem as FilingProfile ?? _orchestrator.GetActiveBaseProfile();

        var dlg = new ProfileOverrideDialog(
            _orchestrator,
            baseProfile,
            _editingMonitoredOverride,
            title: "Custom Overrides — Monitored Folder",
            subtitle: "Customize rules, exclusions, AI model, thresholds, or prompts for this monitored folder without creating a new profile.",
            confirmButtonText: "Apply Overrides")
        {
            Owner = this
        };

        if (dlg.ShowDialog() != true)
            return;

        var profiles = EditMonProfileCombo.ItemsSource as List<FilingProfile>;
        var chosenBase = profiles?.FirstOrDefault(p =>
            string.Equals(p.Id, dlg.SelectedBaseProfile.Id, StringComparison.Ordinal));
        if (chosenBase is not null && !ReferenceEquals(EditMonProfileCombo.SelectedItem, chosenBase))
        {
            _suppressEvents = true;
            EditMonProfileCombo.SelectedItem = chosenBase;
            _suppressEvents = false;
        }

        _editingMonitoredOverride = dlg.ResultOverride;
        UpdateMonitoredOverrideSummaryUi(hasUnsavedOverrideChanges: true);
    }

    private void ResetMonOverridesBtn_Click(object sender, RoutedEventArgs e)
    {
        _editingMonitoredOverride = null;
        UpdateMonitoredOverrideSummaryUi(hasUnsavedOverrideChanges: true);
    }

    private void EditMonDepthCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EditMonLevelsBox is null) return;
        EditMonLevelsBox.Visibility = EditMonDepthCombo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EditMonAutoFileCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (EditMonAutoFileOptionsPanel is null) return;
        EditMonAutoFileOptionsPanel.IsEnabled = EditMonAutoFileCheck.IsChecked == true;
    }

    private void EditMonAutoFileSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (EditMonAutoFileScoreText is null) return;
        EditMonAutoFileScoreText.Text = $"{(int)Math.Round(EditMonAutoFileSlider.Value)}%";
    }

    private void SaveMonitoredEditBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedMonitoredId)) return;
        var folder = _orchestrator.Database.GetMonitoredFolder(_selectedMonitoredId);
        if (folder is null) return;

        if (EditMonProfileCombo.SelectedItem is FilingProfile prof)
            folder.ProfileId = prof.Id;

        folder.ProfileOverride = _editingMonitoredOverride is { HasOverrides: true } ov ? ov.Clone() : null;

        folder.MonitoringDepthMode = EditMonDepthCombo.SelectedIndex switch
        {
            1 => DepthMode.UpToLevels,
            2 => DepthMode.EntireTree,
            _ => DepthMode.RootOnly
        };
        if (int.TryParse(EditMonLevelsBox.Text, out int lv) && lv >= 0)
            folder.MonitoringDepthLevels = lv;

        folder.AutoFileEnabled = EditMonAutoFileCheck.IsChecked == true;
        folder.AutoFileMinScore = Math.Clamp(Math.Round(EditMonAutoFileSlider.Value) / 100.0, 0.50, 0.99);
        folder.AutoFileRenameWithSuggestion = EditMonAutoFileRenameCheck.IsChecked == true;

        _orchestrator.UpdateMonitoredFolder(folder);
        var overrideNote = folder.HasProfileOverrides
            ? $" • Custom ({folder.ProfileOverride!.OverrideCount} override(s))"
            : string.Empty;
        SetStatus($"Updated monitoring settings for {folder.RootPath} ({folder.MonitoringDepthDisplay} • {folder.AutoFileDisplay}{overrideNote}).");
    }

    private void TogglePauseMonitoredBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MonitoredGrid.SelectedItem is not MonitoredRowVm row) return;
        bool nextPaused = !row.Folder.IsPaused;
        _orchestrator.SetMonitoredFolderPaused(row.Id, nextPaused);
        SetStatus(nextPaused ? $"Paused monitoring for {row.RootPath}." : $"Resumed monitoring for {row.RootPath}.");
    }

    private void PauseAllMonitoredBtn_Click(object sender, RoutedEventArgs e)
    {
        int changed = _orchestrator.SetAllMonitoredFoldersPaused(true);
        SetStatus(changed > 0
            ? $"Paused monitoring for {changed} folder(s)."
            : "All monitored folders are already paused.");
    }

    private void ResumeAllMonitoredBtn_Click(object sender, RoutedEventArgs e)
    {
        int changed = _orchestrator.SetAllMonitoredFoldersPaused(false);
        SetStatus(changed > 0
            ? $"Resumed monitoring for {changed} folder(s)."
            : "All monitored folders are already running.");
    }

    private async void ManualScanMonitoredBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MonitoredGrid.SelectedItem is not MonitoredRowVm row) return;
        var profiles = _orchestrator.Database.GetProfiles();
        var dlg = new FolderSetupDialog(
            FolderDialogMode.ManualScan,
            _orchestrator,
            profiles,
            row.Folder.ProfileId,
            row.RootPath,
            row.Folder.ProfileOverride)
        { Owner = this };

        if (dlg.ShowDialog() != true)
            return;

        SelectQueueTab();
        SetStatus($"Running manual scan on {row.RootPath} ({dlg.ScanDepthMode.ToDisplayString(dlg.ScanDepthLevels)})...");
        var queued = await _orchestrator.RunManualScanOnMonitoredFolderAsync(
            row.Id,
            dlg.ScanDepthMode,
            dlg.ScanDepthLevels,
            dlg.EffectiveProfile);

        SetStatus($"Manual scan queued {queued.Count} file(s). Monitoring depth remains {row.Folder.MonitoringDepthDisplay}.");
    }

    private void RemoveMonitoredBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MonitoredGrid.SelectedItem is not MonitoredRowVm row) return;
        _orchestrator.RemoveMonitoredFolder(row.Id);
        SetStatus($"Stopped monitoring {row.RootPath}.");
    }

    // ==================== TAB 3: HISTORY & UNDO ====================

    private void RefreshHistory()
    {
        var allEntries = _orchestrator.GetHistoryEntries();
        var search = HistorySearchBox.Text?.Trim();
        ClearHistorySearchBtn.Visibility = string.IsNullOrWhiteSpace(search) ? Visibility.Collapsed : Visibility.Visible;

        var entries = string.IsNullOrWhiteSpace(search)
            ? allEntries
            : allEntries.Where(h =>
                h.OriginalFileName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                h.CurrentFileName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                h.CurrentFolderPath.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                h.OriginalFolderPath.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                h.LastActionDisplay.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();

        _suppressEvents = true;
        HistoryGrid.ItemsSource = entries;
        var toSelect = entries.FirstOrDefault(h => h.Id == _selectedHistoryId) ?? entries.FirstOrDefault();
        if (toSelect is not null)
        {
            HistoryGrid.SelectedItem = toSelect;
            _selectedHistoryId = toSelect.Id;
        }
        else
        {
            _selectedHistoryId = null;
        }
        _suppressEvents = false;

        RenderHistoryDetail(toSelect);
        UpdateHistoryButtonStates();
    }

    private void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents || !IsLoaded) return;
        RefreshHistory();
    }

    private void ClearHistorySearchBtn_Click(object sender, RoutedEventArgs e)
    {
        HistorySearchBox.Text = string.Empty;
        HistorySearchBox.Focus();
    }

    private void HistoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        var entry = HistoryGrid.SelectedItem as HistoryEntry;
        _selectedHistoryId = entry?.Id;
        RenderHistoryDetail(entry);
        UpdateHistoryButtonStates();
    }

    private void UpdateHistoryButtonStates()
    {
        var selected = HistoryGrid.SelectedItems.Cast<HistoryEntry>().ToList();
        UndoHistoryBtn.Content = selected.Count > 1
            ? $"Undo {selected.Count} Selected..."
            : "Undo Last Move...";

        var primary = HistoryGrid.SelectedItem as HistoryEntry;
        SelectHistoryBatchBtn.IsEnabled = primary is not null && !string.IsNullOrWhiteSpace(primary.LastFilingBatchId);
        RemoveHistoryBtn.IsEnabled = selected.Count > 0;
    }

    private void RemoveHistoryBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = HistoryGrid.SelectedItems.Cast<HistoryEntry>().ToList();
        if (selected.Count == 0) return;

        var prompt = selected.Count == 1
            ? $"Remove \"{selected[0].CurrentFileName}\" from History?\n\nFiles on disk will not be moved or deleted, and undo will no longer be available for this entry."
            : $"Remove {selected.Count} selected entries from History?\n\nFiles on disk will not be moved or deleted, and undo will no longer be available for these entries.";

        var confirm = System.Windows.MessageBox.Show(
            this,
            prompt,
            "Remove from History",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        int removed = _orchestrator.RemoveHistoryEntries(selected.Select(h => h.Id));
        SetStatus($"Removed {removed} entry(ies) from History (files on disk untouched).");
    }

    private void OpenSelectedHistoryFileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is not HistoryEntry entry) return;
        OpenFileWithDefaultApp(entry.CurrentFullPath);
    }

    private void RevealSelectedHistoryFileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is not HistoryEntry entry) return;
        RevealFileInExplorer(entry.CurrentFullPath);
    }

    private void SelectHistoryBatchBtn_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is not HistoryEntry entry || string.IsNullOrWhiteSpace(entry.LastFilingBatchId))
        {
            SetStatus("The selected history item was not filed as part of a multi-file batch.");
            return;
        }

        if (HistoryGrid.ItemsSource is not IEnumerable<HistoryEntry> visibleEntries)
            return;

        var batchEntries = visibleEntries
            .Where(h => string.Equals(h.LastFilingBatchId, entry.LastFilingBatchId, StringComparison.Ordinal))
            .ToList();

        _suppressEvents = true;
        HistoryGrid.SelectedItems.Clear();
        foreach (var item in batchEntries)
            HistoryGrid.SelectedItems.Add(item);
        _suppressEvents = false;

        UpdateHistoryButtonStates();
        SetStatus($"Selected {batchEntries.Count} history entry(ies) from the same filing batch.");
    }

    private void RenderHistoryDetail(HistoryEntry? entry)
    {
        if (entry is null)
        {
            HistoryEmptyText.Visibility = Visibility.Visible;
            HistoryDetailContent.Visibility = Visibility.Collapsed;
            return;
        }

        HistoryEmptyText.Visibility = Visibility.Collapsed;
        HistoryDetailContent.Visibility = Visibility.Visible;

        HistTitle.Text = entry.CurrentFileName;
        HistOriginalPath.Text = $"Original: {entry.OriginalFullPath}";
        HistCurrentPath.Text = $"Current: {entry.CurrentFullPath}";
        HistMoveChainList.ItemsSource = entry.MoveChain;
        HistAlternativesList.ItemsSource = entry.DestinationCandidates;
    }

    private async void ReprocessHistoryBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = HistoryGrid.SelectedItems.Cast<HistoryEntry>().Select(h => h.Id).ToList();
        if (selected.Count == 0) return;

        var active = _orchestrator.GetActiveProfile();
        var activeDisplayName = _orchestrator.GetActiveProfileDisplayName();
        SelectQueueTab();
        SetStatus($"Reprocessing {selected.Count} history entry(ies) with profile \"{activeDisplayName}\"...");
        var queued = await _orchestrator.ReprocessHistoryEntriesAsync(selected, active);
        SetStatus($"Brought {queued.Count} file(s) into the Filing Queue for fresh review. Files remain in place until you click File.");
    }

    private async void ReprocessHistoryCustomBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = HistoryGrid.SelectedItems.Cast<HistoryEntry>().Select(h => h.Id).ToList();
        if (selected.Count == 0) return;

        var baseProfile = _orchestrator.GetActiveBaseProfile();
        var initialOverride = _orchestrator.GetActiveProfileOverride();
        var dlg = new ProfileOverrideDialog(
            _orchestrator,
            baseProfile,
            initialOverride,
            title: "Reprocess History with Custom Configuration",
            subtitle: "Customize any rules, exclusions, AI model, or prompts for reprocessing these history items without creating a new profile.",
            confirmButtonText: "Reprocess Now")
        {
            Owner = this
        };

        if (dlg.ShowDialog() != true)
            return;

        var customDisplayName = QueueOrchestrator.FormatProfileDisplayName(
            dlg.SelectedBaseProfile.Name,
            dlg.ResultOverride is { HasOverrides: true });
        SelectQueueTab();
        SetStatus($"Reprocessing {selected.Count} history entry(ies) with profile \"{customDisplayName}\"...");
        var queued = await _orchestrator.ReprocessHistoryEntriesAsync(selected, dlg.EffectiveProfile);
        SetStatus($"Brought {queued.Count} file(s) into the Filing Queue for fresh review. Files remain in place until you click File.");
    }

    private void MoveHistoryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is not HistoryEntry entry) return;
        var dlg = new MoveDestinationDialog(entry) { Owner = this };
        if (dlg.ShowDialog() != true)
            return;

        var outcome = _orchestrator.MoveHistoryItem(entry.Id, dlg.SelectedDestinationFolder);
        SetStatus(outcome.Message);
        if (!outcome.Succeeded)
        {
            System.Windows.MessageBox.Show(this, outcome.Message, "Move Failed",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UndoHistoryBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = HistoryGrid.SelectedItems.Cast<HistoryEntry>().ToList();
        if (selected.Count == 0) return;

        if (selected.Count == 1)
        {
            var entry = selected[0];
            var preview = _orchestrator.PreviewUndo(entry.Id);
            var dlg = new UndoPreviewDialog(preview) { Owner = this };
            if (dlg.ShowDialog() != true)
                return;

            var outcome = _orchestrator.UndoHistoryEntry(entry.Id);
            SetStatus(outcome.Message);
            if (!outcome.Succeeded)
            {
                System.Windows.MessageBox.Show(this, outcome.Message, "Undo Failed",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        var previews = _orchestrator.PreviewUndoBatch(selected.Select(h => h.Id));
        var batchDlg = new BatchUndoPreviewDialog(previews) { Owner = this };
        if (batchDlg.ShowDialog() != true)
            return;

        var result = _orchestrator.UndoHistoryEntries(batchDlg.EligibleHistoryEntryIds);
        if (result.FailedCount == 0)
        {
            SetStatus($"Restored {result.SucceededCount} file(s) to their previous locations.");
        }
        else
        {
            var details = string.Join("\n", result.Outcomes.Select(o =>
                $"{(o.Succeeded ? "[OK]" : "[FAILED]")} {Path.GetFileName(o.SourcePath)}: {o.Message}"));
            SetStatus($"Batch undo completed: {result.SucceededCount} succeeded, {result.FailedCount} failed.");
            System.Windows.MessageBox.Show(this,
                $"Batch undo completed with partial results:\n\n{details}",
                "Batch Undo Report", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ==================== TAB 4: PROFILES & PROMPT LIBRARY ====================

    private void RefreshProfilesAndLibrary()
    {
        var profiles = _orchestrator.Database.GetProfiles();
        var active = _orchestrator.GetActiveBaseProfile();
        bool hasActiveOverrides = _orchestrator.GetActiveProfileOverride() is { HasOverrides: true };
        var items = profiles.Select(p =>
        {
            bool isActive = string.Equals(p.Id, active.Id, StringComparison.Ordinal);
            return new ProfileListItemVm(p, isActive, isActive && hasActiveOverrides);
        }).ToList();

        _suppressEvents = true;
        ProfilesListBox.ItemsSource = items;
        var selectedVm = items.FirstOrDefault(p => p.Profile.Id == _selectedProfileId)
            ?? items.FirstOrDefault(p => p.Profile.Id == active.Id)
            ?? items.FirstOrDefault();

        if (selectedVm is not null)
        {
            ProfilesListBox.SelectedItem = selectedVm;
            _selectedProfileId = selectedVm.Profile.Id;
        }
        _suppressEvents = false;

        var selected = selectedVm?.Profile;
        RefreshPromptLibraryControls(
            selected?.UnderstandFileLibraryPromptId,
            selected?.RankDestinationsLibraryPromptId,
            selected?.SuggestFilenamesLibraryPromptId,
            selected?.CustomInstructionsLibraryPromptId);
        LoadProfileEditor(selected);
    }

    private void RefreshProfilesListActiveBadges()
    {
        var profiles = _orchestrator.Database.GetProfiles();
        var active = _orchestrator.GetActiveBaseProfile();
        bool hasActiveOverrides = _orchestrator.GetActiveProfileOverride() is { HasOverrides: true };
        var items = profiles.Select(p =>
        {
            bool isActive = string.Equals(p.Id, active.Id, StringComparison.Ordinal);
            return new ProfileListItemVm(p, isActive, isActive && hasActiveOverrides);
        }).ToList();

        _suppressEvents = true;
        ProfilesListBox.ItemsSource = items;
        var selectedVm = items.FirstOrDefault(p => p.Profile.Id == _selectedProfileId)
            ?? items.FirstOrDefault(p => p.Profile.Id == active.Id)
            ?? items.FirstOrDefault();
        if (selectedVm is not null)
        {
            ProfilesListBox.SelectedItem = selectedVm;
            _selectedProfileId = selectedVm.Profile.Id;
        }
        _suppressEvents = false;
    }

    private void UpdateProfileActiveOverridesBanner()
    {
        if (ProfileActiveOverridesBanner is null || ProfileActiveOverridesBannerText is null)
            return;

        var activeBase = _orchestrator.GetActiveBaseProfile();
        var activeOverride = _orchestrator.GetActiveProfileOverride();
        bool isViewingActive = !string.IsNullOrWhiteSpace(_selectedProfileId) &&
                               string.Equals(_selectedProfileId, activeBase.Id, StringComparison.Ordinal);

        if (isViewingActive && activeOverride is { HasOverrides: true })
        {
            var displayName = _orchestrator.GetActiveProfileDisplayName();
            ProfileActiveOverridesBannerText.Text =
                $"Active profile is currently \"{displayName}\" ({activeOverride.GetSummaryText(maxVisibleNames: 4)}). The saved \"{activeBase.Name}\" profile is unchanged.";
            ProfileActiveOverridesBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ProfileActiveOverridesBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshPromptLibraryControls(
        string? selectUnderstandId = null,
        string? selectRankId = null,
        string? selectFilenameId = null,
        string? selectInstructionsId = null)
    {
        var understandTargetId = selectUnderstandId ?? (LibUnderstandCombo.SelectedItem as PromptTemplate)?.Id;
        var rankTargetId = selectRankId ?? (LibRankCombo.SelectedItem as PromptTemplate)?.Id;
        var filenameTargetId = selectFilenameId ?? (LibFilenameCombo.SelectedItem as PromptTemplate)?.Id;
        var instructionsTargetId = selectInstructionsId ?? (LibInstructionsCombo.SelectedItem as PromptTemplate)?.Id;

        var allPrompts = _orchestrator.Database.GetPromptTemplates();
        var understandPrompts = allPrompts.Where(p => p.TaskType == PromptTaskType.UnderstandFile).ToList();
        var rankPrompts = allPrompts.Where(p => p.TaskType == PromptTaskType.RankDestinations).ToList();
        var filenamePrompts = allPrompts.Where(p => p.TaskType == PromptTaskType.SuggestFilenames).ToList();
        var instructionsPrompts = allPrompts.Where(p => p.TaskType == PromptTaskType.RankingInstructions).ToList();

        _suppressEvents = true;
        try
        {
            LibUnderstandCombo.ItemsSource = understandPrompts;
            LibUnderstandCombo.SelectedItem = string.IsNullOrWhiteSpace(understandTargetId)
                ? null
                : understandPrompts.FirstOrDefault(p => p.Id == understandTargetId);

            LibRankCombo.ItemsSource = rankPrompts;
            LibRankCombo.SelectedItem = string.IsNullOrWhiteSpace(rankTargetId)
                ? null
                : rankPrompts.FirstOrDefault(p => p.Id == rankTargetId);

            LibFilenameCombo.ItemsSource = filenamePrompts;
            LibFilenameCombo.SelectedItem = string.IsNullOrWhiteSpace(filenameTargetId)
                ? null
                : filenamePrompts.FirstOrDefault(p => p.Id == filenameTargetId);

            LibInstructionsCombo.ItemsSource = instructionsPrompts;
            LibInstructionsCombo.SelectedItem = string.IsNullOrWhiteSpace(instructionsTargetId)
                ? null
                : instructionsPrompts.FirstOrDefault(p => p.Id == instructionsTargetId);
        }
        finally
        {
            _suppressEvents = false;
        }

        UpdatePromptLibraryButtonStates();
    }

    private void UpdatePromptLibraryButtonStates()
    {
        bool hasUnderstand = LibUnderstandCombo.SelectedItem is PromptTemplate;
        LoadUnderstandLibBtn.IsEnabled = hasUnderstand;
        UpdateUnderstandLibBtn.IsEnabled = hasUnderstand;
        RenameUnderstandLibBtn.IsEnabled = hasUnderstand;
        DeleteUnderstandLibBtn.IsEnabled = hasUnderstand;

        bool hasRank = LibRankCombo.SelectedItem is PromptTemplate;
        LoadRankLibBtn.IsEnabled = hasRank;
        UpdateRankLibBtn.IsEnabled = hasRank;
        RenameRankLibBtn.IsEnabled = hasRank;
        DeleteRankLibBtn.IsEnabled = hasRank;

        bool hasFilename = LibFilenameCombo.SelectedItem is PromptTemplate;
        LoadFilenameLibBtn.IsEnabled = hasFilename;
        UpdateFilenameLibBtn.IsEnabled = hasFilename;
        RenameFilenameLibBtn.IsEnabled = hasFilename;
        DeleteFilenameLibBtn.IsEnabled = hasFilename;

        bool hasInstructions = LibInstructionsCombo.SelectedItem is PromptTemplate;
        LoadInstructionsLibBtn.IsEnabled = hasInstructions;
        UpdateInstructionsLibBtn.IsEnabled = hasInstructions;
        RenameInstructionsLibBtn.IsEnabled = hasInstructions;
        DeleteInstructionsLibBtn.IsEnabled = hasInstructions;
    }

    private void LibPromptCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        UpdatePromptLibraryButtonStates();
    }

    private void ProfilesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        var prof = (ProfilesListBox.SelectedItem as ProfileListItemVm)?.Profile;
        _selectedProfileId = prof?.Id;
        LoadProfileEditor(prof);
    }

    private void LoadProfileEditor(FilingProfile? profile)
    {
        if (profile is null)
        {
            ProfileEditorPanel.IsEnabled = false;
            return;
        }

        ProfileEditorPanel.IsEnabled = true;
        _suppressEvents = true;

        ProfNameBox.Text = profile.Name;
        SelectFileTypePreset(ProfFileTypeCombo, profile.FileTypePreset);
        ProfCustomExtBox.Text = FilingProfile.FormatExtensionsForPreset(profile.FileTypePreset, profile.CustomAllowedExtensions);
        UpdateProfCustomExtPlaceholder();
        ProfExcludedPatternsBox.Text = profile.ExcludedFoldersAndPatterns;

        ProfAiProviderCombo.SelectedIndex = (int)profile.AiProvider;
        PopulateModelCombo(profile.AiProvider, profile.AiModel);
        UpdateProfileKeyStatus(profile.AiProvider);

        ProfAnalyzeContentsCheck.IsChecked = profile.AnalyzeFileContents;
        ProfUseFilenamesCheck.IsChecked = profile.UseFilenamesInRanking;
        ProfUseMetadataCheck.IsChecked = profile.UseMetadataInRanking;
        ProfDeeperDestCheck.IsChecked = profile.AllowDeeperSubfoldersAsDestinations;
        ProfAllowNewFolderCheck.IsChecked = profile.AllowNewFolderSuggestions;
        SelectNewFolderGroupingMode(ProfNewFolderGroupingCombo, profile.NewFolderGroupingMode);
        ProfNewFolderGroupingPanel.IsEnabled = profile.AllowNewFolderSuggestions;
        ProfSuggestFilenamesCheck.IsChecked = profile.SuggestFilenames;

        ProfInstructionsBox.Text = profile.CustomInstructions;
        ProfUnderstandPromptBox.Text = profile.UnderstandFilePrompt;
        ProfRankPromptBox.Text = profile.RankDestinationsPrompt;
        ProfFilenamePromptBox.Text = profile.SuggestFilenamesPrompt;

        SelectLibraryComboById(LibInstructionsCombo, profile.CustomInstructionsLibraryPromptId);
        SelectLibraryComboById(LibUnderstandCombo, profile.UnderstandFileLibraryPromptId);
        SelectLibraryComboById(LibRankCombo, profile.RankDestinationsLibraryPromptId);
        SelectLibraryComboById(LibFilenameCombo, profile.SuggestFilenamesLibraryPromptId);

        _suppressEvents = false;
        UpdatePromptLibraryButtonStates();
        UpdateProfileActiveOverridesBanner();
    }

    private static void SelectLibraryComboById(System.Windows.Controls.ComboBox combo, string? templateId)
    {
        if (string.IsNullOrWhiteSpace(templateId) || combo.ItemsSource is not IEnumerable<PromptTemplate> items)
        {
            combo.SelectedItem = null;
            return;
        }

        combo.SelectedItem = items.FirstOrDefault(t => t.Id == templateId);
    }

    private System.Windows.Controls.TextBox? GetModelComboTextBox()
    {
        return ProfAiModelCombo.Template?.FindName("PART_EditableTextBox", ProfAiModelCombo)
            as System.Windows.Controls.TextBox;
    }

    private void SetModelComboItems(List<string> models, string? textToSet, bool preserveCurrentFilter)
    {
        var textBox = GetModelComboTextBox();
        var currentText = textToSet ?? textBox?.Text ?? ProfAiModelCombo.Text;
        var caretIndex = textBox?.CaretIndex ?? currentText.Length;

        _isUpdatingModelCombo = true;
        try
        {
            _allModelsForProvider = models;
            if (!preserveCurrentFilter)
                _activeModelFilterQuery = string.Empty;

            _modelsView = new ListCollectionView(_allModelsForProvider)
            {
                Filter = item => item is string s && ModelFilter.Matches(s, _activeModelFilterQuery)
            };
            _modelsView.MoveCurrentToPosition(-1);

            ProfAiModelCombo.ItemsSource = _modelsView;
            ProfAiModelCombo.SelectedItem = null;
            ProfAiModelCombo.Text = currentText;

            if (textBox is not null)
            {
                if (textBox.Text != currentText)
                    textBox.Text = currentText;
                if (preserveCurrentFilter)
                {
                    textBox.CaretIndex = Math.Min(caretIndex, textBox.Text.Length);
                    textBox.SelectionLength = 0;
                }
            }
        }
        finally
        {
            _isUpdatingModelCombo = false;
        }
    }

    private void PopulateModelCombo(AiProviderType provider, string currentModel)
    {
        var initialModels = _orchestrator.TryGetCachedModels(provider, out var cached)
            ? cached
            : FilingProfile.GetDefaultModelsForProvider(provider).ToList();

        var targetText = string.IsNullOrWhiteSpace(currentModel)
            ? (initialModels.FirstOrDefault() ?? string.Empty)
            : currentModel;

        SetModelComboItems(initialModels, targetText, preserveCurrentFilter: false);
        _ = LoadModelsForProviderAsync(provider, forceRefresh: false, reportToStatusBar: false);
    }

    private async Task LoadModelsForProviderAsync(AiProviderType provider, bool forceRefresh, bool reportToStatusBar)
    {
        _modelLoadCts?.Cancel();
        _modelLoadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _modelLoadCts = cts;

        if (forceRefresh)
        {
            RefreshModelsBtn.IsEnabled = false;
            SetStatus($"Loading available models from {provider}...");
        }

        try
        {
            var result = await _orchestrator.GetAvailableModelsAsync(provider, forceRefresh, cts.Token);
            if (cts.Token.IsCancellationRequested)
                return;

            var selectedProvider = (AiProviderType)Math.Clamp(ProfAiProviderCombo.SelectedIndex, 0, 3);
            if (selectedProvider != provider)
                return;

            bool hasActiveFilter = !string.IsNullOrEmpty(_activeModelFilterQuery);
            SetModelComboItems(result.Models, textToSet: null, preserveCurrentFilter: hasActiveFilter);

            if ((reportToStatusBar || result.LoadedFromProvider) && !string.IsNullOrWhiteSpace(result.StatusMessage))
                SetStatus(result.StatusMessage);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer provider selection or refresh
        }
        finally
        {
            if (ReferenceEquals(_modelLoadCts, cts))
                RefreshModelsBtn.IsEnabled = true;
        }
    }

    private void ProfAiModelCombo_Loaded(object sender, RoutedEventArgs e)
    {
        ProfAiModelCombo.ApplyTemplate();
        var textBox = GetModelComboTextBox();
        if (textBox is not null)
        {
            textBox.TextChanged -= ProfAiModelTextBox_TextChanged;
            textBox.TextChanged += ProfAiModelTextBox_TextChanged;
        }
    }

    private void ProfAiModelTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents || _isUpdatingModelCombo)
            return;

        if (sender is not System.Windows.Controls.TextBox textBox)
            return;

        // If the text matches the currently selected item, the user picked/navigated an item rather than typing a filter
        if (ProfAiModelCombo.SelectedItem is string selected &&
            string.Equals(selected, textBox.Text, StringComparison.Ordinal))
        {
            return;
        }

        var typedText = textBox.Text;
        var caretIndex = textBox.CaretIndex;

        _isUpdatingModelCombo = true;
        _isFilteringByTyping = true;
        try
        {
            _activeModelFilterQuery = typedText;
            ProfAiModelCombo.SelectedItem = null;
            if (_modelsView is not null)
            {
                _modelsView.Refresh();
                _modelsView.MoveCurrentToPosition(-1);
            }

            if (!ProfAiModelCombo.IsDropDownOpen)
                ProfAiModelCombo.IsDropDownOpen = true;

            if (textBox.Text != typedText)
                textBox.Text = typedText;
            textBox.CaretIndex = Math.Min(caretIndex, textBox.Text.Length);
            textBox.SelectionLength = 0;
        }
        finally
        {
            _isFilteringByTyping = false;
            _isUpdatingModelCombo = false;
        }
    }

    private void ProfAiModelCombo_DropDownOpened(object? sender, EventArgs e)
    {
        if (_suppressEvents || _isUpdatingModelCombo || _isFilteringByTyping)
            return;

        if (string.IsNullOrEmpty(_activeModelFilterQuery))
            return;

        var textBox = GetModelComboTextBox();
        var currentText = textBox?.Text ?? ProfAiModelCombo.Text;
        var caretIndex = textBox?.CaretIndex ?? currentText.Length;

        _isUpdatingModelCombo = true;
        try
        {
            _activeModelFilterQuery = string.Empty;
            if (_modelsView is not null)
            {
                _modelsView.Refresh();
                _modelsView.MoveCurrentToPosition(-1);
            }

            ProfAiModelCombo.Text = currentText;
            if (textBox is not null)
            {
                if (textBox.Text != currentText)
                    textBox.Text = currentText;
                textBox.CaretIndex = Math.Min(caretIndex, textBox.Text.Length);
                textBox.SelectionLength = 0;
            }
        }
        finally
        {
            _isUpdatingModelCombo = false;
        }
    }

    private void RefreshModelsBtn_Click(object sender, RoutedEventArgs e)
    {
        var provider = (AiProviderType)Math.Clamp(ProfAiProviderCombo.SelectedIndex, 0, 3);
        _ = LoadModelsForProviderAsync(provider, forceRefresh: true, reportToStatusBar: true);
    }

    private void UpdateProfileKeyStatus(AiProviderType provider)
    {
        bool hasKey = _orchestrator.Credentials.HasApiKey(provider);
        ProfKeyStatusText.Text = hasKey ? "API key configured" : "No API key (uses local engine)";
        ProfKeyStatusText.Foreground = hasKey
            ? (WpfBrush)FindResource("SuccessBrush")
            : (WpfBrush)FindResource("TextSecondaryBrush");
    }

    private static FileTypePreset GetSelectedFileTypePreset(System.Windows.Controls.ComboBox combo)
    {
        var tag = (combo.SelectedItem as ComboBoxItem)?.Tag as string;
        return Enum.TryParse<FileTypePreset>(tag, out var preset) ? preset : FileTypePreset.AllFiles;
    }

    private static void SelectFileTypePreset(System.Windows.Controls.ComboBox combo, FileTypePreset preset)
    {
        var targetTag = preset.ToString();
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, targetTag, StringComparison.Ordinal))
            {
                combo.SelectedItem = cbi;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private static NewFolderGroupingMode GetSelectedNewFolderGroupingMode(System.Windows.Controls.ComboBox combo)
    {
        var tag = (combo.SelectedItem as ComboBoxItem)?.Tag as string;
        return Enum.TryParse<NewFolderGroupingMode>(tag, out var mode) ? mode : NewFolderGroupingMode.Consolidated;
    }

    private static void SelectNewFolderGroupingMode(System.Windows.Controls.ComboBox combo, NewFolderGroupingMode mode)
    {
        var targetTag = mode.ToString();
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, targetTag, StringComparison.Ordinal))
            {
                combo.SelectedItem = cbi;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private void ProfAllowNewFolderCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ProfNewFolderGroupingPanel is not null)
            ProfNewFolderGroupingPanel.IsEnabled = ProfAllowNewFolderCheck.IsChecked == true;
    }

    private void UpdateProfCustomExtPlaceholder()
    {
        if (ProfCustomExtPlaceholder is null || ProfCustomExtBox is null) return;
        bool empty = string.IsNullOrWhiteSpace(ProfCustomExtBox.Text);
        var preset = GetSelectedFileTypePreset(ProfFileTypeCombo);
        ProfCustomExtPlaceholder.Text = preset == FileTypePreset.AllFiles
            ? "All extensions allowed — type extensions (e.g. .pdf, .mp4) to filter"
            : "Enter comma-separated extensions, e.g. .pdf, .mp4, .mp3";
        ProfCustomExtPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ProfFileTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || ProfCustomExtBox is null) return;

        var preset = GetSelectedFileTypePreset(ProfFileTypeCombo);
        _suppressEvents = true;
        try
        {
            if (preset == FileTypePreset.AllFiles)
            {
                ProfCustomExtBox.Text = string.Empty;
            }
            else if (preset == FileTypePreset.Custom)
            {
                if (string.IsNullOrWhiteSpace(ProfCustomExtBox.Text) && !string.IsNullOrWhiteSpace(_selectedProfileId))
                {
                    var saved = _orchestrator.Database.GetProfile(_selectedProfileId);
                    if (saved is not null && !string.IsNullOrWhiteSpace(saved.CustomAllowedExtensions))
                        ProfCustomExtBox.Text = saved.CustomAllowedExtensions;
                }
            }
            else
            {
                ProfCustomExtBox.Text = FilingProfile.FormatExtensionsForPreset(preset);
            }
        }
        finally
        {
            _suppressEvents = false;
        }

        UpdateProfCustomExtPlaceholder();
        if (preset == FileTypePreset.Custom)
            ProfCustomExtBox.Focus();
    }

    private void ProfCustomExtBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents || ProfFileTypeCombo is null) return;

        var currentPreset = GetSelectedFileTypePreset(ProfFileTypeCombo);
        var expectedForPreset = FilingProfile.FormatExtensionsForPreset(currentPreset);
        if (currentPreset != FileTypePreset.Custom &&
            !string.Equals(ProfCustomExtBox.Text.Trim(), expectedForPreset, StringComparison.OrdinalIgnoreCase))
        {
            _suppressEvents = true;
            SelectFileTypePreset(ProfFileTypeCombo, FileTypePreset.Custom);
            _suppressEvents = false;
        }

        UpdateProfCustomExtPlaceholder();
    }

    private void ProfAiProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        var provider = (AiProviderType)Math.Clamp(ProfAiProviderCombo.SelectedIndex, 0, 3);
        PopulateModelCombo(provider, string.Empty);
        UpdateProfileKeyStatus(provider);
    }

    private bool TryBuildProfileFromEditor(FilingProfile baseProfile, out FilingProfile edited, string actionVerb)
    {
        edited = baseProfile.Clone();
        edited.Name = string.IsNullOrWhiteSpace(ProfNameBox.Text) ? baseProfile.Name : ProfNameBox.Text.Trim();
        var selectedPreset = GetSelectedFileTypePreset(ProfFileTypeCombo);
        var extText = ProfCustomExtBox.Text.Trim();
        if (selectedPreset == FileTypePreset.Custom && FilingProfile.ParseExtensions(extText).Count == 0)
        {
            System.Windows.MessageBox.Show(
                this,
                $"Enter at least one file extension (for example, .pdf, .mp4) or select \"All files\" before {actionVerb}.",
                "Extensions Required",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            ProfCustomExtBox.Focus();
            return false;
        }

        edited.FileTypePreset = selectedPreset;
        if (selectedPreset == FileTypePreset.Custom || !string.IsNullOrWhiteSpace(extText))
            edited.CustomAllowedExtensions = extText;
        edited.ExcludedFoldersAndPatterns = ProfExcludedPatternsBox.Text.Trim();
        edited.AiProvider = (AiProviderType)Math.Clamp(ProfAiProviderCombo.SelectedIndex, 0, 3);
        var modelText = ProfAiModelCombo.Text.Trim();
        edited.AiModel = string.IsNullOrWhiteSpace(modelText)
            ? FilingProfile.GetDefaultModelsForProvider(edited.AiProvider)[0]
            : modelText;
        edited.AnalyzeFileContents = ProfAnalyzeContentsCheck.IsChecked == true;
        edited.UseFilenamesInRanking = ProfUseFilenamesCheck.IsChecked == true;
        edited.UseMetadataInRanking = ProfUseMetadataCheck.IsChecked == true;
        edited.AllowDeeperSubfoldersAsDestinations = ProfDeeperDestCheck.IsChecked == true;
        edited.AllowNewFolderSuggestions = ProfAllowNewFolderCheck.IsChecked == true;
        edited.NewFolderGroupingMode = GetSelectedNewFolderGroupingMode(ProfNewFolderGroupingCombo);
        edited.SuggestFilenames = ProfSuggestFilenamesCheck.IsChecked == true;
        edited.CustomInstructions = ProfInstructionsBox.Text.Trim();
        edited.CustomInstructionsLibraryPromptId = (LibInstructionsCombo.SelectedItem as PromptTemplate)?.Id;
        edited.UnderstandFilePrompt = ProfUnderstandPromptBox.Text.Trim();
        edited.UnderstandFileLibraryPromptId = (LibUnderstandCombo.SelectedItem as PromptTemplate)?.Id;
        edited.RankDestinationsPrompt = ProfRankPromptBox.Text.Trim();
        edited.RankDestinationsLibraryPromptId = (LibRankCombo.SelectedItem as PromptTemplate)?.Id;
        edited.SuggestFilenamesPrompt = ProfFilenamePromptBox.Text.Trim();
        edited.SuggestFilenamesLibraryPromptId = (LibFilenameCombo.SelectedItem as PromptTemplate)?.Id;
        return true;
    }

    private void ActivateCurrentProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedProfileId)) return;
        var savedBase = _orchestrator.Database.GetProfile(_selectedProfileId);
        if (savedBase is null) return;

        if (!TryBuildProfileFromEditor(savedBase, out var edited, "activating"))
            return;

        // Preserve any active threshold overrides if we're re-activating on top of the same base profile
        var existingActiveBase = _orchestrator.GetActiveBaseProfile();
        var existingActiveOverride = _orchestrator.GetActiveProfileOverride();
        if (string.Equals(existingActiveBase.Id, savedBase.Id, StringComparison.Ordinal) &&
            existingActiveOverride is not null)
        {
            if (existingActiveOverride.ClearMatchMinScore.HasValue)
                edited.ClearMatchMinScore = existingActiveOverride.ClearMatchMinScore.Value;
            if (existingActiveOverride.ClearMatchMinMargin.HasValue)
                edited.ClearMatchMinMargin = existingActiveOverride.ClearMatchMinMargin.Value;
        }

        var diff = ProfileOverride.FromDiff(savedBase, edited);
        _orchestrator.ActivateCustomProfile(savedBase, diff);

        var displayName = _orchestrator.GetActiveProfileDisplayName();
        if (diff is { HasOverrides: true })
            SetStatus($"Activated \"{displayName}\" as active profile ({diff.GetSummaryText()}). Saved profile \"{savedBase.Name}\" was not modified.");
        else
            SetStatus($"Active profile set to \"{savedBase.Name}\" (matches saved settings).");
    }

    private void LoadActiveOverridesIntoEditorBtn_Click(object sender, RoutedEventArgs e)
    {
        var effectiveActive = _orchestrator.GetActiveProfile();
        LoadProfileEditor(effectiveActive);
        SetStatus($"Loaded active overrides from \"{_orchestrator.GetActiveProfileDisplayName()}\" into the editor (not yet saved to disk).");
    }

    private void SaveProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedProfileId)) return;
        var profile = _orchestrator.Database.GetProfile(_selectedProfileId);
        if (profile is null) return;

        if (!TryBuildProfileFromEditor(profile, out var updated, "saving"))
            return;

        _orchestrator.Database.SaveProfile(updated);
        RefreshProfilesAndLibrary();
        RefreshHeaderSummary();
        RefreshMonitoredFolders();
        SetStatus($"Saved profile \"{updated.Name}\".");
    }

    private void NewProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new TextInputDialog("New Profile", "Enter a name for the new profile:") { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var profile = new FilingProfile { Name = dlg.InputText };
        _orchestrator.Database.SaveProfile(profile);
        _selectedProfileId = profile.Id;
        RefreshProfilesAndLibrary();
        SetStatus($"Created profile \"{profile.Name}\".");
    }

    private void DuplicateProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesListBox.SelectedItem is not ProfileListItemVm vm) return;
        var current = vm.Profile;
        var dlg = new TextInputDialog("Duplicate Profile", "Name for the duplicated profile:", current.Name + " Copy") { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var copy = current.Clone(dlg.InputText);
        _orchestrator.Database.SaveProfile(copy);
        _selectedProfileId = copy.Id;
        RefreshProfilesAndLibrary();
        SetStatus($"Duplicated profile as \"{copy.Name}\".");
    }

    private void SetActiveProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesListBox.SelectedItem is not ProfileListItemVm vm) return;
        var current = vm.Profile;
        _orchestrator.SetActiveProfile(current.Id);
        RefreshProfilesAndLibrary();
        RefreshHeaderSummary();
        SetStatus($"Active profile set to \"{current.Name}\".");
    }

    private void DeleteProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesListBox.SelectedItem is not ProfileListItemVm vm) return;
        var current = vm.Profile;
        var all = _orchestrator.Database.GetProfiles();
        if (all.Count <= 1)
        {
            System.Windows.MessageBox.Show(this, "At least one profile must remain.", "Cannot Delete",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            this,
            $"Delete profile \"{current.Name}\"?\n\nSaved Prompt Library entries will not be affected.",
            "Delete Profile",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        _orchestrator.Database.DeleteProfile(current.Id);
        _selectedProfileId = null;
        RefreshProfilesAndLibrary();
        RefreshHeaderSummary();
        RefreshMonitoredFolders();
        SetStatus($"Deleted profile \"{current.Name}\".");
    }

    // Prompt Library handlers
    private void LoadInstructionsLibBtn_Click(object sender, RoutedEventArgs e) =>
        LoadPromptFromLibrary(LibInstructionsCombo, ProfInstructionsBox);

    private void LoadUnderstandLibBtn_Click(object sender, RoutedEventArgs e) =>
        LoadPromptFromLibrary(LibUnderstandCombo, ProfUnderstandPromptBox);

    private void LoadRankLibBtn_Click(object sender, RoutedEventArgs e) =>
        LoadPromptFromLibrary(LibRankCombo, ProfRankPromptBox);

    private void LoadFilenameLibBtn_Click(object sender, RoutedEventArgs e) =>
        LoadPromptFromLibrary(LibFilenameCombo, ProfFilenamePromptBox);

    private void LoadPromptFromLibrary(System.Windows.Controls.ComboBox combo, System.Windows.Controls.TextBox targetBox)
    {
        if (combo.SelectedItem is not PromptTemplate t) return;
        targetBox.Text = t.Body;
        SetStatus($"Loaded saved prompt \"{t.Name}\" into the editor.");
    }

    private void UpdateInstructionsLibBtn_Click(object sender, RoutedEventArgs e) =>
        UpdateSelectedPromptInLibrary(PromptTaskType.RankingInstructions, LibInstructionsCombo, ProfInstructionsBox);

    private void UpdateUnderstandLibBtn_Click(object sender, RoutedEventArgs e) =>
        UpdateSelectedPromptInLibrary(PromptTaskType.UnderstandFile, LibUnderstandCombo, ProfUnderstandPromptBox);

    private void UpdateRankLibBtn_Click(object sender, RoutedEventArgs e) =>
        UpdateSelectedPromptInLibrary(PromptTaskType.RankDestinations, LibRankCombo, ProfRankPromptBox);

    private void UpdateFilenameLibBtn_Click(object sender, RoutedEventArgs e) =>
        UpdateSelectedPromptInLibrary(PromptTaskType.SuggestFilenames, LibFilenameCombo, ProfFilenamePromptBox);

    private void UpdateSelectedPromptInLibrary(
        PromptTaskType taskType,
        System.Windows.Controls.ComboBox combo,
        System.Windows.Controls.TextBox sourceBox)
    {
        if (combo.SelectedItem is not PromptTemplate selected) return;

        var updatedBody = sourceBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(updatedBody))
        {
            var confirmEmpty = System.Windows.MessageBox.Show(
                this,
                $"The prompt editor is empty. Update saved prompt \"{selected.Name}\" with empty text?",
                "Update Saved Prompt",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirmEmpty != MessageBoxResult.Yes)
                return;
        }

        var updated = _orchestrator.Database.UpdatePromptTemplateBody(selected.Id, updatedBody);
        if (updated is null)
        {
            RefreshPromptLibraryControls();
            SetStatus($"Saved prompt \"{selected.Name}\" no longer exists in the Prompt Library.");
            return;
        }

        RefreshPromptLibraryWithSelection(taskType, updated.Id);
        SetStatus($"Updated saved prompt \"{updated.Name}\" in the Prompt Library.");
    }

    private void RenameInstructionsLibBtn_Click(object sender, RoutedEventArgs e) =>
        RenameSelectedPromptInLibrary(PromptTaskType.RankingInstructions, LibInstructionsCombo);

    private void RenameUnderstandLibBtn_Click(object sender, RoutedEventArgs e) =>
        RenameSelectedPromptInLibrary(PromptTaskType.UnderstandFile, LibUnderstandCombo);

    private void RenameRankLibBtn_Click(object sender, RoutedEventArgs e) =>
        RenameSelectedPromptInLibrary(PromptTaskType.RankDestinations, LibRankCombo);

    private void RenameFilenameLibBtn_Click(object sender, RoutedEventArgs e) =>
        RenameSelectedPromptInLibrary(PromptTaskType.SuggestFilenames, LibFilenameCombo);

    private void RenameSelectedPromptInLibrary(PromptTaskType taskType, System.Windows.Controls.ComboBox combo)
    {
        if (combo.SelectedItem is not PromptTemplate selected) return;

        var dlg = new TextInputDialog("Rename Saved Prompt", "Enter a new name for this saved prompt:", selected.Name)
        { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var newName = dlg.InputText.Trim();
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, selected.Name, StringComparison.Ordinal))
            return;

        var duplicate = _orchestrator.Database.GetPromptTemplates(taskType)
            .FirstOrDefault(p => p.Id != selected.Id && string.Equals(p.Name, newName, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null)
        {
            System.Windows.MessageBox.Show(
                this,
                $"Another saved prompt named \"{duplicate.Name}\" already exists for this task. Choose a different name.",
                "Duplicate Name",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var renamed = _orchestrator.Database.RenamePromptTemplate(selected.Id, newName);
        if (renamed is null)
        {
            RefreshPromptLibraryControls();
            return;
        }

        RefreshPromptLibraryWithSelection(taskType, renamed.Id);
        SetStatus($"Renamed saved prompt \"{selected.Name}\" to \"{renamed.Name}\".");
    }

    private void SaveInstructionsLibBtn_Click(object sender, RoutedEventArgs e) =>
        SavePromptToLibrary(PromptTaskType.RankingInstructions, ProfInstructionsBox.Text);

    private void SaveUnderstandLibBtn_Click(object sender, RoutedEventArgs e) =>
        SavePromptToLibrary(PromptTaskType.UnderstandFile, ProfUnderstandPromptBox.Text);

    private void SaveRankLibBtn_Click(object sender, RoutedEventArgs e) =>
        SavePromptToLibrary(PromptTaskType.RankDestinations, ProfRankPromptBox.Text);

    private void SaveFilenameLibBtn_Click(object sender, RoutedEventArgs e) =>
        SavePromptToLibrary(PromptTaskType.SuggestFilenames, ProfFilenamePromptBox.Text);

    private static string GetPromptTaskDisplayName(PromptTaskType taskType) => taskType switch
    {
        PromptTaskType.UnderstandFile => "Understand the incoming file",
        PromptTaskType.RankDestinations => "Rank destination folders",
        PromptTaskType.SuggestFilenames => "Suggest filenames",
        PromptTaskType.RankingInstructions => "Plain-language ranking instructions",
        _ => taskType.ToString()
    };

    private void SavePromptToLibrary(PromptTaskType taskType, string body)
    {
        var dlg = new TextInputDialog("Save Prompt to Library", $"Name for this {GetPromptTaskDisplayName(taskType)} template:") { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var trimmedName = dlg.InputText.Trim();
        var trimmedBody = body.Trim();

        var existing = _orchestrator.Database.GetPromptTemplates(taskType)
            .FirstOrDefault(p => string.Equals(p.Name, trimmedName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            var overwrite = System.Windows.MessageBox.Show(
                this,
                $"A saved prompt named \"{existing.Name}\" already exists for this task. Overwrite it with the current text?",
                "Prompt Already Exists",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (overwrite != MessageBoxResult.Yes)
                return;

            _orchestrator.Database.UpdatePromptTemplateBody(existing.Id, trimmedBody);
            RefreshPromptLibraryWithSelection(taskType, existing.Id);
            SetStatus($"Updated saved prompt \"{existing.Name}\" in the Prompt Library.");
            return;
        }

        var template = new PromptTemplate
        {
            Name = trimmedName,
            TaskType = taskType,
            Body = trimmedBody
        };
        _orchestrator.Database.SavePromptTemplate(template);
        RefreshPromptLibraryWithSelection(taskType, template.Id);
        SetStatus($"Saved \"{template.Name}\" to the Prompt Library.");
    }

    private void DeleteInstructionsLibBtn_Click(object sender, RoutedEventArgs e) =>
        DeletePromptTemplateWithConfirmation(LibInstructionsCombo.SelectedItem as PromptTemplate);

    private void DeleteUnderstandLibBtn_Click(object sender, RoutedEventArgs e) =>
        DeletePromptTemplateWithConfirmation(LibUnderstandCombo.SelectedItem as PromptTemplate);

    private void DeleteRankLibBtn_Click(object sender, RoutedEventArgs e) =>
        DeletePromptTemplateWithConfirmation(LibRankCombo.SelectedItem as PromptTemplate);

    private void DeleteFilenameLibBtn_Click(object sender, RoutedEventArgs e) =>
        DeletePromptTemplateWithConfirmation(LibFilenameCombo.SelectedItem as PromptTemplate);

    private void DeletePromptTemplateWithConfirmation(PromptTemplate? template)
    {
        if (template is null) return;

        var confirm = System.Windows.MessageBox.Show(
            this,
            $"Delete saved prompt \"{template.Name}\" from the Prompt Library?\n\nThis will not clear the text currently in the profile editor.",
            "Delete Saved Prompt",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        _orchestrator.Database.DeletePromptTemplate(template.Id);
        RefreshPromptLibraryControls();
        SetStatus($"Deleted prompt library entry \"{template.Name}\".");
    }

    private void RefreshPromptLibraryWithSelection(PromptTaskType taskType, string selectedTemplateId)
    {
        RefreshPromptLibraryControls(
            selectUnderstandId: taskType == PromptTaskType.UnderstandFile ? selectedTemplateId : null,
            selectRankId: taskType == PromptTaskType.RankDestinations ? selectedTemplateId : null,
            selectFilenameId: taskType == PromptTaskType.SuggestFilenames ? selectedTemplateId : null,
            selectInstructionsId: taskType == PromptTaskType.RankingInstructions ? selectedTemplateId : null);
    }

    private void RestoreInstructionsDefaultBtn_Click(object sender, RoutedEventArgs e)
    {
        ProfInstructionsBox.Text = DefaultPrompts.RankingInstructions;
        LibInstructionsCombo.SelectedItem = null;
        SetStatus("Restored default 'Plain-language ranking instructions' in this profile (saved library entries preserved).");
    }

    private void RestoreUnderstandDefaultBtn_Click(object sender, RoutedEventArgs e)
    {
        ProfUnderstandPromptBox.Text = DefaultPrompts.UnderstandFile;
        LibUnderstandCombo.SelectedItem = null;
        SetStatus("Restored default 'Understand the incoming file' prompt in this profile (saved library entries preserved).");
    }

    private void RestoreRankDefaultBtn_Click(object sender, RoutedEventArgs e)
    {
        ProfRankPromptBox.Text = DefaultPrompts.RankDestinations;
        LibRankCombo.SelectedItem = null;
        SetStatus("Restored default 'Rank destination folders' prompt in this profile (saved library entries preserved).");
    }

    private void RestoreFilenameDefaultBtn_Click(object sender, RoutedEventArgs e)
    {
        ProfFilenamePromptBox.Text = DefaultPrompts.SuggestFilenames;
        LibFilenameCombo.SelectedItem = null;
        SetStatus("Restored default 'Suggest filenames' prompt in this profile (saved library entries preserved).");
    }

    // ==================== TAB 5: SETTINGS ====================

    private void RefreshSettingsTab()
    {
        _suppressEvents = true;
        var settings = _orchestrator.Database.GetSettings();
        MinimizeToTrayCheck.IsChecked = settings.MinimizeToTrayOnClose;
        StartWithWindowsCheck.IsChecked = _startupService.IsRegistered();
        ShowTrayNotificationsCheck.IsChecked = settings.ShowTrayNotifications;
        ShowAutoFileNotificationsCheck.IsChecked = settings.ShowAutoFileNotifications;

        int displayCap = settings.MaxCandidateFoldersForAi > 0
            ? Math.Clamp(settings.MaxCandidateFoldersForAi, AppSettings.MinCandidateFoldersForAi, AppSettings.MaxAllowedCandidateFoldersForAi)
            : AppSettings.DefaultMaxCandidateFoldersForAi;
        MaxCandidateFoldersBox.Text = displayCap.ToString();
        UnlimitedCandidateFoldersCheck.IsChecked = settings.UnlimitedCandidateFoldersForAi;
        UpdateMaxCandidateFoldersControlsState(settings.UnlimitedCandidateFoldersForAi);

        SetKeyStatusLabel(OpenAiKeyStatus, AiProviderType.OpenAI);
        SetKeyStatusLabel(GoogleKeyStatus, AiProviderType.Google);
        SetKeyStatusLabel(AnthropicKeyStatus, AiProviderType.Anthropic);
        SetKeyStatusLabel(OpenRouterKeyStatus, AiProviderType.OpenRouter);

        bool registered = _explorerService.IsRegistered();
        ExplorerStatusText.Text = registered ? "Registered" : "Not registered";
        ExplorerStatusText.Foreground = registered
            ? (WpfBrush)FindResource("SuccessBrush")
            : (WpfBrush)FindResource("TextSecondaryBrush");

        bool isPortable = _orchestrator.Database.IsPortableMode;
        ApiCredentialsDescriptionText.Text = isPortable
            ? "Portable mode: API keys are stored portably inside the local database alongside the app so they travel across PCs without re-entering (anyone with read access to the portable folder can read stored keys). If no key is set for the active profile's provider, Autofiler II uses its built-in local evidence engine."
            : "Keys are encrypted with Windows DPAPI for your user account. If no key is set for the active profile's provider, Autofiler II uses its built-in local evidence engine.";

        StorageModeValueText.Text = isPortable ? "Portable" : "Standard (per-user AppData)";
        StorageModeValueText.Foreground = isPortable
            ? (WpfBrush)FindResource("SuccessBrush")
            : (WpfBrush)FindResource("TextSecondaryBrush");
        StorageModeDetailText.Text = isPortable
            ? $"Activated via {_orchestrator.Database.StorageModeReason}. All settings, profiles, prompt library entries, monitored folders, history, and portable API keys are stored in the database below."
            : $"Activated via {_orchestrator.Database.StorageModeReason}. Settings, profiles, history, and DPAPI-encrypted API keys are stored in your local Windows user profile.";
        StorageDatabasePathBox.Text = _orchestrator.Database.DatabasePath;

        _suppressEvents = false;
    }

    private void SetKeyStatusLabel(TextBlock label, AiProviderType provider)
    {
        bool has = _orchestrator.Credentials.HasApiKey(provider);
        label.Text = has ? "Configured" : "Not set";
        label.Foreground = has
            ? (WpfBrush)FindResource("SuccessBrush")
            : (WpfBrush)FindResource("TextSecondaryBrush");
    }

    private void SaveApiKeyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string tag) return;
        if (!Enum.TryParse<AiProviderType>(tag, out var provider)) return;

        var box = provider switch
        {
            AiProviderType.OpenAI => OpenAiKeyBox,
            AiProviderType.Google => GoogleKeyBox,
            AiProviderType.Anthropic => AnthropicKeyBox,
            AiProviderType.OpenRouter => OpenRouterKeyBox,
            _ => null
        };
        if (box is null || string.IsNullOrWhiteSpace(box.Password)) return;

        _orchestrator.Credentials.SetApiKey(provider, box.Password);
        _orchestrator.InvalidateModelCache(provider);
        box.Clear();
        RefreshSettingsTab();
        RefreshHeaderSummary();
        if (ProfAiProviderCombo.SelectedIndex == (int)provider)
        {
            UpdateProfileKeyStatus(provider);
            _ = LoadModelsForProviderAsync(provider, forceRefresh: true, reportToStatusBar: false);
        }
        SetStatus(_orchestrator.Database.IsPortableMode
            ? $"Saved portable API key for {provider}."
            : $"Saved encrypted API key for {provider}.");
    }

    private void ClearApiKeyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string tag) return;
        if (!Enum.TryParse<AiProviderType>(tag, out var provider)) return;

        _orchestrator.Credentials.SetApiKey(provider, null);
        _orchestrator.InvalidateModelCache(provider);
        RefreshSettingsTab();
        RefreshHeaderSummary();
        if (ProfAiProviderCombo.SelectedIndex == (int)provider)
        {
            UpdateProfileKeyStatus(provider);
            _ = LoadModelsForProviderAsync(provider, forceRefresh: true, reportToStatusBar: false);
        }
        SetStatus($"Cleared API key for {provider}.");
    }

    private void UpdateMaxCandidateFoldersControlsState(bool unlimited)
    {
        MaxCandidateFoldersBox.IsEnabled = !unlimited;
        SaveMaxCandidateFoldersBtn.IsEnabled = !unlimited;
        MaxCandidateFoldersHintText.Text = unlimited
            ? "Sending all discovered subfolders to AI"
            : $"Range: {AppSettings.MinCandidateFoldersForAi}–{AppSettings.MaxAllowedCandidateFoldersForAi} (default {AppSettings.DefaultMaxCandidateFoldersForAi})";
    }

    private void MaxCandidateFoldersBox_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SaveMaxCandidateFoldersBtn_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void SaveMaxCandidateFoldersBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(MaxCandidateFoldersBox.Text.Trim(), out int parsed) ||
            parsed < AppSettings.MinCandidateFoldersForAi ||
            parsed > AppSettings.MaxAllowedCandidateFoldersForAi)
        {
            System.Windows.MessageBox.Show(
                this,
                $"Enter a whole number between {AppSettings.MinCandidateFoldersForAi} and {AppSettings.MaxAllowedCandidateFoldersForAi}, or check \"Send all discovered subfolders\".",
                "Invalid Folder Limit",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            MaxCandidateFoldersBox.Focus();
            return;
        }

        var settings = _orchestrator.Database.GetSettings();
        settings.MaxCandidateFoldersForAi = parsed;
        settings.UnlimitedCandidateFoldersForAi = false;
        _orchestrator.Database.SaveSettings(settings);
        MaxCandidateFoldersBox.Text = parsed.ToString();
        UpdateMaxCandidateFoldersControlsState(false);
        SetStatus($"Saved AI destination folder limit: up to {parsed} discovered subfolders.");
    }

    private void UnlimitedCandidateFoldersCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        bool unlimited = UnlimitedCandidateFoldersCheck.IsChecked == true;
        var settings = _orchestrator.Database.GetSettings();
        settings.UnlimitedCandidateFoldersForAi = unlimited;
        _orchestrator.Database.SaveSettings(settings);
        UpdateMaxCandidateFoldersControlsState(unlimited);
        SetStatus(unlimited
            ? "AI destination context set to send all discovered subfolders (no limit)."
            : $"AI destination folder limit restored to {settings.GetEffectiveMaxCandidateFoldersForAi()} discovered subfolders.");
    }

    private void RegisterExplorerBtn_Click(object sender, RoutedEventArgs e)
    {
        var exePath = Environment.ProcessPath ?? string.Empty;
        var (ok, msg) = _explorerService.Register(exePath, _storageLocation?.CliOverrideArguments);
        RefreshSettingsTab();
        SetStatus(msg);
        if (!ok)
            System.Windows.MessageBox.Show(this, msg, "Explorer Integration", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void UnregisterExplorerBtn_Click(object sender, RoutedEventArgs e)
    {
        var (_, msg) = _explorerService.Unregister();
        RefreshSettingsTab();
        SetStatus(msg);
    }

    private void MinimizeToTrayCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var settings = _orchestrator.Database.GetSettings();
        settings.MinimizeToTrayOnClose = MinimizeToTrayCheck.IsChecked == true;
        _orchestrator.Database.SaveSettings(settings);
    }

    private void StartWithWindowsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        bool enable = StartWithWindowsCheck.IsChecked == true;
        var exePath = Environment.ProcessPath ?? string.Empty;
        var (ok, msg) = enable
            ? _startupService.Register(exePath, _storageLocation?.CliOverrideArguments)
            : _startupService.Unregister();

        if (ok)
        {
            var settings = _orchestrator.Database.GetSettings();
            settings.StartWithWindows = enable;
            _orchestrator.Database.SaveSettings(settings);
        }
        else
        {
            _suppressEvents = true;
            StartWithWindowsCheck.IsChecked = _startupService.IsRegistered();
            _suppressEvents = false;
            System.Windows.MessageBox.Show(this, msg, "Start with Windows",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        SetStatus(msg);
    }

    private void ShowTrayNotificationsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var settings = _orchestrator.Database.GetSettings();
        settings.ShowTrayNotifications = ShowTrayNotificationsCheck.IsChecked == true;
        _orchestrator.Database.SaveSettings(settings);
        SetStatus(settings.ShowTrayNotifications
            ? "Enabled tray notifications for decisions needed and auto-file conflicts."
            : "Disabled decision/conflict tray notifications.");
    }

    private void ShowAutoFileNotificationsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        var settings = _orchestrator.Database.GetSettings();
        settings.ShowAutoFileNotifications = ShowAutoFileNotificationsCheck.IsChecked == true;
        _orchestrator.Database.SaveSettings(settings);
        SetStatus(settings.ShowAutoFileNotifications
            ? "Enabled tray notifications when monitored folders auto-file arrivals."
            : "Disabled auto-file tray notifications.");
    }

    private void RestoreDefaultProfilesBtn_Click(object sender, RoutedEventArgs e)
    {
        bool resetExisting = ResetModifiedDefaultsCheck.IsChecked == true;
        if (resetExisting)
        {
            var confirm = System.Windows.MessageBox.Show(
                this,
                "Restore any missing built-in profiles and reset modified built-in profiles back to their factory rules and prompts?\n\n" +
                "Existing built-in profiles will keep their configured AI provider and model. Custom profiles, monitored folders, history, and Prompt Library entries will not be affected.",
                "Reset Built-In Profiles",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        var result = _orchestrator.Database.RestoreDefaultProfiles(resetExisting);
        if (resetExisting)
            ResetModifiedDefaultsCheck.IsChecked = false;

        RefreshProfilesAndLibrary();
        RefreshHeaderSummary();
        RefreshMonitoredFolders();

        var summary = FormatRestoreSummary("built-in profile", result);
        ShowBuiltInDefaultsStatus(summary);
        SetStatus(summary);
    }

    private void RestoreCorePromptsBtn_Click(object sender, RoutedEventArgs e)
    {
        bool resetExisting = ResetModifiedDefaultsCheck.IsChecked == true;
        if (resetExisting)
        {
            var confirm = System.Windows.MessageBox.Show(
                this,
                "Restore any missing core Prompt Library templates and reset modified core templates back to their factory text?\n\n" +
                "Custom Prompt Library templates and existing profiles will not be affected.",
                "Reset Core Prompt Templates",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        var result = _orchestrator.Database.RestoreCorePromptTemplates(resetExisting);
        if (resetExisting)
            ResetModifiedDefaultsCheck.IsChecked = false;

        RefreshPromptLibraryControls();

        var summary = FormatRestoreSummary("core Prompt Library template", result);
        ShowBuiltInDefaultsStatus(summary);
        SetStatus(summary);
    }

    private void RestoreAllBuiltInDefaultsBtn_Click(object sender, RoutedEventArgs e)
    {
        bool resetExisting = ResetModifiedDefaultsCheck.IsChecked == true;
        if (resetExisting)
        {
            var confirm = System.Windows.MessageBox.Show(
                this,
                "Restore all missing built-in profiles and core Prompt Library templates, and reset any modified built-in items back to factory defaults?\n\n" +
                "Existing built-in profiles will keep their configured AI provider and model. Custom profiles, custom Prompt Library templates, monitored folders, and history will not be affected.",
                "Reset All Built-In Defaults",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        var profilesResult = _orchestrator.Database.RestoreDefaultProfiles(resetExisting);
        var promptsResult = _orchestrator.Database.RestoreCorePromptTemplates(resetExisting);
        if (resetExisting)
            ResetModifiedDefaultsCheck.IsChecked = false;

        RefreshProfilesAndLibrary();
        RefreshHeaderSummary();
        RefreshMonitoredFolders();

        var summary = $"{FormatRestoreSummary("built-in profile", profilesResult)} {FormatRestoreSummary("core Prompt Library template", promptsResult)}";
        ShowBuiltInDefaultsStatus(summary);
        SetStatus(summary);
    }

    private void ShowBuiltInDefaultsStatus(string message)
    {
        BuiltInDefaultsStatusText.Text = message;
        BuiltInDefaultsStatusText.Visibility = Visibility.Visible;
    }

    private static string FormatRestoreSummary(string singularLabel, RestoreDefaultsResult result)
    {
        string Plural(int n) => n == 1 ? singularLabel : singularLabel + "s";

        if (result.RestoredCount == 0 && result.ResetCount == 0)
            return $"All {result.UnchangedCount} {Plural(result.UnchangedCount)} are already present.";

        var parts = new List<string>();
        if (result.RestoredCount > 0)
            parts.Add($"restored {result.RestoredCount} missing");
        if (result.ResetCount > 0)
            parts.Add($"reset {result.ResetCount} existing");

        var tail = result.UnchangedCount > 0 ? $" ({result.UnchangedCount} unchanged)" : string.Empty;
        return $"{char.ToUpperInvariant(parts[0][0])}{parts[0][1..]}{(parts.Count > 1 ? " and " + parts[1] : "")} {Plural(result.RestoredCount + result.ResetCount)}{tail}.";
    }

    private void OpenDataFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dataDir = Path.GetDirectoryName(_orchestrator.Database.DatabasePath);
        if (string.IsNullOrWhiteSpace(dataDir) || !Directory.Exists(dataDir))
        {
            SetStatus("Data folder does not exist on disk.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dataDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open data folder: {ex.Message}");
        }
    }

    private void SetStatus(string text)
    {
        StatusBarText.Text = text;
    }

    // ==================== VIEW MODEL WRAPPERS ====================

    private sealed class ProfileListItemVm
    {
        public FilingProfile Profile { get; }
        public bool IsActive { get; }
        public bool HasActiveOverrides { get; }

        public string DisplayName => IsActive
            ? $"{QueueOrchestrator.FormatProfileDisplayName(Profile.Name, HasActiveOverrides)} (Active)"
            : Profile.Name;

        public ProfileListItemVm(FilingProfile profile, bool isActive, bool hasActiveOverrides = false)
        {
            Profile = profile;
            IsActive = isActive;
            HasActiveOverrides = hasActiveOverrides;
        }
    }

    private sealed class QueueRowVm
    {
        public QueueItem Item { get; }
        public string Id => Item.Id;
        public string OriginalFileName => Item.OriginalFileName;
        public string PlannedFileName => Item.PlannedFileName;
        public string PlannedDestinationDisplay => Item.PlannedDestinationDisplay;
        public string CurrentFolderPath => Item.CurrentFolderPath;

        public string StatusLabel => Item.Status switch
        {
            QueueItemStatus.Ready => Item.IsKeepInPlace ? "Keep in Place" : "Ready",
            QueueItemStatus.NeedsDecision => Item.IsProposedNewFolderSelected ? "New Folder?" : "Needs Decision",
            QueueItemStatus.Deferred => "Deferred",
            QueueItemStatus.Error => "Error",
            QueueItemStatus.Analyzing => QueueOrchestrator.IsActivelyAnalyzing(Item) ? "Analyzing..." : "Queued...",
            _ => Item.Status.ToString()
        };

        public WpfBrush StatusBackground => Item.Status switch
        {
            QueueItemStatus.Ready => new SolidColorBrush(WpfColor.FromRgb(220, 252, 231)),
            QueueItemStatus.NeedsDecision => new SolidColorBrush(WpfColor.FromRgb(254, 243, 199)),
            QueueItemStatus.Error => new SolidColorBrush(WpfColor.FromRgb(254, 226, 226)),
            QueueItemStatus.Analyzing when QueueOrchestrator.IsActivelyAnalyzing(Item) => new SolidColorBrush(WpfColor.FromRgb(219, 234, 254)),
            _ => new SolidColorBrush(WpfColor.FromRgb(241, 245, 249))
        };

        public WpfBrush StatusForeground => Item.Status switch
        {
            QueueItemStatus.Ready => new SolidColorBrush(WpfColor.FromRgb(21, 128, 61)),
            QueueItemStatus.NeedsDecision => new SolidColorBrush(WpfColor.FromRgb(180, 83, 9)),
            QueueItemStatus.Error => new SolidColorBrush(WpfColor.FromRgb(185, 28, 28)),
            QueueItemStatus.Analyzing when QueueOrchestrator.IsActivelyAnalyzing(Item) => new SolidColorBrush(WpfColor.FromRgb(29, 78, 216)),
            _ => new SolidColorBrush(WpfColor.FromRgb(71, 85, 105))
        };

        public QueueRowVm(QueueItem item) => Item = item;
    }

    private sealed class DestinationCardVm
    {
        public string FolderPath { get; }
        public string RelativePath { get; }
        public string ScoreText { get; }
        public string Reason { get; }
        public Visibility ProposedBadgeVisibility { get; }
        public string ActionButtonText { get; }
        public WpfBrush CardBorderBrush { get; }
        public WpfBrush CardBackground { get; }

        public DestinationCardVm(DestinationCandidate c, bool isSelected)
        {
            FolderPath = c.FolderPath;
            RelativePath = c.RelativePath;
            ScoreText = $"{c.ScorePercent}%";
            Reason = c.Reason;
            ProposedBadgeVisibility = c.IsProposedNewFolder ? Visibility.Visible : Visibility.Collapsed;
            ActionButtonText = isSelected ? "Selected" : (c.IsProposedNewFolder ? "Accept New" : "Choose");
            CardBorderBrush = isSelected
                ? new SolidColorBrush(WpfColor.FromRgb(29, 78, 216))
                : new SolidColorBrush(WpfColor.FromRgb(220, 227, 236));
            CardBackground = isSelected
                ? new SolidColorBrush(WpfColor.FromRgb(239, 246, 255))
                : WpfBrushes.White;
        }
    }

    private sealed class FilenameCardVm
    {
        public string SuggestedName { get; }
        public string Reason { get; }
        public string ActionButtonText { get; }
        public WpfBrush CardBorderBrush { get; }
        public WpfBrush CardBackground { get; }

        public FilenameCardVm(FilenameCandidate f, bool isSelected)
        {
            SuggestedName = f.SuggestedName;
            Reason = f.Reason;
            ActionButtonText = isSelected ? "Selected" : "Use";
            CardBorderBrush = isSelected
                ? new SolidColorBrush(WpfColor.FromRgb(29, 78, 216))
                : new SolidColorBrush(WpfColor.FromRgb(220, 227, 236));
            CardBackground = isSelected
                ? new SolidColorBrush(WpfColor.FromRgb(239, 246, 255))
                : WpfBrushes.White;
        }
    }

    private sealed class MonitoredRowVm
    {
        public MonitoredFolder Folder { get; }
        public string Id => Folder.Id;
        public string RootPath => Folder.RootPath;
        public string ProfileName { get; }
        public string AutoFileDisplay => Folder.AutoFileDisplay;
        public string MonitoringDepthDisplay => Folder.MonitoringDepthDisplay;
        public string StateDisplay => Folder.StateDisplay;
        public string LastScanDisplay => Folder.LastScanAt.HasValue
            ? Folder.LastScanAt.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : "Never";

        public MonitoredRowVm(MonitoredFolder folder, string profileName)
        {
            Folder = folder;
            ProfileName = folder.HasProfileOverrides
                ? $"{profileName} (Custom: {folder.ProfileOverride!.OverrideCount})"
                : profileName;
        }
    }
}
