namespace Autofiler.Core.Models;

public sealed class PendingProposedFolderSnapshot
{
    public string RelativePath { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public bool IsUserAnchored { get; set; }
    public List<string> AssignedFileNames { get; set; } = new();
}

public sealed class BatchSiblingSnapshot
{
    public string FileName { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public string UnderstandingSummary { get; set; } = string.Empty;
}

public sealed class BatchAnalysisContext
{
    public NewFolderGroupingMode GroupingMode { get; set; } = NewFolderGroupingMode.Consolidated;
    public List<PendingProposedFolderSnapshot> PendingProposedFolders { get; set; } = new();
    public List<BatchSiblingSnapshot> SiblingFiles { get; set; } = new();
}

public sealed class CohortConsolidationItem
{
    public string QueueItemId { get; set; } = string.Empty;
    public int FileIndex { get; set; }
    public string OriginalFileName { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public string UnderstandingSummary { get; set; } = string.Empty;
    public List<DestinationCandidate> CurrentCandidates { get; set; } = new();
}

public sealed class CohortConsolidationResult
{
    public int EligibleItemCount { get; set; }
    public int UpdatedItemCount { get; set; }
    public int DistinctProposedFoldersBefore { get; set; }
    public int DistinctProposedFoldersAfter { get; set; }
    public string SummaryMessage { get; set; } = string.Empty;
}
