namespace Autofiler.Core.Models;

/// <summary>
/// Sparse per-setting overrides applied on top of a base <see cref="FilingProfile"/> without creating or modifying a saved profile.
/// Null properties inherit dynamically from the base profile.
/// </summary>
public sealed class ProfileOverride
{
    // Eligible file types & exclusions
    public FileTypePreset? FileTypePreset { get; set; }
    public string? CustomAllowedExtensions { get; set; }
    public string? ExcludedFoldersAndPatterns { get; set; }
    public bool? AnalyzeFileContents { get; set; }

    // Ranking evidence toggles
    public bool? UseFilenamesInRanking { get; set; }
    public bool? UseMetadataInRanking { get; set; }

    // Destination discovery & creation
    public bool? AllowDeeperSubfoldersAsDestinations { get; set; }
    public bool? AllowNewFolderSuggestions { get; set; }
    public NewFolderGroupingMode? NewFolderGroupingMode { get; set; }

    // Filename suggestions
    public bool? SuggestFilenames { get; set; }

    // AI provider & model configuration
    public AiProviderType? AiProvider { get; set; }
    public string? AiModel { get; set; }

    // Plain-language instructions + optional saved library reference
    public string? CustomInstructions { get; set; }
    public string? CustomInstructionsLibraryPromptId { get; set; }

    // Three separate editable prompts + optional saved library references
    public string? UnderstandFilePrompt { get; set; }
    public string? UnderstandFileLibraryPromptId { get; set; }

    public string? RankDestinationsPrompt { get; set; }
    public string? RankDestinationsLibraryPromptId { get; set; }

    public string? SuggestFilenamesPrompt { get; set; }
    public string? SuggestFilenamesLibraryPromptId { get; set; }

    // Confidence thresholds for clear match vs uncertain
    public double? ClearMatchMinScore { get; set; }
    public double? ClearMatchMinMargin { get; set; }

    public bool HasOverrides =>
        FileTypePreset.HasValue ||
        CustomAllowedExtensions is not null ||
        ExcludedFoldersAndPatterns is not null ||
        AnalyzeFileContents.HasValue ||
        UseFilenamesInRanking.HasValue ||
        UseMetadataInRanking.HasValue ||
        AllowDeeperSubfoldersAsDestinations.HasValue ||
        AllowNewFolderSuggestions.HasValue ||
        NewFolderGroupingMode.HasValue ||
        SuggestFilenames.HasValue ||
        AiProvider.HasValue ||
        AiModel is not null ||
        CustomInstructions is not null ||
        UnderstandFilePrompt is not null ||
        RankDestinationsPrompt is not null ||
        SuggestFilenamesPrompt is not null ||
        ClearMatchMinScore.HasValue ||
        ClearMatchMinMargin.HasValue;

    public int OverrideCount => GetOverriddenSettingNames().Count;

    public List<string> GetOverriddenSettingNames()
    {
        var names = new List<string>();

        if (FileTypePreset.HasValue || CustomAllowedExtensions is not null)
            names.Add("File types");
        if (ExcludedFoldersAndPatterns is not null)
            names.Add("Exclusions");
        if (AiProvider.HasValue || AiModel is not null)
            names.Add("AI model");
        if (AnalyzeFileContents.HasValue)
            names.Add("Content analysis");
        if (UseFilenamesInRanking.HasValue)
            names.Add("Filename evidence");
        if (UseMetadataInRanking.HasValue)
            names.Add("Metadata evidence");
        if (AllowDeeperSubfoldersAsDestinations.HasValue)
            names.Add("Deeper subfolders");
        if (AllowNewFolderSuggestions.HasValue)
            names.Add("New folder suggestions");
        if (NewFolderGroupingMode.HasValue)
            names.Add("New folder grouping");
        if (SuggestFilenames.HasValue)
            names.Add("Filename suggestions");
        if (CustomInstructions is not null)
            names.Add("Ranking instructions");
        if (UnderstandFilePrompt is not null)
            names.Add("Understand file prompt");
        if (RankDestinationsPrompt is not null)
            names.Add("Rank destinations prompt");
        if (SuggestFilenamesPrompt is not null)
            names.Add("Suggest filenames prompt");
        if (ClearMatchMinScore.HasValue || ClearMatchMinMargin.HasValue)
            names.Add("Match thresholds");

        return names;
    }

    public string GetSummaryText(int maxVisibleNames = 3)
    {
        var names = GetOverriddenSettingNames();
        if (names.Count == 0)
            return "Using base profile settings";

        string label = names.Count == 1 ? "1 override" : $"{names.Count} overrides";
        if (names.Count <= maxVisibleNames)
            return $"{label}: {string.Join(", ", names)}";

        var visible = names.Take(maxVisibleNames);
        int extra = names.Count - maxVisibleNames;
        return $"{label}: {string.Join(", ", visible)} +{extra} more";
    }

