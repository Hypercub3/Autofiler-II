using System.IO;
using System.Windows;
using System.Windows.Controls;
using Autofiler.Core.Models;
using Autofiler.Core.Services;
using WinForms = System.Windows.Forms;
using WpfBrush = System.Windows.Media.Brush;

namespace Autofiler.App.Dialogs;

public enum FolderDialogMode
{
    OneTimeOpen,
    MonitorFolder,
    ManualScan
}

public partial class FolderSetupDialog : Window
{
    private readonly FolderDialogMode _mode;
    private readonly QueueOrchestrator _orchestrator;
    private readonly List<FilingProfile> _profiles;
    private ProfileOverride? _profileOverride;
    private bool _suppressEvents;

    public string SelectedFolderPath => FolderPathBox.Text.Trim();
    public FilingProfile EffectiveProfile { get; private set; } = new();
    public ProfileOverride? SelectedProfileOverride => _profileOverride is { HasOverrides: true } ? _profileOverride.Clone() : null;
    public string SelectedProfileId => (ProfileCombo.SelectedItem as FilingProfile)?.Id ?? EffectiveProfile.Id;
    public DepthMode ScanDepthMode => GetDepthMode(ScanDepthCombo);
    public int ScanDepthLevels => ParseInt(ScanLevelsBox.Text, 1);
    public DepthMode MonitoringDepthMode => GetDepthMode(MonitorDepthCombo);
    public int MonitoringDepthLevels => ParseInt(MonitorLevelsBox.Text, 1);
    public bool ReviewExistingFiles => ReviewExistingCheck.IsChecked == true;
    public bool AutoFileEnabled => AutoFileCheck.IsChecked == true;
    public double AutoFileMinScore => Math.Clamp(Math.Round(AutoFileThresholdSlider.Value) / 100.0, 0.50, 0.99);
    public bool AutoFileRenameWithSuggestion => AutoFileRenameCheck.IsChecked == true;

    public FolderSetupDialog(
        FolderDialogMode mode,
        QueueOrchestrator orchestrator,
        List<FilingProfile> profiles,
        string activeProfileId,
        string? fixedFolderPath = null,
        ProfileOverride? initialOverride = null)
    {
        InitializeComponent();
        _mode = mode;
        _orchestrator = orchestrator;
        _profiles = profiles;
        _profileOverride = initialOverride is { HasOverrides: true } ? initialOverride.Clone() : null;

        _suppressEvents = true;
        ProfileCombo.ItemsSource = _profiles;
        var initialProfile = _profiles.FirstOrDefault(p => p.Id == activeProfileId) ?? _profiles.FirstOrDefault();
        if (initialProfile is not null)
            ProfileCombo.SelectedItem = initialProfile;

        ScanDepthCombo.SelectedIndex = 0; // Root only
        MonitorDepthCombo.SelectedIndex = 0; // Root only
        _suppressEvents = false;

        switch (_mode)
        {
            case FolderDialogMode.OneTimeOpen:
                Title = "Open Folder";
                HeaderTitle.Text = "Open Folder (One-Time Cleanup)";
                HeaderSubtitle.Text = "Select a folder, choose or customize a profile for this session, pick a scan depth, and click Scan folder. This folder will not be added to monitored folders.";
                MonitorOptionsCard.Visibility = Visibility.Collapsed;
                OverrideStatusLabel.Text = "Full session overrides";
                CustomizeOverridesBtn.Content = "Customize All Rules & Prompts...";
                ConfirmBtn.Content = "Scan folder";
                break;

            case FolderDialogMode.MonitorFolder:
                Title = "Monitor Folder";
                HeaderTitle.Text = "Monitor Folder";
                HeaderSubtitle.Text = "Remember this folder across launches with its assigned profile (plus optional per-folder custom overrides) and monitoring depth.";
                MonitorOptionsCard.Visibility = Visibility.Visible;
                SessionAdjustmentsPanel.Visibility = Visibility.Collapsed;
                OverrideStatusLabel.Text = "Per-folder custom overrides (optional)";
                CustomizeOverridesBtn.Content = "Customize Rules & Prompts...";
                ConfirmBtn.Content = "Scan folder";
                break;

            case FolderDialogMode.ManualScan:
                Title = "Manual Scan";
                HeaderTitle.Text = "Run On-Demand Scan";
                HeaderSubtitle.Text = "Scan existing files at any depth. Your configured monitoring depth and saved folder overrides will remain unchanged.";
                MonitorOptionsCard.Visibility = Visibility.Collapsed;
                SessionAdjustmentsPanel.Visibility = Visibility.Collapsed;
                ProfileCombo.IsEnabled = false;
                OverrideStatusLabel.Text = "Scan overrides (one-time)";
                CustomizeOverridesBtn.Content = "Customize for This Scan...";
                if (!string.IsNullOrWhiteSpace(fixedFolderPath))
                {
                    FolderPathBox.Text = fixedFolderPath;
                    FolderPathBox.IsReadOnly = true;
                    BrowseFolderBtn.IsEnabled = false;
                }
                ConfirmBtn.Content = "Scan folder";
                break;
        }

        SyncUiFromCurrentEffectiveProfile();
    }

