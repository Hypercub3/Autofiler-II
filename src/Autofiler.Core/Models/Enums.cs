namespace Autofiler.Core.Models;

public enum DepthMode
{
    RootOnly = 0,
    UpToLevels = 1,
    EntireTree = 2
}

public enum AiProviderType
{
    OpenAI = 0,
    Google = 1,
    Anthropic = 2,
    OpenRouter = 3
}

public enum FileTypePreset
{
    AllFiles = 0,
    DocumentsOnly = 1,
    Custom = 2,
    Images = 3,
    Audio = 4,
    Video = 5,
    Archives = 6,
    CodeAndData = 7,
    Spreadsheets = 8,
    Ebooks = 9,
    InstallersAndPrograms = 10
}

public enum PromptTaskType
{
    UnderstandFile = 0,
    RankDestinations = 1,
    SuggestFilenames = 2,
    RankingInstructions = 3
}

public enum NewFolderGroupingMode
{
    Consolidated = 0,
    Balanced = 1,
    Individual = 2
}

public enum QueueItemSource
{
    Monitored = 0,
    OneTimeSession = 1,
    ExplorerCommand = 2,
    ReprocessFromHistory = 3
}

public enum QueueItemStatus
{
    Analyzing = 0,
    Ready = 1,
    NeedsDecision = 2,
    Deferred = 3,
    Error = 4,
    Filed = 5
}

public enum HistoryActionType
{
    Filed = 0,
    KeptInPlace = 1,
    Corrected = 2,
    Undone = 3,
    AutoFiled = 4
}

public static class DepthModeExtensions
{
    public static string ToDisplayString(this DepthMode mode, int levels) => mode switch
    {
        DepthMode.RootOnly => "Root only",
        DepthMode.UpToLevels => levels == 1 ? "Up to 1 level deep" : $"Up to {levels} levels deep",
        DepthMode.EntireTree => "Entire folder tree",
        _ => mode.ToString()
    };
}
