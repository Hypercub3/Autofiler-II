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

    public async Task<AiAnalysisResponse> AnalyzeAsync(
        AiProviderType provider,
        string apiKey,
        string model,
        FilingProfile profile,
        FileEvidence evidence,
        string rootPath,
        List<DestinationFolderSnapshot> candidateFolders,
        CancellationToken ct = default)
    {
        var systemPrompt = BuildSystemPrompt(profile);
        var userPrompt = BuildUserPrompt(profile, evidence, rootPath, candidateFolders);

        string rawJson = provider switch
        {
            AiProviderType.OpenAI => await CallOpenAiCompatibleAsync(
                "https://api.openai.com/v1/chat/completions", apiKey, model, systemPrompt, userPrompt, null, ct),
            AiProviderType.OpenRouter => await CallOpenAiCompatibleAsync(
                "https://openrouter.ai/api/v1/chat/completions", apiKey, model, systemPrompt, userPrompt,
                new Dictionary<string, string> { ["HTTP-Referer"] = "https://autofiler.local", ["X-Title"] = "Autofiler II" }, ct),
            AiProviderType.Google => await CallGeminiAsync(apiKey, model, systemPrompt, userPrompt, ct),
            AiProviderType.Anthropic => await CallAnthropicAsync(apiKey, model, systemPrompt, userPrompt, ct),
            _ => throw new NotSupportedException($"Unsupported AI provider: {provider}")
        };

        var extracted = ExtractJsonObject(rawJson);
        var parsed = JsonSerializer.Deserialize<AiAnalysisResponse>(extracted, JsonOpts);
        if (parsed is null)
            throw new InvalidOperationException("AI provider returned an unreadable JSON payload.");

        return parsed;
    }

    private static string BuildSystemPrompt(FilingProfile profile)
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
        List<DestinationFolderSnapshot> candidateFolders)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Root folder: {rootPath}");
        sb.AppendLine($"Allow proposing a new folder: {profile.AllowNewFolderSuggestions}");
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
        sb.AppendLine("Existing candidate destination folders (path and stored filenames only):");
        foreach (var folder in candidateFolders.Take(80))
        {
            var filesSummary = folder.StoredFileNames.Count == 0
                ? "(empty)"
                : string.Join(", ", folder.StoredFileNames.Take(20));
            sb.AppendLine($"- {folder.RelativePath} | Stored files: {filesSummary}");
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
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");

        var payload = new
        {
            model,
            max_tokens = 1400,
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