    private FilingProfile GetBaseProfile()
        => ProfileCombo.SelectedItem as FilingProfile ?? _profiles.First();

    private FilingProfile GetCurrentEffectiveProfile()
    {
        var baseProfile = GetBaseProfile();
        return _profileOverride is { HasOverrides: true }
            ? _profileOverride.ApplyTo(baseProfile)
            : baseProfile.Clone();
    }

    private void SyncUiFromCurrentEffectiveProfile()
    {
        var baseProfile = GetBaseProfile();
        var effective = GetCurrentEffectiveProfile();
        var displayName = QueueOrchestrator.FormatProfileDisplayName(baseProfile.Name, _profileOverride is { HasOverrides: true });

        AiConfigText.Text = _profileOverride is { HasOverrides: true }
            ? $"Effective: {displayName}  •  AI: {effective.AiProvider} / {effective.AiModel}"
            : $"AI: {effective.AiProvider} / {effective.AiModel}";

        _suppressEvents = true;
        try
        {
            SelectFileTypePreset(effective.FileTypePreset);
            CustomExtBox.Text = FilingProfile.FormatExtensionsForPreset(effective.FileTypePreset, effective.CustomAllowedExtensions);

            AnalyzeContentsCheck.IsChecked = effective.AnalyzeFileContents;
            DeeperDestinationsCheck.IsChecked = effective.AllowDeeperSubfoldersAsDestinations;
            AllowNewFoldersCheck.IsChecked = effective.AllowNewFolderSuggestions;
            SuggestFilenamesCheck.IsChecked = effective.SuggestFilenames;
        }
        finally
        {
            _suppressEvents = false;
        }

        RefreshOverrideSummaryUi();
    }

