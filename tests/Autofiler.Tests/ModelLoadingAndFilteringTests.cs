using System.Net;
using System.Text;
using Autofiler.Core.Models;
using Autofiler.Core.Services;
using Autofiler.Core.Storage;
using Xunit;

namespace Autofiler.Tests;

public sealed class ModelLoadingAndFilteringTests : IDisposable
{
    private readonly string _tempRoot;

    public ModelLoadingAndFilteringTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "AutofilerModelTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public void ModelFilter_EmptyOrWhitespaceQuery_MatchesAllModels()
    {
        var models = new[] { "gpt-4o-mini", "claude-sonnet-4", "gemini-2.5-flash" };

        Assert.Equal(models, ModelFilter.Filter(models, null));
        Assert.Equal(models, ModelFilter.Filter(models, ""));
        Assert.Equal(models, ModelFilter.Filter(models, "   "));
    }

    [Fact]
    public void ModelFilter_TreatsSpaceAsLogicalAnd_CaseInsensitiveAndOrderIndependent()
    {
        var models = new[]
        {
            "openai/gpt-4o-mini",
            "openai/gpt-4o",
            "openai/gpt-4.1-mini",
            "google/gemini-2.5-flash",
            "google/gemini-2.5-pro",
            "anthropic/claude-3.5-sonnet"
        };

        // Space acts as AND: must contain BOTH "gpt" and "mini"
        var gptMini = ModelFilter.Filter(models, "gpt mini");
        Assert.Equal(new[] { "openai/gpt-4o-mini", "openai/gpt-4.1-mini" }, gptMini);

        // Order-independent & case-insensitive & multiple spaces
        var geminiFlash = ModelFilter.Filter(models, "  FLASH   2.5   GEMINI  ");
        Assert.Equal(new[] { "google/gemini-2.5-flash" }, geminiFlash);

        // If any term doesn't match, excluded
        var none = ModelFilter.Filter(models, "gpt claude");
        Assert.Empty(none);
    }

    [Fact]
    public async Task AiProviderClient_ListModelsAsync_OpenAI_ParsesSortsAndDeduplicates()
    {
        var capturedRequests = new List<HttpRequestMessage>();
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            capturedRequests.Add(req);
            var json = """
            {
              "object": "list",
              "data": [
                { "id": "gpt-4o" },
                { "id": "gpt-4o-mini" },
                { "id": "GPT-4O-MINI" },
                { "id": "o3-mini" }
              ]
            }
            """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        var client = new AiProviderClient(new HttpClient(handler));
        var models = await client.ListModelsAsync(AiProviderType.OpenAI, "sk-test-key");

        Assert.Single(capturedRequests);
        Assert.Equal("https://api.openai.com/v1/models", capturedRequests[0].RequestUri!.ToString());
        Assert.Equal("Bearer", capturedRequests[0].Headers.Authorization?.Scheme);
        Assert.Equal("sk-test-key", capturedRequests[0].Headers.Authorization?.Parameter);
        Assert.Equal(new[] { "gpt-4o", "gpt-4o-mini", "o3-mini" }, models);
    }

    [Fact]
    public async Task AiProviderClient_ListModelsAsync_OpenRouter_WorksWithoutApiKey()
    {
        var capturedRequests = new List<HttpRequestMessage>();
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            capturedRequests.Add(req);
            var json = """
            {
              "data": [
                { "id": "openai/gpt-4o-mini" },
                { "id": "anthropic/claude-3.5-sonnet" }
              ]
            }
            """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        var client = new AiProviderClient(new HttpClient(handler));
        var models = await client.ListModelsAsync(AiProviderType.OpenRouter, apiKey: null);

        Assert.Single(capturedRequests);
        Assert.Equal("https://openrouter.ai/api/v1/models", capturedRequests[0].RequestUri!.ToString());
        Assert.Null(capturedRequests[0].Headers.Authorization);
        Assert.Equal(new[] { "anthropic/claude-3.5-sonnet", "openai/gpt-4o-mini" }, models);
    }

    [Fact]
    public async Task AiProviderClient_ListModelsAsync_Google_StripsPrefixAndPaginates()
    {
        int callCount = 0;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            callCount++;
            string json = callCount == 1
                ? """
                  {
                    "models": [
                      { "name": "models/gemini-2.5-pro" },
                      { "name": "models/gemini-2.5-flash" }
                    ],
                    "nextPageToken": "page-2"
                  }
                  """
                : """
                  {
                    "models": [
                      { "name": "models/gemini-2.0-flash" }
                    ]
                  }
                  """;

            if (callCount == 2)
                Assert.Contains("pageToken=page-2", req.RequestUri!.Query);

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        var client = new AiProviderClient(new HttpClient(handler));
        var models = await client.ListModelsAsync(AiProviderType.Google, "AIza-test");

        Assert.Equal(2, callCount);
        Assert.Equal(new[] { "gemini-2.0-flash", "gemini-2.5-flash", "gemini-2.5-pro" }, models);
    }

