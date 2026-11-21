using Autofiler.Core.Models;
using Autofiler.Core.Services;
using Autofiler.Core.Storage;
using Xunit;

namespace Autofiler.Tests;

public sealed class CoreEdgeCaseTests : IDisposable
{
    private readonly string _tempRoot;

    public CoreEdgeCaseTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "AutofilerEdge_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public void FilenameSanitizer_PreservesExtension_OmitsAvSuffixes_And_OmitsFolderDates()
    {
        var cleanedAudio = FilenameSanitizer.SanitizeSuggestedFileName(
            "Concert Recording 24bit 96kHz 320kbps FLAC.wav", "raw_audio.mp3");
        Assert.EndsWith(".mp3", cleanedAudio);
        Assert.DoesNotContain("320kbps", cleanedAudio, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("24bit", cleanedAudio, StringComparison.OrdinalIgnoreCase);

        var cleanedVideo = FilenameSanitizer.SanitizeSuggestedFileName(
            "Family Vacation 1080p 60fps H264 AAC", "clip01.mov");
        Assert.EndsWith(".mov", cleanedVideo);
        Assert.DoesNotContain("1080p", cleanedVideo, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("60fps", cleanedVideo, StringComparison.OrdinalIgnoreCase);

        var cleanedFolder = FilenameSanitizer.SanitizeProposedRelativeFolder("2026-11-20 Projects/2026_11 Invoices");
        Assert.DoesNotContain("2026-11-20", cleanedFolder);
        Assert.DoesNotContain("2026_11", cleanedFolder);
        Assert.Contains("Projects", cleanedFolder);
        Assert.Contains("Invoices", cleanedFolder);
    }

    [Fact]
    public void RestoreDefaultPrompt_PreservesSavedPromptLibraryEntry()
    {
        var dbPath = Path.Combine(_tempRoot, "prompts.db");
        using var db = new AutofilerDatabase(dbPath);

        var customTemplate = new PromptTemplate
        {
            Name = "My Project Priority Prompt",
            TaskType = PromptTaskType.RankDestinations,
            Body = "Always prioritize client project folders above archive folders."
        };
        db.SavePromptTemplate(customTemplate);

        var profile = db.GetProfiles().First();
        profile.RankDestinationsPrompt = customTemplate.Body;
        profile.RankDestinationsLibraryPromptId = customTemplate.Id;
        db.SaveProfile(profile);

        // Restore default in the profile
        profile.RestoreDefaultPrompt(PromptTaskType.RankDestinations);
        db.SaveProfile(profile);

        Assert.Equal(DefaultPrompts.RankDestinations, db.GetProfile(profile.Id)!.RankDestinationsPrompt);
        // Saved library entry must still exist untouched!
        var library = db.GetPromptTemplates(PromptTaskType.RankDestinations);
        Assert.Contains(library, t => t.Id == customTemplate.Id && t.Body == customTemplate.Body);
    }

    [Fact]
    public void UpdatePromptTemplateBody_UpdatesExistingEntryInPlace_AndPreservesMetadata()
    {
        var dbPath = Path.Combine(_tempRoot, "prompt_update.db");
        using var db = new AutofilerDatabase(dbPath);

        var original = new PromptTemplate
        {
            Name = "Custom Filename Rules",
            TaskType = PromptTaskType.SuggestFilenames,
            Body = "Initial filename instructions."
        };
        db.SavePromptTemplate(original);

        var updated = db.UpdatePromptTemplateBody(original.Id, "  Updated filename instructions with stricter naming.  ");
        Assert.NotNull(updated);
        Assert.Equal(original.Id, updated!.Id);
        Assert.Equal("Custom Filename Rules", updated.Name);
        Assert.Equal(PromptTaskType.SuggestFilenames, updated.TaskType);
        Assert.Equal("Updated filename instructions with stricter naming.", updated.Body);

        // Verify persisted without creating duplicates
        var fetched = db.GetPromptTemplate(original.Id);
        Assert.NotNull(fetched);
        Assert.Equal("Updated filename instructions with stricter naming.", fetched!.Body);
        var matching = db.GetPromptTemplates(PromptTaskType.SuggestFilenames)
            .Where(t => t.Name == "Custom Filename Rules")
            .ToList();
        Assert.Single(matching);

        // Updating a non-existent entry returns null
        Assert.Null(db.UpdatePromptTemplateBody("does-not-exist", "Body"));
    }

    [Fact]
    public void DeletePromptTemplate_RemovesOnlyTargetEntry_AndPreservesProfilePrompts()
    {
        var dbPath = Path.Combine(_tempRoot, "prompt_delete.db");
        using var db = new AutofilerDatabase(dbPath);

        var toDelete = new PromptTemplate
        {
            Name = "Temporary Test Prompt",
            TaskType = PromptTaskType.SuggestFilenames,
            Body = "Temporary prompt text."
        };
        var toKeep = new PromptTemplate
        {
            Name = "Keeper Prompt",
            TaskType = PromptTaskType.UnderstandFile,
            Body = "Keep this understanding prompt."
        };
        db.SavePromptTemplate(toDelete);
        db.SavePromptTemplate(toKeep);

        var profile = db.GetProfiles().First();
        profile.SuggestFilenamesPrompt = toDelete.Body;
        profile.SuggestFilenamesLibraryPromptId = toDelete.Id;
        db.SaveProfile(profile);

        db.DeletePromptTemplate(toDelete.Id);

        Assert.Null(db.GetPromptTemplate(toDelete.Id));
        Assert.DoesNotContain(db.GetPromptTemplates(PromptTaskType.SuggestFilenames), t => t.Id == toDelete.Id);
        Assert.NotNull(db.GetPromptTemplate(toKeep.Id));
        // Profile's own saved prompt text remains intact
        Assert.Equal("Temporary prompt text.", db.GetProfile(profile.Id)!.SuggestFilenamesPrompt);
    }

    [Fact]
    public void RenamePromptTemplate_UpdatesNameInPlace_AndPreservesBody()
    {
        var dbPath = Path.Combine(_tempRoot, "prompt_rename.db");
        using var db = new AutofilerDatabase(dbPath);

        var template = new PromptTemplate
        {
            Name = "Old Name",
            TaskType = PromptTaskType.UnderstandFile,
            Body = "Summarize key project identifiers."
        };
        db.SavePromptTemplate(template);

        var renamed = db.RenamePromptTemplate(template.Id, "  Project Summary Prompt  ");
        Assert.NotNull(renamed);
        Assert.Equal(template.Id, renamed!.Id);
        Assert.Equal("Project Summary Prompt", renamed.Name);
        Assert.Equal("Summarize key project identifiers.", renamed.Body);

        var reloaded = db.GetPromptTemplate(template.Id);
        Assert.NotNull(reloaded);
        Assert.Equal("Project Summary Prompt", reloaded!.Name);
        Assert.Null(db.RenamePromptTemplate("missing-id", "New Name"));
        Assert.Null(db.RenamePromptTemplate(template.Id, "   "));
    }

    [Fact]
    public void ExcludedFoldersAndPatterns_SkipsFilesAndDestinationsDuringScan()
    {
        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "ExclRoot")).FullName;
        var invoices = Directory.CreateDirectory(Path.Combine(root, "Invoices")).FullName;
        var archive = Directory.CreateDirectory(Path.Combine(root, "Archive")).FullName;
        var archiveSub = Directory.CreateDirectory(Path.Combine(archive, "2025")).FullName;
        var nodeModules = Directory.CreateDirectory(Path.Combine(root, "node_modules")).FullName;

        var keepFile = Path.Combine(root, "receipt.txt");
        var bakFile = Path.Combine(root, "receipt.bak");
        var draftFile = Path.Combine(invoices, "draft_plan.txt");
        var archivedFile = Path.Combine(archiveSub, "old_invoice.txt");
        var pkgFile = Path.Combine(nodeModules, "index.js");

        File.WriteAllText(keepFile, "receipt");
        File.WriteAllText(bakFile, "backup");
        File.WriteAllText(draftFile, "draft");
        File.WriteAllText(archivedFile, "archived");
        File.WriteAllText(pkgFile, "module");

        var profile = new FilingProfile
        {
            FileTypePreset = FileTypePreset.AllFiles,
            ExcludedFoldersAndPatterns = "Archive, node_modules, *.bak, draft_*"
        };

        var scanner = new DestinationScanner();
        var eligibleFiles = scanner.EnumerateEligibleFiles(root, DepthMode.EntireTree, 0, profile);
        Assert.Single(eligibleFiles);
        Assert.Equal(keepFile, eligibleFiles[0]);

        var destinations = scanner.DiscoverDestinationFolders(root, profile);
        Assert.Contains(destinations, d => d.RelativePath == "Invoices");
        Assert.DoesNotContain(destinations, d => d.RelativePath.Contains("Archive", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(destinations, d => d.RelativePath.Contains("node_modules", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DragDropAndBulkQueueActions_AndBatchUndo_WorkEndToEnd()
    {
        var dbPath = Path.Combine(_tempRoot, "bulk_undo.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var dropFolder = Directory.CreateDirectory(Path.Combine(_tempRoot, "DropFolder")).FullName;
        var destFolder = Directory.CreateDirectory(Path.Combine(dropFolder, "Processed")).FullName;
        var standaloneDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "Standalone")).FullName;

        var file1 = Path.Combine(dropFolder, "alpha_report.txt");
        var file2 = Path.Combine(dropFolder, "beta_report.txt");
        var file3 = Path.Combine(standaloneDir, "gamma_notes.txt");
        File.WriteAllText(file1, "Alpha quarterly report");
        File.WriteAllText(file2, "Beta quarterly report");
        File.WriteAllText(file3, "Gamma standalone notes");

        // Drop a folder + an individual file
        var queued = await orch.QueueDroppedPathsAsync(new[] { dropFolder, file3 });
        Assert.Equal(3, queued.Count);

        // Bulk assign destination and keep original filenames
        var ids = queued.Select(q => q.Id).ToList();
        Assert.Equal(3, orch.SetCustomDestinationFolderBulk(ids, destFolder));
        Assert.Equal(3, orch.KeepOriginalFilenameBulk(ids));

        // File all 3 in a single batch
        var filingResult = orch.FileReadyItems();
        Assert.Equal(3, filingResult.SucceededCount);
        Assert.Empty(orch.GetQueueItems());

        var history = orch.GetHistoryEntries();
        Assert.Equal(3, history.Count);
        var batchId = history[0].LastFilingBatchId;
        Assert.False(string.IsNullOrWhiteSpace(batchId));
        Assert.All(history, h => Assert.Equal(batchId, h.LastFilingBatchId));

        // Batch undo preview & execution
        var previews = orch.PreviewUndoBatch(history.Select(h => h.Id));
        Assert.Equal(3, previews.Count);
        Assert.All(previews, p => Assert.True(p.CanUndo));

        var undoResult = orch.UndoHistoryEntries(history.Select(h => h.Id));
        Assert.Equal(3, undoResult.SucceededCount);
        Assert.Equal(0, undoResult.FailedCount);
        Assert.True(File.Exists(file1));
        Assert.True(File.Exists(file2));
        Assert.True(File.Exists(file3));
    }

    [Fact]
    public async Task PauseResumeAllMonitored_ClearQueue_AndSettingsPersistence_Work()
    {
        var dbPath = Path.Combine(_tempRoot, "qol_misc.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var dirA = Directory.CreateDirectory(Path.Combine(_tempRoot, "MonA")).FullName;
        var dirB = Directory.CreateDirectory(Path.Combine(_tempRoot, "MonB")).FullName;
        var profile = orch.GetActiveProfile();

        await orch.SetupMonitoredFolderAsync(dirA, profile.Id, DepthMode.RootOnly, 0, false, DepthMode.RootOnly, 0);
        await orch.SetupMonitoredFolderAsync(dirB, profile.Id, DepthMode.RootOnly, 0, false, DepthMode.RootOnly, 0);

        Assert.Equal(2, orch.SetAllMonitoredFoldersPaused(true));
        Assert.All(orch.GetMonitoredFolders(), f => Assert.True(f.IsPaused));

        Assert.Equal(2, orch.SetAllMonitoredFoldersPaused(false));
        Assert.All(orch.GetMonitoredFolders(), f => Assert.False(f.IsPaused));

        // Queue and clear
        var sample = Path.Combine(dirA, "sample.txt");
        File.WriteAllText(sample, "hello");
        await orch.QueueExplicitFilesAsync(new[] { sample });
        Assert.Single(orch.GetQueueItems());
        Assert.Equal(1, orch.ClearQueue());
        Assert.Empty(orch.GetQueueItems());
        Assert.True(File.Exists(sample)); // File on disk untouched

        // AppSettings geometry & notification flags round-trip
        var settings = db.GetSettings();
        settings.WindowLeft = 120;
        settings.WindowTop = 80;
        settings.WindowWidth = 1440;
        settings.WindowHeight = 900;
        settings.WindowMaximized = true;
        settings.QueueLeftColumnWidth = 720;
        settings.HistoryLeftColumnWidth = 680;
        settings.ShowTrayNotifications = false;
        settings.StartWithWindows = true;
        db.SaveSettings(settings);

        var loaded = db.GetSettings();
        Assert.Equal(120, loaded.WindowLeft);
        Assert.Equal(80, loaded.WindowTop);
        Assert.Equal(1440, loaded.WindowWidth);
        Assert.Equal(900, loaded.WindowHeight);
        Assert.True(loaded.WindowMaximized);
        Assert.Equal(720, loaded.QueueLeftColumnWidth);
        Assert.Equal(680, loaded.HistoryLeftColumnWidth);
        Assert.False(loaded.ShowTrayNotifications);
        Assert.True(loaded.StartWithWindows);

        Assert.Equal("\"C:\\Apps\\AutofilerII.exe\" --minimized",
            StartupRegistrationService.BuildStartupCommand(@"C:\Apps\AutofilerII.exe"));
    }

    [Fact]
    public void FileTypePresets_MatchExpectedKinds_AndCustomExtensionsWork()
    {
        var videoProfile = new FilingProfile { FileTypePreset = FileTypePreset.Video };
        Assert.True(videoProfile.IsFileEligible(@"C:\media\clip.mp4"));
        Assert.True(videoProfile.IsFileEligible(@"C:\media\movie.MKV"));
        Assert.False(videoProfile.IsFileEligible(@"C:\media\song.mp3"));
        Assert.Contains(".mp4", FilingProfile.FormatExtensionsForPreset(FileTypePreset.Video));

        var audioProfile = new FilingProfile { FileTypePreset = FileTypePreset.Audio };
        Assert.True(audioProfile.IsFileEligible(@"C:\media\track.flac"));
        Assert.False(audioProfile.IsFileEligible(@"C:\media\photo.jpg"));

        var imageProfile = new FilingProfile { FileTypePreset = FileTypePreset.Images };
        Assert.True(imageProfile.IsFileEligible(@"C:\pics\holiday.heic"));
        Assert.False(imageProfile.IsFileEligible(@"C:\pics\archive.zip"));

        var archiveProfile = new FilingProfile { FileTypePreset = FileTypePreset.Archives };
        Assert.True(archiveProfile.IsFileEligible(@"C:\downloads\bundle.7z"));
        Assert.False(archiveProfile.IsFileEligible(@"C:\downloads\notes.txt"));

        var codeProfile = new FilingProfile { FileTypePreset = FileTypePreset.CodeAndData };
        Assert.True(codeProfile.IsFileEligible(@"C:\src\app.cs"));
        Assert.True(codeProfile.IsFileEligible(@"C:\src\config.json"));
        Assert.False(codeProfile.IsFileEligible(@"C:\src\video.mov"));

        var sheetProfile = new FilingProfile { FileTypePreset = FileTypePreset.Spreadsheets };
        Assert.True(sheetProfile.IsFileEligible(@"C:\finance\budget.xlsx"));
        Assert.False(sheetProfile.IsFileEligible(@"C:\finance\letter.docx"));

        var ebookProfile = new FilingProfile { FileTypePreset = FileTypePreset.Ebooks };
        Assert.True(ebookProfile.IsFileEligible(@"C:\books\novel.epub"));
        Assert.False(ebookProfile.IsFileEligible(@"C:\books\song.wav"));

        var customProfile = new FilingProfile
        {
            FileTypePreset = FileTypePreset.Custom,
            CustomAllowedExtensions = "mp4, .flac; .png"
        };
        Assert.True(customProfile.IsFileEligible(@"C:\mix\a.mp4"));
        Assert.True(customProfile.IsFileEligible(@"C:\mix\b.flac"));
        Assert.True(customProfile.IsFileEligible(@"C:\mix\c.png"));
        Assert.False(customProfile.IsFileEligible(@"C:\mix\d.txt"));
        Assert.Equal(string.Empty, FilingProfile.FormatExtensionsForPreset(FileTypePreset.AllFiles));
    }

    [Fact]
    public async Task BatchFiling_PreservesExistingOccupiedFile_AndReportsPerFileOutcomes()
    {
        var dbPath = Path.Combine(_tempRoot, "collision.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "Root")).FullName;
        var dest = Directory.CreateDirectory(Path.Combine(root, "Invoices")).FullName;

        // Existing file at destination that MUST be preserved
        var occupiedPath = Path.Combine(dest, "invoice_a.txt");
        File.WriteAllText(occupiedPath, "ORIGINAL IMPORTANT CONTENT");

        var fileA = Path.Combine(root, "invoice_a.txt");
        var fileB = Path.Combine(root, "invoice_b.txt");
        File.WriteAllText(fileA, "New invoice A");
        File.WriteAllText(fileB, "New invoice B");

        var profile = orch.GetActiveProfile();
        profile.SuggestFilenames = false; // keep original names to trigger collision on invoice_a.txt
        db.SaveProfile(profile);

        var queued = await orch.OpenOneTimeFolderScanAsync(root, profile, DepthMode.RootOnly, 0);
        foreach (var q in queued)
            orch.SelectDestinationCandidate(q.Id, dest);

        var result = orch.FileReadyItems();
        Assert.Equal(1, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);

        // Occupied file was NOT overwritten!
        Assert.Equal("ORIGINAL IMPORTANT CONTENT", File.ReadAllText(occupiedPath));
        Assert.True(File.Exists(fileA)); // Source A untouched
        Assert.True(File.Exists(Path.Combine(dest, "invoice_b.txt"))); // File B succeeded!
    }

    [Fact]
    public void CredentialStore_RoundTripsEncryptedApiKeys_ForAllFourProviders()
    {
        var dbPath = Path.Combine(_tempRoot, "creds.db");
        using var db = new AutofilerDatabase(dbPath);
        var creds = new CredentialStore(db);

        foreach (var provider in Enum.GetValues<AiProviderType>())
        {
            var fakeKey = $"sk-test-{provider}-12345";
            creds.SetApiKey(provider, fakeKey);
            Assert.True(creds.HasApiKey(provider));
            Assert.Equal(fakeKey, creds.GetApiKey(provider));

            creds.SetApiKey(provider, null);
            Assert.False(creds.HasApiKey(provider));
        }
    }

    [Fact]
    public async Task SingleInstanceIpc_TransfersMultipleFilesOverNamedPipe()
    {
        var pipeName = "AutofilerII_TestPipe_" + Guid.NewGuid().ToString("N");
        using var server = new SingleInstanceIpcService(pipeName);
        var received = new TaskCompletionSource<IReadOnlyList<string>>();
        server.OrganizeFilesRequested += (_, paths) => received.TrySetResult(paths);
        server.StartServer();

        await Task.Delay(100);
        bool sent1 = SingleInstanceIpcService.SendToPrimaryInstance(new[] { @"C:\temp\a.pdf" }, pipeName);
        bool sent2 = SingleInstanceIpcService.SendToPrimaryInstance(new[] { @"C:\temp\b.pdf" }, pipeName);

        Assert.True(sent1);
        Assert.True(sent2);

        var batch = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, batch.Count);
        Assert.Contains(@"C:\temp\a.pdf", batch);
        Assert.Contains(@"C:\temp\b.pdf", batch);
    }

    [Fact]
    public async Task QueuePersistence_SurvivesRestart()
    {
        var dbPath = Path.Combine(_tempRoot, "persist.db");
        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "PersistRoot")).FullName;
        var dest = Directory.CreateDirectory(Path.Combine(root, "Reports")).FullName;
        File.WriteAllText(Path.Combine(root, "annual_report.txt"), "Annual financial report.");

        string itemId;
        using (var db1 = new AutofilerDatabase(dbPath))
        using (var orch1 = new QueueOrchestrator(db1))
        {
            var queued = await orch1.OpenOneTimeFolderScanAsync(root, orch1.GetActiveProfile(), DepthMode.RootOnly, 0);
            itemId = queued[0].Id;
            orch1.SelectDestinationCandidate(itemId, dest);
        }

        // Simulate app restart with a fresh DB + orchestrator instance
        using (var db2 = new AutofilerDatabase(dbPath))
        using (var orch2 = new QueueOrchestrator(db2))
        {
            var items = orch2.GetQueueItems();
            Assert.Single(items);
            Assert.Equal(itemId, items[0].Id);
            Assert.Equal(dest, items[0].PlannedDestinationFolder);
            Assert.True(items[0].IsReadyToFile);
        }
    }
}
