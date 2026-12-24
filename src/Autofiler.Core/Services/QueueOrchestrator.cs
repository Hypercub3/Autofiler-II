using System.Collections.Concurrent;
using Autofiler.Core.Models;
using Autofiler.Core.Storage;

namespace Autofiler.Core.Services;

public sealed class CommonDestinationOption
{
    public string FolderPath { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public int MatchCount { get; set; }
    public int TotalSelectedCount { get; set; }
    public double AverageScore { get; set; }
    public bool IsProposedNewFolder { get; set; }

    public int AverageScorePercent => (int)Math.Round(Math.Clamp(AverageScore, 0.0, 1.0) * 100);
}

public sealed class MonitoredItemQueuedEventArgs : EventArgs
{
    public MonitoredFolder MonitoredFolder { get; }
    public QueueItem Item { get; }

    public MonitoredItemQueuedEventArgs(MonitoredFolder monitoredFolder, QueueItem item)
    {
        MonitoredFolder = monitoredFolder;
        Item = item;
    }
}

public sealed class MonitoredItemAutoFiledEventArgs : EventArgs
{
    public MonitoredFolder MonitoredFolder { get; }
    public FilingOutcome Outcome { get; }
    public double ConfidenceScore { get; }

    public int ConfidencePercent => (int)Math.Round(Math.Clamp(ConfidenceScore, 0.0, 1.0) * 100);

    public MonitoredItemAutoFiledEventArgs(
        MonitoredFolder monitoredFolder,
        FilingOutcome outcome,
        double confidenceScore)
    {
        MonitoredFolder = monitoredFolder;
        Outcome = outcome;
        ConfidenceScore = confidenceScore;
    }
}

public sealed class AnalysisProgressEventArgs : EventArgs
{
    public string FileName { get; }
    public int CurrentIndex { get; }
    public int TotalCount { get; }
    public bool IsCompleted { get; }

    public AnalysisProgressEventArgs(string fileName, int currentIndex, int totalCount, bool isCompleted)
    {
        FileName = fileName;
        CurrentIndex = currentIndex;
        TotalCount = totalCount;
        IsCompleted = isCompleted;
    }
}

public sealed class QueueOrchestrator : IDisposable
{
    private const string QueuedStatusMessage = "Queued for analysis...";
    private const string ActiveAnalyzingStatusMessage = "Analyzing...";

    private readonly AutofilerDatabase _db;
    private readonly CredentialStore _credentials;
    private readonly IAiProviderClient _aiClient;
    private readonly DestinationScanner _scanner;
    private readonly FileAnalysisService _analysis;
    private readonly FilingExecutionService _execution;
    private readonly FolderMonitorService _monitor;
    private readonly SemaphoreSlim _arrivalLock = new(1, 1);
    private readonly SemaphoreSlim _analysisLock = new(1, 1);
    private readonly object _enqueueGate = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeItemAnalysisCts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<AiProviderType, List<string>> _modelCache = new();
    private bool _disposed;

    public AutofilerDatabase Database => _db;
    public CredentialStore Credentials => _credentials;
    public FolderMonitorService Monitor => _monitor;

    public event EventHandler? QueueChanged;
    public event EventHandler? HistoryChanged;
    public event EventHandler? MonitoredFoldersChanged;
    public event EventHandler? ActiveProfileChanged;
    public event EventHandler<MonitoredItemQueuedEventArgs>? MonitoredItemQueued;
    public event EventHandler<MonitoredItemAutoFiledEventArgs>? MonitoredItemAutoFiled;
    public event EventHandler<AnalysisProgressEventArgs>? AnalysisProgressChanged;

    public QueueOrchestrator(
        AutofilerDatabase db,
        IAiProviderClient? aiClient = null)
    {
        _db = db;
        _credentials = new CredentialStore(db);
        _aiClient = aiClient ?? new AiProviderClient();
        _scanner = new DestinationScanner();
        var extractor = new FileContentExtractor();
        var localEngine = new LocalEvidenceEngine();
        var selfMoves = new SelfMoveTracker();

        _analysis = new FileAnalysisService(
            extractor,
            _scanner,
            _aiClient,
            localEngine,
            _credentials,
            () => _db.GetSettings().GetEffectiveMaxCandidateFoldersForAi());
        _execution = new FilingExecutionService(db, selfMoves);
        _monitor = new FolderMonitorService(db, selfMoves);
        _monitor.FileArrived += OnMonitorFileArrived;
        _monitor.FileRemoved += OnMonitorFileRemoved;
    }

    public bool TryGetCachedModels(AiProviderType provider, out List<string> models)
    {
        if (_modelCache.TryGetValue(provider, out var cached) && cached.Count > 0)
        {
            models = new List<string>(cached);
            return true;
        }
        models = new List<string>();
        return false;
    }

    public void InvalidateModelCache(AiProviderType? provider = null)
    {
        if (provider.HasValue)
            _modelCache.TryRemove(provider.Value, out _);
        else
            _modelCache.Clear();
    }

