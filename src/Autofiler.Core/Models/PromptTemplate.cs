namespace Autofiler.Core.Models;

public sealed class PromptTemplate
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public PromptTaskType TaskType { get; set; }
    public string Body { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public static class DefaultPrompts
{
    public const string UnderstandFile =
        """
        Analyze the incoming file using only the enabled evidence (filename, metadata, and/or extracted contents).
        Summarize what the file is, key entities (people, companies, projects, accounts, properties), topic, and purpose in 2-3 concise sentences.
        List the most important keywords and entity phrases that help determine where this file belongs.
        """;

    public const string RankDestinations =
        """
        Rank the candidate destination folders for the incoming file from best fit to worst fit.
        For each candidate folder, you may use its folder path and the filenames of files already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully.
        Assign each candidate a fit score from 0.0 to 1.0 and provide a specific, concrete reason grounded in the evidence used (e.g., matching entities, topics, or existing filenames in that folder).
        Explain why the top folder ranks above similarly named folders in different branches.
        If new folder suggestions are enabled and no existing folder is a strong fit, you may propose a concise new folder path without adding automatic document creation dates to folder names.
        """;

    public const string CohortConsolidatedRankDestinations =
        """
        Rank the candidate destination folders for the incoming file from best fit to worst fit.
        For each candidate folder, you may use its folder path and the filenames of files already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully, applying "most specific matching folder" preferences to existing folders on disk.
        Assign each candidate a fit score from 0.0 to 1.0 and provide a specific, concrete reason grounded in the evidence used (e.g., matching entities, topics, sibling files in the batch, or existing filenames in that folder).
        If new folder suggestions are enabled and no existing folder is a strong fit:
        - Consider sibling files in the batch and pending proposed folders already in the queue so related files share a minimal, meaningful set of folders rather than isolated single-file folders.
        - Reuse an existing pending proposed folder path verbatim whenever the incoming file belongs in that group.
        - Rank the shared consolidated group folder first (#1), and if proposing additional folder options (#2/#3), offer consistent narrower or broader category tiers without automatic creation dates.
        """;

    public const string SuggestFilenames =
        """
        Suggest up to 3 clear, descriptive, well-formatted filenames for the incoming file, ranked from best to worst.
        Always preserve the exact original file extension.
        Use clean human-readable naming grounded in the file's content, entities, and purpose.
        Do NOT append automatic audio/video technical metadata suffixes (such as resolution, bitrate, codec, sample rate, or frame rate) to filenames.
        """;

    public const string RankingInstructions =
        "Prefer the most specific matching folder. Prefer the project folder when a document fits both a project and a general topic.";

    public static string GetDefault(PromptTaskType taskType) => taskType switch
    {
        PromptTaskType.UnderstandFile => UnderstandFile,
        PromptTaskType.RankDestinations => RankDestinations,
        PromptTaskType.SuggestFilenames => SuggestFilenames,
        PromptTaskType.RankingInstructions => RankingInstructions,
        _ => string.Empty
    };
}