    [Fact]
    public async Task AiProviderClient_ListModelsAsync_Anthropic_PaginatesAndSendsHeaders()
    {
        int callCount = 0;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            callCount++;
            Assert.True(req.Headers.TryGetValues("x-api-key", out var keys) && keys.Contains("sk-ant-test"));
            Assert.True(req.Headers.TryGetValues("anthropic-version", out var vers) && vers.Contains("2023-06-01"));

            string json = callCount == 1
                ? """
                  {
                    "data": [ { "id": "claude-sonnet-4-20250514" } ],
                    "has_more": true,
                    "last_id": "claude-sonnet-4-20250514"
                  }
                  """
                : """
                  {
                    "data": [ { "id": "claude-3-5-haiku-20241022" } ],
                    "has_more": false,
                    "last_id": "claude-3-5-haiku-20241022"
                  }
                  """;

            if (callCount == 2)
                Assert.Contains("after_id=claude-sonnet-4-20250514", req.RequestUri!.Query);

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        var client = new AiProviderClient(new HttpClient(handler));
        var models = await client.ListModelsAsync(AiProviderType.Anthropic, "sk-ant-test");

        Assert.Equal(2, callCount);
        Assert.Equal(new[] { "claude-3-5-haiku-20241022", "claude-sonnet-4-20250514" }, models);
    }

    [Fact]
    public async Task QueueOrchestrator_GetAvailableModelsAsync_CachesAndFallsBackGracefully()
    {
        var dbPath = Path.Combine(_tempRoot, "models.db");
        using var db = new AutofilerDatabase(dbPath);
        var fakeAi = new FakeAiProviderClient
        {
            ModelsByProvider =
            {
                [AiProviderType.OpenAI] = new List<string> { "gpt-4o", "gpt-4o-mini", "o3-mini" },
                [AiProviderType.OpenRouter] = new List<string> { "openai/gpt-4o-mini", "google/gemini-2.5-flash" }
            }
        };

        using var orch = new QueueOrchestrator(db, fakeAi);

        // OpenAI without API key -> falls back to defaults without calling provider
        var noKeyRes = await orch.GetAvailableModelsAsync(AiProviderType.OpenAI);
        Assert.False(noKeyRes.LoadedFromProvider);
        Assert.Equal(FilingProfile.GetDefaultModelsForProvider(AiProviderType.OpenAI), noKeyRes.Models);
        Assert.Equal(0, fakeAi.ListCallCount);

        // OpenRouter works even without API key and caches results
        var orRes1 = await orch.GetAvailableModelsAsync(AiProviderType.OpenRouter);
        Assert.True(orRes1.LoadedFromProvider);
        Assert.Equal(2, orRes1.Models.Count);
        Assert.Equal(1, fakeAi.ListCallCount);

        var orRes2 = await orch.GetAvailableModelsAsync(AiProviderType.OpenRouter);
        Assert.True(orRes2.LoadedFromProvider);
        Assert.Equal(1, fakeAi.ListCallCount); // served from cache

        // Force refresh bypasses cache
        var orRes3 = await orch.GetAvailableModelsAsync(AiProviderType.OpenRouter, forceRefresh: true);
        Assert.True(orRes3.LoadedFromProvider);
        Assert.Equal(2, fakeAi.ListCallCount);

        // Saving an API key for OpenAI allows loading live models
        orch.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-live-test");
        var openAiRes = await orch.GetAvailableModelsAsync(AiProviderType.OpenAI);
        Assert.True(openAiRes.LoadedFromProvider);
        Assert.Equal(new[] { "gpt-4o", "gpt-4o-mini", "o3-mini" }, openAiRes.Models);

        // Error from provider falls back to defaults cleanly
        fakeAi.ThrowOnList = true;
        orch.InvalidateModelCache(AiProviderType.OpenAI);
        var errRes = await orch.GetAvailableModelsAsync(AiProviderType.OpenAI);
        Assert.False(errRes.LoadedFromProvider);
        Assert.Equal(FilingProfile.GetDefaultModelsForProvider(AiProviderType.OpenAI), errRes.Models);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request, cancellationToken);
    }

    private sealed class FakeAiProviderClient : IAiProviderClient
    {
        public Dictionary<AiProviderType, List<string>> ModelsByProvider { get; } = new();
        public int ListCallCount { get; private set; }
        public bool ThrowOnList { get; set; }

        public Task<AiAnalysisResponse> AnalyzeAsync(
            AiProviderType provider, string apiKey, string model, FilingProfile profile,
            FileEvidence evidence, string rootPath, List<DestinationFolderSnapshot> candidateFolders,
            CancellationToken ct = default)
            => Task.FromResult(new AiAnalysisResponse());

        public Task<List<string>> ListModelsAsync(AiProviderType provider, string? apiKey, CancellationToken ct = default)
        {
            ListCallCount++;
            if (ThrowOnList)
                throw new HttpRequestException("Simulated network failure");

            return Task.FromResult(ModelsByProvider.TryGetValue(provider, out var list)
                ? new List<string>(list)
                : new List<string>());
        }
    }
}