    private void RefreshOverrideSummaryUi()
    {
        var baseProfile = GetBaseProfile();
        if (_profileOverride is { HasOverrides: true })
        {
            var displayName = QueueOrchestrator.FormatProfileDisplayName(baseProfile.Name, hasOverrides: true);
            OverrideSummaryText.Text = $"{displayName} — {_profileOverride.GetSummaryText(maxVisibleNames: 4)}";
            OverrideSummaryText.Foreground = (WpfBrush)FindResource("PrimaryBrush");
            OverrideSummaryText.ToolTip = string.Join(", ", _profileOverride.GetOverriddenSettingNames());
            ResetOverridesBtn.Visibility = Visibility.Visible;
        }
        else
        {
            OverrideSummaryText.Text = "Using base profile settings (no overrides)";
            OverrideSummaryText.Foreground = (WpfBrush)FindResource("TextSecondaryBrush");
            OverrideSummaryText.ToolTip = null;
            ResetOverridesBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void SyncInlineSessionControlsIntoOverride()
    {
        if (_mode != FolderDialogMode.OneTimeOpen)
            return;

        var baseProfile = GetBaseProfile();
        var effective = GetCurrentEffectiveProfile();

        var selectedPreset = GetSelectedFileTypePreset();
        var extText = CustomExtBox.Text.Trim();
        effective.FileTypePreset = selectedPreset;
        if (selectedPreset == FileTypePreset.Custom || !string.IsNullOrWhiteSpace(extText))
            effective.CustomAllowedExtensions = extText;

        effective.AnalyzeFileContents = AnalyzeContentsCheck.IsChecked == true;
        effective.AllowDeeperSubfoldersAsDestinations = DeeperDestinationsCheck.IsChecked == true;
        effective.AllowNewFolderSuggestions = AllowNewFoldersCheck.IsChecked == true;
        effective.SuggestFilenames = SuggestFilenamesCheck.IsChecked == true;

        _profileOverride = ProfileOverride.FromDiff(baseProfile, effective);
        RefreshOverrideSummaryUi();
    }

    private void BrowseFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = "Select a root folder for Autofiler II",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (Directory.Exists(FolderPathBox.Text))
            dlg.SelectedPath = FolderPathBox.Text;

        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
            FolderPathBox.Text = dlg.SelectedPath;
    }

    private void ProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (ProfileCombo.SelectedItem is not FilingProfile)
            return;

        // Switching base profile starts fresh against that profile
        _profileOverride = null;
        SyncUiFromCurrentEffectiveProfile();
    }