    /// <summary>
    /// Returns a cloned <see cref="FilingProfile"/> with these overrides applied on top of <paramref name="baseProfile"/>.
    /// Does not mutate <paramref name="baseProfile"/>.
    /// </summary>
    public FilingProfile ApplyTo(FilingProfile baseProfile)
    {
        var result = baseProfile.Clone();
        if (!HasOverrides)
            return result;

        if (FileTypePreset.HasValue)
            result.FileTypePreset = FileTypePreset.Value;
        if (CustomAllowedExtensions is not null)
            result.CustomAllowedExtensions = CustomAllowedExtensions;
        if (ExcludedFoldersAndPatterns is not null)
            result.ExcludedFoldersAndPatterns = ExcludedFoldersAndPatterns;
        if (AnalyzeFileContents.HasValue)
            result.AnalyzeFileContents = AnalyzeFileContents.Value;
        if (UseFilenamesInRanking.HasValue)
            result.UseFilenamesInRanking = UseFilenamesInRanking.Value;
        if (UseMetadataInRanking.HasValue)
            result.UseMetadataInRanking = UseMetadataInRanking.Value;
        if (AllowDeeperSubfoldersAsDestinations.HasValue)
            result.AllowDeeperSubfoldersAsDestinations = AllowDeeperSubfoldersAsDestinations.Value;
        if (AllowNewFolderSuggestions.HasValue)
            result.AllowNewFolderSuggestions = AllowNewFolderSuggestions.Value;
        if (NewFolderGroupingMode.HasValue)
            result.NewFolderGroupingMode = NewFolderGroupingMode.Value;
        if (SuggestFilenames.HasValue)
            result.SuggestFilenames = SuggestFilenames.Value;

        if (AiProvider.HasValue)
            result.AiProvider = AiProvider.Value;
        if (AiModel is not null)
            result.AiModel = AiModel;

        if (CustomInstructions is not null)
        {
            result.CustomInstructions = CustomInstructions;
            result.CustomInstructionsLibraryPromptId = CustomInstructionsLibraryPromptId;
        }
        if (UnderstandFilePrompt is not null)
        {
            result.UnderstandFilePrompt = UnderstandFilePrompt;
            result.UnderstandFileLibraryPromptId = UnderstandFileLibraryPromptId;
        }
        if (RankDestinationsPrompt is not null)
        {
            result.RankDestinationsPrompt = RankDestinationsPrompt;
            result.RankDestinationsLibraryPromptId = RankDestinationsLibraryPromptId;
        }
        if (SuggestFilenamesPrompt is not null)
        {
            result.SuggestFilenamesPrompt = SuggestFilenamesPrompt;
            result.SuggestFilenamesLibraryPromptId = SuggestFilenamesLibraryPromptId;
        }

        if (ClearMatchMinScore.HasValue)
            result.ClearMatchMinScore = ClearMatchMinScore.Value;
        if (ClearMatchMinMargin.HasValue)
            result.ClearMatchMinMargin = ClearMatchMinMargin.Value;

        return result;
    }

    public ProfileOverride Clone() => new()
    {
        FileTypePreset = FileTypePreset,
        CustomAllowedExtensions = CustomAllowedExtensions,
        ExcludedFoldersAndPatterns = ExcludedFoldersAndPatterns,
        AnalyzeFileContents = AnalyzeFileContents,
        UseFilenamesInRanking = UseFilenamesInRanking,
        UseMetadataInRanking = UseMetadataInRanking,
        AllowDeeperSubfoldersAsDestinations = AllowDeeperSubfoldersAsDestinations,
        AllowNewFolderSuggestions = AllowNewFolderSuggestions,
        NewFolderGroupingMode = NewFolderGroupingMode,
        SuggestFilenames = SuggestFilenames,
        AiProvider = AiProvider,
        AiModel = AiModel,
        CustomInstructions = CustomInstructions,
        CustomInstructionsLibraryPromptId = CustomInstructionsLibraryPromptId,
        UnderstandFilePrompt = UnderstandFilePrompt,
        UnderstandFileLibraryPromptId = UnderstandFileLibraryPromptId,
        RankDestinationsPrompt = RankDestinationsPrompt,
        RankDestinationsLibraryPromptId = RankDestinationsLibraryPromptId,
        SuggestFilenamesPrompt = SuggestFilenamesPrompt,
        SuggestFilenamesLibraryPromptId = SuggestFilenamesLibraryPromptId,
        ClearMatchMinScore = ClearMatchMinScore,
        ClearMatchMinMargin = ClearMatchMinMargin
    };

