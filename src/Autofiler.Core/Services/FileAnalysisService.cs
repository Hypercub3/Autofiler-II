using System.Text.RegularExpressions;
using Autofiler.Core.Models;
using Autofiler.Core.Storage;

namespace Autofiler.Core.Services;

public sealed class FileAnalysisService
{
    private readonly FileContentExtractor _extractor;
    private readonly DestinationScanner _scanner;
    private readonly IAiProviderClient _aiClient;
    private readonly LocalEvidenceEngine _localEngine;
    private readonly CredentialStore _credentials;
    private readonly Func<int> _getMaxCandidateFoldersForAi;

    public FileAnalysisService(
        FileContentExtractor extractor,
        DestinationScanner scanner,
        IAiProviderClient aiClient,
        LocalEvidenceEngine localEngine,
        CredentialStore credentials,
        Func<int>? getMaxCandidateFoldersForAi = null)
    {
        _extractor = extractor;
        _scanner = scanner;
        _aiClient = aiClient;
        _localEngine = localEngine;
        _credentials = credentials;
        _getMaxCandidateFoldersForAi = getMaxCandidateFoldersForAi ?? (() => AppSettings.DefaultMaxCandidateFoldersForAi);
    }

    private const int MaxCohortItemsPerChunk = 50;

    public async Task AnalyzeItemAsync(
        QueueItem item,
        FilingProfile profile,
        bool preserveManualDestination = false,
        BatchAnalysisContext? batchContext = null,
        CancellationToken ct = default)
    {
        var previousManualDest = preserveManualDestination && item.IsManualDestinationSelection
            ? item.PlannedDestinationFolder
            : null;
        var previousKeepInPlace = preserveManualDestination && item.IsKeepInPlace;
        var previousAcceptedNewFolder = preserveManualDestination && item.IsManualDestinationSelection && item.IsProposedNewFolderAccepted;
        var previousProposedSelected = preserveManualDestination && item.IsManualDestinationSelection && item.IsProposedNewFolderSelected;

        item.Status = QueueItemStatus.Analyzing;
        item.StatusMessage = "Analyzing...";
        item.AnalysisError = null;

        try
        {
            ct.ThrowIfCancellationRequested();

            var evidence = _extractor.Extract(item.CurrentFullPath, profile.AnalyzeFileContents);
            item.AvailableEvidenceSummary = evidence.BuildAvailableEvidenceSummary(
                profile.UseFilenamesInRanking,
                profile.UseMetadataInRanking,
                profile.AnalyzeFileContents);

            if (!File.Exists(item.CurrentFullPath))
            {
                item.AnalysisError = QueueItem.MissingFileErrorMessage;
                item.Status = QueueItemStatus.Error;
                item.StatusMessage = item.AnalysisError;
                return;
            }

            var candidateFolders = _scanner.DiscoverDestinationFolders(item.RootPath, profile);

            AiAnalysisResponse response;
            try
            {
                var apiKey = _credentials.GetApiKey(profile.AiProvider);
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    var aiCandidateFolders = ApplyAiFolderCap(candidateFolders);
                    response = await _aiClient.AnalyzeAsync(
                        profile.AiProvider,
                        apiKey,
                        profile.AiModel,
                        profile,
                        evidence,
                        item.RootPath,
                        aiCandidateFolders,
                        batchContext,
                        ct);
                }
                else
                {
                    response = _localEngine.Analyze(profile, evidence, item.RootPath, candidateFolders, batchContext);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (TaskCanceledException)
            {
                item.AnalysisError = $"Analysis timed out ({profile.AiProvider}/{profile.AiModel}). Choose a destination manually or retry.";
                FinalizeFailedAnalysisStatus(item, preserveManualDestination);
                return;
            }
            catch (Exception ex)
            {
                item.AnalysisError = $"Analysis failed ({profile.AiProvider}/{profile.AiModel}): {ex.Message}";
                FinalizeFailedAnalysisStatus(item, preserveManualDestination);
                return;
            }

            var understanding = response?.Understanding ?? string.Empty;
            var destinations = response?.Destinations ?? new List<AiDestinationResult>();
            var filenames = response?.Filenames ?? new List<AiFilenameResult>();

            // If content extraction failed, note it in understanding while still presenting any filename/metadata ranking
            item.FileUnderstandingSummary = string.IsNullOrWhiteSpace(evidence.ContentReadError)
                ? understanding
                : $"{understanding} (Note: {evidence.ContentReadError})";

            // Map destination candidates (with canonical snapping to existing & pending cohort folders)
            var normRoot = AutofilerDatabase.NormalizePath(item.RootPath);
            item.DestinationCandidates = MapDestinationCandidates(
                destinations,
                normRoot,
                profile,
                candidateFolders,
                batchContext?.PendingProposedFolders);

            // Map filename candidates
            if (profile.SuggestFilenames)
            {
                var mappedNames = filenames
                    .Where(f => f is not null && !string.IsNullOrWhiteSpace(f.SuggestedName))
                    .Select(f => new FilenameCandidate
                    {
                        SuggestedName = FilenameSanitizer.SanitizeSuggestedFileName(f.SuggestedName, item.OriginalFileName),
                        Score = Math.Clamp(f.Score, 0.0, 1.0),
                        Reason = string.IsNullOrWhiteSpace(f.Reason) ? "Suggested filename." : f.Reason
                    })
                    .DistinctBy(f => f.SuggestedName, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(f => f.Score)
                    .ToList();

                item.FilenameCandidates = mappedNames;
                if (!preserveManualDestination || string.IsNullOrWhiteSpace(item.PlannedFileName))
                {
                    item.PlannedFileName = mappedNames.Count > 0
                        ? mappedNames[0].SuggestedName
                        : item.OriginalFileName;
                }
            }
            else
            {
                item.FilenameCandidates = new List<FilenameCandidate>();
                item.PlannedFileName = item.OriginalFileName;
            }

            // Settle destination choice
            if (preserveManualDestination && (previousManualDest is not null || previousKeepInPlace))
            {
                // Preserve user's manual destination choice even if its rank changed!
                item.IsKeepInPlace = previousKeepInPlace;
                item.PlannedDestinationFolder = previousManualDest;
                item.IsManualDestinationSelection = previousManualDest is not null;
                item.IsProposedNewFolderSelected = previousProposedSelected;
                item.IsProposedNewFolderAccepted = previousAcceptedNewFolder;
            }
            else
            {
                item.IsKeepInPlace = false;
                item.IsManualDestinationSelection = false;
                item.IsProposedNewFolderSelected = false;
                item.IsProposedNewFolderAccepted = false;
                item.PlannedDestinationFolder = null;

                ApplyAutomaticDestinationPreselection(item, profile);
            }

            item.Status = QueueItemStatus.NeedsDecision; // RecalculateStatus will set Ready/NeedsDecision/Deferred
            item.RecalculateStatus();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            item.AnalysisError = $"Analysis failed ({profile.AiProvider}/{profile.AiModel}): {ex.Message}";
            FinalizeFailedAnalysisStatus(item, preserveManualDestination);
        }
    }

    private List<DestinationFolderSnapshot> ApplyAiFolderCap(List<DestinationFolderSnapshot> folders)
    {
        int limit = _getMaxCandidateFoldersForAi();
        if (limit <= 0 || limit == int.MaxValue || folders.Count <= limit)
            return folders;

        return folders.Take(limit).ToList();
    }

    private static void FinalizeFailedAnalysisStatus(QueueItem item, bool preserveManualDestination)
    {
        if (!preserveManualDestination || (!item.IsManualDestinationSelection && !item.IsKeepInPlace))
        {
            item.Status = QueueItemStatus.Error;
            item.StatusMessage = "Analysis failed — choose destination manually or retry";
        }
        else
        {
            item.Status = QueueItemStatus.NeedsDecision;
            item.RecalculateStatus();
        }
    }

    public async Task<Dictionary<string, List<DestinationCandidate>>> ConsolidateCohortItemsAsync(
        FilingProfile profile,
        string rootPath,
        IReadOnlyList<QueueItem> targetItems,
        IReadOnlyList<PendingProposedFolderSnapshot> anchoredNewFolders,
        bool aggressiveManualMerge,
        CancellationToken ct = default)
    {
        var updatedByItemId = new Dictionary<string, List<DestinationCandidate>>(StringComparer.Ordinal);
        if (!profile.AllowNewFolderSuggestions || targetItems.Count < 2)
            return updatedByItemId;

        var normRoot = AutofilerDatabase.NormalizePath(rootPath);
        var existingFolders = _scanner.DiscoverDestinationFolders(normRoot, profile);
        var aiExistingFolders = ApplyAiFolderCap(existingFolders);
        var runningAnchors = new List<PendingProposedFolderSnapshot>(anchoredNewFolders);
        var apiKey = _credentials.GetApiKey(profile.AiProvider);

        for (int offset = 0; offset < targetItems.Count; offset += MaxCohortItemsPerChunk)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = targetItems.Skip(offset).Take(MaxCohortItemsPerChunk).ToList();
            if (chunk.Count < 2 && offset == 0)
                break;

            var cohortInputs = new List<CohortConsolidationItem>(chunk.Count);
            for (int i = 0; i < chunk.Count; i++)
            {
                var q = chunk[i];
                cohortInputs.Add(new CohortConsolidationItem
                {
                    QueueItemId = q.Id,
                    FileIndex = i + 1,
                    OriginalFileName = q.OriginalFileName,
                    Extension = Path.GetExtension(q.OriginalFileName),
                    UnderstandingSummary = q.FileUnderstandingSummary,
                    CurrentCandidates = q.DestinationCandidates.ToList()
                });
            }

            AiCohortConsolidationResponse? response;
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                response = await _aiClient.ConsolidateCohortAsync(
                    profile.AiProvider,
                    apiKey,
                    profile.AiModel,
                    profile,
                    normRoot,
                    aiExistingFolders,
                    runningAnchors,
                    cohortInputs,
                    aggressiveManualMerge,
                    ct);
            }
            else
            {
                response = _localEngine.ConsolidateCohort(
                    profile,
                    normRoot,
                    existingFolders,
                    runningAnchors,
                    cohortInputs,
                    aggressiveManualMerge);
            }

            if (response is null || response.Assignments is null || response.Assignments.Count == 0)
                continue;

            // Register canonical palette from response.CohortFolders so assignments snap cleanly
            var paletteSnapshots = new List<PendingProposedFolderSnapshot>(runningAnchors);
            if (response.CohortFolders is not null)
            {
                foreach (var cf in response.CohortFolders)
                {
                    if (cf is null || string.IsNullOrWhiteSpace(cf.RelativePath))
                        continue;

                    var cleanRel = FilenameSanitizer.SanitizeProposedRelativeFolder(cf.RelativePath);
                    if (string.IsNullOrWhiteSpace(cleanRel))
                        continue;

                    var full = AutofilerDatabase.NormalizePath(Path.Combine(normRoot, cleanRel));
                    if (Directory.Exists(full))
                        continue;

                    if (!paletteSnapshots.Any(p => BuildFolderComparisonKey(p.RelativePath) == BuildFolderComparisonKey(cleanRel)))
                    {
                        paletteSnapshots.Add(new PendingProposedFolderSnapshot
                        {
                            RelativePath = cleanRel,
                            FullPath = full,
                            IsUserAnchored = false
                        });
                    }
                }
            }

            foreach (var assignment in response.Assignments)
            {
                if (assignment is null || assignment.Destinations is null || assignment.Destinations.Count == 0)
                    continue;

                QueueItem? matchedItem = null;
                if (assignment.FileIndex >= 1 && assignment.FileIndex <= chunk.Count)
                {
                    matchedItem = chunk[assignment.FileIndex - 1];
                }
                else if (!string.IsNullOrWhiteSpace(assignment.FileName))
                {
                    matchedItem = chunk.FirstOrDefault(q =>
                        string.Equals(q.OriginalFileName, assignment.FileName, StringComparison.OrdinalIgnoreCase) &&
                        !updatedByItemId.ContainsKey(q.Id));
                }

                if (matchedItem is null)
                    continue;

                var mapped = MapDestinationCandidates(
                    assignment.Destinations,
                    normRoot,
                    profile,
                    existingFolders,
                    paletteSnapshots);

                if (mapped.Count == 0)
                    continue;

                // Preserve plausible existing folder alternatives if the consolidation response omitted them
                foreach (var prevExisting in matchedItem.DestinationCandidates.Where(c => c.IsExistingFolder))
                {
                    if (!mapped.Any(m => string.Equals(m.FolderPath, prevExisting.FolderPath, StringComparison.OrdinalIgnoreCase)))
                    {
                        mapped.Add(new DestinationCandidate
                        {
                            FolderPath = prevExisting.FolderPath,
                            RelativePath = prevExisting.RelativePath,
                            Score = Math.Min(prevExisting.Score, Math.Max(0.10, mapped[^1].Score - 0.02)),
                            Reason = prevExisting.Reason,
                            IsProposedNewFolder = false
                        });
                    }
                }

                mapped = mapped
                    .OrderByDescending(c => c.Score)
                    .ToList();

                updatedByItemId[matchedItem.Id] = mapped;

                // Record top proposed folder in runningAnchors so subsequent chunks reuse it
                var topProposed = mapped.FirstOrDefault(c => c.IsProposedNewFolder);
                if (topProposed is not null)
                {
                    var existingAnchor = runningAnchors.FirstOrDefault(a =>
                        string.Equals(a.FullPath, topProposed.FolderPath, StringComparison.OrdinalIgnoreCase));
                    if (existingAnchor is null)
                    {
                        runningAnchors.Add(new PendingProposedFolderSnapshot
                        {
                            RelativePath = topProposed.RelativePath,
                            FullPath = topProposed.FolderPath,
                            IsUserAnchored = false,
                            AssignedFileNames = new List<string> { matchedItem.OriginalFileName }
                        });
                    }
                    else if (!existingAnchor.AssignedFileNames.Contains(matchedItem.OriginalFileName, StringComparer.OrdinalIgnoreCase))
                    {
                        existingAnchor.AssignedFileNames.Add(matchedItem.OriginalFileName);
                    }
                }
            }
        }

        return updatedByItemId;
    }