    private void FileTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || CustomExtBox is null) return;
        var preset = GetSelectedFileTypePreset();
        _suppressEvents = true;
        try
        {
            if (preset == FileTypePreset.AllFiles)
                CustomExtBox.Text = string.Empty;
            else if (preset != FileTypePreset.Custom)
                CustomExtBox.Text = FilingProfile.FormatExtensionsForPreset(preset);
        }
        finally
        {
            _suppressEvents = false;
        }

        SyncInlineSessionControlsIntoOverride();
    }

    private void CustomExtBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents || FileTypeCombo is null) return;
        var currentPreset = GetSelectedFileTypePreset();
        var expected = FilingProfile.FormatExtensionsForPreset(currentPreset);
        if (currentPreset != FileTypePreset.Custom &&
            !string.Equals(CustomExtBox.Text.Trim(), expected, StringComparison.OrdinalIgnoreCase))
        {
            _suppressEvents = true;
            SelectFileTypePreset(FileTypePreset.Custom);
            _suppressEvents = false;
        }

        SyncInlineSessionControlsIntoOverride();
    }

    private void InlineOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        SyncInlineSessionControlsIntoOverride();
    }

    private void CustomizeOverridesBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_mode == FolderDialogMode.OneTimeOpen)
            SyncInlineSessionControlsIntoOverride();

        var baseProfile = GetBaseProfile();
        var (title, subtitle, confirmText) = _mode switch
        {
            FolderDialogMode.OneTimeOpen => (
                "Custom Overrides — One-Time Folder Scan",
                "Customize any rules, exclusions, AI model, thresholds, or prompts for this one-time scan without creating a new profile.",
                "Apply for Scan"),
            FolderDialogMode.MonitorFolder => (
                "Custom Overrides — Monitored Folder",
                "Configure per-folder overrides on top of the selected base profile. Unchanged settings continue inheriting from the base profile.",
                "Apply to Folder"),
            _ => (
                "Custom Overrides — Manual Scan",
                "Temporarily override rules, exclusions, AI model, or prompts for this manual scan without modifying the monitored folder or any profile.",
                "Apply for Scan")
        };

        var dlg = new ProfileOverrideDialog(
            _orchestrator,
            baseProfile,
            _profileOverride,
            title: title,
            subtitle: subtitle,
            confirmButtonText: confirmText)
        {
            Owner = this
        };

        if (dlg.ShowDialog() == true)
        {
            var chosenBase = _profiles.FirstOrDefault(p =>
                string.Equals(p.Id, dlg.SelectedBaseProfile.Id, StringComparison.Ordinal));
            if (chosenBase is not null && !ReferenceEquals(ProfileCombo.SelectedItem, chosenBase))
            {
                _suppressEvents = true;
                ProfileCombo.SelectedItem = chosenBase;
                _suppressEvents = false;
            }

            _profileOverride = dlg.ResultOverride;
            SyncUiFromCurrentEffectiveProfile();
        }
    }

    private void ResetOverridesBtn_Click(object sender, RoutedEventArgs e)
    {
        _profileOverride = null;
        SyncUiFromCurrentEffectiveProfile();
    }

    private FileTypePreset GetSelectedFileTypePreset()
    {
        var tag = (FileTypeCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        return Enum.TryParse<FileTypePreset>(tag, out var preset) ? preset : FileTypePreset.AllFiles;
    }

    private void SelectFileTypePreset(FileTypePreset preset)
    {
        var target = preset.ToString();
        foreach (var item in FileTypeCombo.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, target, StringComparison.Ordinal))
            {
                FileTypeCombo.SelectedItem = cbi;
                return;
            }
        }
        FileTypeCombo.SelectedIndex = 0;
    }

    private void ScanDepthCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScanLevelsPanel is null) return;
        ScanLevelsPanel.Visibility = GetDepthMode(ScanDepthCombo) == DepthMode.UpToLevels
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void MonitorDepthCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MonitorLevelsPanel is null) return;
        MonitorLevelsPanel.Visibility = GetDepthMode(MonitorDepthCombo) == DepthMode.UpToLevels
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ReviewExistingCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ScanDepthCard is null) return;
        ScanDepthCard.IsEnabled = ReviewExistingCheck.IsChecked == true;
        ScanDepthCard.Opacity = ReviewExistingCheck.IsChecked == true ? 1.0 : 0.55;
    }

    private void AutoFileCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (AutoFileOptionsPanel is null) return;
        AutoFileOptionsPanel.Visibility = AutoFileCheck.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void AutoFileThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AutoFileThresholdText is null) return;
        AutoFileThresholdText.Text = $"{(int)Math.Round(AutoFileThresholdSlider.Value)}%";
    }

    private void ConfirmBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SelectedFolderPath) || !Directory.Exists(SelectedFolderPath))
        {
            System.Windows.MessageBox.Show(this, "Please select an existing folder.", "Folder Required",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_mode == FolderDialogMode.OneTimeOpen)
        {
            var selectedPreset = GetSelectedFileTypePreset();
            var extText = CustomExtBox.Text.Trim();
            if (selectedPreset == FileTypePreset.Custom && FilingProfile.ParseExtensions(extText).Count == 0)
            {
                System.Windows.MessageBox.Show(this,
                    "Enter at least one file extension (for example, .pdf, .mp4) or choose \"All files\".",
                    "Extensions Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                CustomExtBox.Focus();
                return;
            }

            SyncInlineSessionControlsIntoOverride();
        }

        EffectiveProfile = GetCurrentEffectiveProfile();
        DialogResult = true;
    }

    private static DepthMode GetDepthMode(System.Windows.Controls.ComboBox combo)
    {
        var tag = (combo.SelectedItem as ComboBoxItem)?.Tag as string;
        return tag switch
        {
            "UpToLevels" => DepthMode.UpToLevels,
            "EntireTree" => DepthMode.EntireTree,
            _ => DepthMode.RootOnly
        };
    }

    private static int ParseInt(string text, int fallback)
    {
        return int.TryParse(text, out int val) && val >= 0 ? val : fallback;
    }
}
