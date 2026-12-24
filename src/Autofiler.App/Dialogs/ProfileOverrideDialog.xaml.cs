using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using Autofiler.Core.Models;
using Autofiler.Core.Services;
using WinForms = System.Windows.Forms;
using WpfBrush = System.Windows.Media.Brush;
using WpfSize = System.Windows.Size;

namespace Autofiler.App.Dialogs;

public partial class ProfileOverrideDialog : Window
{
    private readonly QueueOrchestrator _orchestrator;
    private readonly List<FilingProfile> _availableProfiles;
    private FilingProfile _baseProfile;
    private bool _suppressEvents;
    private bool _isUpdatingModelCombo;
    private bool _isFilteringByTyping;
    private string _activeModelFilterQuery = string.Empty;
    private List<string> _allProviderModels = new();
    private ICollectionView? _modelsView;
    private CancellationTokenSource? _modelLoadCts;

    private string? _rankingLibPromptId;
    private string? _understandLibPromptId;
    private string? _rankLibPromptId;
    private string? _filenameLibPromptId;

    public FilingProfile SelectedBaseProfile => _baseProfile.Clone();
    public ProfileOverride? ResultOverride { get; private set; }
    public FilingProfile EffectiveProfile { get; private set; }
    public bool ResetManualDecisions => ResetDecisionsCheck.IsChecked == true;

    public ProfileOverrideDialog(
        QueueOrchestrator orchestrator,
        FilingProfile baseProfile,
        ProfileOverride? existingOverride = null,
        string? title = null,
        string? subtitle = null,
        string confirmButtonText = "Apply Overrides",
        bool showResetDecisionsOption = false,
        bool showActivateCurrentOption = true)
    {
        InitializeComponent();

        _orchestrator = orchestrator;
        _baseProfile = baseProfile.Clone();
        _availableProfiles = _orchestrator.Database.GetProfiles();
        if (!_availableProfiles.Any(p => string.Equals(p.Id, _baseProfile.Id, StringComparison.Ordinal)))
            _availableProfiles.Insert(0, _baseProfile.Clone());

        EffectiveProfile = existingOverride is { HasOverrides: true }
            ? existingOverride.ApplyTo(_baseProfile)
            : _baseProfile.Clone();
        ResultOverride = existingOverride?.Clone();

        if (!string.IsNullOrWhiteSpace(title))
        {
            Title = title;
            HeaderTitle.Text = title;
        }
        if (!string.IsNullOrWhiteSpace(subtitle))
            HeaderSubtitle.Text = subtitle;

        ConfirmBtn.Content = confirmButtonText;
        ResetDecisionsCheck.Visibility = showResetDecisionsOption ? Visibility.Visible : Visibility.Collapsed;
        ActivateCurrentBtn.Visibility = showActivateCurrentOption ? Visibility.Visible : Visibility.Collapsed;

        _suppressEvents = true;
        BaseProfileCombo.ItemsSource = _availableProfiles;
        BaseProfileCombo.SelectedItem = _availableProfiles.FirstOrDefault(p =>
            string.Equals(p.Id, _baseProfile.Id, StringComparison.Ordinal)) ?? _availableProfiles.FirstOrDefault();
        _suppressEvents = false;

        UpdateBaseProfileNote();
        LoadPromptLibraryCombos();
        LoadFromProfile(EffectiveProfile);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        FitDialogToMonitorWorkArea();
    }

