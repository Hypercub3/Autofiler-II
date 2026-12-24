using Autofiler.Core.Models;
using Autofiler.Core.Services;
using Autofiler.Core.Storage;
using Xunit;

namespace Autofiler.Tests;

public sealed class ProfileOverrideTests : IDisposable
{
    private readonly string _tempRoot;

    public ProfileOverrideTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "AutofilerOverrideTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore cleanup lock contention
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 6000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
                return true;
            await Task.Delay(50);
        }
        return predicate();
    }

    [Fact]
    public void ProfileOverride_FromDiff_And_ApplyTo_SupportsSparseInheritance_AndIgnoresLineEndingNoise()
    {
        var baseProfile = new FilingProfile
        {
            Id = "base-1",
            Name = "General Filing",
            FileTypePreset = FileTypePreset.AllFiles,
            ExcludedFoldersAndPatterns = "temp*",
            AiProvider = AiProviderType.OpenAI,
            AiModel = "gpt-4o-mini",
            AnalyzeFileContents = true,
            SuggestFilenames = true,
            AllowNewFolderSuggestions = true,
            NewFolderGroupingMode = NewFolderGroupingMode.Consolidated,
            CustomInstructions = "Line one\nLine two",
            UnderstandFilePrompt = "Understand\nPrompt"
        };

        // Identical except CRLF vs LF should produce null (no phantom overrides)
        var crlfClone = baseProfile.Clone();
        crlfClone.CustomInstructions = "Line one\r\nLine two";
        crlfClone.UnderstandFilePrompt = "Understand\r\nPrompt";
        Assert.Null(ProfileOverride.FromDiff(baseProfile, crlfClone));

        // Switching to another non-custom preset should NOT record CustomAllowedExtensions
        var presetChanged = baseProfile.Clone();
        presetChanged.FileTypePreset = FileTypePreset.DocumentsOnly;
        presetChanged.CustomAllowedExtensions = FilingProfile.FormatExtensionsForPreset(FileTypePreset.DocumentsOnly);
        var presetDiff = ProfileOverride.FromDiff(baseProfile, presetChanged);
        Assert.NotNull(presetDiff);
        Assert.Equal(FileTypePreset.DocumentsOnly, presetDiff!.FileTypePreset);
        Assert.Null(presetDiff.CustomAllowedExtensions);
        Assert.Equal(1, presetDiff.OverrideCount);

        // Sparse override: only override Exclusions, Ranking instructions, and NewFolderGroupingMode
        var customized = baseProfile.Clone();
        customized.ExcludedFoldersAndPatterns = "Archive, *.bak";
        customized.CustomInstructions = "Prefer Finance folder.";
        customized.NewFolderGroupingMode = NewFolderGroupingMode.Individual;

        var diff = ProfileOverride.FromDiff(baseProfile, customized);
        Assert.NotNull(diff);
        Assert.True(diff!.HasOverrides);
        Assert.Equal(3, diff.OverrideCount);
        Assert.Contains("Exclusions", diff.GetOverriddenSettingNames());
        Assert.Contains("Ranking instructions", diff.GetOverriddenSettingNames());
        Assert.Contains("New folder grouping", diff.GetOverriddenSettingNames());
        Assert.Null(diff.AiModel);
        Assert.Null(diff.SuggestFilenames);

        // Mutating non-overridden fields on baseProfile is dynamically inherited when applying diff
        baseProfile.AiModel = "gpt-4.1";
        baseProfile.SuggestFilenames = false;

        var effective = diff.ApplyTo(baseProfile);
        Assert.Equal("base-1", effective.Id);
        Assert.Equal("gpt-4.1", effective.AiModel);
        Assert.False(effective.SuggestFilenames);
        Assert.Equal("Archive, *.bak", effective.ExcludedFoldersAndPatterns);
        Assert.Equal("Prefer Finance folder.", effective.CustomInstructions);
        Assert.Equal(NewFolderGroupingMode.Individual, effective.NewFolderGroupingMode);

        // Base profile remains untouched
        Assert.Equal("temp*", baseProfile.ExcludedFoldersAndPatterns);
        Assert.Equal(NewFolderGroupingMode.Consolidated, baseProfile.NewFolderGroupingMode);

        // Overriding AiProvider always captures AiModel too so provider/model stay paired
        var providerChanged = baseProfile.Clone();
        providerChanged.AiProvider = AiProviderType.Google;
        providerChanged.AiModel = "gemini-2.5-flash";
        var providerDiff = ProfileOverride.FromDiff(baseProfile, providerChanged);
        Assert.NotNull(providerDiff);
        Assert.Equal(AiProviderType.Google, providerDiff!.AiProvider);
        Assert.Equal("gemini-2.5-flash", providerDiff.AiModel);
    }

    [Fact]
    public async Task ActiveProfileOverride_AppliesWithoutCreatingOrModifyingSavedProfiles_AndClearsOnSwitch()
    {
        var dbPath = Path.Combine(_tempRoot, "active_override.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        int initialProfileCount = db.GetProfiles().Count;
        var baseActive = orch.GetActiveBaseProfile();
        Assert.True(baseActive.SuggestFilenames);
        Assert.True(baseActive.AllowNewFolderSuggestions);

        var ov = new ProfileOverride
        {
            SuggestFilenames = false,
            AllowNewFolderSuggestions = false,
            ExcludedFoldersAndPatterns = "*.skip",
            AiProvider = AiProviderType.Google,
            AiModel = "gemini-2.5-flash"
        };
        orch.SetActiveProfileOverride(ov);

        // Saved profile & profile count must remain unchanged
        Assert.Equal(initialProfileCount, db.GetProfiles().Count);
        var baseAfter = orch.GetActiveBaseProfile();
        Assert.True(baseAfter.SuggestFilenames);
        Assert.True(baseAfter.AllowNewFolderSuggestions);
        Assert.Equal(baseActive.AiProvider, baseAfter.AiProvider);

        // Effective active profile reflects overrides
        var effective = orch.GetActiveProfile();
        Assert.Equal(baseActive.Id, effective.Id);
        Assert.False(effective.SuggestFilenames);
        Assert.False(effective.AllowNewFolderSuggestions);
        Assert.Equal("*.skip", effective.ExcludedFoldersAndPatterns);
        Assert.Equal(AiProviderType.Google, effective.AiProvider);
        Assert.Equal("gemini-2.5-flash", effective.AiModel);

        // Drag-and-drop uses active overrides
        var dropDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "DropRoot")).FullName;
        var keptFile = Path.Combine(dropDir, "random_unmatched_note.txt");
        var skippedFile = Path.Combine(dropDir, "ignore_me.skip");
        File.WriteAllText(keptFile, "Some miscellaneous note with no matching folders.");
        File.WriteAllText(skippedFile, "Should be excluded by active override.");

        var queued = await orch.QueueDroppedPathsAsync(new[] { dropDir });
        Assert.Single(queued);
        Assert.Equal("random_unmatched_note.txt", queued[0].OriginalFileName);
        Assert.Empty(queued[0].FilenameCandidates); // SuggestFilenames = false
        Assert.DoesNotContain(queued[0].DestinationCandidates, c => c.IsProposedNewFolder); // AllowNewFolderSuggestions = false
        Assert.True(queued[0].HasProfileOverrides);

        // Switching active profile clears the previous active override
        var otherProfile = db.GetProfiles().First(p => p.Id != baseActive.Id);
        orch.SetActiveProfile(otherProfile.Id);
        Assert.Null(orch.GetActiveProfileOverride());
        Assert.Equal(otherProfile.Id, orch.GetActiveProfile().Id);
        Assert.Equal(otherProfile.Name, orch.GetActiveProfileDisplayName());
    }

    [Fact]
    public async Task ActivateCustomProfile_PersistsAcrossReload_ShowsAsteriskName_AndClearsOnSetActiveProfile()
    {
        var dbPath = Path.Combine(_tempRoot, "activate_current.db");
        string targetBaseId;
        string targetBaseName;
        int initialProfileCount;

        using (var db = new AutofilerDatabase(dbPath))
        using (var orch = new QueueOrchestrator(db))
        {
            initialProfileCount = db.GetProfiles().Count;
            var targetBase = db.GetProfiles().First(p => p.Id == "default-existing-only");
            targetBaseId = targetBase.Id;
            targetBaseName = targetBase.Name;

            int activeChangedCount = 0;
            orch.ActiveProfileChanged += (_, _) => activeChangedCount++;

            var customOverride = new ProfileOverride
            {
                AllowNewFolderSuggestions = true,
                SuggestFilenames = true,
                ExcludedFoldersAndPatterns = "*.tmpcustom",
                CustomInstructions = "Prefer CustomTarget"
            };

            orch.ActivateCustomProfile(targetBase, customOverride);

            Assert.Equal(1, activeChangedCount);
            Assert.Equal(initialProfileCount, db.GetProfiles().Count);
            Assert.Equal($"{targetBaseName}*", orch.GetActiveProfileDisplayName());

            // Saved base profile must remain untouched
            var savedBase = db.GetProfile(targetBaseId)!;
            Assert.False(savedBase.AllowNewFolderSuggestions);
            Assert.False(savedBase.SuggestFilenames);
        }

        // Reopen database to verify persistence across app restarts
        using (var db2 = new AutofilerDatabase(dbPath))
        using (var orch2 = new QueueOrchestrator(db2))
        {
            Assert.Equal(initialProfileCount, db2.GetProfiles().Count);
            Assert.Equal($"{targetBaseName}*", orch2.GetActiveProfileDisplayName());

            var active = orch2.GetActiveProfile();
            Assert.Equal(targetBaseId, active.Id);
            Assert.True(active.AllowNewFolderSuggestions);
            Assert.True(active.SuggestFilenames);
            Assert.Equal("*.tmpcustom", active.ExcludedFoldersAndPatterns);
            Assert.Equal("Prefer CustomTarget", active.CustomInstructions);

            // Active profile operations (e.g., Explorer right-click outside monitored folders) use activated custom settings
            var folder = Directory.CreateDirectory(Path.Combine(_tempRoot, "ActivateOps")).FullName;
            var targetDir = Directory.CreateDirectory(Path.Combine(folder, "CustomTarget")).FullName;
            var otherDir = Directory.CreateDirectory(Path.Combine(folder, "OtherFolder")).FullName;
            File.WriteAllText(Path.Combine(targetDir, "a.txt"), "stored");
            File.WriteAllText(Path.Combine(otherDir, "b.txt"), "stored");

            var sample = Path.Combine(folder, "general_note.txt");
            File.WriteAllText(sample, "General note without specific folder clues.");

            var queued = await orch2.QueueExplicitFilesAsync(new[] { sample });
            Assert.Single(queued);
            Assert.True(queued[0].HasProfileOverrides);
            Assert.NotEmpty(queued[0].FilenameCandidates); // SuggestFilenames = true from active override
            Assert.Contains(queued[0].DestinationCandidates, c => c.IsProposedNewFolder); // AllowNewFolderSuggestions = true from active override
            var existingCandidates = queued[0].DestinationCandidates.Where(c => !c.IsProposedNewFolder).ToList();
            Assert.NotEmpty(existingCandidates);
            Assert.Equal(targetDir, existingCandidates[0].FolderPath); // CustomInstructions = "Prefer CustomTarget"

            // Explicitly setting the same saved profile as active clears custom overrides & removes asterisk
            orch2.SetActiveProfile(targetBaseId);
            Assert.Null(orch2.GetActiveProfileOverride());
            Assert.Equal(targetBaseName, orch2.GetActiveProfileDisplayName());
            Assert.False(orch2.GetActiveProfile().AllowNewFolderSuggestions);
        }
    }

    [Fact]
    public async Task OneTimeFolderScan_CustomOverrides_AreHonoredDuringAnalysis_AndPersistedOnQueueItem()
    {
        var dbPath = Path.Combine(_tempRoot, "onetime_override.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "OneTimeRoot")).FullName;
        var alphaDir = Directory.CreateDirectory(Path.Combine(root, "AlphaFolder")).FullName;
        var betaDir = Directory.CreateDirectory(Path.Combine(root, "BetaFolder")).FullName;
        File.WriteAllText(Path.Combine(alphaDir, "note.txt"), "stored");
        File.WriteAllText(Path.Combine(betaDir, "note.txt"), "stored");

        var docFile = Path.Combine(root, "misc_doc.txt");
        var skippedFile = Path.Combine(root, "draft_ignore.txt");
        File.WriteAllText(docFile, "General memo referencing beta and alpha concepts.");
        File.WriteAllText(skippedFile, "Draft to skip.");

        int initialProfileCount = db.GetProfiles().Count;
        var baseProfile = orch.GetActiveBaseProfile();
        var sessionOverride = new ProfileOverride
        {
            ExcludedFoldersAndPatterns = "draft_*",
            AnalyzeFileContents = false,
            SuggestFilenames = false,
            AllowNewFolderSuggestions = false,
            CustomInstructions = "Prefer AlphaFolder. Avoid BetaFolder."
        };
        var sessionProfile = sessionOverride.ApplyTo(baseProfile);

        var queued = await orch.OpenOneTimeFolderScanAsync(root, sessionProfile, DepthMode.RootOnly, 0);

        Assert.Single(queued);
        var item = queued[0];
        Assert.Equal("misc_doc.txt", item.OriginalFileName);
        // Proves AnalyzeStagedItemAsync used the overridden profile rather than reloading saved baseProfile from DB
        Assert.Contains("Content analysis disabled by profile", item.AvailableEvidenceSummary);
        Assert.Empty(item.FilenameCandidates);
        Assert.DoesNotContain(item.DestinationCandidates, c => c.IsProposedNewFolder);
        Assert.NotEmpty(item.DestinationCandidates);
        Assert.Equal(alphaDir, item.DestinationCandidates[0].FolderPath);

        // QueueItem persisted its override snapshot in SQLite without creating or editing any profile
        var reloadedItem = db.GetQueueItem(item.Id);
        Assert.NotNull(reloadedItem);
        Assert.True(reloadedItem!.HasProfileOverrides);
        Assert.False(reloadedItem.ProfileOverride!.AnalyzeFileContents);
        Assert.False(reloadedItem.ProfileOverride.SuggestFilenames);
        Assert.Equal(initialProfileCount, db.GetProfiles().Count);
        Assert.True(db.GetProfile(baseProfile.Id)!.AnalyzeFileContents);
        Assert.True(db.GetProfile(baseProfile.Id)!.SuggestFilenames);
    }

    [Fact]
    public async Task MonitoredFolder_PerFolderOverrides_PersistAndApplyToScanArrivalAndExplorer_WithoutCreatingProfile()
    {
        var dbPath = Path.Combine(_tempRoot, "monitored_override.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "MonOverrideRoot")).FullName;
        var taxDir = Directory.CreateDirectory(Path.Combine(root, "Taxes")).FullName;
        File.WriteAllText(Path.Combine(taxDir, "2025_return.txt"), "stored");

        File.WriteAllText(Path.Combine(root, "existing_report.txt"), "Tax return summary for federal filing.");
        File.WriteAllText(Path.Combine(root, "ignored_notes.md"), "Markdown file that should be filtered out.");

        int initialProfileCount = db.GetProfiles().Count;
        var baseProfile = orch.GetActiveBaseProfile(); // General Filing (AllFiles, SuggestFilenames = true)

        var folderOverride = new ProfileOverride
        {
            FileTypePreset = FileTypePreset.Custom,
            CustomAllowedExtensions = ".txt",
            SuggestFilenames = false,
            AllowNewFolderSuggestions = false
        };

        var (monitored, initialQueued) = await orch.SetupMonitoredFolderAsync(
            root,
            baseProfile.Id,
            DepthMode.RootOnly,
            0,
            reviewExistingFiles: true,
            DepthMode.RootOnly,
            0,
            profileOverride: folderOverride);

        // No new profile created and General Filing remains AllFiles + SuggestFilenames=true
        Assert.Equal(initialProfileCount, db.GetProfiles().Count);
        var savedBase = db.GetProfile(baseProfile.Id)!;
        Assert.Equal(FileTypePreset.AllFiles, savedBase.FileTypePreset);
        Assert.True(savedBase.SuggestFilenames);

        // Monitored folder persisted its overrides
        var reloadedFolder = db.GetMonitoredFolder(monitored.Id);
        Assert.NotNull(reloadedFolder);
        Assert.True(reloadedFolder!.HasProfileOverrides);
        Assert.Equal(FileTypePreset.Custom, reloadedFolder.ProfileOverride!.FileTypePreset);
        Assert.Equal(".txt", reloadedFolder.ProfileOverride.CustomAllowedExtensions);

        // Setup scan honored per-folder overrides (only .txt queued, no filename suggestions)
        Assert.Single(initialQueued);
        Assert.Equal("existing_report.txt", initialQueued[0].OriginalFileName);
        Assert.Empty(initialQueued[0].FilenameCandidates);

        // Clear queue and test live arrival with FolderMonitorService honoring per-folder overrides
        orch.ClearQueue();
        File.WriteAllText(Path.Combine(root, "live_ignored.md"), "Should be skipped by .txt override.");
        File.WriteAllText(Path.Combine(root, "live_tax_receipt.txt"), "Federal tax return receipt.");

        Assert.True(await WaitUntilAsync(() => orch.GetQueueItems().Any(i => i.OriginalFileName == "live_tax_receipt.txt")));
        await Task.Delay(500);
        var arrivedItems = orch.GetQueueItems();
        Assert.Single(arrivedItems);
        Assert.Equal("live_tax_receipt.txt", arrivedItems[0].OriginalFileName);
        Assert.Empty(arrivedItems[0].FilenameCandidates);

        // Test one-time manual scan override does NOT mutate the monitored folder's saved overrides
        orch.ClearQueue();
        var oneTimeManualProfile = new ProfileOverride
        {
            FileTypePreset = FileTypePreset.Custom,
            CustomAllowedExtensions = ".md",
            SuggestFilenames = true
        }.ApplyTo(baseProfile);

        var manualQueued = await orch.RunManualScanOnMonitoredFolderAsync(
            monitored.Id,
            DepthMode.RootOnly,
            0,
            profileOverride: oneTimeManualProfile);

        Assert.Equal(2, manualQueued.Count); // ignored_notes.md and live_ignored.md
        Assert.All(manualQueued, q => Assert.EndsWith(".md", q.OriginalFileName, StringComparison.OrdinalIgnoreCase));
        Assert.All(manualQueued, q => Assert.NotEmpty(q.FilenameCandidates));

        // Saved monitored folder override is still strictly ".txt" + SuggestFilenames = false
        var afterManual = db.GetMonitoredFolder(monitored.Id)!;
        Assert.Equal(".txt", afterManual.ProfileOverride!.CustomAllowedExtensions);
        Assert.False(afterManual.ProfileOverride.SuggestFilenames);
    }

    [Fact]
    public async Task ReprocessAndConsolidation_WithCustomOverrides_PassOverriddenModelAndPromptsToAiClient()
    {
        var dbPath = Path.Combine(_tempRoot, "reprocess_override_ai.db");
        using var db = new AutofilerDatabase(dbPath);
        var spyAi = new SpyAiProviderClient();
        using var orch = new QueueOrchestrator(db, spyAi);
        orch.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-test-openai");
        orch.Credentials.SetApiKey(AiProviderType.Google, "gk-test-google");

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "ReprocessRoot")).FullName;
        var fileA = Path.Combine(root, "installer_one.txt");
        var fileB = Path.Combine(root, "installer_two.txt");
        File.WriteAllText(fileA, "Git version control setup notes");
        File.WriteAllText(fileB, "Mercurial version control setup notes");

        var baseProfile = orch.GetActiveBaseProfile();
        int initialProfileCount = db.GetProfiles().Count;

        // First scan with base profile
        var initialItems = await orch.OpenOneTimeFolderScanAsync(root, baseProfile, DepthMode.RootOnly, 0);
        Assert.Equal(2, initialItems.Count);
        spyAi.RecordedAnalyzeCalls.Clear();
        spyAi.RecordedConsolidationCalls.Clear();

        // Reprocess using custom override (Google / gemini-2.5-pro + custom ranking instruction) without creating a profile
        var customProfile = new ProfileOverride
        {
            AiProvider = AiProviderType.Google,
            AiModel = "gemini-2.5-pro",
            CustomInstructions = "CUSTOM_RULE_TOKEN_99",
            RankDestinationsPrompt = "CUSTOM_RANK_PROMPT_99"
        }.ApplyTo(baseProfile);

        var reprocessed = await orch.ReprocessQueueItemsAsync(
            initialItems.Select(i => i.Id),
            customProfile,
            preserveManualDestination: true);

        Assert.Equal(2, reprocessed.Count);
        Assert.Equal(initialProfileCount, db.GetProfiles().Count);
        Assert.Equal(AiProviderType.OpenAI, db.GetProfile(baseProfile.Id)!.AiProvider);

        Assert.Equal(2, spyAi.RecordedAnalyzeCalls.Count);
        Assert.All(spyAi.RecordedAnalyzeCalls, call =>
        {
            Assert.Equal(AiProviderType.Google, call.Provider);
            Assert.Equal("gemini-2.5-pro", call.Model);
            Assert.Equal("CUSTOM_RULE_TOKEN_99", call.CustomInstructions);
            Assert.Equal("CUSTOM_RANK_PROMPT_99", call.RankDestinationsPrompt);
        });

        // Manual consolidation also resolves the QueueItem's persisted ProfileOverride
        spyAi.RecordedConsolidationCalls.Clear();
        var consolResult = await orch.ConsolidateProposedFoldersAsync(reprocessed.Select(i => i.Id));
        Assert.Equal(2, consolResult.EligibleItemCount);
        Assert.Single(spyAi.RecordedConsolidationCalls);
        Assert.Equal(AiProviderType.Google, spyAi.RecordedConsolidationCalls[0].Provider);
        Assert.Equal("gemini-2.5-pro", spyAi.RecordedConsolidationCalls[0].Model);
        Assert.Equal("CUSTOM_RULE_TOKEN_99", spyAi.RecordedConsolidationCalls[0].CustomInstructions);
    }

    private sealed class SpyAiProviderClient : IAiProviderClient
    {
        public sealed record RecordedCall(
            AiProviderType Provider,
            string Model,
            string CustomInstructions,
            string RankDestinationsPrompt);

        public List<RecordedCall> RecordedAnalyzeCalls { get; } = new();
        public List<RecordedCall> RecordedConsolidationCalls { get; } = new();

        public Task<List<string>> ListModelsAsync(AiProviderType provider, string? apiKey, CancellationToken ct = default)
            => Task.FromResult(FilingProfile.GetDefaultModelsForProvider(provider).ToList());

        public Task<AiAnalysisResponse> AnalyzeAsync(
            AiProviderType provider,
            string apiKey,
            string model,
            FilingProfile profile,
            FileEvidence evidence,
            string rootPath,
            List<DestinationFolderSnapshot> candidateFolders,
            CancellationToken ct = default)
        {
            RecordedAnalyzeCalls.Add(new RecordedCall(
                provider,
                model,
                profile.CustomInstructions,
                profile.RankDestinationsPrompt));

            var folderName = evidence.FileName.Contains("one", StringComparison.OrdinalIgnoreCase)
                ? "Tools One"
                : "Tools Two";

            return Task.FromResult(new AiAnalysisResponse
            {
                Understanding = "Tool notes",
                Destinations = new List<AiDestinationResult>
                {
                    new() { RelativePath = folderName, Score = 0.80, Reason = "Proposed bucket", IsProposedNewFolder = true }
                },
                Filenames = new List<AiFilenameResult>
                {
                    new() { SuggestedName = evidence.FileName, Score = 0.85, Reason = "Clean name" }
                }
            });
        }

        public Task<AiCohortConsolidationResponse?> ConsolidateCohortAsync(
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
            RecordedConsolidationCalls.Add(new RecordedCall(
                provider,
                model,
                profile.CustomInstructions,
                profile.RankDestinationsPrompt));

            var resp = new AiCohortConsolidationResponse
            {
                CohortFolders = new List<AiCohortFolderDefinition>
                {
                    new() { RelativePath = "Version Control", Purpose = "Shared VCS group" }
                }
            };
            for (int i = 0; i < items.Count; i++)
            {
                resp.Assignments.Add(new AiCohortItemAssignment
                {
                    FileIndex = items[i].FileIndex,
                    FileName = items[i].OriginalFileName,
                    Destinations = new List<AiDestinationResult>
                    {
                        new() { RelativePath = "Version Control", Score = 0.86, Reason = "Shared VCS group", IsProposedNewFolder = true }
                    }
                });
            }
            return Task.FromResult<AiCohortConsolidationResponse?>(resp);
        }
    }
}