    public static void ApplyAutomaticDestinationPreselection(QueueItem item, FilingProfile profile)
    {
        if (item.DestinationCandidates.Count == 0)
            return;

        var top = item.DestinationCandidates[0];

        // Proposed new folders are NEVER auto-ready; they must be explicitly accepted by the user!
        if (top.IsProposedNewFolder)
        {
            item.PlannedDestinationFolder = top.FolderPath;
            item.IsProposedNewFolderSelected = true;
            item.IsProposedNewFolderAccepted = false;
            return;
        }

        var secondExisting = item.DestinationCandidates
            .Skip(1)
            .FirstOrDefault(c => c.IsExistingFolder);

        double margin = secondExisting is null ? 1.0 : top.Score - secondExisting.Score;

        bool isClearMatch = top.Score >= profile.ClearMatchMinScore && margin >= profile.ClearMatchMinMargin;

        if (isClearMatch)
        {
            item.PlannedDestinationFolder = top.FolderPath;
        }
        else
        {
            // Uncertain match -> leave pending and show plausible alternatives
            item.PlannedDestinationFolder = null;
        }
    }

    private static List<DestinationCandidate> MapDestinationCandidates(
        IEnumerable<AiDestinationResult> destinations,
        string normRoot,
        FilingProfile profile,
        IReadOnlyList<DestinationFolderSnapshot> existingFolders,
        IReadOnlyList<PendingProposedFolderSnapshot>? pendingProposedFolders)
    {
        var mapped = new List<DestinationCandidate>();

        foreach (var d in destinations)
        {
            if (d is null || string.IsNullOrWhiteSpace(d.RelativePath))
                continue;

            string rel;
            string fullPath;
            try
            {
                rel = d.IsProposedNewFolder
                    ? FilenameSanitizer.SanitizeProposedRelativeFolder(d.RelativePath)
                    : d.RelativePath.Replace('/', '\\').Trim('\\');

                if (string.IsNullOrWhiteSpace(rel))
                    continue;

                fullPath = Path.IsPathRooted(rel)
                    ? AutofilerDatabase.NormalizePath(rel)
                    : AutofilerDatabase.NormalizePath(Path.Combine(normRoot, rel));
            }
            catch
            {
                try
                {
                    rel = FilenameSanitizer.SanitizeProposedRelativeFolder(d.RelativePath);
                    fullPath = AutofilerDatabase.NormalizePath(Path.Combine(normRoot, rel));
                }
                catch
                {
                    continue;
                }
            }

            // 1. Exact or canonical match against existing disk folders
            var exactDisk = existingFolders.FirstOrDefault(f =>
                string.Equals(f.FullPath, fullPath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(f.RelativePath, rel, StringComparison.OrdinalIgnoreCase));
            if (exactDisk is not null)
            {
                rel = exactDisk.RelativePath;
                fullPath = exactDisk.FullPath;
            }

            bool exists = exactDisk is not null || Directory.Exists(fullPath);

            // 2. Canonical snap against pending proposed folders in the queue / cohort palette
            if (!exists && profile.NewFolderGroupingMode != NewFolderGroupingMode.Individual && pendingProposedFolders is { Count: > 0 })
            {
                var candKey = BuildFolderComparisonKey(rel);
                if (!string.IsNullOrEmpty(candKey))
                {
                    var matchedPending = pendingProposedFolders
                        .OrderByDescending(p => p.IsUserAnchored)
                        .ThenByDescending(p => p.AssignedFileNames.Count)
                        .FirstOrDefault(p =>
                            string.Equals(p.RelativePath, rel, StringComparison.OrdinalIgnoreCase) ||
                            BuildFolderComparisonKey(p.RelativePath) == candKey);

                    if (matchedPending is not null)
                    {
                        rel = matchedPending.RelativePath;
                        fullPath = matchedPending.FullPath;
                        exists = Directory.Exists(fullPath);
                    }
                }
            }

            bool isProposedNew = (d.IsProposedNewFolder || !exists) && !exists;
            if (isProposedNew && !profile.AllowNewFolderSuggestions)
                continue;

            mapped.Add(new DestinationCandidate
            {
                FolderPath = fullPath,
                RelativePath = rel,
                Score = Math.Clamp(d.Score, 0.0, 1.0),
                Reason = string.IsNullOrWhiteSpace(d.Reason) ? "Ranked by profile rules." : d.Reason,
                IsProposedNewFolder = isProposedNew
            });
        }

        return mapped
            .OrderByDescending(c => c.Score)
            .DistinctBy(c => c.FolderPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string BuildFolderComparisonKey(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return string.Empty;

        var segments = relativePath
            .Replace('/', '\\')
            .Split('\\', StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeFolderSegmentKey)
            .Where(s => !string.IsNullOrEmpty(s));

        return string.Join("\\", segments);
    }

    private static string NormalizeFolderSegmentKey(string segment)
    {
        var lower = segment.Trim().ToLowerInvariant();
        lower = lower.Replace("&", " and ").Replace("+", " and ");
        lower = Regex.Replace(lower, @"\.net\b", "dotnet");
        lower = Regex.Replace(lower, @"[^a-z0-9\s]", " ");

        var words = lower
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w is not ("the" or "a" or "an"))
            .Select(SingularizeComparisonToken)
            .ToList();

        // Keep "and" out of the comparison key so "Code Editors & IDEs", "Code Editors and IDEs", and "Code Editors IDEs" snap cleanly
        var withoutConj = words.Where(w => w != "and").ToList();
        return string.Join(" ", withoutConj.Count > 0 ? withoutConj : words);
    }

    private static string SingularizeComparisonToken(string word)
    {
        if (word.Length <= 3)
            return word == "ids" ? word : (word.EndsWith('s') && word is "ides" or "sdks" or "apis" or "clis" or "vms"
                ? word[..^1]
                : word);

        if (word is "ides" or "sdks" or "apis" or "clis" or "guis")
            return word[..^1];
        if (word.EndsWith("ies") && word.Length > 4)
            return word[..^3] + "y";
        if ((word.EndsWith("xes") || word.EndsWith("ches") || word.EndsWith("shes")) && word.Length > 4)
            return word[..^2];
        if (word.EndsWith('s') && !word.EndsWith("ss") && word is not ("windows" or "macos" or "nodejs" or "devops"))
            return word[..^1];
        return word;
    }
}
