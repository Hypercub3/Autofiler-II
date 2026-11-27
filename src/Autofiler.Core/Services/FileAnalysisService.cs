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

    public FileAnalysisService(
        FileContentExtractor extractor,
        DestinationScanner scanner,
        IAiProviderClient aiClient,
        LocalEvidenceEngine localEngine,
        CredentialStore credentials)
    {
        _extractor = extractor;
        _scanner = scanner;
        _aiClient = aiClient;
        _localEngine = localEngine;
        _credentials = credentials;
    }

    public async Task AnalyzeItemAsync(
        QueueItem item,
        FilingProfile profile,
        bool preserveManualDestination = false,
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
                    response = await _aiClient.AnalyzeAsync(
                        profile.AiProvider,
                        apiKey,
                        profile.AiModel,
                        profile,
                        evidence,
                        item.RootPath,
                        candidateFolders,
                        ct);
                }
                else
                {
                    response = _localEngine.Analyze(profile, evidence, item.RootPath, candidateFolders);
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

            // Map destination candidates
            var normRoot = AutofilerDatabase.NormalizePath(item.RootPath);
            var mappedDestinations = new List<DestinationCandidate>();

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
                    // Fall back to sanitized relative path if provider emitted illegal Windows path characters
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

                bool exists = Directory.Exists(fullPath);
                bool isProposedNew = d.IsProposedNewFolder && !exists;

                if (isProposedNew && !profile.AllowNewFolderSuggestions)
                    continue;

                mappedDestinations.Add(new DestinationCandidate
                {
                    FolderPath = fullPath,
                    RelativePath = rel,
                    Score = Math.Clamp(d.Score, 0.0, 1.0),
                    Reason = string.IsNullOrWhiteSpace(d.Reason) ? "Ranked by profile rules." : d.Reason,
                    IsProposedNewFolder = isProposedNew
                });
            }

            item.DestinationCandidates = mappedDestinations
                .OrderByDescending(c => c.Score)
                .ToList();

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

    private static void ApplyAutomaticDestinationPreselection(QueueItem item, FilingProfile profile)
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
}
