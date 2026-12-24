using System.Text.RegularExpressions;

namespace Autofiler.Core.Models;

public sealed class FilingProfile
{
    public static readonly string[] DefaultDocumentExtensions =
    {
        ".pdf", ".doc", ".docx", ".txt", ".md", ".rtf",
        ".xls", ".xlsx", ".csv", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".eml", ".msg"
    };

    public static readonly string[] DefaultImageExtensions =
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff",
        ".heic", ".heif", ".svg", ".ico", ".raw", ".cr2", ".nef", ".arw", ".dng", ".psd"
    };

    public static readonly string[] DefaultAudioExtensions =
    {
        ".mp3", ".wav", ".flac", ".aac", ".m4a", ".ogg", ".opus", ".wma",
        ".aiff", ".aif", ".alac", ".mid", ".midi"
    };

    public static readonly string[] DefaultVideoExtensions =
    {
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg",
        ".flv", ".ts", ".3gp"
    };

    public static readonly string[] DefaultArchiveExtensions =
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".iso"
    };

    public static readonly string[] DefaultCodeAndDataExtensions =
    {
        ".cs", ".py", ".js", ".ts", ".jsx", ".tsx", ".java", ".cpp", ".c", ".h",
        ".go", ".rs", ".rb", ".php", ".html", ".css", ".json", ".xml", ".yaml", ".yml",
        ".toml", ".sql", ".sh", ".ps1", ".bat"
    };

    public static readonly string[] DefaultSpreadsheetExtensions =
    {
        ".xls", ".xlsx", ".xlsm", ".csv", ".tsv", ".ods", ".numbers"
    };

    public static readonly string[] DefaultEbookExtensions =
    {
        ".epub", ".mobi", ".azw", ".azw3", ".djvu", ".cbz", ".cbr", ".pdf"
    };

    public static readonly string[] DefaultInstallerAndProgramExtensions =
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle",
        ".msp", ".mst", ".cab", ".inf", ".reg",
        ".bat", ".cmd", ".ps1", ".vbs", ".ahk", ".jar", ".com", ".scr",
        ".iso", ".img", ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz",
        ".vsix", ".whl", ".apk", ".xapk", ".dmg", ".pkg", ".deb", ".rpm", ".appimage"
    };

    public static string[] GetDefaultExtensionsForPreset(FileTypePreset preset) => preset switch
    {
        FileTypePreset.DocumentsOnly => DefaultDocumentExtensions,
        FileTypePreset.Images => DefaultImageExtensions,
        FileTypePreset.Audio => DefaultAudioExtensions,
        FileTypePreset.Video => DefaultVideoExtensions,
        FileTypePreset.Archives => DefaultArchiveExtensions,
        FileTypePreset.CodeAndData => DefaultCodeAndDataExtensions,
        FileTypePreset.Spreadsheets => DefaultSpreadsheetExtensions,
        FileTypePreset.Ebooks => DefaultEbookExtensions,
        FileTypePreset.InstallersAndPrograms => DefaultInstallerAndProgramExtensions,
        _ => Array.Empty<string>()
    };

    public static string FormatExtensionsForPreset(FileTypePreset preset, string? customExtensions = null) => preset switch
    {
        FileTypePreset.AllFiles => string.Empty,
        FileTypePreset.Custom => customExtensions?.Trim() ?? string.Empty,
        _ => string.Join(", ", GetDefaultExtensionsForPreset(preset))
    };

    public static readonly string[] DefaultExcludedExtensions =
    {
        ".tmp", ".temp", ".part", ".crdownload", ".partial", ".lnk", ".ini", ".db", ".db-wal", ".db-shm"
    };

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Default Profile";
    public string Description { get; set; } = string.Empty;

    // Eligible file types & content analysis
    public FileTypePreset FileTypePreset { get; set; } = FileTypePreset.AllFiles;
    public string CustomAllowedExtensions { get; set; } = string.Join(", ", DefaultDocumentExtensions);
    public string ExcludedFoldersAndPatterns { get; set; } = string.Empty;
    public bool AnalyzeFileContents { get; set; } = true;

    // Ranking evidence toggles
    public bool UseFilenamesInRanking { get; set; } = true;
    public bool UseMetadataInRanking { get; set; } = true;

    // Destination discovery & creation
    public bool AllowDeeperSubfoldersAsDestinations { get; set; } = true;
    public bool AllowNewFolderSuggestions { get; set; } = true;
    public NewFolderGroupingMode NewFolderGroupingMode { get; set; } = NewFolderGroupingMode.Consolidated;

    // Filename suggestions (audio/video metadata suffixes and doc creation dates in folder names are always omitted)
    public bool SuggestFilenames { get; set; } = true;

    // AI provider & model configuration
    public AiProviderType AiProvider { get; set; } = AiProviderType.OpenAI;
    public string AiModel { get; set; } = "gpt-4o-mini";

    // Plain-language instructions + optional saved library reference
    public string CustomInstructions { get; set; } = DefaultPrompts.RankingInstructions;
    public string? CustomInstructionsLibraryPromptId { get; set; }

    // Three separate editable prompts + optional saved library references
    public string UnderstandFilePrompt { get; set; } = DefaultPrompts.UnderstandFile;
    public string? UnderstandFileLibraryPromptId { get; set; }

    public string RankDestinationsPrompt { get; set; } = DefaultPrompts.RankDestinations;
    public string? RankDestinationsLibraryPromptId { get; set; }

    public string SuggestFilenamesPrompt { get; set; } = DefaultPrompts.SuggestFilenames;
    public string? SuggestFilenamesLibraryPromptId { get; set; }

    // Confidence thresholds for clear match vs uncertain
    public double ClearMatchMinScore { get; set; } = 0.58;
    public double ClearMatchMinMargin { get; set; } = 0.12;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public void RestoreDefaultPrompt(PromptTaskType taskType)
    {
        switch (taskType)
        {
            case PromptTaskType.UnderstandFile:
                UnderstandFilePrompt = DefaultPrompts.UnderstandFile;
                UnderstandFileLibraryPromptId = null;
                break;
            case PromptTaskType.RankDestinations:
                RankDestinationsPrompt = DefaultPrompts.RankDestinations;
                RankDestinationsLibraryPromptId = null;
                break;
            case PromptTaskType.SuggestFilenames:
                SuggestFilenamesPrompt = DefaultPrompts.SuggestFilenames;
                SuggestFilenamesLibraryPromptId = null;
                break;
            case PromptTaskType.RankingInstructions:
                CustomInstructions = DefaultPrompts.RankingInstructions;
                CustomInstructionsLibraryPromptId = null;
                break;
        }
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public bool IsFileEligible(string filePath, string? rootPath = null)
    {
        var fileName = Path.GetFileName(filePath);
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        // Skip Office lock files / hidden temp files
        if (fileName.StartsWith("~$", StringComparison.Ordinal) || fileName.StartsWith(".", StringComparison.Ordinal))
            return false;

        if (IsFileExcluded(filePath, rootPath))
            return false;

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (DefaultExcludedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            return false;

        return FileTypePreset switch
        {
            FileTypePreset.AllFiles => true,
            FileTypePreset.Custom => ParseExtensions(CustomAllowedExtensions).Contains(ext),
            _ => GetDefaultExtensionsForPreset(FileTypePreset).Contains(ext, StringComparer.OrdinalIgnoreCase)
        };
    }

    public static List<string> ParseExclusionPatterns(string? raw)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
            return list;

        foreach (var part in raw.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var cleaned = part.Trim().TrimEnd('/', '\\');
            if (!string.IsNullOrWhiteSpace(cleaned))
                list.Add(cleaned);
        }
        return list;
    }

    public bool IsFolderExcluded(string folderPath, string? rootPath = null)
    {
        var patterns = ParseExclusionPatterns(ExcludedFoldersAndPatterns);
        if (patterns.Count == 0 || string.IsNullOrWhiteSpace(folderPath))
            return false;

        var normFolder = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var segmentsToCheck = new List<string>();
        string? relativeNormalized = null;

        if (!string.IsNullOrWhiteSpace(rootPath))
        {
            var normRoot = rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(normFolder, normRoot, StringComparison.OrdinalIgnoreCase))
                return false;

            if (normFolder.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                var rel = normFolder[(normRoot.Length + 1)..];
                relativeNormalized = rel.Replace('\\', '/');
                segmentsToCheck.AddRange(rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                    StringSplitOptions.RemoveEmptyEntries));
            }
        }

        if (segmentsToCheck.Count == 0)
        {
            var leaf = Path.GetFileName(normFolder);
            if (!string.IsNullOrWhiteSpace(leaf))
                segmentsToCheck.Add(leaf);
        }

        foreach (var pattern in patterns)
        {
            var normPattern = pattern.Replace('\\', '/');
            if (normPattern.Contains('/'))
            {
                if (relativeNormalized is not null &&
                    (MatchesWildcard(relativeNormalized, normPattern) ||
                     relativeNormalized.StartsWith(normPattern + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            else
            {
                foreach (var segment in segmentsToCheck)
                {
                    if (MatchesWildcard(segment, normPattern))
                        return true;
                }
            }
        }

        return false;
    }

    public bool IsFileExcluded(string filePath, string? rootPath = null)
    {
        var patterns = ParseExclusionPatterns(ExcludedFoldersAndPatterns);
        if (patterns.Count == 0 || string.IsNullOrWhiteSpace(filePath))
            return false;

        var fileName = Path.GetFileName(filePath);
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            foreach (var pattern in patterns)
            {
                var normPattern = pattern.Replace('\\', '/');
                if (!normPattern.Contains('/') && MatchesWildcard(fileName, normPattern))
                    return true;
            }
        }

        var parentDir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(parentDir) && !string.IsNullOrWhiteSpace(rootPath))
        {
            if (IsFolderExcluded(parentDir, rootPath))
                return true;
        }

        return false;
    }

    public static bool MatchesWildcard(string input, string pattern)
    {
        if (string.IsNullOrEmpty(pattern))
            return false;

        if (!pattern.Contains('*') && !pattern.Contains('?'))
            return string.Equals(input, pattern, StringComparison.OrdinalIgnoreCase);

        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(input, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static HashSet<string> ParseExtensions(string raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return set;

        foreach (var part in raw.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var cleaned = part.Trim().ToLowerInvariant();
            if (!cleaned.StartsWith('.'))
                cleaned = "." + cleaned;
            set.Add(cleaned);
        }
        return set;
    }

    public FilingProfile Clone(string? newName = null)
    {
        return new FilingProfile
        {
            Id = newName is null ? Id : Guid.NewGuid().ToString("N"),
            Name = newName ?? Name,
            Description = Description,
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
            ClearMatchMinMargin = ClearMatchMinMargin,
            CreatedAt = newName is null ? CreatedAt : DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    public static string[] GetDefaultModelsForProvider(AiProviderType provider) => provider switch
    {
        AiProviderType.OpenAI => new[] { "gpt-4o-mini", "gpt-4o", "gpt-4.1-mini", "gpt-4.1" },
        AiProviderType.Google => new[] { "gemini-2.5-flash", "gemini-2.5-pro", "gemini-2.0-flash" },
        AiProviderType.Anthropic => new[] { "claude-sonnet-4-20250514", "claude-3-5-haiku-latest", "claude-3-7-sonnet-latest" },
        AiProviderType.OpenRouter => new[] { "openai/gpt-4o-mini", "anthropic/claude-3.5-sonnet", "google/gemini-2.5-flash" },
        _ => new[] { "gpt-4o-mini" }
    };
}
