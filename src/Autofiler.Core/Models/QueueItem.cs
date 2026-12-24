namespace Autofiler.Core.Models;

public sealed class DestinationCandidate
{
    public string FolderPath { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public double Score { get; set; }
    public string Reason { get; set; } = string.Empty;
    public List<string> EvidenceHighlights { get; set; } = new();
    public bool IsProposedNewFolder { get; set; }
    public bool IsExistingFolder => !IsProposedNewFolder;

    public int ScorePercent => (int)Math.Round(Math.Clamp(Score, 0.0, 1.0) * 100);
}

public sealed class FilenameCandidate
{
    public string SuggestedName { get; set; } = string.Empty;
    public double Score { get; set; }
    public string Reason { get; set; } = string.Empty;
    public int ScorePercent => (int)Math.Round(Math.Clamp(Score, 0.0, 1.0) * 100);
}

public sealed class FileEvidence
{
    public string FullPath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public string ParentFolder { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ModifiedAt { get; set; }
    public string ExtractedText { get; set; } = string.Empty;
    public bool ContentExtractionAttempted { get; set; }
    public bool ContentExtractionSucceeded { get; set; }
    public string? ContentReadError { get; set; }

    public string BuildAvailableEvidenceSummary(bool useFilenames, bool useMetadata, bool useContents)
    {
        var parts = new List<string>();
        if (useFilenames)
            parts.Add($"Filename: {FileName}");
        if (useMetadata)
            parts.Add($"Metadata: {Extension} ({FileSizeBytes:N0} bytes, modified {ModifiedAt.LocalDateTime:yyyy-MM-dd})");
        if (useContents)
        {
            if (ContentExtractionSucceeded && !string.IsNullOrWhiteSpace(ExtractedText))
                parts.Add($"Content extracted ({ExtractedText.Length:N0} chars)");
            else if (!string.IsNullOrWhiteSpace(ContentReadError))
                parts.Add($"Content unavailable: {ContentReadError}");
            else
                parts.Add("No text content found");
        }
        else
        {
            parts.Add("Content analysis disabled by profile");
        }
        return string.Join(" | ", parts);
    }
}

public sealed class QueueItem
{
    public const string MissingFileErrorMessage = "File could not be found on disk.";
    public const string AutoFileConflictPrefix = "Auto-file skipped";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public QueueItemSource SourceType { get; set; } = QueueItemSource.OneTimeSession;
    public string? SessionId { get; set; }
    public string? MonitoredFolderId { get; set; }
    public string? HistoryEntryId { get; set; }
    public string RootPath { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public ProfileOverride? ProfileOverride { get; set; }
    public bool HasProfileOverrides => ProfileOverride?.HasOverrides == true;

    public string CurrentFullPath { get; set; } = string.Empty;
    public string CurrentFolderPath { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;

    public string? PlannedDestinationFolder { get; set; }
    public string PlannedFileName { get; set; } = string.Empty;

    public bool IsKeepInPlace { get; set; }
    public bool IsManualDestinationSelection { get; set; }
    public bool IsProposedNewFolderSelected { get; set; }
    public bool IsProposedNewFolderAccepted { get; set; }
    public bool IsDeferred { get; set; }

    public QueueItemStatus Status { get; set; } = QueueItemStatus.NeedsDecision;
    public string StatusMessage { get; set; } = string.Empty;
    public string? AnalysisError { get; set; }
    public string AvailableEvidenceSummary { get; set; } = string.Empty;
    public string FileUnderstandingSummary { get; set; } = string.Empty;

    public List<DestinationCandidate> DestinationCandidates { get; set; } = new();
    public List<FilenameCandidate> FilenameCandidates { get; set; } = new();

    public DateTimeOffset QueuedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool HasMissingFileError =>
        string.Equals(AnalysisError, MissingFileErrorMessage, StringComparison.Ordinal);

    public bool HasAutoFileConflictError =>
        !string.IsNullOrWhiteSpace(AnalysisError) &&
        AnalysisError.StartsWith(AutoFileConflictPrefix, StringComparison.Ordinal);

    public bool IsReadyToFile
    {
        get
        {
            if (IsDeferred || HasMissingFileError || Status is QueueItemStatus.Analyzing or QueueItemStatus.Error or QueueItemStatus.Filed)
                return false;

            if (IsKeepInPlace)
                return true;

            if (string.IsNullOrWhiteSpace(PlannedDestinationFolder))
                return false;

            if (IsProposedNewFolderSelected && !IsProposedNewFolderAccepted)
                return false;

            return true;
        }
    }

    public void RecalculateStatus()
    {
        if (Status == QueueItemStatus.Filed || Status == QueueItemStatus.Analyzing)
            return;

        if (HasMissingFileError)
        {
            Status = QueueItemStatus.Error;
            StatusMessage = MissingFileErrorMessage;
            return;
        }

        if (IsDeferred)
        {
            Status = QueueItemStatus.Deferred;
            StatusMessage = "Deferred by user";
            return;
        }

        if (!string.IsNullOrWhiteSpace(AnalysisError) && !IsManualDestinationSelection && !IsKeepInPlace)
        {
            Status = QueueItemStatus.Error;
            return;
        }

        // Clear stale Error status once blocking error has been resolved or overridden
        if (Status == QueueItemStatus.Error)
            Status = QueueItemStatus.NeedsDecision;

        if (IsReadyToFile)
        {
            Status = QueueItemStatus.Ready;
            if (IsKeepInPlace)
            {
                StatusMessage = string.Equals(PlannedFileName, OriginalFileName, StringComparison.Ordinal)
                    ? "Ready (keep in place)"
                    : "Ready (rename in place)";
            }
            else if (IsProposedNewFolderSelected && IsProposedNewFolderAccepted)
            {
                StatusMessage = "Ready (create accepted new folder)";
            }
            else if (IsManualDestinationSelection)
            {
                StatusMessage = "Ready (manual selection)";
            }
            else
            {
                StatusMessage = "Ready (clear match)";
            }
        }
        else
        {
            Status = QueueItemStatus.NeedsDecision;
            if (IsProposedNewFolderSelected && !IsProposedNewFolderAccepted)
                StatusMessage = "Proposed new folder awaits approval";
            else if (DestinationCandidates.Any(c => c.IsProposedNewFolder) && string.IsNullOrWhiteSpace(PlannedDestinationFolder))
                StatusMessage = "Proposed new folder awaits approval";
            else
                StatusMessage = "Needs destination decision";
        }
    }

    public string PlannedDestinationDisplay
    {
        get
        {
            if (IsKeepInPlace)
                return $"(Keep in place) {CurrentFolderPath}";
            if (!string.IsNullOrWhiteSpace(PlannedDestinationFolder))
            {
                if (IsProposedNewFolderSelected)
                {
                    return IsProposedNewFolderAccepted
                        ? $"[New folder - Accepted] {PlannedDestinationFolder}"
                        : $"[Proposed new folder] {PlannedDestinationFolder}";
                }
                return PlannedDestinationFolder;
            }
            var proposed = DestinationCandidates.FirstOrDefault(c => c.IsProposedNewFolder);
            if (proposed is not null)
                return $"[Proposed new folder] {proposed.FolderPath}";
            return "(Choose destination)";
        }
    }
}