    public async Task<ModelListResult> GetAvailableModelsAsync(
        AiProviderType provider,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        if (!forceRefresh && _modelCache.TryGetValue(provider, out var cached) && cached.Count > 0)
        {
            return new ModelListResult
            {
                Models = new List<string>(cached),
                LoadedFromProvider = true,
                StatusMessage = $"Loaded {cached.Count} models from {provider}."
            };
        }

        var apiKey = _credentials.GetApiKey(provider);
        if (provider != AiProviderType.OpenRouter && string.IsNullOrWhiteSpace(apiKey))
        {
            return new ModelListResult
            {
                Models = FilingProfile.GetDefaultModelsForProvider(provider).ToList(),
                LoadedFromProvider = false,
                StatusMessage = $"Showing default models for {provider} (configure API key to load all models)."
            };
        }

        try
        {
            var fetched = await _aiClient.ListModelsAsync(provider, apiKey, ct);
            if (fetched.Count > 0)
            {
                _modelCache[provider] = fetched;
                return new ModelListResult
                {
                    Models = new List<string>(fetched),
                    LoadedFromProvider = true,
                    StatusMessage = $"Loaded {fetched.Count} models from {provider}."
                };
            }

            return new ModelListResult
            {
                Models = FilingProfile.GetDefaultModelsForProvider(provider).ToList(),
                LoadedFromProvider = false,
                StatusMessage = $"No models returned by {provider}; showing default models."
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ModelListResult
            {
                Models = FilingProfile.GetDefaultModelsForProvider(provider).ToList(),
                LoadedFromProvider = false,
                StatusMessage = $"Could not load models from {provider}: {ex.Message}"
            };
        }
    }

    public void StartMonitoring()
    {
        _monitor.ReloadAll();
    }

    public FilingProfile GetActiveBaseProfile()
    {
        var settings = _db.GetSettings();
        if (!string.IsNullOrWhiteSpace(settings.ActiveProfileId))
        {
            var found = _db.GetProfile(settings.ActiveProfileId);
            if (found is not null)
                return found;
        }

        var profiles = _db.GetProfiles();
        return profiles.FirstOrDefault() ?? new FilingProfile();
    }

    public FilingProfile GetActiveProfile()
    {
        var baseProfile = GetActiveBaseProfile();
        var activeOverride = GetActiveProfileOverride();
        return activeOverride is { HasOverrides: true }
            ? activeOverride.ApplyTo(baseProfile)
            : baseProfile;
    }

    public ProfileOverride? GetActiveProfileOverride()
    {
        var ov = _db.GetSettings().ActiveProfileOverride;
        return ov is { HasOverrides: true } ? ov : null;
    }

    public static string FormatProfileDisplayName(string baseProfileName, bool hasOverrides)
        => hasOverrides ? $"{baseProfileName}*" : baseProfileName;

    public string GetActiveProfileDisplayName()
    {
        var baseProfile = GetActiveBaseProfile();
        bool hasOverrides = GetActiveProfileOverride() is { HasOverrides: true };
        return FormatProfileDisplayName(baseProfile.Name, hasOverrides);
    }

    public void SetActiveProfileOverride(ProfileOverride? profileOverride)
    {
        var settings = _db.GetSettings();
        settings.ActiveProfileOverride = profileOverride is { HasOverrides: true } ? profileOverride.Clone() : null;
        _db.SaveSettings(settings);
        ActiveProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ActivateCustomProfile(FilingProfile baseProfile, ProfileOverride? profileOverride)
    {
        var settings = _db.GetSettings();
        settings.ActiveProfileId = baseProfile.Id;
        settings.ActiveProfileOverride = profileOverride is { HasOverrides: true } ? profileOverride.Clone() : null;
        _db.SaveSettings(settings);
        ActiveProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetActiveProfile(string profileId)
    {
        var settings = _db.GetSettings();
        settings.ActiveProfileId = profileId;
        settings.ActiveProfileOverride = null;
        _db.SaveSettings(settings);
        ActiveProfileChanged?.Invoke(this, EventArgs.Empty);
    }

    public FilingProfile ResolveProfileForMonitoredFolder(MonitoredFolder folder)
    {
        var baseProfile = _db.GetProfile(folder.ProfileId) ?? GetActiveBaseProfile();
        return folder.ResolveEffectiveProfile(baseProfile);
    }

    public FilingProfile ResolveProfileForQueueItem(QueueItem item, FilingProfile? fallbackProfile = null)
    {
        var fallback = fallbackProfile ?? GetActiveProfile();
        var baseProfile = !string.IsNullOrWhiteSpace(item.ProfileId)
            ? _db.GetProfile(item.ProfileId)
            : null;

        if (baseProfile is not null)
        {
            return item.ProfileOverride is { HasOverrides: true } ov
                ? ov.ApplyTo(baseProfile)
                : baseProfile;
        }

        return item.ProfileOverride is { HasOverrides: true } fallbackOv
            ? fallbackOv.ApplyTo(fallback)
            : fallback;
    }

    private ProfileOverride? ComputeProfileOverrideSnapshot(FilingProfile effectiveProfile)
    {
        if (string.IsNullOrWhiteSpace(effectiveProfile.Id))
            return null;

        var savedBase = _db.GetProfile(effectiveProfile.Id);
        return savedBase is not null
            ? ProfileOverride.FromDiff(savedBase, effectiveProfile)
            : null;
    }

    // --- One-Time Open Folder Session ---

    public async Task<List<QueueItem>> OpenOneTimeFolderScanAsync(
        string rootPath,
        FilingProfile profile,
        DepthMode scanDepthMode,
        int scanDepthLevels,
        CancellationToken ct = default)
    {
        var normRoot = AutofilerDatabase.NormalizePath(rootPath);
        var sessionId = Guid.NewGuid().ToString("N");
        var files = await Task.Run(
            () => _scanner.EnumerateEligibleFiles(normRoot, scanDepthMode, scanDepthLevels, profile),
            ct);

        var staged = new List<StagedAnalysisEntry>(files.Count);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            staged.Add(StageFileForAnalysis(
                file,
                normRoot,
                profile,
                QueueItemSource.OneTimeSession,
                sessionId: sessionId,
                monitoredFolderId: null,
                historyEntryId: null));
        }

        if (staged.Count > 0)
            RaiseQueueChanged();

        return await AnalyzeStagedEntriesAsync(staged, ct);
    }

    // --- Monitored Folders ---

    public async Task<(MonitoredFolder Folder, List<QueueItem> QueuedItems)> SetupMonitoredFolderAsync(
        string rootPath,
        string profileId,
        DepthMode monitorDepthMode,
        int monitorDepthLevels,
        bool reviewExistingFiles,
        DepthMode scanDepthMode,
        int scanDepthLevels,
        bool autoFileEnabled = false,
        double autoFileMinScore = 0.75,
        bool autoFileRenameWithSuggestion = true,
        ProfileOverride? profileOverride = null,
        CancellationToken ct = default)
    {
        var normRoot = AutofilerDatabase.NormalizePath(rootPath);
        var existing = _db.GetMonitoredFolders()
            .FirstOrDefault(f => string.Equals(f.RootPath, normRoot, StringComparison.OrdinalIgnoreCase));

        var folder = existing ?? new MonitoredFolder { RootPath = normRoot };
        folder.ProfileId = profileId;
        folder.ProfileOverride = profileOverride is { HasOverrides: true } ? profileOverride.Clone() : null;
        folder.MonitoringDepthMode = monitorDepthMode;
        folder.MonitoringDepthLevels = Math.Max(0, monitorDepthLevels);
        folder.ReviewExistingOnSetup = reviewExistingFiles;
        folder.AutoFileEnabled = autoFileEnabled;
        folder.AutoFileMinScore = Math.Clamp(autoFileMinScore, 0.50, 0.99);
        folder.AutoFileRenameWithSuggestion = autoFileRenameWithSuggestion;
        folder.IsPaused = false;

        _db.SaveMonitoredFolder(folder);
        _monitor.StartOrUpdateFolder(folder);
        MonitoredFoldersChanged?.Invoke(this, EventArgs.Empty);

        var queued = new List<QueueItem>();
        if (reviewExistingFiles)
        {
            queued = await RunManualScanOnMonitoredFolderAsync(folder.Id, scanDepthMode, scanDepthLevels, ct: ct);
        }

        return (folder, queued);
    }

    /// <summary>
    /// Runs an on-demand scan at the chosen scan depth WITHOUT modifying the folder's monitoring depth or saved overrides.
    /// </summary>
    public async Task<List<QueueItem>> RunManualScanOnMonitoredFolderAsync(
        string monitoredFolderId,
        DepthMode scanDepthMode,
        int scanDepthLevels,
        FilingProfile? profileOverride = null,
        CancellationToken ct = default)
    {
        var folder = _db.GetMonitoredFolder(monitoredFolderId)
            ?? throw new InvalidOperationException("Monitored folder not found.");

        var profile = profileOverride ?? ResolveProfileForMonitoredFolder(folder);
        var files = await Task.Run(
            () => _scanner.EnumerateEligibleFiles(folder.RootPath, scanDepthMode, scanDepthLevels, profile),
            ct);

        var staged = new List<StagedAnalysisEntry>(files.Count);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            staged.Add(StageFileForAnalysis(
                file,
                folder.RootPath,
                profile,
                QueueItemSource.Monitored,
                sessionId: null,
                monitoredFolderId: folder.Id,
                historyEntryId: null));
        }

        if (staged.Count > 0)
            RaiseQueueChanged();

        var added = await AnalyzeStagedEntriesAsync(staged, ct);

        var latestFolder = _db.GetMonitoredFolder(folder.Id) ?? folder;
        latestFolder.LastScanAt = DateTimeOffset.UtcNow;
        _db.SaveMonitoredFolder(latestFolder);
        MonitoredFoldersChanged?.Invoke(this, EventArgs.Empty);
        RaiseQueueChanged();
        return added;
    }

    public void UpdateMonitoredFolder(MonitoredFolder updated)
    {
        updated.AutoFileMinScore = Math.Clamp(updated.AutoFileMinScore, 0.50, 0.99);
        updated.ProfileOverride = updated.ProfileOverride is { HasOverrides: true } ov ? ov.Clone() : null;
        _db.SaveMonitoredFolder(updated);
        _monitor.StartOrUpdateFolder(updated);
        MonitoredFoldersChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetMonitoredFolderPaused(string monitoredFolderId, bool paused)
    {
        var folder = _db.GetMonitoredFolder(monitoredFolderId);
        if (folder is null) return;

        folder.IsPaused = paused;
        _db.SaveMonitoredFolder(folder);

        if (paused)
            _monitor.StopFolder(folder.Id);
        else
            _monitor.StartOrUpdateFolder(folder);

        MonitoredFoldersChanged?.Invoke(this, EventArgs.Empty);
    }

    public int SetAllMonitoredFoldersPaused(bool paused)
    {
        var folders = _db.GetMonitoredFolders();
        int changed = 0;
        foreach (var folder in folders)
        {
            if (folder.IsPaused == paused)
                continue;

            folder.IsPaused = paused;
            _db.SaveMonitoredFolder(folder);
            if (paused)
                _monitor.StopFolder(folder.Id);
            else
                _monitor.StartOrUpdateFolder(folder);
            changed++;
        }

        if (changed > 0)
            MonitoredFoldersChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public void RemoveMonitoredFolder(string monitoredFolderId)
    {
        _monitor.StopFolder(monitoredFolderId);
        _db.DeleteMonitoredFolder(monitoredFolderId);
        MonitoredFoldersChanged?.Invoke(this, EventArgs.Empty);
    }

    // --- File Explorer Right-Click Explicit Command ---

    /// <summary>
    /// Opens one or more explicitly selected files for review even if their monitored folder is paused.
    /// Other work in that paused folder stays paused.
    /// </summary>
    public async Task<List<QueueItem>> QueueExplicitFilesAsync(
        IEnumerable<string> filePaths,
        CancellationToken ct = default)
    {
        var monitoredFolders = _db.GetMonitoredFolders();
        var activeProfile = GetActiveProfile();
        var staged = new List<StagedAnalysisEntry>();

        foreach (var rawPath in filePaths)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                continue;

            var normPath = AutofilerDatabase.NormalizePath(rawPath);
            var parentDir = Path.GetDirectoryName(normPath) ?? string.Empty;

            // Find deepest matching monitored folder (if any), regardless of whether it is paused!
            var matchedFolder = monitoredFolders
                .Where(m => DestinationScanner.GetRelativeDepth(m.RootPath, parentDir) >= 0)
                .OrderByDescending(m => m.RootPath.Length)
                .FirstOrDefault();

            var rootPath = matchedFolder?.RootPath ?? parentDir;
            var profile = matchedFolder is not null
                ? ResolveProfileForMonitoredFolder(matchedFolder)
                : activeProfile;

            staged.Add(StageFileForAnalysis(
                normPath,
                rootPath,
                profile,
                QueueItemSource.ExplorerCommand,
                sessionId: null,
                monitoredFolderId: matchedFolder?.Id,
                historyEntryId: null));
        }

        if (staged.Count > 0)
            RaiseQueueChanged();

        return await AnalyzeStagedEntriesAsync(staged, ct);
    }

    /// <summary>
    /// Queues files and/or folders dropped onto the application window.
    /// Dropped folders are scanned at root depth using the active profile; individual files are queued directly.
    /// </summary>
    public async Task<List<QueueItem>> QueueDroppedPathsAsync(
        IEnumerable<string> paths,
        FilingProfile? profileOverride = null,
        CancellationToken ct = default)
    {
        var monitoredFolders = _db.GetMonitoredFolders();
        var activeProfile = profileOverride ?? GetActiveProfile();
        var staged = new List<StagedAnalysisEntry>();

        foreach (var rawPath in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            if (Directory.Exists(rawPath))
            {
                var normDir = AutofilerDatabase.NormalizePath(rawPath);
                var sessionId = Guid.NewGuid().ToString("N");
                var files = await Task.Run(
                    () => _scanner.EnumerateEligibleFiles(normDir, DepthMode.RootOnly, 0, activeProfile),
                    ct);
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    staged.Add(StageFileForAnalysis(
                        file,
                        normDir,
                        activeProfile,
                        QueueItemSource.OneTimeSession,
                        sessionId: sessionId,
                        monitoredFolderId: null,
                        historyEntryId: null));
                }
            }
            else if (File.Exists(rawPath))
            {
                var normPath = AutofilerDatabase.NormalizePath(rawPath);
                var parentDir = Path.GetDirectoryName(normPath) ?? string.Empty;
                var matchedFolder = monitoredFolders
                    .Where(m => DestinationScanner.GetRelativeDepth(m.RootPath, parentDir) >= 0)
                    .OrderByDescending(m => m.RootPath.Length)
                    .FirstOrDefault();

                var rootPath = matchedFolder?.RootPath ?? parentDir;
                var profile = profileOverride
                    ?? (matchedFolder is not null ? ResolveProfileForMonitoredFolder(matchedFolder) : activeProfile);

                staged.Add(StageFileForAnalysis(
                    normPath,
                    rootPath,
                    profile,
                    QueueItemSource.OneTimeSession,
                    sessionId: null,
                    monitoredFolderId: matchedFolder?.Id,
                    historyEntryId: null));
            }
        }

        if (staged.Count > 0)
            RaiseQueueChanged();

        return await AnalyzeStagedEntriesAsync(staged, ct);
    }

    // --- Queue Decisions ---

    private static bool ShouldPreserveMissingFileError(QueueItem item)
        => item.HasMissingFileError && !File.Exists(item.CurrentFullPath);

    public QueueItem? SelectDestinationCandidate(string queueItemId, string candidateFolderPath)
    {
        var item = GetQueueItem(queueItemId);
        if (item is null) return null;

        var normTarget = AutofilerDatabase.NormalizePath(candidateFolderPath);
        var cand = item.DestinationCandidates.FirstOrDefault(c =>
            string.Equals(AutofilerDatabase.NormalizePath(c.FolderPath), normTarget, StringComparison.OrdinalIgnoreCase));

        item.IsKeepInPlace = false;
        item.PlannedDestinationFolder = normTarget;
        item.IsManualDestinationSelection = true;
        if (!ShouldPreserveMissingFileError(item))
            item.AnalysisError = null;

        if (cand is not null && cand.IsProposedNewFolder)
        {
            item.IsProposedNewFolderSelected = true;
            item.IsProposedNewFolderAccepted = true;
        }
        else
        {
            item.IsProposedNewFolderSelected = !Directory.Exists(normTarget);
            item.IsProposedNewFolderAccepted = true;
        }

        item.RecalculateStatus();
        _db.SaveQueueItem(item);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return item;
    }

    public QueueItem? SetCustomDestinationFolder(string queueItemId, string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return null;
        return SelectDestinationCandidate(queueItemId, folderPath);
    }

    public QueueItem? AcceptProposedNewFolder(string queueItemId)
    {
        var item = GetQueueItem(queueItemId);
        if (item is null) return null;

        var proposed = item.DestinationCandidates.FirstOrDefault(c => c.IsProposedNewFolder);
        if (proposed is null && !item.IsProposedNewFolderSelected)
            return item;

        var path = proposed?.FolderPath ?? item.PlannedDestinationFolder;
        if (string.IsNullOrWhiteSpace(path))
            return item;

        item.IsKeepInPlace = false;
        item.PlannedDestinationFolder = AutofilerDatabase.NormalizePath(path);
        item.IsManualDestinationSelection = true;
        item.IsProposedNewFolderSelected = true;
        item.IsProposedNewFolderAccepted = true;
        if (!ShouldPreserveMissingFileError(item))
            item.AnalysisError = null;
        item.RecalculateStatus();

        _db.SaveQueueItem(item);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return item;
    }

    public QueueItem? SetKeepInPlace(string queueItemId)
    {
        var item = GetQueueItem(queueItemId);
        if (item is null) return null;

        item.IsKeepInPlace = true;
        item.IsManualDestinationSelection = true;
        item.IsProposedNewFolderSelected = false;
        item.IsProposedNewFolderAccepted = false;
        item.PlannedDestinationFolder = item.CurrentFolderPath;
        item.PlannedFileName = item.OriginalFileName;
        if (!ShouldPreserveMissingFileError(item))
            item.AnalysisError = null;
        item.RecalculateStatus();

        _db.SaveQueueItem(item);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return item;
    }

    public QueueItem? SetPlannedFilename(string queueItemId, string newFileName)
    {
        var item = GetQueueItem(queueItemId);
        if (item is null) return null;

        // Changing filename NEVER alters the destination choice!
        item.PlannedFileName = FilenameSanitizer.SanitizeSuggestedFileName(newFileName, item.OriginalFileName);
        if (item.HasAutoFileConflictError)
            item.AnalysisError = null;
        item.RecalculateStatus();
        _db.SaveQueueItem(item);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return item;
    }

    public QueueItem? KeepOriginalFilename(string queueItemId)
    {
        var item = GetQueueItem(queueItemId);
        if (item is null) return null;

        item.PlannedFileName = item.OriginalFileName;
        if (item.HasAutoFileConflictError)
            item.AnalysisError = null;
        item.RecalculateStatus();
        _db.SaveQueueItem(item);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return item;
    }

    public QueueItem? SetDeferred(string queueItemId, bool deferred)
    {
        var item = GetQueueItem(queueItemId);
        if (item is null) return null;

        item.IsDeferred = deferred;
        item.RecalculateStatus();
        _db.SaveQueueItem(item);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return item;
    }

    public void RemoveQueueItem(string queueItemId)
    {
        CancelItemAnalysis(queueItemId);
        lock (_enqueueGate)
        {
            _db.DeleteQueueItem(queueItemId);
        }
        RaiseQueueChanged();
    }

    public int RemoveQueueItems(IEnumerable<string> queueItemIds)
    {
        int count = 0;
        var idList = queueItemIds.ToList();
        foreach (var id in idList)
            CancelItemAnalysis(id);

        lock (_enqueueGate)
        {
            foreach (var id in idList)
            {
                _db.DeleteQueueItem(id);
                count++;
            }
        }
        if (count > 0)
            RaiseQueueChanged();
        return count;
    }

    public int ClearQueue()
    {
        CancelAllItemAnalyses();
        int count;
        lock (_enqueueGate)
        {
            count = _db.GetQueueItems().Count;
            if (count == 0)
                return 0;
            _db.ClearQueueItems();
        }
        RaiseQueueChanged();
        return count;
    }

    public int RemoveMissingQueueItems(IEnumerable<string>? onlyIds = null)
    {
        var items = _db.GetQueueItems();
        if (onlyIds is not null)
        {
            var filter = new HashSet<string>(onlyIds);
            items = items.Where(q => filter.Contains(q.Id)).ToList();
        }

        int removed = 0;
        foreach (var item in items)
        {
            if (item.Status == QueueItemStatus.Analyzing)
                continue;

            if (!File.Exists(item.CurrentFullPath))
            {
                _db.DeleteQueueItem(item.Id);
                removed++;
            }
        }

        if (removed > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    public int RemoveHistoryEntries(IEnumerable<string> historyEntryIds)
    {
        int count = 0;
        foreach (var id in historyEntryIds)
        {
            _db.DeleteHistoryEntry(id);
            count++;
        }
        if (count > 0)
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        return count;
    }

    public int SetCustomDestinationFolderBulk(IEnumerable<string> queueItemIds, string folderPath)
        => SetDestinationPathBulk(queueItemIds, folderPath);

    public int SetDestinationPathBulk(IEnumerable<string> queueItemIds, string rawFolderPath)
    {
        var trimmed = rawFolderPath?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return 0;

        bool isRooted = Path.IsPathRooted(trimmed);
        var ids = new HashSet<string>(queueItemIds);
        var items = _db.GetQueueItems().Where(q => ids.Contains(q.Id)).ToList();

        foreach (var item in items)
        {
            var baseRoot = !string.IsNullOrWhiteSpace(item.RootPath) ? item.RootPath : item.CurrentFolderPath;
            var resolved = isRooted ? trimmed : Path.Combine(baseRoot, trimmed);
            var normTarget = AutofilerDatabase.NormalizePath(resolved);

            var cand = item.DestinationCandidates.FirstOrDefault(c =>
                string.Equals(AutofilerDatabase.NormalizePath(c.FolderPath), normTarget, StringComparison.OrdinalIgnoreCase));

            item.IsKeepInPlace = false;
            item.PlannedDestinationFolder = normTarget;
            item.IsManualDestinationSelection = true;
            if (!ShouldPreserveMissingFileError(item))
                item.AnalysisError = null;
            item.IsProposedNewFolderSelected = cand is not null ? cand.IsProposedNewFolder : !Directory.Exists(normTarget);
            item.IsProposedNewFolderAccepted = true;
            item.RecalculateStatus();
            _db.SaveQueueItem(item);
        }

        if (items.Count > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return items.Count;
    }

    public static bool CanAcceptTopDestination(QueueItem item)
    {
        return !item.IsReadyToFile
            && !item.IsDeferred
            && !item.HasMissingFileError
            && item.Status is not (QueueItemStatus.Analyzing or QueueItemStatus.Filed)
            && item.DestinationCandidates.Count > 0;
    }

    public int AcceptTopDestinationBulk(IEnumerable<string> queueItemIds)
    {
        var ids = new HashSet<string>(queueItemIds);
        var items = _db.GetQueueItems().Where(q => ids.Contains(q.Id)).ToList();
        int updated = 0;

        foreach (var item in items)
        {
            if (!CanAcceptTopDestination(item))
                continue;

            var top = item.DestinationCandidates[0];
            var normTarget = AutofilerDatabase.NormalizePath(top.FolderPath);

            item.IsKeepInPlace = false;
            item.PlannedDestinationFolder = normTarget;
            item.IsManualDestinationSelection = true;
            if (!ShouldPreserveMissingFileError(item))
                item.AnalysisError = null;
            item.IsProposedNewFolderSelected = top.IsProposedNewFolder || !Directory.Exists(normTarget);
            item.IsProposedNewFolderAccepted = true;
            item.RecalculateStatus();
            _db.SaveQueueItem(item);
            updated++;
        }

        if (updated > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public static bool HasPendingProposedNewFolder(QueueItem item)
    {
        if (item.IsDeferred || item.HasMissingFileError || item.Status is QueueItemStatus.Analyzing or QueueItemStatus.Filed)
            return false;

        if (item.IsProposedNewFolderSelected && !item.IsProposedNewFolderAccepted &&
            !string.IsNullOrWhiteSpace(item.PlannedDestinationFolder))
        {
            return true;
        }

        return !item.IsReadyToFile && item.DestinationCandidates.Any(c => c.IsProposedNewFolder);
    }

    public static string? GetPendingProposedNewFolderTargetPath(QueueItem item)
    {
        if (!HasPendingProposedNewFolder(item))
            return null;

        var proposed = item.DestinationCandidates.FirstOrDefault(c => c.IsProposedNewFolder);
        var targetPath = (item.IsProposedNewFolderSelected && !string.IsNullOrWhiteSpace(item.PlannedDestinationFolder))
            ? item.PlannedDestinationFolder
            : proposed?.FolderPath;

        return string.IsNullOrWhiteSpace(targetPath)
            ? null
            : AutofilerDatabase.NormalizePath(targetPath);
    }

    /// <summary>
    /// Returns true when "Accept Proposed New Folder(s)" has at least one actionable item
    /// AND would not perform the exact same update as "Accept Top Suggested Destination".
    /// </summary>
    public static bool ShouldShowAcceptProposedNewFolders(IReadOnlyCollection<QueueItem> selectedItems)
    {
        var proposedTargets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in selectedItems)
        {
            var targetPath = GetPendingProposedNewFolderTargetPath(item);
            if (!string.IsNullOrWhiteSpace(targetPath))
                proposedTargets[item.Id] = targetPath;
        }

        if (proposedTargets.Count == 0)
            return false;

        var topTargets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in selectedItems)
        {
            if (!CanAcceptTopDestination(item))
                continue;

            topTargets[item.Id] = AutofilerDatabase.NormalizePath(item.DestinationCandidates[0].FolderPath);
        }

        if (proposedTargets.Count != topTargets.Count)
            return true;

        foreach (var kv in proposedTargets)
        {
            if (!topTargets.TryGetValue(kv.Key, out var topPath) ||
                !string.Equals(kv.Value, topPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool CanApplyTopSuggestedFilename(QueueItem item)
    {
        var topName = item.FilenameCandidates.FirstOrDefault()?.SuggestedName;
        if (string.IsNullOrWhiteSpace(topName))
            return false;

        var sanitized = FilenameSanitizer.SanitizeSuggestedFileName(topName, item.OriginalFileName);
        return !string.Equals(item.PlannedFileName, sanitized, StringComparison.Ordinal);
    }

    public static List<QueueItem> GetConsolidatableCohortItems(
        IReadOnlyList<QueueItem> allQueueItems,
        IReadOnlyCollection<string>? selectedIds = null,
        bool scopeSingleSelectionToRoot = false)
    {
        if (allQueueItems.Count < 2)
            return new List<QueueItem>();

        bool explicitMultiSelect = selectedIds is { Count: >= 2 };
        IEnumerable<QueueItem> pool = allQueueItems;

        if (explicitMultiSelect)
        {
            pool = allQueueItems.Where(q => selectedIds!.Contains(q.Id));
        }
        else if (scopeSingleSelectionToRoot && selectedIds is { Count: 1 })
        {
            var singleId = selectedIds.First();
            var single = allQueueItems.FirstOrDefault(q => string.Equals(q.Id, singleId, StringComparison.Ordinal));
            if (single is null || string.IsNullOrWhiteSpace(single.RootPath))
                return new List<QueueItem>();

            var normSingleRoot = AutofilerDatabase.NormalizePath(single.RootPath);
            pool = allQueueItems.Where(q =>
                string.Equals(AutofilerDatabase.NormalizePath(q.RootPath), normSingleRoot, StringComparison.OrdinalIgnoreCase));
        }

        var eligible = pool
            .Where(q => IsEligibleForCohortConsolidation(q, explicitMultiSelect))
            .ToList();

        return eligible
            .Where(q => !string.IsNullOrWhiteSpace(q.RootPath))
            .GroupBy(q => AutofilerDatabase.NormalizePath(q.RootPath), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= 2)
            .SelectMany(g => g)
            .ToList();
    }

    private static bool IsEligibleForCohortConsolidation(QueueItem item, bool explicitMultiSelect)
    {
        if (item.IsDeferred ||
            item.IsKeepInPlace ||
            item.HasMissingFileError ||
            item.Status is QueueItemStatus.Analyzing or QueueItemStatus.Filed)
        {
            return false;
        }

        if (!explicitMultiSelect)
        {
            if (item.IsManualDestinationSelection || item.IsProposedNewFolderAccepted)
                return false;

            return HasPendingProposedNewFolder(item);
        }

        // In explicit multi-select ("partial wholes"), include any proposed-folder item (even if previously accepted)
        // as well as uncertain items that have not locked onto an existing folder on disk.
        if (item.IsProposedNewFolderSelected || item.DestinationCandidates.Any(c => c.IsProposedNewFolder))
            return true;

        if (!string.IsNullOrWhiteSpace(item.PlannedDestinationFolder) && !Directory.Exists(item.PlannedDestinationFolder))
            return true;

        return !item.IsReadyToFile && item.DestinationCandidates.Count > 0;
    }

    public async Task<CohortConsolidationResult> ConsolidateProposedFoldersAsync(
        IEnumerable<string>? selectedQueueItemIds = null,
        bool scopeSingleSelectionToRoot = false,
        CancellationToken ct = default)
    {
        var selectedSet = selectedQueueItemIds?
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        bool explicitMultiSelect = selectedSet is { Count: >= 2 };

        var allItems = _db.GetQueueItems();
        var targets = GetConsolidatableCohortItems(allItems, selectedSet, scopeSingleSelectionToRoot);
        if (targets.Count < 2)
        {
            return new CohortConsolidationResult
            {
                EligibleItemCount = targets.Count,
                SummaryMessage = "Select at least 2 items with proposed folders in the same root folder to consolidate."
            };
        }

        var fallbackProfile = GetActiveProfile();
        int totalEligible = 0;
        int totalUpdated = 0;
        int totalFoldersBefore = 0;
        int totalFoldersAfter = 0;

        var byRoot = targets
            .GroupBy(q => AutofilerDatabase.NormalizePath(q.RootPath), StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var rootGroup in byRoot)
        {
            ct.ThrowIfCancellationRequested();
            var groupItems = rootGroup.ToList();
            if (groupItems.Count < 2)
                continue;

            var primaryItem = groupItems.FirstOrDefault(i => i.HasProfileOverrides)
                ?? groupItems.FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.ProfileId))
                ?? groupItems[0];
            var profile = ResolveProfileForQueueItem(primaryItem, fallbackProfile);

            // Ensure new folder suggestions are allowed when user explicitly asks to consolidate proposed folders
            var effectiveProfile = profile.AllowNewFolderSuggestions
                ? profile
                : CloneWithNewFoldersEnabled(profile);

            var subResult = await ConsolidateCohortForRootInternalAsync(
                rootGroup.Key,
                effectiveProfile,
                groupItems.Select(g => g.Id).ToHashSet(StringComparer.Ordinal),
                aggressiveManualMerge: true,
                allowReassignAcceptedSelection: explicitMultiSelect,
                ct);

            totalEligible += subResult.EligibleItemCount;
            totalUpdated += subResult.UpdatedItemCount;
            totalFoldersBefore += subResult.DistinctProposedFoldersBefore;
            totalFoldersAfter += subResult.DistinctProposedFoldersAfter;
        }

        string summary;
        if (totalEligible < 2)
        {
            summary = "Not enough eligible proposed-folder items to consolidate.";
        }
        else if (totalFoldersBefore > totalFoldersAfter && totalFoldersAfter > 0)
        {
            summary = $"Consolidated proposed folders from {totalFoldersBefore} down to {totalFoldersAfter} across {totalEligible} files.";
        }
        else if (totalUpdated > 0)
        {
            summary = $"Refined cohort folder proposals ({totalFoldersAfter} proposed folder(s) across {totalEligible} files).";
        }
        else
        {
            summary = $"Proposed folders are already consolidated ({totalFoldersAfter} folder(s) across {totalEligible} files).";
        }

        return new CohortConsolidationResult
        {
            EligibleItemCount = totalEligible,
            UpdatedItemCount = totalUpdated,
            DistinctProposedFoldersBefore = totalFoldersBefore,
            DistinctProposedFoldersAfter = totalFoldersAfter,
            SummaryMessage = summary
        };
    }

    private static FilingProfile CloneWithNewFoldersEnabled(FilingProfile source)
    {
        var copy = source.Clone();
        copy.AllowNewFolderSuggestions = true;
        if (copy.NewFolderGroupingMode == NewFolderGroupingMode.Individual)
            copy.NewFolderGroupingMode = NewFolderGroupingMode.Consolidated;
        return copy;
    }

    public int AcceptProposedNewFoldersBulk(IEnumerable<string> queueItemIds)
    {
        var ids = new HashSet<string>(queueItemIds);
        var items = _db.GetQueueItems().Where(q => ids.Contains(q.Id)).ToList();
        int updated = 0;

        foreach (var item in items)
        {
            var targetPath = GetPendingProposedNewFolderTargetPath(item);
            if (string.IsNullOrWhiteSpace(targetPath))
                continue;

            item.IsKeepInPlace = false;
            item.PlannedDestinationFolder = targetPath;
            item.IsManualDestinationSelection = true;
            item.IsProposedNewFolderSelected = true;
            item.IsProposedNewFolderAccepted = true;
            if (!ShouldPreserveMissingFileError(item))
                item.AnalysisError = null;
            item.RecalculateStatus();
            _db.SaveQueueItem(item);
            updated++;
        }

        if (updated > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public int SetKeepInPlaceBulk(IEnumerable<string> queueItemIds)
    {
        var ids = new HashSet<string>(queueItemIds);
        var items = _db.GetQueueItems().Where(q => ids.Contains(q.Id)).ToList();

        foreach (var item in items)
        {
            item.IsKeepInPlace = true;
            item.IsManualDestinationSelection = true;
            item.IsProposedNewFolderSelected = false;
            item.IsProposedNewFolderAccepted = false;
            item.PlannedDestinationFolder = item.CurrentFolderPath;
            item.PlannedFileName = item.OriginalFileName;
            if (!ShouldPreserveMissingFileError(item))
                item.AnalysisError = null;
            item.RecalculateStatus();
            _db.SaveQueueItem(item);
        }

        if (items.Count > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return items.Count;
    }

    public int KeepOriginalFilenameBulk(IEnumerable<string> queueItemIds)
    {
        var ids = new HashSet<string>(queueItemIds);
        var items = _db.GetQueueItems().Where(q => ids.Contains(q.Id)).ToList();

        foreach (var item in items)
        {
            item.PlannedFileName = item.OriginalFileName;
            if (item.HasAutoFileConflictError)
                item.AnalysisError = null;
            item.RecalculateStatus();
            _db.SaveQueueItem(item);
        }

        if (items.Count > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return items.Count;
    }

    public int ApplyTopSuggestedFilenameBulk(IEnumerable<string> queueItemIds)
    {
        var ids = new HashSet<string>(queueItemIds);
        var items = _db.GetQueueItems().Where(q => ids.Contains(q.Id)).ToList();
        int updated = 0;

        foreach (var item in items)
        {
            var topName = item.FilenameCandidates.FirstOrDefault()?.SuggestedName;
            if (string.IsNullOrWhiteSpace(topName))
                continue;

            var sanitized = FilenameSanitizer.SanitizeSuggestedFileName(topName, item.OriginalFileName);
            item.PlannedFileName = sanitized;
            if (item.HasAutoFileConflictError)
                item.AnalysisError = null;
            item.RecalculateStatus();
            _db.SaveQueueItem(item);
            updated++;
        }

        if (updated > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public int ApplyBatchRenameBulk(
        IEnumerable<string> queueItemIds,
        string? prefix,
        string? suffix,
        string? findText,
        string? replaceText,
        bool caseSensitive = false,
        bool useOriginalNameAsBase = false)
    {
        var ids = new HashSet<string>(queueItemIds);
        var items = _db.GetQueueItems().Where(q => ids.Contains(q.Id)).ToList();
        int updated = 0;

        foreach (var item in items)
        {
            var nextName = FilenameSanitizer.ApplyBatchRename(
                item.PlannedFileName,
                item.OriginalFileName,
                prefix,
                suffix,
                findText,
                replaceText,
                caseSensitive,
                useOriginalNameAsBase);

            if (string.Equals(nextName, item.PlannedFileName, StringComparison.Ordinal))
                continue;

            item.PlannedFileName = nextName;
            if (item.HasAutoFileConflictError)
                item.AnalysisError = null;
            item.RecalculateStatus();
            _db.SaveQueueItem(item);
            updated++;
        }

        if (updated > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public int SetDeferredBulk(IEnumerable<string> queueItemIds, bool toggle)
    {
        var ids = new HashSet<string>(queueItemIds);
        var items = _db.GetQueueItems().Where(q => ids.Contains(q.Id)).ToList();

        foreach (var item in items)
        {
            item.IsDeferred = toggle ? !item.IsDeferred : true;
            item.RecalculateStatus();
            _db.SaveQueueItem(item);
        }

        if (items.Count > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return items.Count;
    }

    public int SetDeferredStateBulk(IEnumerable<string> queueItemIds, bool deferred)
    {
        var ids = new HashSet<string>(queueItemIds);
        var items = _db.GetQueueItems().Where(q => ids.Contains(q.Id)).ToList();
        int changed = 0;

        foreach (var item in items)
        {
            if (item.Status is QueueItemStatus.Analyzing or QueueItemStatus.Filed)
                continue;
            if (item.IsDeferred == deferred)
                continue;

            item.IsDeferred = deferred;
            item.RecalculateStatus();
            _db.SaveQueueItem(item);
            changed++;
        }

        if (changed > 0)
            QueueChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public static List<CommonDestinationOption> FindCommonDestinationCandidates(
        IEnumerable<QueueItem> items,
        int maxResults = 8)
    {
        var list = items.ToList();
        if (list.Count == 0 || maxResults <= 0)
            return new List<CommonDestinationOption>();

        var buckets = new Dictionary<string, (string FolderPath, string RelativePath, int Count, double ScoreSum, bool IsProposed)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var item in list)
        {
            var seenForItem = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cand in item.DestinationCandidates)
            {
                if (string.IsNullOrWhiteSpace(cand.FolderPath))
                    continue;

                var norm = AutofilerDatabase.NormalizePath(cand.FolderPath);
                if (!seenForItem.Add(norm))
                    continue;

                var rel = string.IsNullOrWhiteSpace(cand.RelativePath) ? norm : cand.RelativePath;
                if (buckets.TryGetValue(norm, out var existing))
                {
                    buckets[norm] = (
                        existing.FolderPath,
                        existing.RelativePath,
                        existing.Count + 1,
                        existing.ScoreSum + cand.Score,
                        existing.IsProposed && cand.IsProposedNewFolder);
                }
                else
                {
                    buckets[norm] = (norm, rel, 1, cand.Score, cand.IsProposedNewFolder);
                }
            }
        }

        return buckets.Values
            .OrderByDescending(b => b.Count)
            .ThenByDescending(b => b.ScoreSum / b.Count)
            .ThenBy(b => b.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .Select(b => new CommonDestinationOption
            {
                FolderPath = b.FolderPath,
                RelativePath = b.RelativePath,
                MatchCount = b.Count,
                TotalSelectedCount = list.Count,
                AverageScore = b.ScoreSum / b.Count,
                IsProposedNewFolder = b.IsProposed
            })
            .ToList();
    }

    // --- Reprocessing (Queue & History) ---

    public async Task<List<QueueItem>> ReprocessQueueItemsAsync(
        IEnumerable<string> queueItemIds,
        FilingProfile activeProfile,
        bool preserveManualDestination = true,
        CancellationToken ct = default)
    {
        var ids = queueItemIds.Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
            return new List<QueueItem>();

        foreach (var id in ids)
            CancelItemAnalysis(id);

        var staged = new List<StagedAnalysisEntry>(ids.Count);
        lock (_enqueueGate)
        {
            foreach (var id in ids)
            {
                var item = _db.GetQueueItem(id);
                if (item is null)
                    continue;

                item.ProfileId = activeProfile.Id;
                item.ProfileOverride = ComputeProfileOverrideSnapshot(activeProfile);
                if (!preserveManualDestination)
                {
                    item.IsKeepInPlace = false;
                    item.IsManualDestinationSelection = false;
                    item.IsProposedNewFolderSelected = false;
                    item.IsProposedNewFolderAccepted = false;
                    item.PlannedDestinationFolder = null;
                    item.PlannedFileName = item.OriginalFileName;
                }

                item.Status = QueueItemStatus.Analyzing;
                item.StatusMessage = QueuedStatusMessage;
                item.AnalysisError = null;
                _db.SaveQueueItem(item);

                bool keepManual = preserveManualDestination && (item.IsManualDestinationSelection || item.IsKeepInPlace);
                staged.Add(new StagedAnalysisEntry(item, activeProfile, keepManual));
            }
        }

        if (staged.Count > 0)
            RaiseQueueChanged();

        return await AnalyzeStagedEntriesAsync(staged, ct);
    }

    public async Task<List<QueueItem>> ReprocessHistoryEntriesAsync(
        IEnumerable<string> historyEntryIds,
        FilingProfile activeProfile,
        CancellationToken ct = default)
    {
        var staged = new List<StagedAnalysisEntry>();
        foreach (var id in historyEntryIds)
        {
            ct.ThrowIfCancellationRequested();
            var entry = _db.GetHistoryEntry(id);
            if (entry is null)
                continue;

            staged.Add(StageFileForAnalysis(
                entry.CurrentFullPath,
                entry.RootPath,
                activeProfile,
                QueueItemSource.ReprocessFromHistory,
                sessionId: null,
                monitoredFolderId: entry.MonitoredFolderId,
                historyEntryId: entry.Id));
        }

        if (staged.Count > 0)
            RaiseQueueChanged();

        return await AnalyzeStagedEntriesAsync(staged, ct);
    }

    /// <summary>
    /// Resumes analysis for any queue items that remained in Analyzing status from an interrupted session.
    /// </summary>
    public async Task<List<QueueItem>> ResumeIncompleteQueueItemsAsync(CancellationToken ct = default)
    {
        var incomplete = _db.GetQueueItems()
            .Where(q => q.Status == QueueItemStatus.Analyzing)
            .ToList();
        if (incomplete.Count == 0)
            return new List<QueueItem>();

        var fallbackProfile = GetActiveProfile();
        var staged = incomplete.Select(item =>
        {
            var profile = ResolveProfileForQueueItem(item, fallbackProfile);
            bool preserveManual = item.IsManualDestinationSelection || item.IsKeepInPlace;
            return new StagedAnalysisEntry(item, profile, preserveManual);
        }).ToList();

        return await AnalyzeStagedEntriesAsync(staged, ct);
    }

    // --- Explicit Filing, Corrections & Undo ---

    public FilingOutcome FileSingleItem(string queueItemId)
    {
        var item = GetQueueItem(queueItemId);
        if (item is null)
            return new FilingOutcome { QueueItemId = queueItemId, Succeeded = false, Message = "Queue item not found." };

        var outcome = _execution.FileSingleItem(item);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        if (outcome.Succeeded)
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        return outcome;
    }

    public BatchFilingResult FileReadyItems(IEnumerable<string>? onlyIds = null)
    {
        var all = _db.GetQueueItems();
        if (onlyIds is not null)
        {
            var filter = new HashSet<string>(onlyIds);
            all = all.Where(q => filter.Contains(q.Id)).ToList();
        }

        var ready = all.Where(q => q.IsReadyToFile).ToList();
        var result = _execution.FileItems(ready);

        QueueChanged?.Invoke(this, EventArgs.Empty);
        if (result.SucceededCount > 0)
            HistoryChanged?.Invoke(this, EventArgs.Empty);

        return result;
    }

    public FilingOutcome MoveHistoryItem(string historyEntryId, string newDestinationFolder, string? newFileName = null)
    {
        var entry = _db.GetHistoryEntry(historyEntryId);
        if (entry is null)
            return new FilingOutcome { Succeeded = false, Message = "History entry not found." };

        var outcome = _execution.MoveHistoryItem(entry, newDestinationFolder, newFileName);
        if (outcome.Succeeded)
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        return outcome;
    }

    public UndoPreview PreviewUndo(string historyEntryId)
    {
        var entry = _db.GetHistoryEntry(historyEntryId);
        if (entry is null)
            return new UndoPreview { HistoryEntryId = historyEntryId, CanUndo = false, ReasonIfCannotUndo = "History entry not found." };

        return _execution.PreviewUndo(entry);
    }

    public List<UndoPreview> PreviewUndoBatch(IEnumerable<string> historyEntryIds)
    {
        var previews = new List<UndoPreview>();
        foreach (var id in historyEntryIds)
        {
            previews.Add(PreviewUndo(id));
        }
        return previews;
    }

    public FilingOutcome UndoHistoryEntry(string historyEntryId)
    {
        var entry = _db.GetHistoryEntry(historyEntryId);
        if (entry is null)
            return new FilingOutcome { Succeeded = false, Message = "History entry not found." };

        var outcome = _execution.UndoLastMove(entry);
        if (outcome.Succeeded)
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        return outcome;
    }

    public BatchFilingResult UndoHistoryEntries(IEnumerable<string> historyEntryIds)
    {
        var entries = new List<HistoryEntry>();
        foreach (var id in historyEntryIds)
        {
            var entry = _db.GetHistoryEntry(id);
            if (entry is not null)
                entries.Add(entry);
        }

        var result = _execution.UndoBatch(entries);
        if (result.SucceededCount > 0)
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    // --- Helpers ---

    public List<QueueItem> GetQueueItems() => _db.GetQueueItems();
    public QueueItem? GetQueueItem(string id) => _db.GetQueueItem(id);
    public List<HistoryEntry> GetHistoryEntries() => _db.GetHistoryEntries();
    public List<MonitoredFolder> GetMonitoredFolders() => _db.GetMonitoredFolders();

    public static bool IsActivelyAnalyzing(QueueItem item)
        => item.Status == QueueItemStatus.Analyzing &&
           !string.Equals(item.StatusMessage, QueuedStatusMessage, StringComparison.Ordinal);

    private void RaiseQueueChanged()
        => QueueChanged?.Invoke(this, EventArgs.Empty);

    private void RaiseAnalysisProgress(string fileName, int currentIndex, int totalCount, bool isCompleted)
        => AnalysisProgressChanged?.Invoke(this, new AnalysisProgressEventArgs(fileName, currentIndex, totalCount, isCompleted));

    private void CancelItemAnalysis(string queueItemId)
    {
        if (string.IsNullOrWhiteSpace(queueItemId))
            return;
        if (_activeItemAnalysisCts.TryRemove(queueItemId, out var cts))
        {
            try { cts.Cancel(); } catch { }
        }
    }

    private void CancelAllItemAnalyses()
    {
        foreach (var key in _activeItemAnalysisCts.Keys.ToList())
            CancelItemAnalysis(key);
    }

    private sealed record StagedAnalysisEntry(QueueItem Item, FilingProfile Profile, bool PreserveManual);

    private StagedAnalysisEntry StageFileForAnalysis(
        string filePath,
        string rootPath,
        FilingProfile profile,
        QueueItemSource sourceType,
        string? sessionId,
        string? monitoredFolderId,
        string? historyEntryId)
    {
        var normPath = AutofilerDatabase.NormalizePath(filePath);
        var normRoot = AutofilerDatabase.NormalizePath(rootPath);

        lock (_enqueueGate)
        {
            var existing = _db.GetQueueItemByPath(normPath);
            if (existing is not null)
                CancelItemAnalysis(existing.Id);

            var overrideSnapshot = ComputeProfileOverrideSnapshot(profile);
            QueueItem item;
            bool preserveManual = false;
            if (existing is not null)
            {
                item = existing;
                item.ProfileId = profile.Id;
                item.ProfileOverride = overrideSnapshot;
                if (!string.IsNullOrWhiteSpace(historyEntryId))
                    item.HistoryEntryId = historyEntryId;
                preserveManual = item.IsManualDestinationSelection || item.IsKeepInPlace;
                item.Status = QueueItemStatus.Analyzing;
                item.StatusMessage = QueuedStatusMessage;
                item.AnalysisError = null;
            }
            else
            {
                item = new QueueItem
                {
                    SourceType = sourceType,
                    SessionId = sessionId,
                    MonitoredFolderId = monitoredFolderId,
                    HistoryEntryId = historyEntryId,
                    RootPath = normRoot,
                    ProfileId = profile.Id,
                    ProfileOverride = overrideSnapshot,
                    CurrentFullPath = normPath,
                    CurrentFolderPath = Path.GetDirectoryName(normPath) ?? string.Empty,
                    OriginalFileName = Path.GetFileName(normPath),
                    PlannedFileName = Path.GetFileName(normPath),
                    Status = QueueItemStatus.Analyzing,
                    StatusMessage = QueuedStatusMessage
                };
            }

            _db.SaveQueueItem(item);
            return new StagedAnalysisEntry(item, profile, preserveManual);
        }
    }

    private async Task<List<QueueItem>> AnalyzeStagedEntriesAsync(
        IReadOnlyList<StagedAnalysisEntry> staged,
        CancellationToken ct)
    {
        var results = new List<QueueItem>(staged.Count);
        for (int i = 0; i < staged.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = staged[i];
            var analyzed = await AnalyzeStagedItemAsync(
                entry.Item.Id,
                entry.Profile,
                entry.PreserveManual,
                currentIndex: i + 1,
                totalCount: staged.Count,
                batchStaged: staged,
                ct: ct);
            if (analyzed is not null)
                results.Add(analyzed);
        }

        if (results.Count >= 2 && !ct.IsCancellationRequested)
        {
            await TryAutoConsolidateBatchCohortsAsync(staged, results, ct);
            lock (_enqueueGate)
            {
                for (int i = 0; i < results.Count; i++)
                {
                    var refreshed = _db.GetQueueItem(results[i].Id);
                    if (refreshed is not null)
                        results[i] = refreshed;
                }
            }
        }

        return results;
    }

    private async Task<QueueItem?> AnalyzeStagedItemAsync(
        string queueItemId,
        FilingProfile fallbackProfile,
        bool preserveManual,
        int currentIndex,
        int totalCount,
        IReadOnlyList<StagedAnalysisEntry>? batchStaged = null,
        CancellationToken ct = default)
    {
        await _analysisLock.WaitAsync(ct);
        CancellationTokenSource? linkedCts = null;
        try
        {
            if (_disposed)
                return null;

            QueueItem? working;
            lock (_enqueueGate)
            {
                working = _db.GetQueueItem(queueItemId);
                if (working is null)
                    return null;

                // Already finished by an overlapping request or already filed/resolved while waiting
                if (working.Status != QueueItemStatus.Analyzing)
                    return working;

                working.StatusMessage = ActiveAnalyzingStatusMessage;
                _db.SaveQueueItem(working);
            }

            // Preserve the exact staged profile (including any one-time, reprocess, active, or monitored-folder overrides)
            var effectiveProfile = fallbackProfile;
            bool effectivePreserveManual = preserveManual || working.IsManualDestinationSelection || working.IsKeepInPlace;
            var batchContext = BuildBatchAnalysisContext(working, effectiveProfile, batchStaged);

            // Snapshot user-editable fields right before analysis starts so concurrent UI decisions survive
            var prePlannedFileName = working.PlannedFileName;
            bool preIsDeferred = working.IsDeferred;
            bool preManualSelection = working.IsManualDestinationSelection;
            bool preKeepInPlace = working.IsKeepInPlace;
            var prePlannedDest = working.PlannedDestinationFolder;
            bool preProposedSelected = working.IsProposedNewFolderSelected;
            bool preProposedAccepted = working.IsProposedNewFolderAccepted;

            RaiseQueueChanged();
            RaiseAnalysisProgress(working.OriginalFileName, currentIndex, totalCount, isCompleted: false);

            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _activeItemAnalysisCts[queueItemId] = linkedCts;
            var itemToken = linkedCts.Token;

            try
            {
                await Task.Run(
                    () => _analysis.AnalyzeItemAsync(
                        working,
                        effectiveProfile,
                        preserveManualDestination: effectivePreserveManual,
                        batchContext: batchContext,
                        ct: itemToken),
                    itemToken);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Item-level cancellation (removed, cleared, or superseded by a newer reprocess)
                return _db.GetQueueItem(queueItemId);
            }

            QueueItem? saved;
            lock (_enqueueGate)
            {
                var latestInDb = _db.GetQueueItem(queueItemId);
                if (latestInDb is null)
                    return null;

                if (latestInDb.Status == QueueItemStatus.Filed)
                    return latestInDb;

                // Merge any manual decisions the user made while analysis was running
                bool userChangedDestWhileAnalyzing =
                    (latestInDb.IsManualDestinationSelection || latestInDb.IsKeepInPlace) &&
                    (latestInDb.IsManualDestinationSelection != preManualSelection ||
                     latestInDb.IsKeepInPlace != preKeepInPlace ||
                     !string.Equals(latestInDb.PlannedDestinationFolder, prePlannedDest, StringComparison.OrdinalIgnoreCase) ||
                     latestInDb.IsProposedNewFolderAccepted != preProposedAccepted);

                if (userChangedDestWhileAnalyzing)
                {
                    working.IsKeepInPlace = latestInDb.IsKeepInPlace;
                    working.PlannedDestinationFolder = latestInDb.PlannedDestinationFolder;
                    working.IsManualDestinationSelection = latestInDb.IsManualDestinationSelection;
                    working.IsProposedNewFolderSelected = latestInDb.IsProposedNewFolderSelected;
                    working.IsProposedNewFolderAccepted = latestInDb.IsProposedNewFolderAccepted;
                    if (!ShouldPreserveMissingFileError(working))
                        working.AnalysisError = null;
                }

                bool userChangedFilenameWhileAnalyzing =
                    !string.Equals(latestInDb.PlannedFileName, prePlannedFileName, StringComparison.Ordinal);
                if (userChangedFilenameWhileAnalyzing)
                {
                    working.PlannedFileName = latestInDb.PlannedFileName;
                }

                if (latestInDb.IsDeferred != preIsDeferred)
                {
                    working.IsDeferred = latestInDb.IsDeferred;
                }

                if (working.Status != QueueItemStatus.Error || userChangedDestWhileAnalyzing || working.IsDeferred)
                {
                    if (working.Status == QueueItemStatus.Analyzing)
                        working.Status = QueueItemStatus.NeedsDecision;
                    working.RecalculateStatus();
                }

                _db.SaveQueueItem(working);
                saved = working;
            }

            RaiseQueueChanged();
            RaiseAnalysisProgress(saved.OriginalFileName, currentIndex, totalCount, isCompleted: currentIndex >= totalCount);
            return saved;
        }
        finally
        {
            if (linkedCts is not null)
            {
                _activeItemAnalysisCts.TryRemove(new KeyValuePair<string, CancellationTokenSource>(queueItemId, linkedCts));
                linkedCts.Dispose();
            }
            if (!_disposed)
            {
                try { _analysisLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private BatchAnalysisContext? BuildBatchAnalysisContext(
        QueueItem working,
        FilingProfile profile,
        IReadOnlyList<StagedAnalysisEntry>? batchStaged)
    {
        if (!profile.AllowNewFolderSuggestions ||
            profile.NewFolderGroupingMode == NewFolderGroupingMode.Individual ||
            string.IsNullOrWhiteSpace(working.RootPath))
        {
            return null;
        }

        var normRoot = AutofilerDatabase.NormalizePath(working.RootPath);
        List<QueueItem> sameRootQueue;
        lock (_enqueueGate)
        {
            sameRootQueue = _db.GetQueueItems()
                .Where(q => !string.Equals(q.Id, working.Id, StringComparison.Ordinal) &&
                            q.Status != QueueItemStatus.Filed &&
                            string.Equals(AutofilerDatabase.NormalizePath(q.RootPath), normRoot, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var pendingFolders = BuildPendingProposedFolders(normRoot, sameRootQueue, excludeItemIds: null);
        var siblings = new List<BatchSiblingSnapshot>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AutofilerDatabase.NormalizePath(working.CurrentFullPath)
        };

        foreach (var q in sameRootQueue)
        {
            var normFile = AutofilerDatabase.NormalizePath(q.CurrentFullPath);
            if (!seenPaths.Add(normFile))
                continue;

            siblings.Add(new BatchSiblingSnapshot
            {
                FileName = q.OriginalFileName,
                Extension = Path.GetExtension(q.OriginalFileName),
                UnderstandingSummary = q.FileUnderstandingSummary
            });
        }

        if (batchStaged is not null)
        {
            foreach (var s in batchStaged)
            {
                if (string.Equals(s.Item.Id, working.Id, StringComparison.Ordinal))
                    continue;
                if (!string.Equals(AutofilerDatabase.NormalizePath(s.Item.RootPath), normRoot, StringComparison.OrdinalIgnoreCase))
                    continue;

                var normFile = AutofilerDatabase.NormalizePath(s.Item.CurrentFullPath);
                if (!seenPaths.Add(normFile))
                    continue;

                siblings.Add(new BatchSiblingSnapshot
                {
                    FileName = s.Item.OriginalFileName,
                    Extension = Path.GetExtension(s.Item.OriginalFileName)
                });
            }
        }

        if (pendingFolders.Count == 0 && siblings.Count == 0)
            return null;

        return new BatchAnalysisContext
        {
            GroupingMode = profile.NewFolderGroupingMode,
            PendingProposedFolders = pendingFolders,
            SiblingFiles = siblings
        };
    }

    private static List<PendingProposedFolderSnapshot> BuildPendingProposedFolders(
        string normRoot,
        IEnumerable<QueueItem> sameRootItems,
        HashSet<string>? excludeItemIds,
        bool onlyUserAnchored = false)
    {
        var map = new Dictionary<string, PendingProposedFolderSnapshot>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in sameRootItems)
        {
            if (excludeItemIds is not null && excludeItemIds.Contains(q.Id))
                continue;
            if (q.IsKeepInPlace || q.IsDeferred || q.Status is QueueItemStatus.Analyzing or QueueItemStatus.Error or QueueItemStatus.Filed)
                continue;

            string? fullPath = null;
            string? relPath = null;
            bool isAnchored = false;

            if ((q.IsManualDestinationSelection || q.IsProposedNewFolderSelected) &&
                !string.IsNullOrWhiteSpace(q.PlannedDestinationFolder))
            {
                var normDest = AutofilerDatabase.NormalizePath(q.PlannedDestinationFolder);
                if (!Directory.Exists(normDest) && TryGetRelativeSubfolder(normRoot, normDest, out var subRel))
                {
                    fullPath = normDest;
                    relPath = subRel;
                    isAnchored = q.IsManualDestinationSelection || q.IsProposedNewFolderAccepted;
                }
            }
            else if (!onlyUserAnchored)
            {
                var topProposed = q.DestinationCandidates.FirstOrDefault(c => c.IsProposedNewFolder);
                if (topProposed is not null && !string.IsNullOrWhiteSpace(topProposed.FolderPath))
                {
                    var normDest = AutofilerDatabase.NormalizePath(topProposed.FolderPath);
                    if (!Directory.Exists(normDest) && TryGetRelativeSubfolder(normRoot, normDest, out var subRel))
                    {
                        fullPath = normDest;
                        relPath = subRel;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(relPath))
                continue;
            if (onlyUserAnchored && !isAnchored)
                continue;

            var compKey = FileAnalysisService.BuildFolderComparisonKey(relPath);
            if (string.IsNullOrEmpty(compKey))
                compKey = fullPath;

            if (map.TryGetValue(compKey, out var existing))
            {
                if (isAnchored && !existing.IsUserAnchored)
                {
                    existing.RelativePath = relPath;
                    existing.FullPath = fullPath;
                    existing.IsUserAnchored = true;
                }
                if (!existing.AssignedFileNames.Contains(q.OriginalFileName, StringComparer.OrdinalIgnoreCase))
                    existing.AssignedFileNames.Add(q.OriginalFileName);
            }
            else
            {
                map[compKey] = new PendingProposedFolderSnapshot
                {
                    RelativePath = relPath,
                    FullPath = fullPath,
                    IsUserAnchored = isAnchored,
                    AssignedFileNames = new List<string> { q.OriginalFileName }
                };
            }
        }

        return map.Values
            .OrderByDescending(p => p.IsUserAnchored)
            .ThenByDescending(p => p.AssignedFileNames.Count)
            .ThenBy(p => p.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool TryGetRelativeSubfolder(string normRoot, string normTarget, out string relativePath)
    {
        var prefix = normRoot + Path.DirectorySeparatorChar;
        if (normTarget.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && normTarget.Length > prefix.Length)
        {
            relativePath = normTarget[prefix.Length..];
            return true;
        }

        relativePath = string.Empty;
        return false;
    }

    private async Task TryAutoConsolidateBatchCohortsAsync(
        IReadOnlyList<StagedAnalysisEntry> staged,
        IReadOnlyList<QueueItem> analyzedResults,
        CancellationToken ct)
    {
        var groups = analyzedResults
            .Where(r => !string.IsNullOrWhiteSpace(r.RootPath))
            .GroupBy(r => (NormRoot: AutofilerDatabase.NormalizePath(r.RootPath), r.ProfileId))
            .ToList();

        var stagedProfileByItemId = staged
            .GroupBy(s => s.Item.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Profile, StringComparer.Ordinal);

        foreach (var grp in groups)
        {
            ct.ThrowIfCancellationRequested();
            var profile = grp
                .Select(r => stagedProfileByItemId.TryGetValue(r.Id, out var sp) ? sp : null)
                .FirstOrDefault(p => p is not null)
                ?? _db.GetProfile(grp.Key.ProfileId)
                ?? GetActiveProfile();

            if (!profile.AllowNewFolderSuggestions || profile.NewFolderGroupingMode == NewFolderGroupingMode.Individual)
                continue;

            List<QueueItem> eligibleInRoot;
            lock (_enqueueGate)
            {
                eligibleInRoot = _db.GetQueueItems()
                    .Where(q => string.Equals(AutofilerDatabase.NormalizePath(q.RootPath), grp.Key.NormRoot, StringComparison.OrdinalIgnoreCase) &&
                                IsEligibleForCohortConsolidation(q, explicitMultiSelect: false))
                    .ToList();
            }

            if (eligibleInRoot.Count < 2)
                continue;

            var distinctProposed = GetDistinctTopProposedFolders(eligibleInRoot);
            if (distinctProposed.Count < 2)
                continue;

            try
            {
                await ConsolidateCohortForRootInternalAsync(
                    grp.Key.NormRoot,
                    profile,
                    eligibleInRoot.Select(e => e.Id).ToHashSet(StringComparer.Ordinal),
                    aggressiveManualMerge: false,
                    allowReassignAcceptedSelection: false,
                    ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Non-fatal: per-file analysis results are already persisted and usable
            }
        }
    }

    private async Task<CohortConsolidationResult> ConsolidateCohortForRootInternalAsync(
        string normRoot,
        FilingProfile profile,
        HashSet<string> targetIds,
        bool aggressiveManualMerge,
        bool allowReassignAcceptedSelection,
        CancellationToken ct)
    {
        await _analysisLock.WaitAsync(ct);
        try
        {
            if (_disposed)
                return new CohortConsolidationResult();

            List<QueueItem> targetSnapshots;
            List<PendingProposedFolderSnapshot> anchoredFolders;
            var preState = new Dictionary<string, (string? PlannedDest, bool Manual, bool KeepInPlace, bool Accepted, bool Deferred)>(
                StringComparer.Ordinal);

            lock (_enqueueGate)
            {
                var sameRootAll = _db.GetQueueItems()
                    .Where(q => string.Equals(AutofilerDatabase.NormalizePath(q.RootPath), normRoot, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                targetSnapshots = sameRootAll
                    .Where(q => targetIds.Contains(q.Id) &&
                                IsEligibleForCohortConsolidation(q, explicitMultiSelect: allowReassignAcceptedSelection))
                    .ToList();

                if (targetSnapshots.Count < 2)
                {
                    return new CohortConsolidationResult
                    {
                        EligibleItemCount = targetSnapshots.Count
                    };
                }

                var snapshotIdSet = targetSnapshots.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
                anchoredFolders = BuildPendingProposedFolders(
                    normRoot,
                    sameRootAll,
                    excludeItemIds: snapshotIdSet,
                    onlyUserAnchored: true);

                foreach (var q in targetSnapshots)
                {
                    preState[q.Id] = (
                        q.PlannedDestinationFolder,
                        q.IsManualDestinationSelection,
                        q.IsKeepInPlace,
                        q.IsProposedNewFolderAccepted,
                        q.IsDeferred);
                }
            }

            int beforeFolders = GetDistinctTopProposedFolders(targetSnapshots).Count;
            RaiseAnalysisProgress($"Consolidating folders ({targetSnapshots.Count} files)...", 0, targetSnapshots.Count, isCompleted: false);

            var consolidatedMap = await Task.Run(
                () => _analysis.ConsolidateCohortItemsAsync(
                    profile,
                    normRoot,
                    targetSnapshots,
                    anchoredFolders,
                    aggressiveManualMerge,
                    ct),
                ct);

            int updatedCount = 0;
            var finalItemsForCount = new List<QueueItem>(targetSnapshots.Count);

            lock (_enqueueGate)
            {
                foreach (var snap in targetSnapshots)
                {
                    var latest = _db.GetQueueItem(snap.Id);
                    if (latest is null ||
                        latest.Status is QueueItemStatus.Filed or QueueItemStatus.Analyzing ||
                        latest.IsDeferred)
                    {
                        continue;
                    }

                    var pre = preState[snap.Id];
                    bool userModifiedConcurrently =
                        latest.IsKeepInPlace != pre.KeepInPlace ||
                        latest.IsDeferred != pre.Deferred ||
                        latest.IsManualDestinationSelection != pre.Manual ||
                        latest.IsProposedNewFolderAccepted != pre.Accepted ||
                        !string.Equals(latest.PlannedDestinationFolder, pre.PlannedDest, StringComparison.OrdinalIgnoreCase);

                    if (userModifiedConcurrently)
                    {
                        finalItemsForCount.Add(latest);
                        continue;
                    }

                    if (!consolidatedMap.TryGetValue(latest.Id, out var newCandidates) || newCandidates.Count == 0)
                    {
                        finalItemsForCount.Add(latest);
                        continue;
                    }

                    var oldTopPath = latest.PlannedDestinationFolder
                        ?? latest.DestinationCandidates.FirstOrDefault()?.FolderPath;

                    latest.DestinationCandidates = newCandidates;

                    if (pre.Accepted && allowReassignAcceptedSelection)
                    {
                        var newTop = newCandidates[0];
                        bool samePath = string.Equals(
                            AutofilerDatabase.NormalizePath(newTop.FolderPath),
                            AutofilerDatabase.NormalizePath(pre.PlannedDest ?? string.Empty),
                            StringComparison.OrdinalIgnoreCase);

                        if (samePath)
                        {
                            // Preserve accepted state when path did not change
                            latest.PlannedDestinationFolder = newTop.FolderPath;
                            latest.IsProposedNewFolderSelected = newTop.IsProposedNewFolder;
                            latest.IsProposedNewFolderAccepted = true;
                            latest.IsManualDestinationSelection = true;
                        }
                        else
                        {
                            // Path changed during explicit re-consolidation -> require explicit user approval for new folder name
                            latest.IsManualDestinationSelection = false;
                            latest.IsProposedNewFolderSelected = false;
                            latest.IsProposedNewFolderAccepted = false;
                            latest.PlannedDestinationFolder = null;
                            FileAnalysisService.ApplyAutomaticDestinationPreselection(latest, profile);
                        }
                    }
                    else if (!latest.IsManualDestinationSelection && !latest.IsKeepInPlace)
                    {
                        latest.IsProposedNewFolderSelected = false;
                        latest.IsProposedNewFolderAccepted = false;
                        latest.PlannedDestinationFolder = null;
                        FileAnalysisService.ApplyAutomaticDestinationPreselection(latest, profile);
                    }

                    latest.RecalculateStatus();
                    _db.SaveQueueItem(latest);
                    finalItemsForCount.Add(latest);

                    var newTopPath = latest.PlannedDestinationFolder
                        ?? latest.DestinationCandidates.FirstOrDefault()?.FolderPath;
                    if (!string.Equals(oldTopPath, newTopPath, StringComparison.OrdinalIgnoreCase))
                        updatedCount++;
                }

                // Refresh local references in analyzed batch results if callers inspect returned objects
                foreach (var snap in targetSnapshots)
                {
                    var latest = _db.GetQueueItem(snap.Id);
                    if (latest is not null)
                    {
                        snap.DestinationCandidates = latest.DestinationCandidates;
                        snap.PlannedDestinationFolder = latest.PlannedDestinationFolder;
                        snap.IsManualDestinationSelection = latest.IsManualDestinationSelection;
                        snap.IsProposedNewFolderSelected = latest.IsProposedNewFolderSelected;
                        snap.IsProposedNewFolderAccepted = latest.IsProposedNewFolderAccepted;
                        snap.Status = latest.Status;
                        snap.StatusMessage = latest.StatusMessage;
                    }
                }
            }

            int afterFolders = GetDistinctTopProposedFolders(finalItemsForCount).Count;
            RaiseQueueChanged();
            RaiseAnalysisProgress("Folder consolidation complete", targetSnapshots.Count, targetSnapshots.Count, isCompleted: true);

            return new CohortConsolidationResult
            {
                EligibleItemCount = finalItemsForCount.Count,
                UpdatedItemCount = updatedCount,
                DistinctProposedFoldersBefore = beforeFolders,
                DistinctProposedFoldersAfter = afterFolders
            };
        }
        finally
        {
            if (!_disposed)
            {
                try { _analysisLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private static HashSet<string> GetDistinctTopProposedFolders(IEnumerable<QueueItem> items)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.IsProposedNewFolderSelected && !string.IsNullOrWhiteSpace(item.PlannedDestinationFolder))
            {
                set.Add(AutofilerDatabase.NormalizePath(item.PlannedDestinationFolder));
                continue;
            }

            var topProposed = item.DestinationCandidates.FirstOrDefault(c => c.IsProposedNewFolder);
            if (topProposed is not null && !string.IsNullOrWhiteSpace(topProposed.FolderPath))
            {
                set.Add(AutofilerDatabase.NormalizePath(topProposed.FolderPath));
            }
        }
        return set;
    }

    public static (bool Eligible, double TopScore, string? SkipReason) EvaluateAutoFileEligibility(
        QueueItem item,
        MonitoredFolder folder,
        FilingProfile profile)
    {
        if (!folder.AutoFileEnabled)
            return (false, 0.0, "Auto-filing is disabled for this folder.");

        if (item.IsDeferred || item.IsManualDestinationSelection || item.IsKeepInPlace)
            return (false, 0.0, "Item has an existing manual or deferred state.");

        if (!string.IsNullOrWhiteSpace(item.AnalysisError))
            return (false, 0.0, item.AnalysisError);

        if (item.DestinationCandidates.Count == 0)
            return (false, 0.0, "No destination candidates were found.");

        var top = item.DestinationCandidates[0];
        if (!top.IsExistingFolder)
            return (false, top.Score, "Proposed new folders are never auto-created.");

        if (string.IsNullOrWhiteSpace(top.FolderPath) || !Directory.Exists(top.FolderPath))
            return (false, top.Score, "Top destination folder does not exist on disk.");

        var secondExisting = item.DestinationCandidates
            .Skip(1)
            .FirstOrDefault(c => c.IsExistingFolder);
        double margin = secondExisting is null ? 1.0 : top.Score - secondExisting.Score;
        if (margin < profile.ClearMatchMinMargin)
            return (false, top.Score, "Top match is too close to an alternative folder.");

        double minScore = Math.Clamp(folder.AutoFileMinScore, 0.50, 0.99);
        if (top.Score < minScore)
            return (false, top.Score, $"Top match ({top.ScorePercent}%) is below the {folder.AutoFileMinScorePercent}% auto-file threshold.");

        return (true, top.Score, null);
    }

    private async void OnMonitorFileArrived(object? sender, FileArrivedEventArgs e)
    {
        if (_disposed)
            return;

        StagedAnalysisEntry staged;
        try
        {
            var initialFolder = _db.GetMonitoredFolder(e.MonitoredFolder.Id);
            if (initialFolder is null || initialFolder.IsPaused)
                return;

            if (!File.Exists(e.FilePath))
                return;

            var initialProfile = ResolveProfileForMonitoredFolder(initialFolder);
            if (!initialProfile.IsFileEligible(e.FilePath, initialFolder.RootPath))
                return;

            // Stage immediately so newly arrived files show up in the queue right away even when multiple files arrive together
            staged = StageFileForAnalysis(
                e.FilePath,
                initialFolder.RootPath,
                initialProfile,
                QueueItemSource.Monitored,
                sessionId: null,
                monitoredFolderId: initialFolder.Id,
                historyEntryId: null);
            RaiseQueueChanged();
        }
        catch
        {
            return;
        }

        QueueItem? queuedItem;
        try
        {
            queuedItem = await AnalyzeStagedItemAsync(
                staged.Item.Id,
                staged.Profile,
                staged.PreserveManual,
                currentIndex: 1,
                totalCount: 1,
                ct: CancellationToken.None);
        }
        catch
        {
            return;
        }

        if (_disposed || queuedItem is null)
            return;

        await _arrivalLock.WaitAsync();
        try
        {
            // Reload latest state after analysis
            queuedItem = _db.GetQueueItem(queuedItem.Id);
            if (queuedItem is null)
                return;

            // If the file disappeared before or during analysis, don't leave an orphaned missing-file entry
            if (!File.Exists(e.FilePath))
            {
                lock (_enqueueGate)
                {
                    _db.DeleteQueueItem(queuedItem.Id);
                }
                RaiseQueueChanged();
                return;
            }

            var latestFolder = _db.GetMonitoredFolder(e.MonitoredFolder.Id);
            if (latestFolder is null || latestFolder.IsPaused)
                return;

            var profile = ResolveProfileForMonitoredFolder(latestFolder);

            if (latestFolder.AutoFileEnabled)
            {
                var (eligible, topScore, _) = EvaluateAutoFileEligibility(queuedItem, latestFolder, profile);
                if (eligible)
                {
                    var top = queuedItem.DestinationCandidates[0];
                    queuedItem.PlannedDestinationFolder = AutofilerDatabase.NormalizePath(top.FolderPath);
                    queuedItem.IsProposedNewFolderSelected = false;
                    queuedItem.IsProposedNewFolderAccepted = false;

                    if (!latestFolder.AutoFileRenameWithSuggestion)
                        queuedItem.PlannedFileName = queuedItem.OriginalFileName;

                    queuedItem.RecalculateStatus();

                    var outcome = _execution.FileSingleItem(
                        queuedItem,
                        batchId: null,
                        isAutoFiled: true,
                        autoFileScore: topScore);

                    if (outcome.Succeeded)
                    {
                        RaiseQueueChanged();
                        HistoryChanged?.Invoke(this, EventArgs.Empty);
                        MonitoredItemAutoFiled?.Invoke(
                            this,
                            new MonitoredItemAutoFiledEventArgs(latestFolder, outcome, topScore));
                        return;
                    }

                    if (outcome.IsSourceMissing)
                    {
                        lock (_enqueueGate)
                        {
                            _db.DeleteQueueItem(queuedItem.Id);
                        }
                        RaiseQueueChanged();
                        return;
                    }

                    queuedItem.AnalysisError = outcome.IsDestinationConflict
                        ? $"{QueueItem.AutoFileConflictPrefix} — a file already exists at {outcome.DestinationPath}. Rename the file or choose another destination to file."
                        : $"{QueueItem.AutoFileConflictPrefix} — {outcome.Message}";
                    queuedItem.Status = QueueItemStatus.Error;
                    queuedItem.StatusMessage = outcome.IsDestinationConflict
                        ? "Auto-file conflict — destination file already exists"
                        : "Auto-file failed — review in queue";
                    lock (_enqueueGate)
                    {
                        _db.SaveQueueItem(queuedItem);
                    }

                    RaiseQueueChanged();
                    MonitoredItemQueued?.Invoke(this, new MonitoredItemQueuedEventArgs(latestFolder, queuedItem));
                    return;
                }

                if (queuedItem.Status == QueueItemStatus.Ready)
                {
                    int topPercent = (int)Math.Round(Math.Clamp(topScore, 0.0, 1.0) * 100);
                    queuedItem.StatusMessage = $"Ready ({topPercent}% — below {latestFolder.AutoFileMinScorePercent}% auto-file threshold)";
                    lock (_enqueueGate)
                    {
                        _db.SaveQueueItem(queuedItem);
                    }
                    RaiseQueueChanged();
                }
            }

            MonitoredItemQueued?.Invoke(this, new MonitoredItemQueuedEventArgs(latestFolder, queuedItem));
        }
        catch
        {
            // Keep monitor loop resilient
        }
        finally
        {
            if (!_disposed)
            {
                try { _arrivalLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private async void OnMonitorFileRemoved(object? sender, FileRemovedEventArgs e)
    {
        if (_disposed)
            return;

        await _arrivalLock.WaitAsync();
        try
        {
            if (File.Exists(e.FilePath))
                return;

            var normPath = AutofilerDatabase.NormalizePath(e.FilePath);
            var matches = _db.GetQueueItems()
                .Where(q => string.Equals(AutofilerDatabase.NormalizePath(q.CurrentFullPath), normPath, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matches.Count == 0)
                return;

            foreach (var item in matches)
                CancelItemAnalysis(item.Id);

            lock (_enqueueGate)
            {
                foreach (var item in matches)
                    _db.DeleteQueueItem(item.Id);
            }

            RaiseQueueChanged();
        }
        catch
        {
            // Keep monitor loop resilient
        }
        finally
        {
            if (!_disposed)
            {
                try { _arrivalLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _monitor.FileArrived -= OnMonitorFileArrived;
        _monitor.FileRemoved -= OnMonitorFileRemoved;
        _monitor.Dispose();
        CancelAllItemAnalyses();
        _arrivalLock.Dispose();
        _analysisLock.Dispose();
    }
}
