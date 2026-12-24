using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Autofiler.Core.Models;

namespace Autofiler.Core.Services;

public sealed class AiAnalysisResponse
{
    [JsonPropertyName("understanding")]
    public string Understanding { get; set; } = string.Empty;

    [JsonPropertyName("destinations")]
    public List<AiDestinationResult> Destinations { get; set; } = new();

    [JsonPropertyName("filenames")]
    public List<AiFilenameResult> Filenames { get; set; } = new();
}

public sealed class AiDestinationResult
{
    [JsonPropertyName("relativePath")]
    public string RelativePath { get; set; } = string.Empty;

    [JsonPropertyName("score")]
    public double Score { get; set; }

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;

    [JsonPropertyName("isProposedNewFolder")]
    public bool IsProposedNewFolder { get; set; }
}

public sealed class AiFilenameResult
{
    [JsonPropertyName("suggestedName")]
    public string SuggestedName { get; set; } = string.Empty;

    [JsonPropertyName("score")]
    public double Score { get; set; }

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;
}

public sealed class AiCohortConsolidationResponse
{
    [JsonPropertyName("cohortFolders")]
    public List<AiCohortFolderDefinition> CohortFolders { get; set; } = new();

    [JsonPropertyName("assignments")]
    public List<AiCohortItemAssignment> Assignments { get; set; } = new();
}

public sealed class AiCohortFolderDefinition
{
    [JsonPropertyName("relativePath")]
    public string RelativePath { get; set; } = string.Empty;

    [JsonPropertyName("purpose")]
    public string Purpose { get; set; } = string.Empty;
}

public sealed class AiCohortItemAssignment
{
    [JsonPropertyName("fileIndex")]
    public int FileIndex { get; set; }

    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = string.Empty;

    [JsonPropertyName("destinations")]
    public List<AiDestinationResult> Destinations { get; set; } = new();
}

public sealed class ModelListResult
{
    public List<string> Models { get; init; } = new();
    public bool LoadedFromProvider { get; init; }
    public string? StatusMessage { get; init; }
}

public interface IAiProviderClient
{
    Task<AiAnalysisResponse> AnalyzeAsync(
        AiProviderType provider,
        string apiKey,
        string model,
        FilingProfile profile,
        FileEvidence evidence,
        string rootPath,
        List<DestinationFolderSnapshot> candidateFolders,
        CancellationToken ct = default);

    Task<AiAnalysisResponse> AnalyzeAsync(
        AiProviderType provider,
        string apiKey,
        string model,
        FilingProfile profile,
        FileEvidence evidence,
        string rootPath,
        List<DestinationFolderSnapshot> candidateFolders,
        BatchAnalysisContext? batchContext,
        CancellationToken ct = default)
        => AnalyzeAsync(provider, apiKey, model, profile, evidence, rootPath, candidateFolders, ct);

    Task<AiCohortConsolidationResponse?> ConsolidateCohortAsync(
        AiProviderType provider,
        string apiKey,
        string model,
        FilingProfile profile,
        string rootPath,
        List<DestinationFolderSnapshot> existingFolders,
        List<PendingProposedFolderSnapshot> anchoredNewFolders,
        List<CohortConsolidationItem> items,
        bool aggressiveManualMerge,
        CancellationToken ct = default)
        => Task.FromResult<AiCohortConsolidationResponse?>(null);

    Task<List<string>> ListModelsAsync(
        AiProviderType provider,
        string? apiKey,
        CancellationToken ct = default);
}

public sealed class AiProviderClient : IAiProviderClient
{
    private static readonly HttpClient DefaultHttp = new() { Timeout = TimeSpan.FromSeconds(60) };
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;

