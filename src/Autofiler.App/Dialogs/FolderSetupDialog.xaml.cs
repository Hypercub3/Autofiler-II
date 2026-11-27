using System.IO;
using System.Windows;
using System.Windows.Controls;
using Autofiler.Core.Models;
using WinForms = System.Windows.Forms;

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
    private readonly List<FilingProfile> _profiles;
    private bool _suppressEvents;

    public string SelectedFolderPath => FolderPathBox.Text.Trim();
    public FilingProfile EffectiveProfile { get; private set; } = new();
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
        List<FilingProfile> profiles,
        string activeProfileId,
        string? fixedFolderPath = null)
    {
        InitializeComponent();
        _mode = mode;
        _profiles = profiles;

        ProfileCombo.ItemsSource = _profiles;
        var initialProfile = _profiles.FirstOrDefault(p => p.Id == activeProfileId) ?? _profiles.FirstOrDefault();
        if (initialProfile is not null)
            ProfileCombo.SelectedItem = initialProfile;

        ScanDepthCombo.SelectedIndex = 0; // Root only
        MonitorDepthCombo.SelectedIndex = 0; // Root only

        switch (_mode)
        {
            case FolderDialogMode.OneTimeOpen:
                Title = "Open Folder";
                HeaderTitle.Text = "Open Folder (One-Time Cleanup)";
                HeaderSubtitle.Text = "Select a folder, choose or adjust a profile for this session, pick a scan depth, and click Scan folder. This folder will not be added to monitored folders.";
                MonitorOptionsCard.Visibility = Visibility.Collapsed;
                ConfirmBtn.Content = "Scan folder";
                break;

            case FolderDialogMode.MonitorFolder:
                Title = "Monitor Folder";
                HeaderTitle.Text = "Monitor Folder";
                HeaderSubtitle.Text = "Remember this folder across launches with its assigned profile and monitoring depth. Click Scan folder to begin.";
                MonitorOptionsCard.Visibility = Visibility.Visible;
                SessionAdjustmentsPanel.Visibility = Visibility.Collapsed;
                ConfirmBtn.Content = "Scan folder";
                break;

            case FolderDialogMode.ManualScan:
                Title = "Manual Scan";
                HeaderTitle.Text = "Run On-Demand Scan";
                HeaderSubtitle.Text = "Scan existing files at any depth. Your configured monitoring depth will remain unchanged.";
                MonitorOptionsCard.Visibility = Visibility.Collapsed;
                SessionAdjustmentsPanel.Visibility = Visibility.Collapsed;
                ProfileCombo.IsEnabled = false;
                if (!string.IsNullOrWhiteSpace(fixedFolderPath))
                {
                    FolderPathBox.Text = fixedFolderPath;
                    FolderPathBox.IsReadOnly = true;
                    BrowseFolderBtn.IsEnabled = false;
                }
                ConfirmBtn.Content = "Scan folder";
                break;
        }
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
        if (ProfileCombo.SelectedItem is not FilingProfile profile)
            return;

        AiConfigText.Text = $"AI: {profile.AiProvider} / {profile.AiModel}";

        _suppressEvents = true;
        SelectFileTypePreset(profile.FileTypePreset);
        CustomExtBox.Text = FilingProfile.FormatExtensionsForPreset(profile.FileTypePreset, profile.CustomAllowedExtensions);
        _suppressEvents = false;

        AnalyzeContentsCheck.IsChecked = profile.AnalyzeFileContents;
        DeeperDestinationsCheck.IsChecked = profile.AllowDeeperSubfoldersAsDestinations;
        AllowNewFoldersCheck.IsChecked = profile.AllowNewFolderSuggestions;
        SuggestFilenamesCheck.IsChecked = profile.SuggestFilenames;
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

        var baseProfile = ProfileCombo.SelectedItem as FilingProfile ?? _profiles.First();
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

            // Clone so one-time session adjustments do not overwrite the saved profile
            var sessionProfile = baseProfile.Clone();
            sessionProfile.FileTypePreset = selectedPreset;
            if (!string.IsNullOrWhiteSpace(extText))
                sessionProfile.CustomAllowedExtensions = extText;
            sessionProfile.AnalyzeFileContents = AnalyzeContentsCheck.IsChecked == true;
            sessionProfile.AllowDeeperSubfoldersAsDestinations = DeeperDestinationsCheck.IsChecked == true;
            sessionProfile.AllowNewFolderSuggestions = AllowNewFoldersCheck.IsChecked == true;
            sessionProfile.SuggestFilenames = SuggestFilenamesCheck.IsChecked == true;
            EffectiveProfile = sessionProfile;
        }
        else
        {
            EffectiveProfile = baseProfile;
        }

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