    /// <summary>
    /// Computes the minimal <see cref="ProfileOverride"/> representing differences between
    /// <paramref name="customizedProfile"/> and <paramref name="baseProfile"/>, or null if identical.
    /// </summary>
    public static ProfileOverride? FromDiff(FilingProfile baseProfile, FilingProfile customizedProfile)
    {
        var ov = new ProfileOverride();

        if (customizedProfile.FileTypePreset != baseProfile.FileTypePreset)
            ov.FileTypePreset = customizedProfile.FileTypePreset;

        if (customizedProfile.FileTypePreset == Models.FileTypePreset.Custom)
        {
            var customExt = (customizedProfile.CustomAllowedExtensions ?? string.Empty).Trim();
            var baseExt = (baseProfile.CustomAllowedExtensions ?? string.Empty).Trim();
            if (baseProfile.FileTypePreset != Models.FileTypePreset.Custom ||
                !string.Equals(customExt, baseExt, StringComparison.OrdinalIgnoreCase))
            {
                ov.CustomAllowedExtensions = customExt;
            }
        }

        var customExcl = (customizedProfile.ExcludedFoldersAndPatterns ?? string.Empty).Trim();
        var baseExcl = (baseProfile.ExcludedFoldersAndPatterns ?? string.Empty).Trim();
        if (!string.Equals(customExcl, baseExcl, StringComparison.Ordinal))
            ov.ExcludedFoldersAndPatterns = customExcl;

        if (customizedProfile.AnalyzeFileContents != baseProfile.AnalyzeFileContents)
            ov.AnalyzeFileContents = customizedProfile.AnalyzeFileContents;
        if (customizedProfile.UseFilenamesInRanking != baseProfile.UseFilenamesInRanking)
            ov.UseFilenamesInRanking = customizedProfile.UseFilenamesInRanking;
        if (customizedProfile.UseMetadataInRanking != baseProfile.UseMetadataInRanking)
            ov.UseMetadataInRanking = customizedProfile.UseMetadataInRanking;
        if (customizedProfile.AllowDeeperSubfoldersAsDestinations != baseProfile.AllowDeeperSubfoldersAsDestinations)
            ov.AllowDeeperSubfoldersAsDestinations = customizedProfile.AllowDeeperSubfoldersAsDestinations;
        if (customizedProfile.AllowNewFolderSuggestions != baseProfile.AllowNewFolderSuggestions)
            ov.AllowNewFolderSuggestions = customizedProfile.AllowNewFolderSuggestions;
        if (customizedProfile.NewFolderGroupingMode != baseProfile.NewFolderGroupingMode)
            ov.NewFolderGroupingMode = customizedProfile.NewFolderGroupingMode;
        if (customizedProfile.SuggestFilenames != baseProfile.SuggestFilenames)
            ov.SuggestFilenames = customizedProfile.SuggestFilenames;

        var customModel = (customizedProfile.AiModel ?? string.Empty).Trim();
        var baseModel = (baseProfile.AiModel ?? string.Empty).Trim();
        if (customizedProfile.AiProvider != baseProfile.AiProvider)
        {
            ov.AiProvider = customizedProfile.AiProvider;
            ov.AiModel = customModel;
        }
        else if (!string.Equals(customModel, baseModel, StringComparison.Ordinal))
        {
            ov.AiModel = customModel;
        }

        if (!NormalizedTextEquals(customizedProfile.CustomInstructions, baseProfile.CustomInstructions))
        {
            ov.CustomInstructions = NormalizeText(customizedProfile.CustomInstructions);
            ov.CustomInstructionsLibraryPromptId = customizedProfile.CustomInstructionsLibraryPromptId;
        }

        if (!NormalizedTextEquals(customizedProfile.UnderstandFilePrompt, baseProfile.UnderstandFilePrompt))
        {
            ov.UnderstandFilePrompt = NormalizeText(customizedProfile.UnderstandFilePrompt);
            ov.UnderstandFileLibraryPromptId = customizedProfile.UnderstandFileLibraryPromptId;
        }

        if (!NormalizedTextEquals(customizedProfile.RankDestinationsPrompt, baseProfile.RankDestinationsPrompt))
        {
            ov.RankDestinationsPrompt = NormalizeText(customizedProfile.RankDestinationsPrompt);
            ov.RankDestinationsLibraryPromptId = customizedProfile.RankDestinationsLibraryPromptId;
        }

        if (!NormalizedTextEquals(customizedProfile.SuggestFilenamesPrompt, baseProfile.SuggestFilenamesPrompt))
        {
            ov.SuggestFilenamesPrompt = NormalizeText(customizedProfile.SuggestFilenamesPrompt);
            ov.SuggestFilenamesLibraryPromptId = customizedProfile.SuggestFilenamesLibraryPromptId;
        }

        if (Math.Abs(customizedProfile.ClearMatchMinScore - baseProfile.ClearMatchMinScore) > 0.0001)
            ov.ClearMatchMinScore = customizedProfile.ClearMatchMinScore;
        if (Math.Abs(customizedProfile.ClearMatchMinMargin - baseProfile.ClearMatchMinMargin) > 0.0001)
            ov.ClearMatchMinMargin = customizedProfile.ClearMatchMinMargin;

        return ov.HasOverrides ? ov : null;
    }

    private static string NormalizeText(string? value)
        => (value ?? string.Empty).Replace("\r\n", "\n").Trim();

    private static bool NormalizedTextEquals(string? a, string? b)
        => string.Equals(NormalizeText(a), NormalizeText(b), StringComparison.Ordinal);
}
