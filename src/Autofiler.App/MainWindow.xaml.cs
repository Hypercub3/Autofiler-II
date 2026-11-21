using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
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
    private readonly ExplorerContextMenuService _explorerService = new();
    private readonly StartupRegistrationService _startupService = new();
    private bool _pendingRestoreMaximized;
    private string? _selectedQueueItemId;
    private string? _lastInspectorFingerprint;
    private string? _selectedHistoryId;
    private string? _selectedProfileId;
    private string? _selectedMonitoredId;
    private bool _suppressEvents;
    private List<string> _allModelsForProvider = new();
    private ListCollectionView? _modelsView;
    private string _activeModelFilterQuery = string.Empty;
    private bool _isUpdatingModelCombo;
    private bool _isFilteringByTyping;
    private CancellationTokenSource? _modelLoadCts;

    public MainWindow(QueueOrchestrator orchestrator, Action requestExit)
    {
        InitializeComponent();
        _orchestrator = orchestrator;
        _requestExit = requestExit;

        RestoreWindowLayout();

        _orchestrator.QueueChanged += (_, _) => Dispatcher.Invoke(RefreshQueue);
        _orchestrator.HistoryChanged += (_, _) => Dispatcher.Invoke(RefreshHistory);
        _orchestrator.MonitoredFoldersChanged += (_, _) => Dispatcher.Invoke(RefreshMonitoredFolders);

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

    public void SelectQueueTab()
    {
        MainTabs.SelectedIndex = 0;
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
        if (result.FailedCount == 0)
        {
            SetStatus($"Filed {result.SucceededCount} selected file(s).");
        }
        else
        {
            var details = string.Join("\n", result.Outcomes.Select(o =>
                $"{(o.Succeeded ? "[OK]" : "[FAILED]")} {Path.GetFileName(o.SourcePath)}: {o.Message}"));
            SetStatus($"Batch completed: {result.SucceededCount} succeeded, {result.FailedCount} failed.");
            System.Windows.MessageBox.Show(this,
                $"Filing selected items completed with partial results:\n\n{details}",
                "Batch Filing Report", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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

    private void RefreshHeaderSummary()
    {
        var active = _orchestrator.GetActiveProfile();
        bool hasKey = _orchestrator.Credentials.HasApiKey(active.AiProvider);
        var modeNote = hasKey ? "API key configured" : "Local evidence engine (no API key)";
        ActiveProfileSummaryText.Text = $"Active Profile: {active.Name}  •  AI: {active.AiProvider} / {active.AiModel} ({modeNote})";
    }

    // ==================== TAB 1: FILING QUEUE ====================

    private void RefreshQueue()
    {
        var items = _orchestrator.GetQueueItems();
        var filtered = ApplyQueueFilters(items);
        var rows = filtered.Select(i => new QueueRowVm(i)).ToList();

        _suppressEvents = true;
        QueueGrid.ItemsSource = rows;

        int readyCount = items.Count(i => i.IsReadyToFile);
        int needsDecision = items.Count(i => i.Status == QueueItemStatus.NeedsDecision);
        int deferred = items.Count(i => i.Status == QueueItemStatus.Deferred);

        bool isFiltered = !string.IsNullOrWhiteSpace(QueueSearchBox.Text) || QueueStatusFilterCombo.SelectedIndex > 0;
        ClearQueueFilterBtn.Visibility = isFiltered ? Visibility.Visible : Visibility.Collapsed;

        var prefix = isFiltered ? $"Showing {rows.Count} of {items.Count}  •  " : string.Empty;
        QueueCountsText.Text = $"{prefix}{items.Count} queued  •  {readyCount} ready  •  {needsDecision} need decision"
            + (deferred > 0 ? $"  •  {deferred} deferred" : string.Empty);

        FileReadyBtn.Content = readyCount == 1 ? "File 1 file" : $"File {readyCount} files";
        FileReadyBtn.IsEnabled = readyCount > 0;
        ClearQueueBtn.IsEnabled = items.Count > 0;

        // Re-select previous item if still present
        QueueRowVm? toSelect = null;
        if (!string.IsNullOrWhiteSpace(_selectedQueueItemId))
            toSelect = rows.FirstOrDefault(r => r.Id == _selectedQueueItemId);
        toSelect ??= rows.FirstOrDefault();

        if (toSelect is not null)
        {
            QueueGrid.SelectedItem = toSelect;
            _selectedQueueItemId = toSelect.Id;
        }
        else
        {
            _selectedQueueItemId = null;
        }
        _suppressEvents = false;

        RenderInspector(toSelect?.Item);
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
        var row = QueueGrid.SelectedItem as QueueRowVm;
        _selectedQueueItemId = row?.Id;
        RenderInspector(row?.Item);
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

        var fingerprint = BuildInspectorFingerprint(item);
        if (string.Equals(_lastInspectorFingerprint, fingerprint, StringComparison.Ordinal))
            return;
        _lastInspectorFingerprint = fingerprint;

        InspectorEmptyText.Visibility = Visibility.Collapsed;
        InspectorContent.Visibility = Visibility.Visible;

        InspOriginalName.Text = item.OriginalFileName;
        InspCurrentFolder.Text = $"Current folder: {item.CurrentFolderPath}";
        InspUnderstanding.Text = string.IsNullOrWhiteSpace(item.FileUnderstandingSummary)
            ? "No summary available."
            : item.FileUnderstandingSummary;
        InspAvailableEvidence.Text = $"Evidence used: {item.AvailableEvidenceSummary}";

        if (!string.IsNullOrWhiteSpace(item.AnalysisError))
        {
            InspErrorBanner.Visibility = Visibility.Visible;
            InspErrorText.Text = item.AnalysisError;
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

        FileSingleItemBtn.IsEnabled = item.IsReadyToFile;
        InspDeferBtn.Content = item.IsDeferred ? "Undefer" : "Defer";
    }

    private static string BuildInspectorFingerprint(QueueItem item)
    {
        var sb = new System.Text.StringBuilder(512);
        sb.Append(item.Id).Append('\u001f')
          .Append((int)item.Status).Append('\u001f')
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
        var active = _orchestrator.GetActiveProfile();
        var dlg = new FolderSetupDialog(FolderDialogMode.OneTimeOpen, profiles, active.Id) { Owner = this };

        if (dlg.ShowDialog() != true)
            return;

        SetStatus($"Scanning {dlg.SelectedFolderPath} ({dlg.ScanDepthMode.ToDisplayString(dlg.ScanDepthLevels)})...");
        try
        {
            var items = await _orchestrator.OpenOneTimeFolderScanAsync(
                dlg.SelectedFolderPath,
                dlg.EffectiveProfile,
                dlg.ScanDepthMode,
                dlg.ScanDepthLevels);

            SelectQueueTab();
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
        var active = _orchestrator.GetActiveProfile();
        var dlg = new FolderSetupDialog(FolderDialogMode.MonitorFolder, profiles, active.Id) { Owner = this };

        if (dlg.ShowDialog() != true)
            return;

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
                dlg.ScanDepthLevels);

            if (dlg.ReviewExistingFiles)
            {
                SelectQueueTab();
                SetStatus($"Monitoring {folder.RootPath} ({folder.MonitoringDepthDisplay}). Queued {queued.Count} existing file(s).");
            }
            else
            {
                SetStatus($"Monitoring {folder.RootPath} ({folder.MonitoringDepthDisplay}) for future arrivals.");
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
            System.Windows.MessageBox.Show(this, outcome.Message, "Could Not File Item",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void FileReadyBtn_Click(object sender, RoutedEventArgs e)
    {
        var result = _orchestrator.FileReadyItems();
        if (result.FailedCount == 0)
        {
            SetStatus($"Filed {result.SucceededCount} file(s) successfully.");
        }
        else
        {
            var details = string.Join("\n", result.Outcomes.Select(o =>
                $"{(o.Succeeded ? "[OK]" : "[FAILED]")} {Path.GetFileName(o.SourcePath)}: {o.Message}"));
            SetStatus($"Batch completed: {result.SucceededCount} succeeded, {result.FailedCount} failed.");
            System.Windows.MessageBox.Show(this,
                $"Batch filing completed with partial results:\n\n{details}",
                "Batch Filing Report",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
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
        var item = (QueueGrid.SelectedItem as QueueRowVm)?.Item
            ?? (!string.IsNullOrWhiteSpace(_selectedQueueItemId) ? _orchestrator.GetQueueItem(_selectedQueueItemId) : null);
        if (item is null) return;
        RevealFileInExplorer(item.CurrentFullPath);
    }

    private void OpenPlannedDestinationBtn_Click(object sender, RoutedEventArgs e)
    {
        var item = (QueueGrid.SelectedItem as QueueRowVm)?.Item
            ?? (!string.IsNullOrWhiteSpace(_selectedQueueItemId) ? _orchestrator.GetQueueItem(_selectedQueueItemId) : null);
        if (item is null) return;
        var folder = item.IsKeepInPlace ? item.CurrentFolderPath : item.PlannedDestinationFolder;
        OpenFolderInExplorer(folder);
    }

    private void BulkSetDestinationBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = QueueGrid.SelectedItems.Cast<QueueRowVm>().ToList();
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
        var selected = QueueGrid.SelectedItems.Cast<QueueRowVm>().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;
        int updated = _orchestrator.SetKeepInPlaceBulk(selected);
        SetStatus($"Marked {updated} item(s) to keep in place.");
    }

    private void BulkKeepOriginalNameBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = QueueGrid.SelectedItems.Cast<QueueRowVm>().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;
        int updated = _orchestrator.KeepOriginalFilenameBulk(selected);
        SetStatus($"Reset planned filename to original name for {updated} item(s).");
    }

    private void ToggleDeferBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = QueueGrid.SelectedItems.Cast<QueueRowVm>().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;

        int updated = _orchestrator.SetDeferredBulk(selected, toggle: true);
        SetStatus($"Updated deferred state for {updated} item(s).");
    }

    private void RemoveQueueItemBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = QueueGrid.SelectedItems.Cast<QueueRowVm>().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;

        int removed = _orchestrator.RemoveQueueItems(selected);
        SetStatus($"Removed {removed} item(s) from queue (files on disk untouched).");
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
        var selected = QueueGrid.SelectedItems.Cast<QueueRowVm>().Select(r => r.Id).ToList();
        if (selected.Count == 0) return;

        var active = _orchestrator.GetActiveProfile();
        SetStatus($"Reprocessing {selected.Count} item(s) with profile \"{active.Name}\"...");
        await _orchestrator.ReprocessQueueItemsAsync(selected, active);
        SetStatus($"Reprocessed {selected.Count} item(s). Manual destination selections were preserved.");
    }

    private async void RetrySelectedAnalysisBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedQueueItemId)) return;
        var active = _orchestrator.GetActiveProfile();
        SetStatus("Reprocessing selected file...");
        await _orchestrator.ReprocessQueueItemsAsync(new[] { _selectedQueueItemId }, active);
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
            return;
        }

        MonitoredEditCard.IsEnabled = true;
        var profiles = EditMonProfileCombo.ItemsSource as List<FilingProfile>;
        EditMonProfileCombo.SelectedItem = profiles?.FirstOrDefault(p => p.Id == folder.ProfileId);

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
    }

    private void EditMonDepthCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EditMonLevelsBox is null) return;
        EditMonLevelsBox.Visibility = EditMonDepthCombo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveMonitoredEditBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedMonitoredId)) return;
        var folder = _orchestrator.Database.GetMonitoredFolder(_selectedMonitoredId);
        if (folder is null) return;

        if (EditMonProfileCombo.SelectedItem is FilingProfile prof)
            folder.ProfileId = prof.Id;

        folder.MonitoringDepthMode = EditMonDepthCombo.SelectedIndex switch
        {
            1 => DepthMode.UpToLevels,
            2 => DepthMode.EntireTree,
            _ => DepthMode.RootOnly
        };
        if (int.TryParse(EditMonLevelsBox.Text, out int lv) && lv >= 0)
            folder.MonitoringDepthLevels = lv;

        _orchestrator.UpdateMonitoredFolder(folder);
        SetStatus($"Updated monitoring settings for {folder.RootPath} ({folder.MonitoringDepthDisplay}).");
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
        var dlg = new FolderSetupDialog(FolderDialogMode.ManualScan, profiles, row.Folder.ProfileId, row.RootPath)
        { Owner = this };

        if (dlg.ShowDialog() != true)
            return;

        SetStatus($"Running manual scan on {row.RootPath} ({dlg.ScanDepthMode.ToDisplayString(dlg.ScanDepthLevels)})...");
        var queued = await _orchestrator.RunManualScanOnMonitoredFolderAsync(
            row.Id, dlg.ScanDepthMode, dlg.ScanDepthLevels);

        SelectQueueTab();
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
        SetStatus($"Reprocessing {selected.Count} history entry(ies) with profile \"{active.Name}\"...");
        var queued = await _orchestrator.ReprocessHistoryEntriesAsync(selected, active);
        SelectQueueTab();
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
        var active = _orchestrator.GetActiveProfile();
        var items = profiles.Select(p => new ProfileListItemVm(p, string.Equals(p.Id, active.Id, StringComparison.Ordinal))).ToList();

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
            selected?.SuggestFilenamesLibraryPromptId);
        LoadProfileEditor(selected);
    }

    private void RefreshPromptLibraryControls(
        string? selectUnderstandId = null,
        string? selectRankId = null,
        string? selectFilenameId = null)
    {
        var understandTargetId = selectUnderstandId ?? (LibUnderstandCombo.SelectedItem as PromptTemplate)?.Id;
        var rankTargetId = selectRankId ?? (LibRankCombo.SelectedItem as PromptTemplate)?.Id;
        var filenameTargetId = selectFilenameId ?? (LibFilenameCombo.SelectedItem as PromptTemplate)?.Id;

        var allPrompts = _orchestrator.Database.GetPromptTemplates();
        var understandPrompts = allPrompts.Where(p => p.TaskType == PromptTaskType.UnderstandFile).ToList();
        var rankPrompts = allPrompts.Where(p => p.TaskType == PromptTaskType.RankDestinations).ToList();
        var filenamePrompts = allPrompts.Where(p => p.TaskType == PromptTaskType.SuggestFilenames).ToList();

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
        ProfSuggestFilenamesCheck.IsChecked = profile.SuggestFilenames;

        ProfInstructionsBox.Text = profile.CustomInstructions;
        ProfUnderstandPromptBox.Text = profile.UnderstandFilePrompt;
        ProfRankPromptBox.Text = profile.RankDestinationsPrompt;
        ProfFilenamePromptBox.Text = profile.SuggestFilenamesPrompt;

        SelectLibraryComboById(LibUnderstandCombo, profile.UnderstandFileLibraryPromptId);
        SelectLibraryComboById(LibRankCombo, profile.RankDestinationsLibraryPromptId);
        SelectLibraryComboById(LibFilenameCombo, profile.SuggestFilenamesLibraryPromptId);

        _suppressEvents = false;
        UpdatePromptLibraryButtonStates();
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

    private void SaveProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedProfileId)) return;
        var profile = _orchestrator.Database.GetProfile(_selectedProfileId);
        if (profile is null) return;

        profile.Name = string.IsNullOrWhiteSpace(ProfNameBox.Text) ? profile.Name : ProfNameBox.Text.Trim();
        var selectedPreset = GetSelectedFileTypePreset(ProfFileTypeCombo);
        var extText = ProfCustomExtBox.Text.Trim();
        if (selectedPreset == FileTypePreset.Custom && FilingProfile.ParseExtensions(extText).Count == 0)
        {
            System.Windows.MessageBox.Show(
                this,
                "Enter at least one file extension (for example, .pdf, .mp4) or select \"All files\" before saving.",
                "Extensions Required",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            ProfCustomExtBox.Focus();
            return;
        }
        profile.FileTypePreset = selectedPreset;
        if (!string.IsNullOrWhiteSpace(extText))
            profile.CustomAllowedExtensions = extText;
        profile.ExcludedFoldersAndPatterns = ProfExcludedPatternsBox.Text.Trim();
        profile.AiProvider = (AiProviderType)Math.Clamp(ProfAiProviderCombo.SelectedIndex, 0, 3);
        profile.AiModel = ProfAiModelCombo.Text.Trim();
        profile.AnalyzeFileContents = ProfAnalyzeContentsCheck.IsChecked == true;
        profile.UseFilenamesInRanking = ProfUseFilenamesCheck.IsChecked == true;
        profile.UseMetadataInRanking = ProfUseMetadataCheck.IsChecked == true;
        profile.AllowDeeperSubfoldersAsDestinations = ProfDeeperDestCheck.IsChecked == true;
        profile.AllowNewFolderSuggestions = ProfAllowNewFolderCheck.IsChecked == true;
        profile.SuggestFilenames = ProfSuggestFilenamesCheck.IsChecked == true;
        profile.CustomInstructions = ProfInstructionsBox.Text.Trim();
        profile.UnderstandFilePrompt = ProfUnderstandPromptBox.Text.Trim();
        profile.UnderstandFileLibraryPromptId = (LibUnderstandCombo.SelectedItem as PromptTemplate)?.Id;
        profile.RankDestinationsPrompt = ProfRankPromptBox.Text.Trim();
        profile.RankDestinationsLibraryPromptId = (LibRankCombo.SelectedItem as PromptTemplate)?.Id;
        profile.SuggestFilenamesPrompt = ProfFilenamePromptBox.Text.Trim();
        profile.SuggestFilenamesLibraryPromptId = (LibFilenameCombo.SelectedItem as PromptTemplate)?.Id;

        _orchestrator.Database.SaveProfile(profile);
        RefreshProfilesAndLibrary();
        RefreshHeaderSummary();
        RefreshMonitoredFolders();
        SetStatus($"Saved profile \"{profile.Name}\".");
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

    private void SaveUnderstandLibBtn_Click(object sender, RoutedEventArgs e) =>
        SavePromptToLibrary(PromptTaskType.UnderstandFile, ProfUnderstandPromptBox.Text);

    private void SaveRankLibBtn_Click(object sender, RoutedEventArgs e) =>
        SavePromptToLibrary(PromptTaskType.RankDestinations, ProfRankPromptBox.Text);

    private void SaveFilenameLibBtn_Click(object sender, RoutedEventArgs e) =>
        SavePromptToLibrary(PromptTaskType.SuggestFilenames, ProfFilenamePromptBox.Text);

    private void SavePromptToLibrary(PromptTaskType taskType, string body)
    {
        var dlg = new TextInputDialog("Save Prompt to Library", $"Name for this {taskType} prompt:") { Owner = this };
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
            selectFilenameId: taskType == PromptTaskType.SuggestFilenames ? selectedTemplateId : null);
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

        SetKeyStatusLabel(OpenAiKeyStatus, AiProviderType.OpenAI);
        SetKeyStatusLabel(GoogleKeyStatus, AiProviderType.Google);
        SetKeyStatusLabel(AnthropicKeyStatus, AiProviderType.Anthropic);
        SetKeyStatusLabel(OpenRouterKeyStatus, AiProviderType.OpenRouter);

        bool registered = _explorerService.IsRegistered();
        ExplorerStatusText.Text = registered ? "Registered" : "Not registered";
        ExplorerStatusText.Foreground = registered
            ? (WpfBrush)FindResource("SuccessBrush")
            : (WpfBrush)FindResource("TextSecondaryBrush");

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
        SetStatus($"Saved encrypted API key for {provider}.");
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

    private void RegisterExplorerBtn_Click(object sender, RoutedEventArgs e)
    {
        var exePath = Environment.ProcessPath ?? string.Empty;
        var (ok, msg) = _explorerService.Register(exePath);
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
            ? _startupService.Register(exePath)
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
            ? "Enabled tray notifications for monitored arrivals needing a decision."
            : "Disabled tray notifications.");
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
        public string DisplayName => IsActive ? $"{Profile.Name} (Active)" : Profile.Name;

        public ProfileListItemVm(FilingProfile profile, bool isActive)
        {
            Profile = profile;
            IsActive = isActive;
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
            QueueItemStatus.Analyzing => "Analyzing...",
            _ => Item.Status.ToString()
        };

        public WpfBrush StatusBackground => Item.Status switch
        {
            QueueItemStatus.Ready => new SolidColorBrush(WpfColor.FromRgb(220, 252, 231)),
            QueueItemStatus.NeedsDecision => new SolidColorBrush(WpfColor.FromRgb(254, 243, 199)),
            QueueItemStatus.Error => new SolidColorBrush(WpfColor.FromRgb(254, 226, 226)),
            _ => new SolidColorBrush(WpfColor.FromRgb(241, 245, 249))
        };

        public WpfBrush StatusForeground => Item.Status switch
        {
            QueueItemStatus.Ready => new SolidColorBrush(WpfColor.FromRgb(21, 128, 61)),
            QueueItemStatus.NeedsDecision => new SolidColorBrush(WpfColor.FromRgb(180, 83, 9)),
            QueueItemStatus.Error => new SolidColorBrush(WpfColor.FromRgb(185, 28, 28)),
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
        public string MonitoringDepthDisplay => Folder.MonitoringDepthDisplay;
        public string StateDisplay => Folder.StateDisplay;
        public string LastScanDisplay => Folder.LastScanAt.HasValue
            ? Folder.LastScanAt.Value.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : "Never";

        public MonitoredRowVm(MonitoredFolder folder, string profileName)
        {
            Folder = folder;
            ProfileName = profileName;
        }
    }
}
