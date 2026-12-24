using System.Text.Json;
using Autofiler.Core.Models;
using Microsoft.Data.Sqlite;

namespace Autofiler.Core.Storage;

public sealed record RestoreDefaultsResult(int RestoredCount, int ResetCount, int UnchangedCount);

public sealed class AutofilerDatabase : IDisposable
{
    private readonly string _connectionString;
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public string DatabasePath { get; }
    public bool IsPortableMode { get; }
    public string StorageModeReason { get; }

    public AutofilerDatabase(StorageLocationInfo location)
        : this(location.DatabasePath, location.IsPortable, location.ModeReason)
    {
    }

    public AutofilerDatabase(string? databasePath = null, bool isPortableMode = false, string? storageModeReason = null)
    {
        IsPortableMode = isPortableMode;
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            var appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AutofilerII");
            Directory.CreateDirectory(appData);
            DatabasePath = Path.Combine(appData, "autofiler.db");
            StorageModeReason = storageModeReason ?? "Standard per-user (%LocalAppData%)";
        }
        else
        {
            var dir = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            DatabasePath = databasePath;
            StorageModeReason = storageModeReason ?? (isPortableMode ? "Portable storage" : "Custom database path");
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
        SeedDefaultsIfEmpty();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                PRAGMA journal_mode = WAL;

                CREATE TABLE IF NOT EXISTS Profiles (
                    Id TEXT PRIMARY KEY,
                    Name TEXT NOT NULL,
                    Json TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS PromptLibrary (
                    Id TEXT PRIMARY KEY,
                    Name TEXT NOT NULL,
                    TaskType INTEGER NOT NULL,
                    Json TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS MonitoredFolders (
                    Id TEXT PRIMARY KEY,
                    RootPath TEXT NOT NULL UNIQUE,
                    Json TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS QueueItems (
                    Id TEXT PRIMARY KEY,
                    CurrentFullPath TEXT NOT NULL,
                    Status INTEGER NOT NULL,
                    Json TEXT NOT NULL,
                    QueuedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS HistoryEntries (
                    Id TEXT PRIMARY KEY,
                    OriginalFullPath TEXT NOT NULL,
                    CurrentFullPath TEXT NOT NULL,
                    Json TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Credentials (
                    Provider TEXT PRIMARY KEY,
                    EncryptedKey TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Settings (
                    Key TEXT PRIMARY KEY,
                    Value TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    private static List<PromptTemplate> CreateCoreBuiltInPromptTemplates() =>
    [
        new PromptTemplate
        {
            Id = "builtin-understand-default",
            Name = "Standard File Understanding",
            TaskType = PromptTaskType.UnderstandFile,
            Body = DefaultPrompts.UnderstandFile,
            IsBuiltIn = true
        },
        new PromptTemplate
        {
            Id = "builtin-rank-default",
            Name = "Standard Destination Ranking",
            TaskType = PromptTaskType.RankDestinations,
            Body = DefaultPrompts.RankDestinations,
            IsBuiltIn = true
        },
        new PromptTemplate
        {
            Id = "builtin-rank-cohort-consolidated",
            Name = "Cohort-Consolidated Destination Ranking",
            TaskType = PromptTaskType.RankDestinations,
            Body = DefaultPrompts.CohortConsolidatedRankDestinations,
            IsBuiltIn = true
        },
        new PromptTemplate
        {
            Id = "builtin-filename-default",
            Name = "Clean Descriptive Filenames",
            TaskType = PromptTaskType.SuggestFilenames,
            Body = DefaultPrompts.SuggestFilenames,
            IsBuiltIn = true
        },
        new PromptTemplate
        {
            Id = "builtin-ranking-instructions-default",
            Name = "Standard Ranking Instructions",
            TaskType = PromptTaskType.RankingInstructions,
            Body = DefaultPrompts.RankingInstructions,
            IsBuiltIn = true
        }
    ];

    private static List<FilingProfile> CreateBuiltInProfiles(AiProviderType aiProvider, string aiModel) =>
    [
        new FilingProfile
        {
            Id = "default-general",
            Name = "General Filing",
            Description = "Organize all eligible files with content inspection, deeper destination folders, and filename suggestions.",
            FileTypePreset = FileTypePreset.AllFiles,
            AnalyzeFileContents = true,
            UseFilenamesInRanking = true,
            UseMetadataInRanking = true,
            AllowDeeperSubfoldersAsDestinations = true,
            AllowNewFolderSuggestions = true,
            SuggestFilenames = true,
            AiProvider = aiProvider,
            AiModel = aiModel
        },
        new FilingProfile
        {
            Id = "default-documents",
            Name = "Documents Only",
            Description = "Focus exclusively on PDFs, Office documents, text, and spreadsheets.",
            FileTypePreset = FileTypePreset.DocumentsOnly,
            AnalyzeFileContents = true,
            UseFilenamesInRanking = true,
            UseMetadataInRanking = true,
            AllowDeeperSubfoldersAsDestinations = true,
            AllowNewFolderSuggestions = true,
            SuggestFilenames = true,
            AiProvider = aiProvider,
            AiModel = aiModel
        },
        new FilingProfile
        {
            Id = "default-installers",
            Name = "Installers & Programs",
            Description = "Organize Windows installers, executables, portable archives, scripts, plugins, and packages into consolidated category folders with clean versioned filenames.",
            FileTypePreset = FileTypePreset.InstallersAndPrograms,
            CustomAllowedExtensions = FilingProfile.FormatExtensionsForPreset(FileTypePreset.InstallersAndPrograms),
            AnalyzeFileContents = true,
            UseFilenamesInRanking = true,
            UseMetadataInRanking = true,
            AllowDeeperSubfoldersAsDestinations = true,
            AllowNewFolderSuggestions = true,
            NewFolderGroupingMode = NewFolderGroupingMode.Consolidated,
            SuggestFilenames = true,
            AiProvider = aiProvider,
            AiModel = aiModel,
            CustomInstructions = DefaultPrompts.InstallersRankingInstructions,
            UnderstandFilePrompt = DefaultPrompts.UnderstandInstallers,
            RankDestinationsPrompt = DefaultPrompts.RankInstallersDestinations,
            SuggestFilenamesPrompt = DefaultPrompts.SuggestInstallerFilenames
        },
        new FilingProfile
        {
            Id = "default-downloads",
            Name = "Downloads Triage",
            Description = "Sort mixed browser downloads (documents, installers, archives, images, and media) into a few clean top-level folders while stripping browser copy suffixes and messy slugs.",
            FileTypePreset = FileTypePreset.AllFiles,
            CustomAllowedExtensions = string.Empty,
            AnalyzeFileContents = true,
            UseFilenamesInRanking = true,
            UseMetadataInRanking = true,
            AllowDeeperSubfoldersAsDestinations = true,
            AllowNewFolderSuggestions = true,
            NewFolderGroupingMode = NewFolderGroupingMode.Consolidated,
            SuggestFilenames = true,
            AiProvider = aiProvider,
            AiModel = aiModel,
            CustomInstructions = DefaultPrompts.DownloadsRankingInstructions,
            UnderstandFilePrompt = DefaultPrompts.UnderstandDownloads,
            RankDestinationsPrompt = DefaultPrompts.RankDownloadsDestinations,
            SuggestFilenamesPrompt = DefaultPrompts.SuggestDownloadsFilenames
        },
        new FilingProfile
        {
            Id = "default-existing-only",
            Name = "Existing Folders Only",
            Description = "Strictly route files into your existing folder hierarchy without proposing new folders or renaming files. Ideal for curated folder trees and monitored auto-filing.",
            FileTypePreset = FileTypePreset.AllFiles,
            CustomAllowedExtensions = string.Empty,
            AnalyzeFileContents = true,
            UseFilenamesInRanking = true,
            UseMetadataInRanking = true,
            AllowDeeperSubfoldersAsDestinations = true,
            AllowNewFolderSuggestions = false,
            NewFolderGroupingMode = NewFolderGroupingMode.Consolidated,
            SuggestFilenames = false,
            AiProvider = aiProvider,
            AiModel = aiModel,
            CustomInstructions = DefaultPrompts.ExistingOnlyRankingInstructions,
            UnderstandFilePrompt = DefaultPrompts.UnderstandFile,
            RankDestinationsPrompt = DefaultPrompts.RankExistingOnlyDestinations,
            SuggestFilenamesPrompt = DefaultPrompts.SuggestFilenames
        },
        new FilingProfile
        {
            Id = "default-ebooks",
            Name = "Ebooks & Reference Library",
            Description = "Organize ebooks, manuals, comics, and reference books into consolidated subject, genre, or author folders with clean Author - Title filenames.",
            FileTypePreset = FileTypePreset.Ebooks,
            CustomAllowedExtensions = FilingProfile.FormatExtensionsForPreset(FileTypePreset.Ebooks),
            AnalyzeFileContents = true,
            UseFilenamesInRanking = true,
            UseMetadataInRanking = true,
            AllowDeeperSubfoldersAsDestinations = true,
            AllowNewFolderSuggestions = true,
            NewFolderGroupingMode = NewFolderGroupingMode.Consolidated,
            SuggestFilenames = true,
            AiProvider = aiProvider,
            AiModel = aiModel,
            CustomInstructions = DefaultPrompts.EbooksRankingInstructions,
            UnderstandFilePrompt = DefaultPrompts.UnderstandEbooks,
            RankDestinationsPrompt = DefaultPrompts.RankEbooksDestinations,
            SuggestFilenamesPrompt = DefaultPrompts.SuggestEbooksFilenames
        },
        new FilingProfile
        {
            Id = "default-code-scripts",
            Name = "Code, Scripts & Configs",
            Description = "Organize loose source files, automation scripts, queries, and config files by project or language without renaming files and while skipping repo/build directories.",
            FileTypePreset = FileTypePreset.CodeAndData,
            CustomAllowedExtensions = FilingProfile.FormatExtensionsForPreset(FileTypePreset.CodeAndData),
            ExcludedFoldersAndPatterns = "node_modules, .git, bin, obj, dist, build, __pycache__, .venv, venv, .vs, .idea",
            AnalyzeFileContents = true,
            UseFilenamesInRanking = true,
            UseMetadataInRanking = true,
            AllowDeeperSubfoldersAsDestinations = true,
            AllowNewFolderSuggestions = true,
            NewFolderGroupingMode = NewFolderGroupingMode.Consolidated,
            SuggestFilenames = false,
            AiProvider = aiProvider,
            AiModel = aiModel,
            CustomInstructions = DefaultPrompts.CodeRankingInstructions,
            UnderstandFilePrompt = DefaultPrompts.UnderstandCode,
            RankDestinationsPrompt = DefaultPrompts.RankCodeDestinations,
            SuggestFilenamesPrompt = DefaultPrompts.SuggestFilenames
        },
        new FilingProfile
        {
            Id = "default-research-papers",
            Name = "Academic & Research Papers",
            Description = "Organize scholarly papers, preprints, manuscripts, and bibliographies by research topic or project with clean citation-style filenames.",
            FileTypePreset = FileTypePreset.Custom,
            CustomAllowedExtensions = ".pdf, .docx, .doc, .md, .tex, .bib, .rtf, .txt",
            AnalyzeFileContents = true,
            UseFilenamesInRanking = true,
            UseMetadataInRanking = true,
            AllowDeeperSubfoldersAsDestinations = true,
            AllowNewFolderSuggestions = true,
            NewFolderGroupingMode = NewFolderGroupingMode.Consolidated,
            SuggestFilenames = true,
            AiProvider = aiProvider,
            AiModel = aiModel,
            CustomInstructions = DefaultPrompts.ResearchRankingInstructions,
            UnderstandFilePrompt = DefaultPrompts.UnderstandResearch,
            RankDestinationsPrompt = DefaultPrompts.RankResearchDestinations,
            SuggestFilenamesPrompt = DefaultPrompts.SuggestResearchFilenames
        }
    ];

    private (AiProviderType Provider, string Model) GetInheritedAiDefaults(List<FilingProfile> currentProfiles)
    {
        var settings = GetSettings();
        var activeProfile = !string.IsNullOrWhiteSpace(settings.ActiveProfileId)
            ? currentProfiles.FirstOrDefault(p => string.Equals(p.Id, settings.ActiveProfileId, StringComparison.Ordinal))
            : null;
        var provider = activeProfile?.AiProvider ?? AiProviderType.OpenAI;
        var model = !string.IsNullOrWhiteSpace(activeProfile?.AiModel) ? activeProfile.AiModel : "gpt-4o-mini";
        return (provider, model);
    }

    public RestoreDefaultsResult RestoreDefaultProfiles(bool resetExistingBuiltIns = false)
    {
        var currentProfiles = GetProfiles();
        var byId = currentProfiles.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var (inheritedProvider, inheritedModel) = GetInheritedAiDefaults(currentProfiles);

        int restored = 0;
        int reset = 0;
        int unchanged = 0;

        foreach (var builtIn in CreateBuiltInProfiles(inheritedProvider, inheritedModel))
        {
            if (!byId.TryGetValue(builtIn.Id, out var existing))
            {
                SaveProfile(builtIn);
                restored++;
            }
            else if (resetExistingBuiltIns)
            {
                builtIn.CreatedAt = existing.CreatedAt;
                builtIn.AiProvider = existing.AiProvider;
                builtIn.AiModel = !string.IsNullOrWhiteSpace(existing.AiModel) ? existing.AiModel : inheritedModel;
                SaveProfile(builtIn);
                reset++;
            }
            else
            {
                unchanged++;
            }
        }

        var settings = GetSettings();
        if (string.IsNullOrWhiteSpace(settings.ActiveProfileId) || GetProfile(settings.ActiveProfileId) is null)
        {
            settings.ActiveProfileId = "default-general";
            SaveSettings(settings);
        }

        return new RestoreDefaultsResult(restored, reset, unchanged);
    }

    public RestoreDefaultsResult RestoreCorePromptTemplates(bool resetExistingBuiltIns = false)
    {
        var currentPrompts = GetPromptTemplates();
        var byId = currentPrompts.ToDictionary(p => p.Id, StringComparer.Ordinal);

        int restored = 0;
        int reset = 0;
        int unchanged = 0;

        foreach (var builtIn in CreateCoreBuiltInPromptTemplates())
        {
            if (!byId.TryGetValue(builtIn.Id, out var existing))
            {
                SavePromptTemplate(builtIn);
                restored++;
            }
            else if (resetExistingBuiltIns)
            {
                builtIn.CreatedAt = existing.CreatedAt;
                SavePromptTemplate(builtIn);
                reset++;
            }
            else
            {
                unchanged++;
            }
        }

        return new RestoreDefaultsResult(restored, reset, unchanged);
    }

    private void SeedDefaultsIfEmpty()
    {
        var profiles = GetProfiles();
        if (profiles.Count == 0)
        {
            var initialBuiltIns = CreateBuiltInProfiles(AiProviderType.OpenAI, "gpt-4o-mini");
            var general = initialBuiltIns.First(p => p.Id == "default-general");
            var docsOnly = initialBuiltIns.First(p => p.Id == "default-documents");
            SaveProfile(general);
            SaveProfile(docsOnly);

            var settings = GetSettings();
            settings.ActiveProfileId = general.Id;
            SaveSettings(settings);
        }

        var prompts = GetPromptTemplates();
        if (prompts.Count == 0)
        {
            foreach (var template in CreateCoreBuiltInPromptTemplates())
                SavePromptTemplate(template);
            SetSettingFlag("SeededRankingInstructionsDefault");
            SetSettingFlag("SeededCohortRankPrompt");
        }
        else
        {
            var coreTemplates = CreateCoreBuiltInPromptTemplates();
            if (!HasSettingFlag("SeededRankingInstructionsDefault"))
            {
                if (!prompts.Any(p => p.TaskType == PromptTaskType.RankingInstructions))
                {
                    SavePromptTemplate(coreTemplates.First(t => t.Id == "builtin-ranking-instructions-default"));
                }
                SetSettingFlag("SeededRankingInstructionsDefault");
            }

            if (!HasSettingFlag("SeededCohortRankPrompt"))
            {
                if (!prompts.Any(p => string.Equals(p.Id, "builtin-rank-cohort-consolidated", StringComparison.Ordinal)))
                {
                    SavePromptTemplate(coreTemplates.First(t => t.Id == "builtin-rank-cohort-consolidated"));
                }
                SetSettingFlag("SeededCohortRankPrompt");
            }
        }

        if (!HasSettingFlag("SeededInstallersProfile"))
        {
            var currentProfiles = GetProfiles();
            if (!currentProfiles.Any(p => string.Equals(p.Id, "default-installers", StringComparison.Ordinal)))
            {
                var (inheritedProvider, inheritedModel) = GetInheritedAiDefaults(currentProfiles);
                var installers = CreateBuiltInProfiles(inheritedProvider, inheritedModel)
                    .First(p => p.Id == "default-installers");
                SaveProfile(installers);
            }

            SetSettingFlag("SeededInstallersProfile");
        }

        if (!HasSettingFlag("SeededExpandedBuiltInProfiles"))
        {
            var currentProfiles = GetProfiles();
            var (inheritedProvider, inheritedModel) = GetInheritedAiDefaults(currentProfiles);
            var expandedIds = new HashSet<string>(StringComparer.Ordinal)
            {
                "default-downloads",
                "default-existing-only",
                "default-ebooks",
                "default-code-scripts",
                "default-research-papers"
            };

            foreach (var profile in CreateBuiltInProfiles(inheritedProvider, inheritedModel))
            {
                if (expandedIds.Contains(profile.Id) &&
                    !currentProfiles.Any(p => string.Equals(p.Id, profile.Id, StringComparison.Ordinal)))
                {
                    SaveProfile(profile);
                    currentProfiles.Add(profile);
                }
            }

            SetSettingFlag("SeededExpandedBuiltInProfiles");
        }
    }

    private bool HasSettingFlag(string key)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Value FROM Settings WHERE Key = $key";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() is not null;
        }
    }

    private void SetSettingFlag(string key)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO Settings (Key, Value) VALUES ($key, '1')
                ON CONFLICT(Key) DO UPDATE SET Value = '1'
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.ExecuteNonQuery();
        }
    }

    // --- Profiles ---

    public List<FilingProfile> GetProfiles()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM Profiles ORDER BY Name COLLATE NOCASE";
            using var reader = cmd.ExecuteReader();
            var list = new List<FilingProfile>();
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<FilingProfile>(reader.GetString(0), JsonOptions);
                if (item is not null) list.Add(item);
            }
            return list;
        }
    }

    public FilingProfile? GetProfile(string id)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM Profiles WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            var json = cmd.ExecuteScalar() as string;
            return json is null ? null : JsonSerializer.Deserialize<FilingProfile>(json, JsonOptions);
        }
    }

    public void SaveProfile(FilingProfile profile)
    {
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO Profiles (Id, Name, Json, UpdatedAt)
                VALUES ($id, $name, $json, $updated)
                ON CONFLICT(Id) DO UPDATE SET Name = $name, Json = $json, UpdatedAt = $updated
                """;
            cmd.Parameters.AddWithValue("$id", profile.Id);
            cmd.Parameters.AddWithValue("$name", profile.Name);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$updated", profile.UpdatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteProfile(string id)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Profiles WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // --- Prompt Library ---

    public List<PromptTemplate> GetPromptTemplates(PromptTaskType? taskType = null)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            if (taskType.HasValue)
            {
                cmd.CommandText = "SELECT Json FROM PromptLibrary WHERE TaskType = $task ORDER BY Name COLLATE NOCASE";
                cmd.Parameters.AddWithValue("$task", (int)taskType.Value);
            }
            else
            {
                cmd.CommandText = "SELECT Json FROM PromptLibrary ORDER BY TaskType, Name COLLATE NOCASE";
            }
            using var reader = cmd.ExecuteReader();
            var list = new List<PromptTemplate>();
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<PromptTemplate>(reader.GetString(0), JsonOptions);
                if (item is not null) list.Add(item);
            }
            return list;
        }
    }

    public PromptTemplate? GetPromptTemplate(string id)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM PromptLibrary WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            var json = cmd.ExecuteScalar() as string;
            return json is null ? null : JsonSerializer.Deserialize<PromptTemplate>(json, JsonOptions);
        }
    }

    public PromptTemplate? UpdatePromptTemplateBody(string id, string body)
    {
        var existing = GetPromptTemplate(id);
        if (existing is null)
            return null;

        existing.Body = body.Trim();
        SavePromptTemplate(existing);
        return existing;
    }

    public PromptTemplate? RenamePromptTemplate(string id, string newName)
    {
        var trimmed = newName?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return null;

        var existing = GetPromptTemplate(id);
        if (existing is null)
            return null;

        existing.Name = trimmed;
        SavePromptTemplate(existing);
        return existing;
    }

    public void SavePromptTemplate(PromptTemplate template)
    {
        template.UpdatedAt = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(template, JsonOptions);
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO PromptLibrary (Id, Name, TaskType, Json, UpdatedAt)
                VALUES ($id, $name, $task, $json, $updated)
                ON CONFLICT(Id) DO UPDATE SET Name = $name, TaskType = $task, Json = $json, UpdatedAt = $updated
                """;
            cmd.Parameters.AddWithValue("$id", template.Id);
            cmd.Parameters.AddWithValue("$name", template.Name);
            cmd.Parameters.AddWithValue("$task", (int)template.TaskType);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$updated", template.UpdatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeletePromptTemplate(string id)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM PromptLibrary WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // --- Monitored Folders ---

    public List<MonitoredFolder> GetMonitoredFolders()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM MonitoredFolders ORDER BY RootPath COLLATE NOCASE";
            using var reader = cmd.ExecuteReader();
            var list = new List<MonitoredFolder>();
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<MonitoredFolder>(reader.GetString(0), JsonOptions);
                if (item is not null) list.Add(item);
            }
            return list;
        }
    }

    public MonitoredFolder? GetMonitoredFolder(string id)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM MonitoredFolders WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            var json = cmd.ExecuteScalar() as string;
            return json is null ? null : JsonSerializer.Deserialize<MonitoredFolder>(json, JsonOptions);
        }
    }

    public void SaveMonitoredFolder(MonitoredFolder folder)
    {
        var normalizedRoot = NormalizePath(folder.RootPath);
        folder.RootPath = normalizedRoot;
        var json = JsonSerializer.Serialize(folder, JsonOptions);
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO MonitoredFolders (Id, RootPath, Json, UpdatedAt)
                VALUES ($id, $root, $json, $updated)
                ON CONFLICT(Id) DO UPDATE SET RootPath = $root, Json = $json, UpdatedAt = $updated
                """;
            cmd.Parameters.AddWithValue("$id", folder.Id);
            cmd.Parameters.AddWithValue("$root", normalizedRoot);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteMonitoredFolder(string id)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM MonitoredFolders WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // --- Queue Items ---

    public List<QueueItem> GetQueueItems()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM QueueItems ORDER BY QueuedAt ASC";
            using var reader = cmd.ExecuteReader();
            var list = new List<QueueItem>();
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<QueueItem>(reader.GetString(0), JsonOptions);
                if (item is not null) list.Add(item);
            }
            return list;
        }
    }

    public QueueItem? GetQueueItem(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM QueueItems WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            var json = cmd.ExecuteScalar() as string;
            return json is null ? null : JsonSerializer.Deserialize<QueueItem>(json, JsonOptions);
        }
    }

    public QueueItem? GetQueueItemByPath(string currentFullPath)
    {
        if (string.IsNullOrWhiteSpace(currentFullPath))
            return null;

        var normPath = NormalizePath(currentFullPath);
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM QueueItems WHERE CurrentFullPath = $path COLLATE NOCASE LIMIT 1";
            cmd.Parameters.AddWithValue("$path", normPath);
            var json = cmd.ExecuteScalar() as string;
            return json is null ? null : JsonSerializer.Deserialize<QueueItem>(json, JsonOptions);
        }
    }

    public void SaveQueueItem(QueueItem item)
    {
        item.UpdatedAt = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(item, JsonOptions);
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO QueueItems (Id, CurrentFullPath, Status, Json, QueuedAt)
                VALUES ($id, $path, $status, $json, $queued)
                ON CONFLICT(Id) DO UPDATE SET CurrentFullPath = $path, Status = $status, Json = $json
                """;
            cmd.Parameters.AddWithValue("$id", item.Id);
            cmd.Parameters.AddWithValue("$path", item.CurrentFullPath);
            cmd.Parameters.AddWithValue("$status", (int)item.Status);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$queued", item.QueuedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteQueueItem(string id)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM QueueItems WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearQueueItems()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM QueueItems";
            cmd.ExecuteNonQuery();
        }
    }

    // --- History Entries ---

    public List<HistoryEntry> GetHistoryEntries()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM HistoryEntries ORDER BY UpdatedAt DESC";
            using var reader = cmd.ExecuteReader();
            var list = new List<HistoryEntry>();
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<HistoryEntry>(reader.GetString(0), JsonOptions);
                if (item is not null) list.Add(item);
            }
            return list;
        }
    }

    public HistoryEntry? GetHistoryEntry(string id)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Json FROM HistoryEntries WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            var json = cmd.ExecuteScalar() as string;
            return json is null ? null : JsonSerializer.Deserialize<HistoryEntry>(json, JsonOptions);
        }
    }

    public void SaveHistoryEntry(HistoryEntry entry)
    {
        entry.UpdatedAt = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(entry, JsonOptions);
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO HistoryEntries (Id, OriginalFullPath, CurrentFullPath, Json, CreatedAt, UpdatedAt)
                VALUES ($id, $orig, $curr, $json, $created, $updated)
                ON CONFLICT(Id) DO UPDATE SET CurrentFullPath = $curr, Json = $json, UpdatedAt = $updated
                """;
            cmd.Parameters.AddWithValue("$id", entry.Id);
            cmd.Parameters.AddWithValue("$orig", entry.OriginalFullPath);
            cmd.Parameters.AddWithValue("$curr", entry.CurrentFullPath);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$created", entry.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$updated", entry.UpdatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteHistoryEntry(string id)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM HistoryEntries WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // --- Credentials ---

    internal void SaveCredential(string provider, string encryptedKey)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO Credentials (Provider, EncryptedKey, UpdatedAt)
                VALUES ($p, $k, $u)
                ON CONFLICT(Provider) DO UPDATE SET EncryptedKey = $k, UpdatedAt = $u
                """;
            cmd.Parameters.AddWithValue("$p", provider);
            cmd.Parameters.AddWithValue("$k", encryptedKey);
            cmd.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    internal string? GetCredential(string provider)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT EncryptedKey FROM Credentials WHERE Provider = $p";
            cmd.Parameters.AddWithValue("$p", provider);
            return cmd.ExecuteScalar() as string;
        }
    }

    internal void DeleteCredential(string provider)
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Credentials WHERE Provider = $p";
            cmd.Parameters.AddWithValue("$p", provider);
            cmd.ExecuteNonQuery();
        }
    }

    // --- App Settings ---

    public AppSettings GetSettings()
    {
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Value FROM Settings WHERE Key = 'AppSettings'";
            var json = cmd.ExecuteScalar() as string;
            if (string.IsNullOrWhiteSpace(json))
                return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        lock (_gate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO Settings (Key, Value) VALUES ('AppSettings', $val)
                ON CONFLICT(Key) DO UPDATE SET Value = $val
                """;
            cmd.Parameters.AddWithValue("$val", json);
            cmd.ExecuteNonQuery();
        }
    }

    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