    private void FitDialogToMonitorWorkArea()
    {
        var workArea = GetTargetMonitorWorkArea();
        if (workArea.Width <= 0 || workArea.Height <= 0)
            return;

        double maxAllowedWidth = Math.Max(MinWidth, workArea.Width * 0.92);
        double maxAllowedHeight = Math.Max(MinHeight, workArea.Height * 0.94);

        double targetWidth = Math.Min(1180, maxAllowedWidth);
        Width = Math.Max(MinWidth, targetWidth);
        UpdateLayout();

        // Measure full desired height of all expanded content so the dialog expands cleanly to fit it
        double contentWidth = Math.Max(400, EditorScrollViewer.ActualWidth > 0
            ? EditorScrollViewer.ActualWidth - 32
            : targetWidth - 72);
        EditorContentPanel.Measure(new WpfSize(contentWidth, double.PositiveInfinity));

        double chromeHeight = Math.Max(38, ActualHeight - (Content is FrameworkElement fe ? fe.ActualHeight : ActualHeight - 38));
        double desiredTotalHeight =
            chromeHeight +
            HeaderPanel.ActualHeight +
            FooterPanel.ActualHeight +
            EditorContentPanel.DesiredSize.Height +
            76; // outer/inner margins & card borders

        Height = Math.Max(MinHeight, Math.Min(desiredTotalHeight, maxAllowedHeight));

        // Center cleanly within the monitor's working area
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2.0);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2.0);
    }

    private Rect GetTargetMonitorWorkArea()
    {
        try
        {
            var referenceWindow = Owner ?? this;
            var hwnd = new WindowInteropHelper(referenceWindow).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var screen = WinForms.Screen.FromHandle(hwnd);
                var source = PresentationSource.FromVisual(this) ?? PresentationSource.FromVisual(referenceWindow);
                if (source?.CompositionTarget is not null)
                {
                    var transform = source.CompositionTarget.TransformFromDevice;
                    var topLeft = transform.Transform(new System.Windows.Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
                    var bottomRight = transform.Transform(new System.Windows.Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
                    return new Rect(topLeft, bottomRight);
                }

                return new Rect(
                    screen.WorkingArea.Left,
                    screen.WorkingArea.Top,
                    screen.WorkingArea.Width,
                    screen.WorkingArea.Height);
            }
        }
        catch
        {
            // Fall back to primary monitor working area
        }

        return SystemParameters.WorkArea;
    }

    private void UpdateBaseProfileNote()
    {
        BaseProfileInfoText.Text = $"Changes here will not modify \"{_baseProfile.Name}\" or create a new profile.";
    }

    private void BaseProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (BaseProfileCombo.SelectedItem is not FilingProfile selected)
            return;

        _baseProfile = selected.Clone();
        UpdateBaseProfileNote();
        LoadFromProfile(_baseProfile);
    }

    private void LoadPromptLibraryCombos()
    {
        LibRankingCombo.ItemsSource = _orchestrator.Database.GetPromptTemplates(PromptTaskType.RankingInstructions);
        LibUnderstandCombo.ItemsSource = _orchestrator.Database.GetPromptTemplates(PromptTaskType.UnderstandFile);
        LibRankCombo.ItemsSource = _orchestrator.Database.GetPromptTemplates(PromptTaskType.RankDestinations);
        LibFilenameCombo.ItemsSource = _orchestrator.Database.GetPromptTemplates(PromptTaskType.SuggestFilenames);
    }

    private void LoadFromProfile(FilingProfile profile)
    {
        _suppressEvents = true;
        try
        {
            SelectFileTypePreset(profile.FileTypePreset);
            CustomExtBox.Text = FilingProfile.FormatExtensionsForPreset(profile.FileTypePreset, profile.CustomAllowedExtensions);
            UpdateCustomExtPlaceholder();

            AiProviderCombo.SelectedIndex = (int)profile.AiProvider;
            PopulateModelCombo(profile.AiProvider, profile.AiModel);
            UpdateKeyStatus(profile.AiProvider);

            ExcludedPatternsBox.Text = profile.ExcludedFoldersAndPatterns ?? string.Empty;

            AnalyzeContentsCheck.IsChecked = profile.AnalyzeFileContents;
            UseFilenamesCheck.IsChecked = profile.UseFilenamesInRanking;
            UseMetadataCheck.IsChecked = profile.UseMetadataInRanking;
            DeeperDestCheck.IsChecked = profile.AllowDeeperSubfoldersAsDestinations;
            AllowNewFolderCheck.IsChecked = profile.AllowNewFolderSuggestions;
            SuggestFilenamesCheck.IsChecked = profile.SuggestFilenames;
            SelectNewFolderGroupingMode(profile.NewFolderGroupingMode);
            NewFolderGroupingPanel.IsEnabled = profile.AllowNewFolderSuggestions;

            RankingInstructionsBox.Text = profile.CustomInstructions ?? string.Empty;
            UnderstandPromptBox.Text = profile.UnderstandFilePrompt ?? string.Empty;
            RankPromptBox.Text = profile.RankDestinationsPrompt ?? string.Empty;
            FilenamePromptBox.Text = profile.SuggestFilenamesPrompt ?? string.Empty;

            _rankingLibPromptId = profile.CustomInstructionsLibraryPromptId;
            _understandLibPromptId = profile.UnderstandFileLibraryPromptId;
            _rankLibPromptId = profile.RankDestinationsLibraryPromptId;
            _filenameLibPromptId = profile.SuggestFilenamesLibraryPromptId;

            SelectPromptComboItem(LibRankingCombo, _rankingLibPromptId);
            SelectPromptComboItem(LibUnderstandCombo, _understandLibPromptId);
            SelectPromptComboItem(LibRankCombo, _rankLibPromptId);
            SelectPromptComboItem(LibFilenameCombo, _filenameLibPromptId);

            int scorePct = (int)Math.Round(Math.Clamp(profile.ClearMatchMinScore, 0.30, 0.95) * 100);
            int marginPct = (int)Math.Round(Math.Clamp(profile.ClearMatchMinMargin, 0.0, 0.50) * 100);
            ClearScoreSlider.Value = scorePct;
            ClearScoreText.Text = $"{scorePct}%";
            ClearMarginSlider.Value = marginPct;
            ClearMarginText.Text = $"{marginPct}%";
        }
        finally
        {
            _suppressEvents = false;
        }

        UpdateOverrideSummary();
    }

    private FilingProfile BuildProfileFromUi()
    {
        var edited = _baseProfile.Clone();
        var selectedPreset = GetSelectedFileTypePreset();
        var extText = CustomExtBox.Text.Trim();

        edited.FileTypePreset = selectedPreset;
        if (selectedPreset == FileTypePreset.Custom)
            edited.CustomAllowedExtensions = extText;
        else if (!string.IsNullOrWhiteSpace(extText))
            edited.CustomAllowedExtensions = extText;

        edited.ExcludedFoldersAndPatterns = ExcludedPatternsBox.Text.Trim();
        edited.AiProvider = (AiProviderType)Math.Clamp(AiProviderCombo.SelectedIndex, 0, 3);
        var modelText = AiModelCombo.Text.Trim();
        edited.AiModel = string.IsNullOrWhiteSpace(modelText)
            ? FilingProfile.GetDefaultModelsForProvider(edited.AiProvider)[0]
            : modelText;

        edited.AnalyzeFileContents = AnalyzeContentsCheck.IsChecked == true;
        edited.UseFilenamesInRanking = UseFilenamesCheck.IsChecked == true;
        edited.UseMetadataInRanking = UseMetadataCheck.IsChecked == true;
        edited.AllowDeeperSubfoldersAsDestinations = DeeperDestCheck.IsChecked == true;
        edited.AllowNewFolderSuggestions = AllowNewFolderCheck.IsChecked == true;
        edited.NewFolderGroupingMode = GetSelectedNewFolderGroupingMode();
        edited.SuggestFilenames = SuggestFilenamesCheck.IsChecked == true;

        edited.CustomInstructions = RankingInstructionsBox.Text;
        edited.CustomInstructionsLibraryPromptId = _rankingLibPromptId;
        edited.UnderstandFilePrompt = UnderstandPromptBox.Text;
        edited.UnderstandFileLibraryPromptId = _understandLibPromptId;
        edited.RankDestinationsPrompt = RankPromptBox.Text;
        edited.RankDestinationsLibraryPromptId = _rankLibPromptId;
        edited.SuggestFilenamesPrompt = FilenamePromptBox.Text;
        edited.SuggestFilenamesLibraryPromptId = _filenameLibPromptId;

        edited.ClearMatchMinScore = Math.Clamp(Math.Round(ClearScoreSlider.Value) / 100.0, 0.30, 0.95);
        edited.ClearMatchMinMargin = Math.Clamp(Math.Round(ClearMarginSlider.Value) / 100.0, 0.0, 0.50);

        return edited;
    }

    private ProfileOverride? BuildOverrideFromUi()
        => ProfileOverride.FromDiff(_baseProfile, BuildProfileFromUi());

    private void UpdateOverrideSummary(ProfileOverride? diff = null)
    {
        if (ActivateStatusText is not null && ActivateStatusText.Visibility == Visibility.Visible)
            ActivateStatusText.Visibility = Visibility.Collapsed;

        diff ??= BuildOverrideFromUi();
        if (diff is { HasOverrides: true })
        {
            OverrideBadgeText.Text = $"{_baseProfile.Name}* — {diff.GetSummaryText(maxVisibleNames: 3)}";
            OverrideBadgeText.Foreground = (WpfBrush)FindResource("PrimaryBrush");
            OverrideBadgeBorder.Background = (WpfBrush)FindResource("AccentSoftBrush");
            OverrideBadgeBorder.BorderBrush = (WpfBrush)FindResource("PrimaryBrush");
            OverrideBadgeBorder.ToolTip = string.Join(", ", diff.GetOverriddenSettingNames());
            ResetAllBtn.IsEnabled = true;
        }
        else
        {
            OverrideBadgeText.Text = "Matches base profile (no overrides)";
            OverrideBadgeText.Foreground = (WpfBrush)FindResource("TextSecondaryBrush");
            OverrideBadgeBorder.Background = (WpfBrush)FindResource("SurfaceAltBrush");
            OverrideBadgeBorder.BorderBrush = (WpfBrush)FindResource("BorderBrushLight");
            OverrideBadgeBorder.ToolTip = null;
            ResetAllBtn.IsEnabled = false;
        }
    }

    private void UpdateCustomExtPlaceholder()
    {
        if (CustomExtPlaceholder is null || CustomExtBox is null) return;
        bool empty = string.IsNullOrWhiteSpace(CustomExtBox.Text);
        var preset = GetSelectedFileTypePreset();
        CustomExtPlaceholder.Text = preset == FileTypePreset.AllFiles
            ? "All extensions allowed — type extensions (e.g. .pdf, .mp4) to filter"
            : "Enter comma-separated extensions, e.g. .pdf, .mp4, .mp3";
        CustomExtPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FileTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || CustomExtBox is null) return;

        var preset = GetSelectedFileTypePreset();
        _suppressEvents = true;
        try
        {
            if (preset == FileTypePreset.AllFiles)
            {
                CustomExtBox.Text = string.Empty;
            }
            else if (preset == FileTypePreset.Custom)
            {
                if (string.IsNullOrWhiteSpace(CustomExtBox.Text) &&
                    !string.IsNullOrWhiteSpace(_baseProfile.CustomAllowedExtensions))
                {
                    CustomExtBox.Text = _baseProfile.CustomAllowedExtensions;
                }
            }
            else
            {
                CustomExtBox.Text = FilingProfile.FormatExtensionsForPreset(preset);
            }
        }
        finally
        {
            _suppressEvents = false;
        }

        UpdateCustomExtPlaceholder();
        UpdateOverrideSummary();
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

        UpdateCustomExtPlaceholder();
        UpdateOverrideSummary();
    }

    private void AiProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        var provider = (AiProviderType)Math.Clamp(AiProviderCombo.SelectedIndex, 0, 3);
        var defaultModel = provider == _baseProfile.AiProvider
            ? _baseProfile.AiModel
            : FilingProfile.GetDefaultModelsForProvider(provider)[0];
        PopulateModelCombo(provider, defaultModel);
        UpdateKeyStatus(provider);
        UpdateOverrideSummary();
    }

    private void AiModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _isUpdatingModelCombo) return;
        UpdateOverrideSummary();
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
        _ = LoadModelsForProviderAsync(provider, forceRefresh: false);
    }

    private void SetModelComboItems(List<string> models, string? textToSet, bool preserveCurrentFilter)
    {
        var textBox = GetModelComboTextBox();
        var currentText = textToSet ?? textBox?.Text ?? AiModelCombo.Text;
        var caretIndex = textBox?.CaretIndex ?? currentText.Length;

        _allProviderModels = models
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.IsNullOrWhiteSpace(currentText) &&
            !_allProviderModels.Contains(currentText, StringComparer.OrdinalIgnoreCase))
        {
            _allProviderModels.Insert(0, currentText);
        }

        _isUpdatingModelCombo = true;
        try
        {
            if (!preserveCurrentFilter)
                _activeModelFilterQuery = string.Empty;

            var view = CollectionViewSource.GetDefaultView(_allProviderModels);
            view.Filter = item => item is string s && ModelFilter.Matches(s, _activeModelFilterQuery);
            _modelsView = view;
            AiModelCombo.ItemsSource = view;
            view.Refresh();

            if (!preserveCurrentFilter &&
                _allProviderModels.FirstOrDefault(m => string.Equals(m, currentText, StringComparison.OrdinalIgnoreCase)) is string match)
            {
                AiModelCombo.SelectedItem = match;
                AiModelCombo.Text = match;
            }
            else
            {
                AiModelCombo.SelectedItem = null;
                AiModelCombo.Text = currentText;
            }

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

    private async Task LoadModelsForProviderAsync(AiProviderType provider, bool forceRefresh)
    {
        _modelLoadCts?.Cancel();
        _modelLoadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _modelLoadCts = cts;

        if (forceRefresh)
            RefreshModelsBtn.IsEnabled = false;

        try
        {
            var result = await _orchestrator.GetAvailableModelsAsync(provider, forceRefresh, cts.Token);
            if (cts.Token.IsCancellationRequested)
                return;

            var selectedProvider = (AiProviderType)Math.Clamp(AiProviderCombo.SelectedIndex, 0, 3);
            if (selectedProvider != provider)
                return;

            bool hasActiveFilter = !string.IsNullOrEmpty(_activeModelFilterQuery);
            SetModelComboItems(result.Models, textToSet: null, preserveCurrentFilter: hasActiveFilter);
        }
        catch (OperationCanceledException)
        {
            // Superseded
        }
        finally
        {
            if (ReferenceEquals(_modelLoadCts, cts))
                RefreshModelsBtn.IsEnabled = true;
        }
    }

    private System.Windows.Controls.TextBox? GetModelComboTextBox()
        => AiModelCombo.Template?.FindName("PART_EditableTextBox", AiModelCombo) as System.Windows.Controls.TextBox;

    private void AiModelCombo_Loaded(object sender, RoutedEventArgs e)
    {
        AiModelCombo.ApplyTemplate();
        var textBox = GetModelComboTextBox();
        if (textBox is not null)
        {
            textBox.TextChanged -= AiModelTextBox_TextChanged;
            textBox.TextChanged += AiModelTextBox_TextChanged;
        }
    }

    private void AiModelTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents || _isUpdatingModelCombo)
            return;

        if (sender is not System.Windows.Controls.TextBox textBox)
            return;

        if (AiModelCombo.SelectedItem is string selected &&
            string.Equals(selected, textBox.Text, StringComparison.Ordinal))
        {
            UpdateOverrideSummary();
            return;
        }

        var typedText = textBox.Text;
        var caretIndex = textBox.CaretIndex;

        _isUpdatingModelCombo = true;
        _isFilteringByTyping = true;
        try
        {
            _activeModelFilterQuery = typedText;
            AiModelCombo.SelectedItem = null;
            if (_modelsView is not null)
            {
                _modelsView.Refresh();
                _modelsView.MoveCurrentToPosition(-1);
            }

            if (!AiModelCombo.IsDropDownOpen)
                AiModelCombo.IsDropDownOpen = true;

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

        UpdateOverrideSummary();
    }

    private void AiModelCombo_DropDownOpened(object? sender, EventArgs e)
    {
        if (_suppressEvents || _isUpdatingModelCombo || _isFilteringByTyping)
            return;

        if (string.IsNullOrEmpty(_activeModelFilterQuery))
            return;

        var textBox = GetModelComboTextBox();
        var currentText = textBox?.Text ?? AiModelCombo.Text;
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

            AiModelCombo.Text = currentText;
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
        var provider = (AiProviderType)Math.Clamp(AiProviderCombo.SelectedIndex, 0, 3);
        _ = LoadModelsForProviderAsync(provider, forceRefresh: true);
    }

    private void UpdateKeyStatus(AiProviderType provider)
    {
        bool hasKey = _orchestrator.Credentials.HasApiKey(provider);
        KeyStatusText.Text = hasKey ? "API key configured" : "No API key (uses local engine)";
        KeyStatusText.Foreground = hasKey
            ? (WpfBrush)FindResource("SuccessBrush")
            : (WpfBrush)FindResource("TextSecondaryBrush");
    }

    private void AllowNewFolderCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (NewFolderGroupingPanel is not null)
            NewFolderGroupingPanel.IsEnabled = AllowNewFolderCheck.IsChecked == true;
        if (!_suppressEvents)
            UpdateOverrideSummary();
    }

    private void AnySetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        UpdateOverrideSummary();
    }

    private void ThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ClearScoreText is null || ClearMarginText is null) return;
        ClearScoreText.Text = $"{(int)Math.Round(ClearScoreSlider.Value)}%";
        ClearMarginText.Text = $"{(int)Math.Round(ClearMarginSlider.Value)}%";
        if (!_suppressEvents)
            UpdateOverrideSummary();
    }

    private void RankingInstructionsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents) return;
        UpdateOverrideSummary();
    }

    private void UnderstandPromptBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents) return;
        UpdateOverrideSummary();
    }

    private void RankPromptBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents) return;
        UpdateOverrideSummary();
    }

    private void FilenamePromptBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEvents) return;
        UpdateOverrideSummary();
    }

    private void LoadLibRankingBtn_Click(object sender, RoutedEventArgs e)
    {
        if (LibRankingCombo.SelectedItem is not PromptTemplate tpl) return;
        _rankingLibPromptId = tpl.Id;
        RankingInstructionsBox.Text = tpl.Body;
        UpdateOverrideSummary();
    }

    private void ResetRankingToBaseBtn_Click(object sender, RoutedEventArgs e)
    {
        _rankingLibPromptId = _baseProfile.CustomInstructionsLibraryPromptId;
        RankingInstructionsBox.Text = _baseProfile.CustomInstructions;
        SelectPromptComboItem(LibRankingCombo, _rankingLibPromptId);
        UpdateOverrideSummary();
    }

    private void LoadLibUnderstandBtn_Click(object sender, RoutedEventArgs e)
    {
        if (LibUnderstandCombo.SelectedItem is not PromptTemplate tpl) return;
        _understandLibPromptId = tpl.Id;
        UnderstandPromptBox.Text = tpl.Body;
        UpdateOverrideSummary();
    }

    private void ResetUnderstandToBaseBtn_Click(object sender, RoutedEventArgs e)
    {
        _understandLibPromptId = _baseProfile.UnderstandFileLibraryPromptId;
        UnderstandPromptBox.Text = _baseProfile.UnderstandFilePrompt;
        SelectPromptComboItem(LibUnderstandCombo, _understandLibPromptId);
        UpdateOverrideSummary();
    }

    private void LoadLibRankBtn_Click(object sender, RoutedEventArgs e)
    {
        if (LibRankCombo.SelectedItem is not PromptTemplate tpl) return;
        _rankLibPromptId = tpl.Id;
        RankPromptBox.Text = tpl.Body;
        UpdateOverrideSummary();
    }

    private void ResetRankToBaseBtn_Click(object sender, RoutedEventArgs e)
    {
        _rankLibPromptId = _baseProfile.RankDestinationsLibraryPromptId;
        RankPromptBox.Text = _baseProfile.RankDestinationsPrompt;
        SelectPromptComboItem(LibRankCombo, _rankLibPromptId);
        UpdateOverrideSummary();
    }

    private void LoadLibFilenameBtn_Click(object sender, RoutedEventArgs e)
    {
        if (LibFilenameCombo.SelectedItem is not PromptTemplate tpl) return;
        _filenameLibPromptId = tpl.Id;
        FilenamePromptBox.Text = tpl.Body;
        UpdateOverrideSummary();
    }

    private void ResetFilenameToBaseBtn_Click(object sender, RoutedEventArgs e)
    {
        _filenameLibPromptId = _baseProfile.SuggestFilenamesLibraryPromptId;
        FilenamePromptBox.Text = _baseProfile.SuggestFilenamesPrompt;
        SelectPromptComboItem(LibFilenameCombo, _filenameLibPromptId);
        UpdateOverrideSummary();
    }

    private void ResetAllBtn_Click(object sender, RoutedEventArgs e)
    {
        LoadFromProfile(_baseProfile);
    }

    private bool ValidateCurrentInputs()
    {
        var selectedPreset = GetSelectedFileTypePreset();
        var extText = CustomExtBox.Text.Trim();
        if (selectedPreset == FileTypePreset.Custom && FilingProfile.ParseExtensions(extText).Count == 0)
        {
            System.Windows.MessageBox.Show(
                this,
                "Enter at least one file extension (for example, .pdf, .mp4) or select \"All files\".",
                "Extensions Required",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            CustomExtBox.Focus();
            return false;
        }
        return true;
    }

    private void ActivateCurrentBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateCurrentInputs())
            return;

        var edited = BuildProfileFromUi();
        var diff = ProfileOverride.FromDiff(_baseProfile, edited);
        _orchestrator.ActivateCustomProfile(_baseProfile, diff);

        var displayName = QueueOrchestrator.FormatProfileDisplayName(_baseProfile.Name, diff is { HasOverrides: true });
        ActivateStatusText.Text = $"Activated \"{displayName}\" as active profile.";
        ActivateStatusText.ToolTip = diff is { HasOverrides: true }
            ? $"Active profile overrides: {string.Join(", ", diff.GetOverriddenSettingNames())}"
            : $"Active profile is using saved settings for \"{_baseProfile.Name}\".";
        ActivateStatusText.Visibility = Visibility.Visible;
    }

    private void ConfirmBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateCurrentInputs())
            return;

        var edited = BuildProfileFromUi();
        ResultOverride = ProfileOverride.FromDiff(_baseProfile, edited);
        EffectiveProfile = ResultOverride is { HasOverrides: true }
            ? ResultOverride.ApplyTo(_baseProfile)
            : _baseProfile.Clone();

        DialogResult = true;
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

    private NewFolderGroupingMode GetSelectedNewFolderGroupingMode()
    {
        var tag = (NewFolderGroupingCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        return Enum.TryParse<NewFolderGroupingMode>(tag, out var mode) ? mode : NewFolderGroupingMode.Consolidated;
    }

    private void SelectNewFolderGroupingMode(NewFolderGroupingMode mode)
    {
        var target = mode.ToString();
        foreach (var item in NewFolderGroupingCombo.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, target, StringComparison.Ordinal))
            {
                NewFolderGroupingCombo.SelectedItem = cbi;
                return;
            }
        }
        NewFolderGroupingCombo.SelectedIndex = 0;
    }

    private static void SelectPromptComboItem(System.Windows.Controls.ComboBox combo, string? promptId)
    {
        if (string.IsNullOrWhiteSpace(promptId) || combo.ItemsSource is not IEnumerable<PromptTemplate> list)
        {
            combo.SelectedItem = null;
            return;
        }

        combo.SelectedItem = list.FirstOrDefault(p => string.Equals(p.Id, promptId, StringComparison.Ordinal));
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _modelLoadCts?.Cancel();
        _modelLoadCts?.Dispose();
        _modelLoadCts = null;
    }
}