    public AiProviderClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? DefaultHttp;
    }

    public async Task<List<string>> ListModelsAsync(
        AiProviderType provider,
        string? apiKey,
        CancellationToken ct = default)
    {
        List<string> rawModels = provider switch
        {
            AiProviderType.OpenAI => await ListOpenAiCompatibleModelsAsync(
                "https://api.openai.com/v1/models", apiKey, requireApiKey: true, null, ct),
            AiProviderType.OpenRouter => await ListOpenAiCompatibleModelsAsync(
                "https://openrouter.ai/api/v1/models", apiKey, requireApiKey: false,
                new Dictionary<string, string> { ["HTTP-Referer"] = "https://autofiler.local", ["X-Title"] = "Autofiler II" }, ct),
            AiProviderType.Google => await ListGeminiModelsAsync(apiKey, ct),
            AiProviderType.Anthropic => await ListAnthropicModelsAsync(apiKey, ct),
            _ => throw new NotSupportedException($"Unsupported AI provider: {provider}")
        };

        return rawModels
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task<AiAnalysisResponse> AnalyzeAsync(
        AiProviderType provider,
        string apiKey,
        string model,
        FilingProfile profile,
        FileEvidence evidence,
        string rootPath,
        List<DestinationFolderSnapshot> candidateFolders,
        CancellationToken ct = default)
        => AnalyzeAsync(provider, apiKey, model, profile, evidence, rootPath, candidateFolders, batchContext: null, ct);

    public async Task<AiAnalysisResponse> AnalyzeAsync(
        AiProviderType provider,
        string apiKey,
        string model,
        FilingProfile profile,
        FileEvidence evidence,
        string rootPath,
        List<DestinationFolderSnapshot> candidateFolders,
        BatchAnalysisContext? batchContext,
        CancellationToken ct = default)
    {
        var systemPrompt = BuildSystemPrompt(profile, batchContext);
        var userPrompt = BuildUserPrompt(profile, evidence, rootPath, candidateFolders, batchContext);

        string rawJson = await SendChatJsonAsync(provider, apiKey, model, systemPrompt, userPrompt, maxTokens: 1600, ct);

        var extracted = ExtractJsonObject(rawJson);
        var parsed = JsonSerializer.Deserialize<AiAnalysisResponse>(extracted, JsonOpts);
        if (parsed is null)
            throw new InvalidOperationException("AI provider returned an unreadable JSON payload.");

        return parsed;
    }

    public async Task<AiCohortConsolidationResponse?> ConsolidateCohortAsync(
        AiProviderType provider,
        string apiKey,
        string model,
        FilingProfile profile,
        string rootPath,
        List<DestinationFolderSnapshot> existingFolders,
        List<PendingProposedFolderSnapshot> anchoredNewFolders,
        List<CohortConsolidationItem> items,
        bool aggressiveManualMerge,
        CancellationToken ct = default)
    {
        if (items.Count < 2)
            return null;

        var systemPrompt = BuildCohortConsolidationSystemPrompt(profile, aggressiveManualMerge);
        var userPrompt = BuildCohortConsolidationUserPrompt(
            profile,
            rootPath,
            existingFolders,
            anchoredNewFolders,
            items,
            aggressiveManualMerge);

        string rawJson = await SendChatJsonAsync(provider, apiKey, model, systemPrompt, userPrompt, maxTokens: 4096, ct);
        var extracted = ExtractJsonObject(rawJson);
        var parsed = JsonSerializer.Deserialize<AiCohortConsolidationResponse>(extracted, JsonOpts);
        if (parsed is null)
            throw new InvalidOperationException("AI provider returned an unreadable cohort consolidation payload.");

        return parsed;
    }

    private Task<string> SendChatJsonAsync(
        AiProviderType provider,
        string apiKey,
        string model,
        string systemPrompt,
        string userPrompt,
        int maxTokens,
        CancellationToken ct)
    {
        return provider switch
        {
            AiProviderType.OpenAI => CallOpenAiCompatibleAsync(
                "https://api.openai.com/v1/chat/completions", apiKey, model, systemPrompt, userPrompt, null, ct),
            AiProviderType.OpenRouter => CallOpenAiCompatibleAsync(
                "https://openrouter.ai/api/v1/chat/completions", apiKey, model, systemPrompt, userPrompt,
                new Dictionary<string, string> { ["HTTP-Referer"] = "https://autofiler.local", ["X-Title"] = "Autofiler II" }, ct),
            AiProviderType.Google => CallGeminiAsync(apiKey, model, systemPrompt, userPrompt, ct),
            AiProviderType.Anthropic => CallAnthropicAsync(apiKey, model, systemPrompt, userPrompt, maxTokens, ct),
            _ => throw new NotSupportedException($"Unsupported AI provider: {provider}")
        };
    }

    private static string BuildSystemPrompt(FilingProfile profile, BatchAnalysisContext? batchContext)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Autofiler II's file organization assistant. Return ONLY valid JSON matching the schema below.");
        sb.AppendLine();
        sb.AppendLine("### Task 1: Understand the incoming file");
        sb.AppendLine(profile.UnderstandFilePrompt);
        sb.AppendLine();
        sb.AppendLine("### Task 2: Rank destination folders");
        sb.AppendLine(profile.RankDestinationsPrompt);
        sb.AppendLine();
        if (profile.SuggestFilenames)
        {
            sb.AppendLine("### Task 3: Suggest filenames");
            sb.AppendLine(profile.SuggestFilenamesPrompt);
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(profile.CustomInstructions))
        {
            sb.AppendLine("### Additional user instructions");
            sb.AppendLine(profile.CustomInstructions);
            sb.AppendLine();
        }

        if (profile.AllowNewFolderSuggestions &&
            batchContext is not null &&
            batchContext.GroupingMode != NewFolderGroupingMode.Individual &&
            (batchContext.PendingProposedFolders.Count > 0 || batchContext.SiblingFiles.Count > 0))
        {
            sb.AppendLine("### Cohort folder grouping policy (batch-aware new folders)");
            sb.AppendLine("- Apply any 'most specific matching folder' preference strictly to EXISTING destination folders on disk.");
            if (batchContext.GroupingMode == NewFolderGroupingMode.Consolidated)
            {
                sb.AppendLine("- Mode: CONSOLIDATED GROUPS. Treat this file and its batch/queue siblings as a single collection to organize into the FEWEST meaningful folders.");
                sb.AppendLine("- Avoid creating isolated 1-file or narrow per-product folders when related sibling files share a functional category, domain, or tool family (e.g., prefer a shared 'Version Control', 'Code Editors', or 'Runtimes & SDKs' folder over separate one-off product folders).");
            }
            else
            {
                sb.AppendLine("- Mode: BALANCED COHORTS. Group related files into shared category folders by default; propose a dedicated narrower folder only when 2 or more files in the batch/queue clearly belong to that specific product, project, or subtopic.");
            }
            sb.AppendLine("- Whenever this file fits any entry in 'Pending proposed folders already in queue', reuse that EXACT relativePath (with isProposedNewFolder=true) rather than inventing a synonymous or slightly reworded folder name.");
            sb.AppendLine("- If proposing multiple folder candidates (e.g., 2-3 paths), rank the shared consolidated group folder FIRST (#1) across all related files, and use #2/#3 for consistent narrower (app/subtopic) or broader category alternatives.");
            sb.AppendLine();
        }

        sb.AppendLine("Strict rules:");
        sb.AppendLine("- For existing destination folders, use ONLY the exact relativePath provided.");
        sb.AppendLine("- Never add automatic document creation dates to proposed folder names.");
        sb.AppendLine("- Never add automatic audio/video metadata suffixes (e.g. 1080p, 320kbps, H264, 48kHz) to suggested filenames.");
        sb.AppendLine("- Always preserve the original file extension in suggested filenames.");
        sb.AppendLine("- Return valid JSON with schema:");
        sb.AppendLine("""
        {
          "understanding": "string",
          "destinations": [
            { "relativePath": "Folder\\Subfolder", "score": 0.92, "reason": "specific evidence", "isProposedNewFolder": false }
          ],
          "filenames": [
            { "suggestedName": "Clean Name.ext", "score": 0.90, "reason": "why this name" }
          ]
        }
        """);
        return sb.ToString();
    }

    private static string BuildUserPrompt(
        FilingProfile profile,
        FileEvidence evidence,
        string rootPath,
        List<DestinationFolderSnapshot> candidateFolders,
        BatchAnalysisContext? batchContext)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Root folder: {rootPath}");
        sb.AppendLine($"Allow proposing a new folder: {profile.AllowNewFolderSuggestions}");
        if (profile.AllowNewFolderSuggestions)
            sb.AppendLine($"New folder grouping mode: {profile.NewFolderGroupingMode}");
        sb.AppendLine($"Suggest filenames: {profile.SuggestFilenames}");
        sb.AppendLine();
        sb.AppendLine("Incoming file evidence:");
        if (profile.UseFilenamesInRanking)
            sb.AppendLine($"- Filename: {evidence.FileName}");
        else
            sb.AppendLine($"- File extension: {evidence.Extension} (filename excluded from destination ranking)");

        if (profile.UseMetadataInRanking)
        {
            sb.AppendLine($"- Extension: {evidence.Extension}");
            sb.AppendLine($"- Size: {evidence.FileSizeBytes} bytes");
            sb.AppendLine($"- Modified: {evidence.ModifiedAt:yyyy-MM-dd}");
        }

        if (profile.AnalyzeFileContents)
        {
            if (evidence.ContentExtractionSucceeded && !string.IsNullOrWhiteSpace(evidence.ExtractedText))
            {
                var snippet = evidence.ExtractedText.Length > 4000
                    ? evidence.ExtractedText[..4000]
                    : evidence.ExtractedText;
                sb.AppendLine($"- Extracted text:\n{snippet}");
            }
            else if (!string.IsNullOrWhiteSpace(evidence.ContentReadError))
            {
                sb.AppendLine($"- Content extraction note: {evidence.ContentReadError}");
            }
        }

        sb.AppendLine();
        sb.AppendLine($"Existing candidate destination folders ({candidateFolders.Count} folder(s), path and stored filenames only):");
        if (candidateFolders.Count == 0)
        {
            sb.AppendLine("- (none)");
        }
        else
        {
            int maxSampleFiles = candidateFolders.Count > 150 ? 8 : 20;
            foreach (var folder in candidateFolders)
            {
                var filesSummary = folder.StoredFileNames.Count == 0
                    ? "(empty)"
                    : string.Join(", ", folder.StoredFileNames.Take(maxSampleFiles));
                sb.AppendLine($"- {folder.RelativePath} | Stored files: {filesSummary}");
            }
        }

        if (profile.AllowNewFolderSuggestions &&
            batchContext is not null &&
            batchContext.GroupingMode != NewFolderGroupingMode.Individual)
        {
            if (batchContext.PendingProposedFolders.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Pending proposed folders already in queue for this root folder (reuse exact relativePath with isProposedNewFolder=true when related):");
                foreach (var pending in batchContext.PendingProposedFolders
                    .OrderByDescending(p => p.IsUserAnchored)
                    .ThenByDescending(p => p.AssignedFileNames.Count)
                    .ThenBy(p => p.RelativePath, StringComparer.OrdinalIgnoreCase)
                    .Take(40))
                {
                    var anchorNote = pending.IsUserAnchored ? " [User-anchored]" : string.Empty;
                    var assigned = pending.AssignedFileNames.Count == 0
                        ? "(none)"
                        : string.Join(", ", pending.AssignedFileNames.Take(12));
                    sb.AppendLine($"- {pending.RelativePath}{anchorNote} | Queued files: {assigned}");
                }
            }

            if (batchContext.SiblingFiles.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Other sibling files in this batch/folder (consider shared categories across the group when proposing new folders):");
                foreach (var sib in batchContext.SiblingFiles.Take(50))
                {
                    var label = profile.UseFilenamesInRanking
                        ? sib.FileName
                        : $"({sib.Extension} sibling file)";
                    if (!string.IsNullOrWhiteSpace(sib.UnderstandingSummary))
                        sb.AppendLine($"- {label} — {Truncate(sib.UnderstandingSummary, 140)}");
                    else
                        sb.AppendLine($"- {label}");
                }
            }
        }

        return sb.ToString();
    }

    private static string BuildCohortConsolidationSystemPrompt(
        FilingProfile profile,
        bool aggressiveManualMerge)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Autofiler II's cohort folder architect. Your job is to organize a collection of files from the same root folder as a cohesive whole (and natural partial wholes/clusters) instead of treating each file in isolation.");
        sb.AppendLine("Return ONLY valid JSON matching the schema below.");
        sb.AppendLine();
        sb.AppendLine("### Consolidation Rules");
        sb.AppendLine("- Review all files in the cohort together, noticing shared attributes, domains, tool families, topics, or purposes.");
        sb.AppendLine("- Apply any 'most specific matching folder' preferences ONLY to existing folders on disk, NOT to creating fragmented 1-file new folders.");

        if (aggressiveManualMerge)
        {
            sb.AppendLine("- EXPLICIT CONSOLIDATION REQUESTED: Merge related, overlapping, or overly specific proposed folders aggressively into a smaller, cleaner set of shared category folders. Eliminate single-file proposed folders whenever a file can meaningfully share a category folder with other files in the cohort.");
        }
        else if (profile.NewFolderGroupingMode == NewFolderGroupingMode.Balanced)
        {
            sb.AppendLine("- Grouping mode: BALANCED COHORTS. Merge synonymous proposed folders and roll isolated 1-file proposals into shared category folders with related siblings, while allowing a dedicated folder when 2+ files clearly belong to the same specific product, project, or subtopic.");
        }
        else
        {
            sb.AppendLine("- Grouping mode: CONSOLIDATED GROUPS. Design the minimum number of proposed folders that still provides a clear, meaningful organization for the batch. Merge related tools/topics into shared functional category folders (for example, grouping Git CLI + GitHub Desktop + Sourcetree into 'Version Control', Cursor + Windsurf + Codex into 'Code Editors', or .NET SDK + Windows Desktop Runtime + Python + JDK into 'Runtimes & SDKs' or '.NET').");
        }

        sb.AppendLine("- If user-anchored new folders are listed, preserve and reuse their exact relativePath for any cohort files that belong in them.");
        sb.AppendLine("- For existing folders on disk, use ONLY exact relativePath values from 'Existing destination folders on disk' with \"isProposedNewFolder\": false.");
        sb.AppendLine("- First define \"cohortFolders\": the canonical palette of proposed new folders for this cohort.");
        sb.AppendLine("- Then output \"assignments\" for EVERY fileIndex in the input:");
        sb.AppendLine("  1. Rank the shared consolidated cohort folder FIRST (#1) across every file in that cluster (using the exact relativePath from cohortFolders or user-anchored folders).");
        sb.AppendLine("  2. Include up to 2 additional candidates (#2/#3) when helpful: consistent narrower (e.g., per-app/subtopic) or broader category alternatives, plus any plausible existing disk folder.");
        sb.AppendLine("  3. Give a concrete reason referencing the shared cluster/sibling files or existing folder evidence.");
        sb.AppendLine("- Never add automatic document creation dates to proposed folder names.");
        if (!string.IsNullOrWhiteSpace(profile.CustomInstructions))
        {
            sb.AppendLine();
            sb.AppendLine("### User profile instructions");
            sb.AppendLine(profile.CustomInstructions);
        }
        if (!string.IsNullOrWhiteSpace(profile.RankDestinationsPrompt))
        {
            sb.AppendLine();
            sb.AppendLine("### Profile destination ranking guidance");
            sb.AppendLine(profile.RankDestinationsPrompt);
        }
        sb.AppendLine();
        sb.AppendLine("JSON Schema:");
        sb.AppendLine("""
        {
          "cohortFolders": [
            { "relativePath": "Shared Category", "purpose": "What files belong here" }
          ],
          "assignments": [
            {
              "fileIndex": 1,
              "fileName": "example.ext",
              "destinations": [
                { "relativePath": "Shared Category", "score": 0.89, "reason": "Grouped with related cohort files (...)", "isProposedNewFolder": true },
                { "relativePath": "Specific Subtopic", "score": 0.72, "reason": "Narrower alternative for ...", "isProposedNewFolder": true }
              ]
            }
          ]
        }
        """);
        return sb.ToString();
    }

    private static string BuildCohortConsolidationUserPrompt(
        FilingProfile profile,
        string rootPath,
        List<DestinationFolderSnapshot> existingFolders,
        List<PendingProposedFolderSnapshot> anchoredNewFolders,
        List<CohortConsolidationItem> items,
        bool aggressiveManualMerge)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Root folder: {rootPath}");
        sb.AppendLine($"Grouping mode: {profile.NewFolderGroupingMode} (explicit manual merge: {aggressiveManualMerge})");
        sb.AppendLine($"Allow deeper subfolders: {profile.AllowDeeperSubfoldersAsDestinations}");
        sb.AppendLine();

        sb.AppendLine($"Existing destination folders on disk ({existingFolders.Count} folder(s)):");
        if (existingFolders.Count == 0)
        {
            sb.AppendLine("- (none)");
        }
        else
        {
            int maxSampleFiles = existingFolders.Count > 150 ? 6 : 12;
            foreach (var f in existingFolders)
            {
                var files = f.StoredFileNames.Count == 0 ? "(empty)" : string.Join(", ", f.StoredFileNames.Take(maxSampleFiles));
                sb.AppendLine($"- {f.RelativePath} | Stored files: {files}");
            }
        }

        if (anchoredNewFolders.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("User-anchored / established new folders in queue (reuse exact relativePath when applicable):");
            foreach (var anchor in anchoredNewFolders.Take(30))
            {
                var files = anchor.AssignedFileNames.Count == 0 ? "(none)" : string.Join(", ", anchor.AssignedFileNames.Take(10));
                sb.AppendLine($"- {anchor.RelativePath} | Assigned files: {files}");
            }
        }

        sb.AppendLine();
        sb.AppendLine($"Cohort files to organize together ({items.Count} files):");
        foreach (var item in items)
        {
            var label = profile.UseFilenamesInRanking ? item.OriginalFileName : $"file_{item.FileIndex}{item.Extension}";
            var currentTop = item.CurrentCandidates.Count == 0
                ? "(none)"
                : string.Join("; ", item.CurrentCandidates.Take(3).Select(c =>
                    $"{c.RelativePath} [{(c.IsProposedNewFolder ? "new" : "existing")} {c.ScorePercent}%]"));
            var summary = string.IsNullOrWhiteSpace(item.UnderstandingSummary)
                ? "(no summary)"
                : Truncate(item.UnderstandingSummary.Replace('\r', ' ').Replace('\n', ' '), 220);

            sb.AppendLine($"{item.FileIndex}. {label} (ext: {item.Extension})");
            sb.AppendLine($"   Summary: {summary}");
            sb.AppendLine($"   Current candidates: {currentTop}");
        }

        return sb.ToString();
    }

    private async Task<List<string>> ListOpenAiCompatibleModelsAsync(
        string url,
        string? apiKey,
        bool requireApiKey,
        Dictionary<string, string>? extraHeaders,
        CancellationToken ct)
    {
        if (requireApiKey && string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("API key is required to load models.");

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        if (extraHeaders is not null)
        {
            foreach (var kv in extraHeaders)
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }

        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Model list request failed ({(int)resp.StatusCode}): {Truncate(body, 300)}");

        var models = new List<string>();
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String)
                {
                    var id = idProp.GetString();
                    if (!string.IsNullOrWhiteSpace(id))
                        models.Add(id);
                }
            }
        }
        return models;
    }

    private async Task<List<string>> ListGeminiModelsAsync(string? apiKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("API key is required to load Google Gemini models.");

        var models = new List<string>();
        string? pageToken = null;
        const int maxPages = 20;

        for (int page = 0; page < maxPages; page++)
        {
            var url = $"https://generativelanguage.googleapis.com/v1beta/models?key={Uri.EscapeDataString(apiKey.Trim())}&pageSize=1000";
            if (!string.IsNullOrWhiteSpace(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"Google Gemini model list failed ({(int)resp.StatusCode}): {Truncate(body, 300)}");

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("models", out var modelsArr) && modelsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in modelsArr.EnumerateArray())
                {
                    if (item.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
                    {
                        var name = nameProp.GetString();
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            if (name.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                                name = name["models/".Length..];
                            if (!string.IsNullOrWhiteSpace(name))
                                models.Add(name);
                        }
                    }
                }
            }

            if (doc.RootElement.TryGetProperty("nextPageToken", out var nextProp) &&
                nextProp.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(nextProp.GetString()))
            {
                pageToken = nextProp.GetString();
            }
            else
            {
                break;
            }
        }

        return models;
    }

    private async Task<List<string>> ListAnthropicModelsAsync(string? apiKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("API key is required to load Anthropic models.");

        var models = new List<string>();
        string? afterId = null;
        const int maxPages = 20;

        for (int page = 0; page < maxPages; page++)
        {
            var url = "https://api.anthropic.com/v1/models?limit=1000";
            if (!string.IsNullOrWhiteSpace(afterId))
                url += $"&after_id={Uri.EscapeDataString(afterId)}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("x-api-key", apiKey.Trim());
            req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");

            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"Anthropic model list failed ({(int)resp.StatusCode}): {Truncate(body, 300)}");

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in dataArr.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String)
                    {
                        var id = idProp.GetString();
                        if (!string.IsNullOrWhiteSpace(id))
                            models.Add(id);
                    }
                }
            }

            bool hasMore = doc.RootElement.TryGetProperty("has_more", out var moreProp) &&
                           moreProp.ValueKind == JsonValueKind.True;
            string? lastId = doc.RootElement.TryGetProperty("last_id", out var lastProp) &&
                             lastProp.ValueKind == JsonValueKind.String
                ? lastProp.GetString()
                : null;

            if (hasMore && !string.IsNullOrWhiteSpace(lastId))
                afterId = lastId;
            else
                break;
        }

        return models;
    }

    private async Task<string> CallOpenAiCompatibleAsync(
        string url,
        string apiKey,
        string model,
        string systemPrompt,
        string userPrompt,
        Dictionary<string, string>? extraHeaders,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (extraHeaders is not null)
        {
            foreach (var kv in extraHeaders)
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }

        var payload = new
        {
            model,
            temperature = 0.2,
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            }
        };

        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"AI request failed ({(int)resp.StatusCode}): {Truncate(body, 300)}");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? string.Empty;
    }

    private async Task<string> CallGeminiAsync(
        string apiKey,
        string model,
        string systemPrompt,
        string userPrompt,
        CancellationToken ct)
    {
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);

        var payload = new
        {
            system_instruction = new { parts = new[] { new { text = systemPrompt } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = userPrompt } } } },
            generationConfig = new { temperature = 0.2, responseMimeType = "application/json" }
        };

        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Google Gemini request failed ({(int)resp.StatusCode}): {Truncate(body, 300)}");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString() ?? string.Empty;
    }

    private async Task<string> CallAnthropicAsync(
        string apiKey,
        string model,
        string systemPrompt,
        string userPrompt,
        int maxTokens,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");

        var payload = new
        {
            model,
            max_tokens = Math.Max(1400, maxTokens),
            temperature = 0.2,
            system = systemPrompt,
            messages = new[] { new { role = "user", content = userPrompt } }
        };

        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Anthropic request failed ({(int)resp.StatusCode}): {Truncate(body, 300)}");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement
            .GetProperty("content")[0]
            .GetProperty("text")
            .GetString() ?? string.Empty;
    }

    private static string ExtractJsonObject(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
            return text[start..(end + 1)];
        return text;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}
