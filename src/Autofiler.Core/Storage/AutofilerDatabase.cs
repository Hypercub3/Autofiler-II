using System.Text.Json;
using Autofiler.Core.Models;
using Microsoft.Data.Sqlite;

namespace Autofiler.Core.Storage;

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

    private void SeedDefaultsIfEmpty()
    {
        var profiles = GetProfiles();
        if (profiles.Count == 0)
        {
            var general = new FilingProfile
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
                AiProvider = AiProviderType.OpenAI,
                AiModel = "gpt-4o-mini"
            };
            SaveProfile(general);

            var docsOnly = new FilingProfile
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
                AiProvider = AiProviderType.OpenAI,
                AiModel = "gpt-4o-mini"
            };
            SaveProfile(docsOnly);

            var settings = GetSettings();
            settings.ActiveProfileId = general.Id;
            SaveSettings(settings);
        }

        var prompts = GetPromptTemplates();
        if (prompts.Count == 0)
        {
            SavePromptTemplate(new PromptTemplate
            {
                Id = "builtin-understand-default",
                Name = "Standard File Understanding",
                TaskType = PromptTaskType.UnderstandFile,
                Body = DefaultPrompts.UnderstandFile,
                IsBuiltIn = true
            });
            SavePromptTemplate(new PromptTemplate
            {
                Id = "builtin-rank-default",
                Name = "Standard Destination Ranking",
                TaskType = PromptTaskType.RankDestinations,
                Body = DefaultPrompts.RankDestinations,
                IsBuiltIn = true
            });
            SavePromptTemplate(new PromptTemplate
            {
                Id = "builtin-rank-cohort-consolidated",
                Name = "Cohort-Consolidated Destination Ranking",
                TaskType = PromptTaskType.RankDestinations,
                Body = DefaultPrompts.CohortConsolidatedRankDestinations,
                IsBuiltIn = true
            });
            SavePromptTemplate(new PromptTemplate
            {
                Id = "builtin-filename-default",
                Name = "Clean Descriptive Filenames",
                TaskType = PromptTaskType.SuggestFilenames,
                Body = DefaultPrompts.SuggestFilenames,
                IsBuiltIn = true
            });
            SavePromptTemplate(new PromptTemplate
            {
                Id = "builtin-ranking-instructions-default",
                Name = "Standard Ranking Instructions",
                TaskType = PromptTaskType.RankingInstructions,
                Body = DefaultPrompts.RankingInstructions,
                IsBuiltIn = true
            });
            SetSettingFlag("SeededRankingInstructionsDefault");
            SetSettingFlag("SeededCohortRankPrompt");
        }
        else
        {
            if (!HasSettingFlag("SeededRankingInstructionsDefault"))
            {
                if (!prompts.Any(p => p.TaskType == PromptTaskType.RankingInstructions))
                {
                    SavePromptTemplate(new PromptTemplate
                    {
                        Id = "builtin-ranking-instructions-default",
                        Name = "Standard Ranking Instructions",
                        TaskType = PromptTaskType.RankingInstructions,
                        Body = DefaultPrompts.RankingInstructions,
                        IsBuiltIn = true
                    });
                }
                SetSettingFlag("SeededRankingInstructionsDefault");
            }

            if (!HasSettingFlag("SeededCohortRankPrompt"))
            {
                if (!prompts.Any(p => string.Equals(p.Id, "builtin-rank-cohort-consolidated", StringComparison.Ordinal)))
                {
                    SavePromptTemplate(new PromptTemplate
                    {
                        Id = "builtin-rank-cohort-consolidated",
                        Name = "Cohort-Consolidated Destination Ranking",
                        TaskType = PromptTaskType.RankDestinations,
                        Body = DefaultPrompts.CohortConsolidatedRankDestinations,
                        IsBuiltIn = true
                    });
                }
                SetSettingFlag("SeededCohortRankPrompt");
            }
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
