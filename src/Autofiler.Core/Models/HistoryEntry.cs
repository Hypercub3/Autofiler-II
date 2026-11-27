namespace Autofiler.Core.Models;

public sealed class MoveRecord
{
    public string FromPath { get; set; } = string.Empty;
    public string ToPath { get; set; } = string.Empty;
    public HistoryActionType ActionType { get; set; }
    public string Note { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;

    public string Summary => ActionType switch
    {
        HistoryActionType.Filed => $"Filed from {FromPath} -> {ToPath}",
        HistoryActionType.AutoFiled => $"Auto-filed from {FromPath} -> {ToPath}",
        HistoryActionType.KeptInPlace => $"Reviewed in place at {ToPath}",
        HistoryActionType.Corrected => $"Moved (correction) from {FromPath} -> {ToPath}",
        HistoryActionType.Undone => $"Undid move: restored {FromPath} -> {ToPath}",
        _ => $"{ActionType}: {FromPath} -> {ToPath}"
    };
}

public sealed class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string OriginalFullPath { get; set; } = string.Empty;
    public string OriginalFolderPath { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;

    public string CurrentFullPath { get; set; } = string.Empty;
    public string CurrentFolderPath { get; set; } = string.Empty;
    public string CurrentFileName { get; set; } = string.Empty;

    public HistoryActionType LastActionType { get; set; } = HistoryActionType.Filed;
    public string RootPath { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public string? MonitoredFolderId { get; set; }
    public string? LastFilingBatchId { get; set; }

    public List<DestinationCandidate> DestinationCandidates { get; set; } = new();
    public List<MoveRecord> MoveChain { get; set; } = new();

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public string LastActionDisplay => LastActionType switch
    {
        HistoryActionType.Filed => "Filed",
        HistoryActionType.AutoFiled => "Auto-filed",
        HistoryActionType.KeptInPlace => "Kept in place",
        HistoryActionType.Corrected => "Corrected",
        HistoryActionType.Undone => "Undone",
        _ => LastActionType.ToString()
    };
}

public sealed class UndoPreview
{
    public string HistoryEntryId { get; set; } = string.Empty;
    public string DisplayFileName { get; set; } = string.Empty;
    public bool CanUndo { get; set; }
    public string ReasonIfCannotUndo { get; set; } = string.Empty;
    public string CurrentPath { get; set; } = string.Empty;
    public string RestorePath { get; set; } = string.Empty;
    public string RestoreFolderPath => Path.GetDirectoryName(RestorePath) ?? string.Empty;
    public string RestoreFileName => Path.GetFileName(RestorePath);
    public bool CurrentFileExists { get; set; }
    public bool RestorePathIsOccupied { get; set; }
    public HistoryActionType ActionBeingUndone { get; set; }
}

public sealed class FilingOutcome
{
    public string QueueItemId { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public string? DestinationPath { get; set; }
    public bool Succeeded { get; set; }
    public bool IsSourceMissing { get; set; }
    public bool IsDestinationConflict { get; set; }
    public string Message { get; set; } = string.Empty;
    public HistoryEntry? HistoryEntry { get; set; }
}

public sealed class BatchFilingResult
{
    public List<FilingOutcome> Outcomes { get; set; } = new();
    public int SucceededCount => Outcomes.Count(o => o.Succeeded);
    public int FailedCount => Outcomes.Count(o => !o.Succeeded);
    public bool AllSucceeded => Outcomes.Count > 0 && FailedCount == 0;
}
