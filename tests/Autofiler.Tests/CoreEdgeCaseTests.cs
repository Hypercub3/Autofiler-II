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
    public void RankingInstructionsTemplates_SeedCrudCloneAndRestoreDefault_WorkAsExpected()
    {
        var dbPath = Path.Combine(_tempRoot, "ranking_instructions.db");
        using (var db = new AutofilerDatabase(dbPath))
        {
            // Fresh DB seeds the built-in Standard Ranking Instructions template
            var seeded = db.GetPromptTemplates(PromptTaskType.RankingInstructions);
            Assert.Contains(seeded, t => t.Id == "builtin-ranking-instructions-default" && t.Body == DefaultPrompts.RankingInstructions);

            var custom = new PromptTemplate
            {
                Name = "Academic Library Rules",
                TaskType = PromptTaskType.RankingInstructions,
                Body = "Prefer subject-specific subfolders over general reading folders."
            };
            db.SavePromptTemplate(custom);

            var updated = db.UpdatePromptTemplateBody(custom.Id, "  Prefer narrow topic folders over broad ones.  ");
            Assert.NotNull(updated);
            Assert.Equal("Prefer narrow topic folders over broad ones.", updated!.Body);

            var renamed = db.RenamePromptTemplate(custom.Id, "Math Library Rules");
            Assert.NotNull(renamed);
            Assert.Equal("Math Library Rules", renamed!.Name);

            var profile = db.GetProfiles().First();
            profile.CustomInstructions = updated.Body;
            profile.CustomInstructionsLibraryPromptId = custom.Id;
            db.SaveProfile(profile);

            // Clone preserves CustomInstructionsLibraryPromptId
            var clone = profile.Clone("Cloned Profile");
            Assert.Equal(custom.Id, clone.CustomInstructionsLibraryPromptId);
            Assert.Equal(updated.Body, clone.CustomInstructions);

            // RestoreDefaultPrompt resets CustomInstructions and clears library link without deleting library entry
            profile.RestoreDefaultPrompt(PromptTaskType.RankingInstructions);
            db.SaveProfile(profile);

            var reloadedProfile = db.GetProfile(profile.Id)!;
            Assert.Equal(DefaultPrompts.RankingInstructions, reloadedProfile.CustomInstructions);
            Assert.Null(reloadedProfile.CustomInstructionsLibraryPromptId);
            Assert.NotNull(db.GetPromptTemplate(custom.Id));

            // Deleting all RankingInstructions templates stays deleted across DB reopen
            foreach (var entry in db.GetPromptTemplates(PromptTaskType.RankingInstructions))
                db.DeletePromptTemplate(entry.Id);
            Assert.Empty(db.GetPromptTemplates(PromptTaskType.RankingInstructions));
        }

        using (var reopened = new AutofilerDatabase(dbPath))
        {
            Assert.Empty(reopened.GetPromptTemplates(PromptTaskType.RankingInstructions));
        }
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

        var installersProfile = new FilingProfile { FileTypePreset = FileTypePreset.InstallersAndPrograms };
        Assert.True(installersProfile.IsFileEligible(@"C:\downloads\Everything-1.4.1.1030.x64-Setup.exe"));
        Assert.True(installersProfile.IsFileEligible(@"C:\downloads\gh_2.83.1_windows_amd64.msi"));
        Assert.True(installersProfile.IsFileEligible(@"C:\downloads\ShareX-portable.zip"));
        Assert.True(installersProfile.IsFileEligible(@"C:\downloads\tweak.reg"));
        Assert.True(installersProfile.IsFileEligible(@"C:\downloads\macro.ahk"));
        Assert.True(installersProfile.IsFileEligible(@"C:\downloads\plugin.vsix"));
        Assert.False(installersProfile.IsFileEligible(@"C:\downloads\bookmarks.html"));
        Assert.False(installersProfile.IsFileEligible(@"C:\downloads\manual.pdf"));
        Assert.Contains(".exe", FilingProfile.FormatExtensionsForPreset(FileTypePreset.InstallersAndPrograms));
        Assert.Contains(".msi", FilingProfile.FormatExtensionsForPreset(FileTypePreset.InstallersAndPrograms));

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

    [Fact]
    public void BulkApproval_AcceptProposedNewFolders_And_AcceptTopDestination_RespectStateInvariants()
    {
        var dbPath = Path.Combine(_tempRoot, "bulk_approval.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "ApprovalRoot")).FullName;
        var existingDest = Directory.CreateDirectory(Path.Combine(root, "Invoices")).FullName;
        var proposedDest = Path.Combine(root, "Tax 2026");

        var itemProposed = new QueueItem
        {
            RootPath = root,
            CurrentFolderPath = root,
            CurrentFullPath = Path.Combine(root, "tax_form.pdf"),
            OriginalFileName = "tax_form.pdf",
            PlannedFileName = "tax_form.pdf",
            PlannedDestinationFolder = proposedDest,
            IsProposedNewFolderSelected = true,
            IsProposedNewFolderAccepted = false,
            Status = QueueItemStatus.NeedsDecision,
            DestinationCandidates = new List<DestinationCandidate>
            {
                new() { FolderPath = proposedDest, RelativePath = "Tax 2026", Score = 0.88, IsProposedNewFolder = true }
            }
        };

        var itemNeedsDecision = new QueueItem
        {
            RootPath = root,
            CurrentFolderPath = root,
            CurrentFullPath = Path.Combine(root, "bill.pdf"),
            OriginalFileName = "bill.pdf",
            PlannedFileName = "bill.pdf",
            Status = QueueItemStatus.NeedsDecision,
            DestinationCandidates = new List<DestinationCandidate>
            {
                new() { FolderPath = existingDest, RelativePath = "Invoices", Score = 0.72, IsProposedNewFolder = false }
            }
        };

        var itemDeferred = new QueueItem
        {
            RootPath = root,
            CurrentFolderPath = root,
            CurrentFullPath = Path.Combine(root, "later.pdf"),
            OriginalFileName = "later.pdf",
            PlannedFileName = "later.pdf",
            IsDeferred = true,
            Status = QueueItemStatus.Deferred,
            DestinationCandidates = new List<DestinationCandidate>
            {
                new() { FolderPath = existingDest, RelativePath = "Invoices", Score = 0.90, IsProposedNewFolder = false }
            }
        };

        db.SaveQueueItem(itemProposed);
        db.SaveQueueItem(itemNeedsDecision);
        db.SaveQueueItem(itemDeferred);

        var allIds = new[] { itemProposed.Id, itemNeedsDecision.Id, itemDeferred.Id };

        // Accept only pending proposed new folders
        int proposedAccepted = orch.AcceptProposedNewFoldersBulk(allIds);
        Assert.Equal(1, proposedAccepted);
        var reloadedProposed = orch.GetQueueItem(itemProposed.Id)!;
        Assert.True(reloadedProposed.IsReadyToFile);
        Assert.True(reloadedProposed.IsProposedNewFolderAccepted);
        Assert.False(Directory.Exists(proposedDest)); // Folder must NOT be created until explicit File!

        // Undecided item is still NeedsDecision
        Assert.Equal(QueueItemStatus.NeedsDecision, orch.GetQueueItem(itemNeedsDecision.Id)!.Status);

        // Now accept top destination across all selected
        int topAccepted = orch.AcceptTopDestinationBulk(allIds);
        Assert.Equal(1, topAccepted);
        var reloadedBill = orch.GetQueueItem(itemNeedsDecision.Id)!;
        Assert.True(reloadedBill.IsReadyToFile);
        Assert.Equal(existingDest, reloadedBill.PlannedDestinationFolder);

        // Deferred item remains deferred
        var reloadedDeferred = orch.GetQueueItem(itemDeferred.Id)!;
        Assert.True(reloadedDeferred.IsDeferred);
        Assert.Equal(QueueItemStatus.Deferred, reloadedDeferred.Status);
    }

    [Fact]
    public void BulkFilenames_BatchRename_TopSuggestion_And_RelativeDestinationPath_WorkCorrectly()
    {
        var dbPath = Path.Combine(_tempRoot, "bulk_rename.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var rootA = Directory.CreateDirectory(Path.Combine(_tempRoot, "RootA")).FullName;
        var rootB = Directory.CreateDirectory(Path.Combine(_tempRoot, "RootB")).FullName;

        var item1 = new QueueItem
        {
            RootPath = rootA,
            CurrentFolderPath = rootA,
            CurrentFullPath = Path.Combine(rootA, "draft_q1_report.pdf"),
            OriginalFileName = "draft_q1_report.pdf",
            PlannedFileName = "Draft Q1 Report.pdf",
            FilenameCandidates = new List<FilenameCandidate>
            {
                new() { SuggestedName = "Q1 Financial Summary.pdf", Score = 0.92 }
            }
        };

        var item2 = new QueueItem
        {
            RootPath = rootB,
            CurrentFolderPath = rootB,
            CurrentFullPath = Path.Combine(rootB, "draft_q2_notes.docx"),
            OriginalFileName = "draft_q2_notes.docx",
            PlannedFileName = "Draft Q2 Notes.docx",
            FilenameCandidates = new List<FilenameCandidate>
            {
                new() { SuggestedName = "Q2 Meeting Notes.docx", Score = 0.89 }
            }
        };

        db.SaveQueueItem(item1);
        db.SaveQueueItem(item2);
        var ids = new[] { item1.Id, item2.Id };

        // Relative destination path resolves per item's RootPath
        Assert.Equal(2, orch.SetDestinationPathBulk(ids, @"Archive\2026"));
        Assert.Equal(Path.Combine(rootA, "Archive", "2026"), orch.GetQueueItem(item1.Id)!.PlannedDestinationFolder);
        Assert.Equal(Path.Combine(rootB, "Archive", "2026"), orch.GetQueueItem(item2.Id)!.PlannedDestinationFolder);
        Assert.True(orch.GetQueueItem(item1.Id)!.IsReadyToFile);

        // Apply batch rename (find/replace + prefix + suffix) while preserving extensions & destinations
        int renamed = orch.ApplyBatchRenameBulk(
            ids,
            prefix: "2026 - ",
            suffix: " - Final",
            findText: "draft ",
            replaceText: "",
            caseSensitive: false,
            useOriginalNameAsBase: false);
        Assert.Equal(2, renamed);
        Assert.Equal("2026 - Q1 Report - Final.pdf", orch.GetQueueItem(item1.Id)!.PlannedFileName);
        Assert.Equal("2026 - Q2 Notes - Final.docx", orch.GetQueueItem(item2.Id)!.PlannedFileName);
        // Destinations untouched by rename
        Assert.Equal(Path.Combine(rootA, "Archive", "2026"), orch.GetQueueItem(item1.Id)!.PlannedDestinationFolder);

        // Revert to top suggested filenames
        Assert.Equal(2, orch.ApplyTopSuggestedFilenameBulk(ids));
        Assert.Equal("Q1 Financial Summary.pdf", orch.GetQueueItem(item1.Id)!.PlannedFileName);
        Assert.Equal("Q2 Meeting Notes.docx", orch.GetQueueItem(item2.Id)!.PlannedFileName);

        // Batch rename starting from original filenames
        Assert.Equal(2, orch.ApplyBatchRenameBulk(
            ids,
            prefix: "",
            suffix: "_v2",
            findText: "draft_",
            replaceText: "final_",
            caseSensitive: true,
            useOriginalNameAsBase: true));
        Assert.Equal("final_q1_report_v2.pdf", orch.GetQueueItem(item1.Id)!.PlannedFileName);
        Assert.Equal("final_q2_notes_v2.docx", orch.GetQueueItem(item2.Id)!.PlannedFileName);
    }

    [Fact]
    public async Task BulkDeferExplicit_CommonDestinations_And_ResetDecisionsReprocess_Work()
    {
        var dbPath = Path.Combine(_tempRoot, "bulk_defer_reprocess.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "MixedRoot")).FullName;
        var invoicesDir = Directory.CreateDirectory(Path.Combine(root, "Invoices")).FullName;
        var receiptsDir = Directory.CreateDirectory(Path.Combine(root, "Receipts")).FullName;
        var manualDir = Directory.CreateDirectory(Path.Combine(root, "ManualTarget")).FullName;

        var f1 = Path.Combine(root, "acme_invoice_1.txt");
        var f2 = Path.Combine(root, "acme_invoice_2.txt");
        File.WriteAllText(f1, "Acme monthly invoice");
        File.WriteAllText(f2, "Acme invoice receipt");

        var profile = orch.GetActiveProfile();
        var queued = await orch.OpenOneTimeFolderScanAsync(root, profile, DepthMode.RootOnly, 0);
        Assert.Equal(2, queued.Count);

        var ids = queued.Select(q => q.Id).ToList();

        // Explicit defer on mixed selection (1 already deferred, 1 not)
        orch.SetDeferred(ids[0], true);
        int deferredChanged = orch.SetDeferredStateBulk(ids, deferred: true);
        Assert.Equal(1, deferredChanged); // Only the non-deferred item changed
        Assert.All(orch.GetQueueItems(), q => Assert.True(q.IsDeferred));

        // Explicit undefer on all
        int undeferredChanged = orch.SetDeferredStateBulk(ids, deferred: false);
        Assert.Equal(2, undeferredChanged);
        Assert.All(orch.GetQueueItems(), q => Assert.False(q.IsDeferred));

        // Common destination ranking across selected items
        var common = QueueOrchestrator.FindCommonDestinationCandidates(orch.GetQueueItems());
        Assert.NotEmpty(common);
        Assert.Equal(2, common[0].MatchCount);
        Assert.Equal(2, common[0].TotalSelectedCount);
        Assert.Contains(common, c => string.Equals(c.FolderPath, invoicesDir, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(common, c => string.Equals(c.FolderPath, receiptsDir, StringComparison.OrdinalIgnoreCase));

        // Manual destination preserved when preserveManualDestination=true, cleared when false
        orch.SetCustomDestinationFolderBulk(ids, manualDir);
        Assert.All(orch.GetQueueItems(), q => Assert.True(q.IsManualDestinationSelection));

        await orch.ReprocessQueueItemsAsync(ids, profile, preserveManualDestination: true);
        Assert.All(orch.GetQueueItems(), q =>
        {
            Assert.True(q.IsManualDestinationSelection);
            Assert.Equal(manualDir, q.PlannedDestinationFolder);
        });

        await orch.ReprocessQueueItemsAsync(ids, profile, preserveManualDestination: false);
        Assert.All(orch.GetQueueItems(), q => Assert.False(q.IsManualDestinationSelection));
    }

    [Fact]
    public async Task MissingFile_AutoRemovedWhenMonitoredFileDeletedOrRenamed()
    {
        var dbPath = Path.Combine(_tempRoot, "mon_delete.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var monDir = Directory.CreateDirectory(Path.Combine(_tempRoot, "WatchedShots")).FullName;
        var profile = orch.GetActiveProfile();
        await orch.SetupMonitoredFolderAsync(monDir, profile.Id, DepthMode.RootOnly, 0, false, DepthMode.RootOnly, 0);

        static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 6000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (predicate()) return true;
                await Task.Delay(100);
            }
            return predicate();
        }

        // 1. Delete a queued monitored file -> automatically removed from queue
        var shot1 = Path.Combine(monDir, "shot_1.txt");
        File.WriteAllText(shot1, "temporary screenshot note");
        Assert.True(await WaitUntilAsync(() => orch.GetQueueItems().Any(q => q.OriginalFileName == "shot_1.txt")));

        File.Delete(shot1);
        Assert.True(await WaitUntilAsync(() => orch.GetQueueItems().All(q => q.OriginalFileName != "shot_1.txt")));

        // 2. Rename a queued monitored file -> old entry removed and new name queued
        var shot2 = Path.Combine(monDir, "shot_2.txt");
        var shot2Renamed = Path.Combine(monDir, "shot_2_renamed.txt");
        File.WriteAllText(shot2, "renamed screenshot note");
        Assert.True(await WaitUntilAsync(() => orch.GetQueueItems().Any(q => q.OriginalFileName == "shot_2.txt")));

        File.Move(shot2, shot2Renamed);
        Assert.True(await WaitUntilAsync(() =>
            orch.GetQueueItems().All(q => q.OriginalFileName != "shot_2.txt") &&
            orch.GetQueueItems().Any(q => q.OriginalFileName == "shot_2_renamed.txt")));
    }

    [Fact]
    public async Task MissingFile_FilingMarksError_CannotBecomeReady_And_RemoveMissingPrunesOnlyMissing()
    {
        var dbPath = Path.Combine(_tempRoot, "missing_prune.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "MissingRoot")).FullName;
        var dest = Directory.CreateDirectory(Path.Combine(root, "Archive")).FullName;
        var keepFile = Path.Combine(root, "keep_me.txt");
        var goneFile = Path.Combine(root, "gone.txt");
        File.WriteAllText(keepFile, "still on disk");
        File.WriteAllText(goneFile, "will be deleted");

        var queued = await orch.OpenOneTimeFolderScanAsync(root, orch.GetActiveProfile(), DepthMode.RootOnly, 0);
        Assert.Equal(2, queued.Count);

        var keepItem = queued.Single(q => q.OriginalFileName == "keep_me.txt");
        var goneItem = queued.Single(q => q.OriginalFileName == "gone.txt");
        orch.SelectDestinationCandidate(keepItem.Id, dest);
        orch.SelectDestinationCandidate(goneItem.Id, dest);

        // Delete gone.txt externally, then attempt to file it
        File.Delete(goneFile);
        var outcome = orch.FileSingleItem(goneItem.Id);
        Assert.False(outcome.Succeeded);
        Assert.True(outcome.IsSourceMissing);

        var reloadedGone = orch.GetQueueItem(goneItem.Id)!;
        Assert.Equal(QueueItemStatus.Error, reloadedGone.Status);
        Assert.True(reloadedGone.HasMissingFileError);
        Assert.False(reloadedGone.IsReadyToFile);

        // Re-selecting a destination or Keep in Place must not clear the missing-file error
        orch.SelectDestinationCandidate(goneItem.Id, dest);
        Assert.Equal(QueueItemStatus.Error, orch.GetQueueItem(goneItem.Id)!.Status);
        Assert.False(orch.GetQueueItem(goneItem.Id)!.IsReadyToFile);

        orch.SetKeepInPlace(goneItem.Id);
        Assert.Equal(QueueItemStatus.Error, orch.GetQueueItem(goneItem.Id)!.Status);
        Assert.False(orch.GetQueueItem(goneItem.Id)!.IsReadyToFile);

        // Prune missing items removes only gone.txt and leaves keep_me.txt intact
        int pruned = orch.RemoveMissingQueueItems();
        Assert.Equal(1, pruned);
        var remaining = orch.GetQueueItems();
        Assert.Single(remaining);
        Assert.Equal(keepItem.Id, remaining[0].Id);
    }

    [Fact]
    public async Task RemoveHistoryEntries_DeletesSelectedRecordsWithoutTouchingDisk()
    {
        var dbPath = Path.Combine(_tempRoot, "hist_remove.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "HistRoot")).FullName;
        var dest = Directory.CreateDirectory(Path.Combine(root, "Filed")).FullName;
        var src = Path.Combine(root, "note.txt");
        File.WriteAllText(src, "filed note");

        var queued = await orch.OpenOneTimeFolderScanAsync(root, orch.GetActiveProfile(), DepthMode.RootOnly, 0);
        orch.SelectDestinationCandidate(queued[0].Id, dest);
        orch.KeepOriginalFilename(queued[0].Id);
        var outcome = orch.FileSingleItem(queued[0].Id);
        Assert.True(outcome.Succeeded);

        var history = orch.GetHistoryEntries();
        Assert.Single(history);
        var destPath = history[0].CurrentFullPath;
        Assert.True(File.Exists(destPath));

        int removed = orch.RemoveHistoryEntries(new[] { history[0].Id });
        Assert.Equal(1, removed);
        Assert.Empty(orch.GetHistoryEntries());
        Assert.True(File.Exists(destPath)); // File on disk untouched
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 6000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (predicate()) return true;
            await Task.Delay(100);
        }
        return predicate();
    }

    [Fact]
    public async Task AutoFile_HighConfidenceExistingFolder_AutoFilesWithSuggestedName_AndRecordsHistory()
    {
        var dbPath = Path.Combine(_tempRoot, "autofile_basic.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "AutoRoot")).FullName;
        var roofDir = Directory.CreateDirectory(Path.Combine(root, "House", "Repairs", "Roof")).FullName;
        var taxDir = Directory.CreateDirectory(Path.Combine(root, "Finance", "Taxes")).FullName;
        File.WriteAllText(Path.Combine(roofDir, "Acme Roofing estimate.pdf"), "stored");
        File.WriteAllText(Path.Combine(taxDir, "2025 W2 tax return.pdf"), "stored");

        var profile = orch.GetActiveProfile();
        MonitoredItemAutoFiledEventArgs? autoFiledEvent = null;
        orch.MonitoredItemAutoFiled += (_, e) => autoFiledEvent = e;

        await orch.SetupMonitoredFolderAsync(
            root,
            profile.Id,
            DepthMode.RootOnly,
            0,
            reviewExistingFiles: false,
            DepthMode.RootOnly,
            0,
            autoFileEnabled: true,
            autoFileMinScore: 0.70,
            autoFileRenameWithSuggestion: true);

        var incoming = Path.Combine(root, "scan_001.txt");
        File.WriteAllText(incoming, "Invoice from Acme Roofing for roof shingle repair and flashing.");

        Assert.True(await WaitUntilAsync(() => autoFiledEvent is not null));
        Assert.False(File.Exists(incoming));
        Assert.Empty(orch.GetQueueItems());

        Assert.NotNull(autoFiledEvent);
        Assert.True(autoFiledEvent!.Outcome.Succeeded);
        Assert.Equal(roofDir, Path.GetDirectoryName(autoFiledEvent.Outcome.DestinationPath!));
        Assert.True(File.Exists(autoFiledEvent.Outcome.DestinationPath!));
        Assert.NotEqual("scan_001.txt", Path.GetFileName(autoFiledEvent.Outcome.DestinationPath!));
        Assert.EndsWith(".txt", autoFiledEvent.Outcome.DestinationPath!);

        var history = orch.GetHistoryEntries();
        Assert.Single(history);
        Assert.Equal(HistoryActionType.AutoFiled, history[0].LastActionType);
        Assert.Equal("Auto-filed", history[0].LastActionDisplay);
        Assert.Contains("Auto-filed", history[0].MoveChain[0].Note);
    }

    [Fact]
    public async Task AutoFile_KeepOriginalFilenameOption_PreservesOriginalName()
    {
        var dbPath = Path.Combine(_tempRoot, "autofile_keepname.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "AutoKeepNameRoot")).FullName;
        var taxDir = Directory.CreateDirectory(Path.Combine(root, "Finance", "Taxes")).FullName;
        File.WriteAllText(Path.Combine(taxDir, "2025 W2 tax return.pdf"), "stored");

        var profile = orch.GetActiveProfile();
        Assert.True(profile.SuggestFilenames);

        await orch.SetupMonitoredFolderAsync(
            root,
            profile.Id,
            DepthMode.RootOnly,
            0,
            reviewExistingFiles: false,
            DepthMode.RootOnly,
            0,
            autoFileEnabled: true,
            autoFileMinScore: 0.70,
            autoFileRenameWithSuggestion: false);

        var incoming = Path.Combine(root, "raw_scan_42.txt");
        File.WriteAllText(incoming, "Federal W2 tax return filing statement and deductions.");

        var expectedDest = Path.Combine(taxDir, "raw_scan_42.txt");
        Assert.True(await WaitUntilAsync(() => File.Exists(expectedDest)));
        Assert.False(File.Exists(incoming));
        Assert.Empty(orch.GetQueueItems());

        var history = orch.GetHistoryEntries();
        Assert.Single(history);
        Assert.Equal(HistoryActionType.AutoFiled, history[0].LastActionType);
        Assert.Equal("raw_scan_42.txt", history[0].CurrentFileName);
    }

    [Fact]
    public async Task AutoFile_BelowThreshold_UncertainTie_AndProposedNewFolder_FallBackToQueue()
    {
        var dbPath = Path.Combine(_tempRoot, "autofile_fallback.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "AutoFallbackRoot")).FullName;
        var travelDir = Directory.CreateDirectory(Path.Combine(root, "Personal", "Travel")).FullName;
        var utilitiesDir = Directory.CreateDirectory(Path.Combine(root, "House", "Utilities")).FullName;
        File.WriteAllText(Path.Combine(travelDir, "Delta flight itinerary.pdf"), "stored");
        File.WriteAllText(Path.Combine(utilitiesDir, "Pacific Gas electric bill.pdf"), "stored");

        var profile = orch.GetActiveProfile();

        // Set a very high auto-file threshold (99%) so clear matches below 99%, ties, and proposed new folders all queue
        await orch.SetupMonitoredFolderAsync(
            root,
            profile.Id,
            DepthMode.RootOnly,
            0,
            reviewExistingFiles: false,
            DepthMode.RootOnly,
            0,
            autoFileEnabled: true,
            autoFileMinScore: 0.99,
            autoFileRenameWithSuggestion: true);

        // 1. Clear match (below 99% threshold)
        var belowThreshold = Path.Combine(root, "electric_note.txt");
        File.WriteAllText(belowThreshold, "Pacific Gas electric bill summary.");

        // 2. Uncertain tie
        var tieFile = Path.Combine(root, "mixed_note.txt");
        File.WriteAllText(tieFile, "Travel itinerary and electric utility summary.");

        // 3. Novel topic -> proposes new folder
        var novelFile = Path.Combine(root, "beekeeping_notes.txt");
        File.WriteAllText(novelFile, "Beekeeping apiary hive inspection notes and honeycombs.");

        Assert.True(await WaitUntilAsync(() =>
        {
            var q = orch.GetQueueItems();
            return q.Count == 3 &&
                   q.All(i => i.Status != QueueItemStatus.Analyzing) &&
                   q.Any(i => i.OriginalFileName == "electric_note.txt" &&
                              i.StatusMessage.Contains("auto-file threshold", StringComparison.OrdinalIgnoreCase));
        }));

        // None should have been auto-filed or moved
        Assert.Empty(orch.GetHistoryEntries());
        Assert.True(File.Exists(belowThreshold));
        Assert.True(File.Exists(tieFile));
        Assert.True(File.Exists(novelFile));

        var items = orch.GetQueueItems();
        var belowItem = items.Single(q => q.OriginalFileName == "electric_note.txt");
        Assert.Equal(QueueItemStatus.Ready, belowItem.Status);
        Assert.Contains("below 99% auto-file threshold", belowItem.StatusMessage);

        var tieItem = items.Single(q => q.OriginalFileName == "mixed_note.txt");
        Assert.Equal(QueueItemStatus.NeedsDecision, tieItem.Status);

        var novelItem = items.Single(q => q.OriginalFileName == "beekeeping_notes.txt");
        Assert.Equal(QueueItemStatus.NeedsDecision, novelItem.Status);
        Assert.True(novelItem.DestinationCandidates[0].IsProposedNewFolder);
        Assert.False(Directory.Exists(novelItem.DestinationCandidates[0].FolderPath));
    }

    [Fact]
    public async Task AutoFile_InitialSetupReviewAndManualScan_NeverAutoFileExistingFiles()
    {
        var dbPath = Path.Combine(_tempRoot, "autofile_existing.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "AutoExistingRoot")).FullName;
        var roofDir = Directory.CreateDirectory(Path.Combine(root, "House", "Repairs", "Roof")).FullName;
        File.WriteAllText(Path.Combine(roofDir, "Acme Roofing estimate.pdf"), "stored");

        var existingFile = Path.Combine(root, "existing_roof_invoice.txt");
        File.WriteAllText(existingFile, "Invoice from Acme Roofing for roof shingle repair and flashing.");

        var profile = orch.GetActiveProfile();
        var (folder, queuedOnSetup) = await orch.SetupMonitoredFolderAsync(
            root,
            profile.Id,
            DepthMode.RootOnly,
            0,
            reviewExistingFiles: true,
            DepthMode.RootOnly,
            0,
            autoFileEnabled: true,
            autoFileMinScore: 0.60,
            autoFileRenameWithSuggestion: true);

        // Initial review must queue, never auto-file
        Assert.Single(queuedOnSetup);
        Assert.True(File.Exists(existingFile));
        Assert.Empty(orch.GetHistoryEntries());

        // Manual scan must also queue, never auto-file
        var queuedOnManual = await orch.RunManualScanOnMonitoredFolderAsync(folder.Id, DepthMode.RootOnly, 0);
        Assert.Single(queuedOnManual);
        Assert.True(File.Exists(existingFile));
        Assert.Empty(orch.GetHistoryEntries());
    }

    [Fact]
    public async Task AutoFile_DestinationConflict_PreservesBothFiles_AndClearsErrorOnRename()
    {
        var dbPath = Path.Combine(_tempRoot, "autofile_conflict.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "AutoConflictRoot")).FullName;
        var taxDir = Directory.CreateDirectory(Path.Combine(root, "Finance", "Taxes")).FullName;
        File.WriteAllText(Path.Combine(taxDir, "2025 W2 tax return.pdf"), "stored");

        // Pre-occupy the exact target filename in Finance\Taxes
        var occupiedDest = Path.Combine(taxDir, "w2_2025.txt");
        File.WriteAllText(occupiedDest, "ORIGINAL DESTINATION CONTENT");

        var profile = orch.GetActiveProfile();
        await orch.SetupMonitoredFolderAsync(
            root,
            profile.Id,
            DepthMode.RootOnly,
            0,
            reviewExistingFiles: false,
            DepthMode.RootOnly,
            0,
            autoFileEnabled: true,
            autoFileMinScore: 0.70,
            autoFileRenameWithSuggestion: false);

        var incoming = Path.Combine(root, "w2_2025.txt");
        File.WriteAllText(incoming, "Federal W2 tax return filing statement and deductions.");

        Assert.True(await WaitUntilAsync(() => orch.GetQueueItems().Any(q => q.HasAutoFileConflictError)));

        // Both files preserved untouched
        Assert.True(File.Exists(incoming));
        Assert.Equal("ORIGINAL DESTINATION CONTENT", File.ReadAllText(occupiedDest));
        Assert.Empty(orch.GetHistoryEntries());

        var conflictItem = orch.GetQueueItems().Single();
        Assert.Equal(QueueItemStatus.Error, conflictItem.Status);
        Assert.True(conflictItem.HasAutoFileConflictError);
        Assert.False(conflictItem.IsReadyToFile);

        // Renaming resolves the conflict error and transitions to Ready
        var renamed = orch.SetPlannedFilename(conflictItem.Id, "w2_2025_copy.txt")!;
        Assert.False(renamed.HasAutoFileConflictError);
        Assert.Null(renamed.AnalysisError);
        Assert.Equal(QueueItemStatus.Ready, renamed.Status);
        Assert.True(renamed.IsReadyToFile);

        var manualOutcome = orch.FileSingleItem(renamed.Id);
        Assert.True(manualOutcome.Succeeded);
        Assert.True(File.Exists(Path.Combine(taxDir, "w2_2025_copy.txt")));
        Assert.Equal("ORIGINAL DESTINATION CONTENT", File.ReadAllText(occupiedDest));
    }

    [Fact]
    public async Task AutoFile_UndoRestoresToMonitoredRoot_WithoutReTriggeringAutoFile()
    {
        var dbPath = Path.Combine(_tempRoot, "autofile_undo.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "AutoUndoRoot")).FullName;
        var roofDir = Directory.CreateDirectory(Path.Combine(root, "House", "Repairs", "Roof")).FullName;
        File.WriteAllText(Path.Combine(roofDir, "Acme Roofing estimate.pdf"), "stored");

        var profile = orch.GetActiveProfile();
        await orch.SetupMonitoredFolderAsync(
            root,
            profile.Id,
            DepthMode.RootOnly,
            0,
            reviewExistingFiles: false,
            DepthMode.RootOnly,
            0,
            autoFileEnabled: true,
            autoFileMinScore: 0.70,
            autoFileRenameWithSuggestion: false);

        var incoming = Path.Combine(root, "roof_bill.txt");
        File.WriteAllText(incoming, "Invoice from Acme Roofing for roof shingle repair and flashing.");

        Assert.True(await WaitUntilAsync(() => orch.GetHistoryEntries().Count == 1));
        var hist = orch.GetHistoryEntries().Single();
        Assert.Equal(HistoryActionType.AutoFiled, hist.LastActionType);
        Assert.False(File.Exists(incoming));

        // Preview and execute Undo
        var preview = orch.PreviewUndo(hist.Id);
        Assert.True(preview.CanUndo);
        Assert.Equal(incoming, preview.RestorePath);
        Assert.Equal(HistoryActionType.AutoFiled, preview.ActionBeingUndone);

        var undoOutcome = orch.UndoHistoryEntry(hist.Id);
        Assert.True(undoOutcome.Succeeded);
        Assert.True(File.Exists(incoming));
        Assert.False(File.Exists(Path.Combine(roofDir, "roof_bill.txt")));

        // Wait past debounce window to prove SelfMoveTracker suppresses re-queuing & re-auto-filing
        await Task.Delay(700);
        Assert.True(File.Exists(incoming));
        Assert.Empty(orch.GetQueueItems());
        Assert.Single(orch.GetHistoryEntries());
        Assert.Equal(HistoryActionType.Undone, orch.Database.GetHistoryEntry(hist.Id)!.LastActionType);
    }

    [Fact]
    public async Task AutoFile_EntireTreeMonitoring_PreventsSelfMoveRequeueLoop()
    {
        var dbPath = Path.Combine(_tempRoot, "autofile_tree.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "AutoTreeRoot")).FullName;
        var roofDir = Directory.CreateDirectory(Path.Combine(root, "House", "Repairs", "Roof")).FullName;
        File.WriteAllText(Path.Combine(roofDir, "Acme Roofing estimate.pdf"), "stored");

        var profile = orch.GetActiveProfile();
        int autoFileCount = 0;
        orch.MonitoredItemAutoFiled += (_, _) => Interlocked.Increment(ref autoFileCount);

        await orch.SetupMonitoredFolderAsync(
            root,
            profile.Id,
            DepthMode.EntireTree,
            0,
            reviewExistingFiles: false,
            DepthMode.RootOnly,
            0,
            autoFileEnabled: true,
            autoFileMinScore: 0.70,
            autoFileRenameWithSuggestion: false);

        var incoming = Path.Combine(root, "tree_roof_bill.txt");
        File.WriteAllText(incoming, "Invoice from Acme Roofing for roof shingle repair and flashing.");

        var expectedDest = Path.Combine(roofDir, "tree_roof_bill.txt");
        Assert.True(await WaitUntilAsync(() => File.Exists(expectedDest)));

        // Wait past watcher debounce to ensure the move into the monitored subtree does not re-trigger
        await Task.Delay(700);
        Assert.Equal(1, autoFileCount);
        Assert.Empty(orch.GetQueueItems());
        Assert.Single(orch.GetHistoryEntries());
        Assert.True(File.Exists(expectedDest));
    }

    [Fact]
    public async Task BatchScan_StreamsProgressiveQueueChangedEvents_BeforeBatchCompletes()
    {
        var dbPath = Path.Combine(_tempRoot, "progressive_refresh.db");
        using var db = new AutofilerDatabase(dbPath);
        var aiClient = new ControlledAiClient();
        using var orch = new QueueOrchestrator(db, aiClient);
        orch.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-test-progressive");

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "ProgressiveRoot")).FullName;
        var mathDir = Directory.CreateDirectory(Path.Combine(root, "Mathematics")).FullName;
        File.WriteAllText(Path.Combine(mathDir, "existing_algebra.pdf"), "stored");

        File.WriteAllText(Path.Combine(root, "book_1.txt"), "First mathematics book");
        File.WriteAllText(Path.Combine(root, "book_2.txt"), "Second uncertain book");
        File.WriteAllText(Path.Combine(root, "book_3.txt"), "Third mathematics book");

        aiClient.SetResponse("book_1.txt", new AiAnalysisResponse
        {
            Understanding = "Algebra reference",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Mathematics", Score = 0.92, Reason = "Clear algebra match" }
            },
            Filenames = new List<AiFilenameResult>
            {
                new() { SuggestedName = "Book 1 Clean.txt", Score = 0.90, Reason = "Clean title" }
            }
        });
        aiClient.SetResponse("book_2.txt", new AiAnalysisResponse
        {
            Understanding = "Ambiguous reference",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Mathematics", Score = 0.50, Reason = "Weak match" }
            }
        });
        aiClient.SetResponse("book_3.txt", new AiAnalysisResponse
        {
            Understanding = "Geometry reference",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Mathematics", Score = 0.89, Reason = "Clear geometry match" }
            }
        });

        int queueChangedEvents = 0;
        var progressEvents = new List<AnalysisProgressEventArgs>();
        orch.QueueChanged += (_, _) => Interlocked.Increment(ref queueChangedEvents);
        orch.AnalysisProgressChanged += (_, e) =>
        {
            lock (progressEvents) progressEvents.Add(e);
        };

        var profile = orch.GetActiveProfile();
        var scanTask = orch.OpenOneTimeFolderScanAsync(root, profile, DepthMode.RootOnly, 0);

        // Wait until book_1.txt enters AnalyzeAsync while book_2 and book_3 are still waiting
        await aiClient.WaitUntilStartedAsync("book_1.txt");

        var initialSnapshot = orch.GetQueueItems();
        Assert.Equal(3, initialSnapshot.Count);
        Assert.All(initialSnapshot, i => Assert.Equal(QueueItemStatus.Analyzing, i.Status));
        Assert.True(QueueOrchestrator.IsActivelyAnalyzing(initialSnapshot.Single(i => i.OriginalFileName == "book_1.txt")));
        Assert.False(QueueOrchestrator.IsActivelyAnalyzing(initialSnapshot.Single(i => i.OriginalFileName == "book_2.txt")));
        Assert.True(Volatile.Read(ref queueChangedEvents) >= 2); // Initial batch stage + active start of book_1

        // Complete ONLY book_1.txt -> UI must receive QueueChanged immediately while scanTask is still running!
        int beforeBook1Finish = Volatile.Read(ref queueChangedEvents);
        aiClient.Release("book_1.txt");
        await aiClient.WaitUntilStartedAsync("book_2.txt");

        Assert.False(scanTask.IsCompleted);
        Assert.True(Volatile.Read(ref queueChangedEvents) > beforeBook1Finish);

        var midSnapshot = orch.GetQueueItems();
        var book1Mid = midSnapshot.Single(i => i.OriginalFileName == "book_1.txt");
        var book2Mid = midSnapshot.Single(i => i.OriginalFileName == "book_2.txt");
        var book3Mid = midSnapshot.Single(i => i.OriginalFileName == "book_3.txt");
        Assert.Equal(QueueItemStatus.Ready, book1Mid.Status);
        Assert.Equal("Book 1 Clean.txt", book1Mid.PlannedFileName);
        Assert.Equal("Algebra reference", book1Mid.FileUnderstandingSummary);
        Assert.Equal(QueueItemStatus.Analyzing, book2Mid.Status);
        Assert.True(QueueOrchestrator.IsActivelyAnalyzing(book2Mid));
        Assert.Equal(QueueItemStatus.Analyzing, book3Mid.Status);

        // Release remaining files and verify completion
        aiClient.Release("book_2.txt");
        await aiClient.WaitUntilStartedAsync("book_3.txt");
        Assert.Equal(QueueItemStatus.NeedsDecision, orch.GetQueueItems().Single(i => i.OriginalFileName == "book_2.txt").Status);

        aiClient.Release("book_3.txt");
        var completed = await scanTask;
        Assert.Equal(3, completed.Count);
        Assert.All(orch.GetQueueItems(), i => Assert.NotEqual(QueueItemStatus.Analyzing, i.Status));
        lock (progressEvents)
        {
            Assert.Contains(progressEvents, p => p.CurrentIndex == 1 && p.TotalCount == 3 && !p.IsCompleted);
            Assert.Contains(progressEvents, p => p.CurrentIndex == 3 && p.TotalCount == 3 && p.IsCompleted);
        }
    }

    [Fact]
    public async Task InFlightAnalysis_PreservesConcurrentUserChoices_AndCancelsRemovedItems()
    {
        var dbPath = Path.Combine(_tempRoot, "inflight_race.db");
        using var db = new AutofilerDatabase(dbPath);
        var aiClient = new ControlledAiClient();
        using var orch = new QueueOrchestrator(db, aiClient);
        orch.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-test-race");

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "RaceRoot")).FullName;
        var aiDest = Directory.CreateDirectory(Path.Combine(root, "AiFolder")).FullName;
        var manualDest = Directory.CreateDirectory(Path.Combine(root, "ManualFolder")).FullName;
        File.WriteAllText(Path.Combine(aiDest, "seed.txt"), "stored");
        File.WriteAllText(Path.Combine(manualDest, "seed.txt"), "stored");

        File.WriteAllText(Path.Combine(root, "f1_edit_inflight.txt"), "content 1");
        File.WriteAllText(Path.Combine(root, "f2_remove_queued.txt"), "content 2");
        File.WriteAllText(Path.Combine(root, "f3_remove_inflight.txt"), "content 3");

        aiClient.SetResponse("f1_edit_inflight.txt", new AiAnalysisResponse
        {
            Understanding = "AI finished after user decision",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "AiFolder", Score = 0.95, Reason = "AI preferred folder" }
            },
            Filenames = new List<AiFilenameResult>
            {
                new() { SuggestedName = "AI Suggested.txt", Score = 0.92, Reason = "AI name" }
            }
        });

        var scanTask = orch.OpenOneTimeFolderScanAsync(root, orch.GetActiveProfile(), DepthMode.RootOnly, 0);
        await aiClient.WaitUntilStartedAsync("f1_edit_inflight.txt");

        var initial = orch.GetQueueItems();
        var item1 = initial.Single(i => i.OriginalFileName == "f1_edit_inflight.txt");
        var item2 = initial.Single(i => i.OriginalFileName == "f2_remove_queued.txt");
        var item3 = initial.Single(i => i.OriginalFileName == "f3_remove_inflight.txt");

        // 1. User makes manual destination + custom filename decisions on item1 WHILE its AI call is in flight
        orch.SelectDestinationCandidate(item1.Id, manualDest);
        orch.SetPlannedFilename(item1.Id, "User Custom Name.txt");

        // 2. User removes item2 while it is queued (before AI ever starts on it)
        orch.RemoveQueueItem(item2.Id);

        // Complete item1 -> item2 should be skipped completely, and item3 should start next
        aiClient.Release("f1_edit_inflight.txt");
        await aiClient.WaitUntilStartedAsync("f3_remove_inflight.txt");
        Assert.False(aiClient.WasStarted("f2_remove_queued.txt"));

        // Verify item1 kept user's manual destination and custom filename while still receiving AI understanding/candidates
        var reloaded1 = orch.GetQueueItem(item1.Id)!;
        Assert.Equal(QueueItemStatus.Ready, reloaded1.Status);
        Assert.True(reloaded1.IsManualDestinationSelection);
        Assert.Equal(manualDest, reloaded1.PlannedDestinationFolder);
        Assert.Equal("User Custom Name.txt", reloaded1.PlannedFileName);
        Assert.Equal("AI finished after user decision", reloaded1.FileUnderstandingSummary);

        // 3. User removes item3 WHILE item3's AI HTTP call is actively in flight -> token cancels and item3 stays deleted
        orch.RemoveQueueItem(item3.Id);
        Assert.True(await WaitUntilAsync(() => aiClient.WasCancelled("f3_remove_inflight.txt")));

        await scanTask;
        var remaining = orch.GetQueueItems();
        Assert.Single(remaining);
        Assert.Equal(item1.Id, remaining[0].Id);
    }

    [Fact]
    public async Task MalformedAiFields_AndInterruptedAnalyzingItems_RecoverWithoutStuckQueueState()
    {
        var dbPath = Path.Combine(_tempRoot, "recover_analyzing.db");
        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "RecoverRoot")).FullName;
        var validDir = Directory.CreateDirectory(Path.Combine(root, "Roofing")).FullName;
        File.WriteAllText(Path.Combine(validDir, "Acme Roofing shingle estimate.pdf"), "stored");

        var weirdFile = Path.Combine(root, "weird_ai.txt");
        var interruptedFile = Path.Combine(root, "interrupted_roofing_invoice.txt");
        File.WriteAllText(weirdFile, "Math notes");
        File.WriteAllText(interruptedFile, "Invoice from Acme Roofing for roof shingle repair and flashing.");

        // 1. Test null lists + illegal Windows colon in AI destination path
        using (var db1 = new AutofilerDatabase(dbPath))
        {
            var malformedClient = new DelegateAiClient((_, _) => Task.FromResult(new AiAnalysisResponse
            {
                Understanding = null!,
                Destinations = new List<AiDestinationResult>
                {
                    new() { RelativePath = "Math: Illegal|Path", Score = 0.85, IsProposedNewFolder = false }
                },
                Filenames = null!
            }));
            using var orch1 = new QueueOrchestrator(db1, malformedClient);
            orch1.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-test-malformed");

            var analyzed = await orch1.QueueExplicitFilesAsync(new[] { weirdFile });
            Assert.Single(analyzed);
            Assert.NotEqual(QueueItemStatus.Analyzing, analyzed[0].Status);
            Assert.NotEmpty(analyzed[0].DestinationCandidates);

            // Persist a second item left in Analyzing status (simulating app exit mid-analysis)
            db1.SaveQueueItem(new QueueItem
            {
                RootPath = root,
                ProfileId = orch1.GetActiveProfile().Id,
                CurrentFolderPath = root,
                CurrentFullPath = interruptedFile,
                OriginalFileName = "interrupted_roofing_invoice.txt",
                PlannedFileName = "interrupted_roofing_invoice.txt",
                Status = QueueItemStatus.Analyzing,
                StatusMessage = "Analyzing..."
            });
            orch1.Credentials.SetApiKey(AiProviderType.OpenAI, null); // Use local engine on restart
        }

        // 2. Simulate restart and verify ResumeIncompleteQueueItemsAsync resolves the stuck Analyzing item
        using (var db2 = new AutofilerDatabase(dbPath))
        using (var orch2 = new QueueOrchestrator(db2))
        {
            Assert.Contains(orch2.GetQueueItems(), q => q.OriginalFileName == "interrupted_roofing_invoice.txt" && q.Status == QueueItemStatus.Analyzing);

            var resumed = await orch2.ResumeIncompleteQueueItemsAsync();
            Assert.Single(resumed);
            var resolved = orch2.GetQueueItems().Single(q => q.OriginalFileName == "interrupted_roofing_invoice.txt");
            Assert.Equal(QueueItemStatus.Ready, resolved.Status);
            Assert.Equal(validDir, resolved.PlannedDestinationFolder);
        }
    }

    private sealed class DelegateAiClient : IAiProviderClient
    {
        private readonly Func<FileEvidence, CancellationToken, Task<AiAnalysisResponse>> _handler;

        public DelegateAiClient(Func<FileEvidence, CancellationToken, Task<AiAnalysisResponse>> handler)
            => _handler = handler;

        public Task<AiAnalysisResponse> AnalyzeAsync(
            AiProviderType provider,
            string apiKey,
            string model,
            FilingProfile profile,
            FileEvidence evidence,
            string rootPath,
            List<DestinationFolderSnapshot> candidateFolders,
            CancellationToken ct = default) => _handler(evidence, ct);

        public Task<List<string>> ListModelsAsync(AiProviderType provider, string? apiKey, CancellationToken ct = default)
            => Task.FromResult(new List<string>());
    }

    private sealed class ControlledAiClient : IAiProviderClient
    {
        private readonly Dictionary<string, TaskCompletionSource> _started = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TaskCompletionSource> _release = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AiAnalysisResponse> _responses = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _cancelled = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _sync = new();

        public void SetResponse(string fileName, AiAnalysisResponse response)
        {
            lock (_sync) _responses[fileName] = response;
        }

        private (TaskCompletionSource Started, TaskCompletionSource Release) GetGates(string fileName)
        {
            lock (_sync)
            {
                if (!_started.TryGetValue(fileName, out var s))
                {
                    s = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _started[fileName] = s;
                }
                if (!_release.TryGetValue(fileName, out var r))
                {
                    r = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _release[fileName] = r;
                }
                return (s, r);
            }
        }

        public Task WaitUntilStartedAsync(string fileName) => GetGates(fileName).Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        public void Release(string fileName) => GetGates(fileName).Release.TrySetResult();
        public bool WasStarted(string fileName) { lock (_sync) return _started.TryGetValue(fileName, out var s) && s.Task.IsCompleted; }
        public bool WasCancelled(string fileName) { lock (_sync) return _cancelled.Contains(fileName); }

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
            var (started, release) = GetGates(evidence.FileName);
            started.TrySetResult();
            try
            {
                await release.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                lock (_sync) _cancelled.Add(evidence.FileName);
                throw;
            }

            lock (_sync)
            {
                if (_responses.TryGetValue(evidence.FileName, out var resp))
                    return resp;
            }
            return new AiAnalysisResponse { Understanding = "Default controlled response" };
        }

        public Task<List<string>> ListModelsAsync(AiProviderType provider, string? apiKey, CancellationToken ct = default)
            => Task.FromResult(new List<string>());
    }

    [Fact]
    public async Task BatchInstallerCohort_PassesLiveSiblingsAndPendingFolders_AndAutoConsolidatesFragmentedProposals()
    {
        var dbPath = Path.Combine(_tempRoot, "cohort_installers.db");
        using var db = new AutofilerDatabase(dbPath);
        var aiClient = new CohortAwareMockAiClient();
        using var orch = new QueueOrchestrator(db, aiClient);
        orch.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-test-cohort");

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "Development and Runtimes")).FullName;
        var vsCodeDir = Directory.CreateDirectory(Path.Combine(root, "VS Code")).FullName;
        File.WriteAllText(Path.Combine(vsCodeDir, "VSCodeUserSetup-x64-1.97.0.exe"), "stored");

        var fileSpecs = new (string Name, string InitialProposed, bool MatchesExistingVsCode)[]
        {
            ("VSCodeUserSetup-x64-1.98.0.exe", "VS Code", true),
            ("CursorUserSetup-x64-3.1.05.exe", "Cursor", false),
            ("WindsurfUserSetup-x64-1.13.5.exe", "Windsurf", false),
            ("Codex Installer.exe", "Codex", false),
            ("Git-2.52.0-64-bit.exe", "Git", false),
            ("GitHubDesktopSetup-x64.exe", "GitHub Desktop", false),
            ("SourceTreeSetup-3.4.25.exe", "Sourcetree", false),
            ("dotnet-sdk-10.0.101-win-x64.exe", ".NET", false),
            ("windowsdesktop-runtime-9.0.11-win-x64.exe", "Windows Desktop Runtime", false)
        };

        var paths = new List<string>();
        foreach (var spec in fileSpecs)
        {
            var full = Path.Combine(root, spec.Name);
            File.WriteAllText(full, $"Installer binary for {spec.Name}");
            paths.Add(full);

            aiClient.PerFileResponses[spec.Name] = new AiAnalysisResponse
            {
                Understanding = $"Windows installer for {spec.InitialProposed}",
                Destinations = spec.MatchesExistingVsCode
                    ? new List<AiDestinationResult>
                    {
                        new() { RelativePath = "VS Code", Score = 0.94, Reason = "Matches existing VS Code folder", IsProposedNewFolder = false }
                    }
                    : new List<AiDestinationResult>
                    {
                        new() { RelativePath = spec.InitialProposed, Score = 0.84, Reason = $"Per-product folder for {spec.InitialProposed}", IsProposedNewFolder = true },
                        new() { RelativePath = "VS Code", Score = 0.25, Reason = "Existing subfolder", IsProposedNewFolder = false }
                    },
                Filenames = new List<AiFilenameResult>
                {
                    new() { SuggestedName = $"Clean {spec.Name}", Score = 0.88, Reason = "Cleaned installer name" }
                }
            };
        }

        aiClient.ConsolidateHandler = (items, anchors, aggressive) =>
        {
            var resp = new AiCohortConsolidationResponse
            {
                CohortFolders = new List<AiCohortFolderDefinition>
                {
                    new() { RelativePath = "Code Editors", Purpose = "AI and code editors" },
                    new() { RelativePath = "Version Control", Purpose = "Git CLI and desktop Git clients" },
                    new() { RelativePath = "Runtimes & SDKs", Purpose = ".NET SDK and desktop runtime installers" }
                }
            };

            foreach (var item in items)
            {
                string groupFolder;
                string narrower;
                if (item.OriginalFileName.Contains("Cursor", StringComparison.OrdinalIgnoreCase) ||
                    item.OriginalFileName.Contains("Windsurf", StringComparison.OrdinalIgnoreCase) ||
                    item.OriginalFileName.Contains("Codex", StringComparison.OrdinalIgnoreCase))
                {
                    groupFolder = "Code Editors";
                    narrower = item.CurrentCandidates[0].RelativePath;
                }
                else if (item.OriginalFileName.Contains("Git", StringComparison.OrdinalIgnoreCase) ||
                         item.OriginalFileName.Contains("SourceTree", StringComparison.OrdinalIgnoreCase))
                {
                    groupFolder = "Version Control";
                    narrower = item.CurrentCandidates[0].RelativePath;
                }
                else
                {
                    groupFolder = "Runtimes & SDKs";
                    narrower = ".NET";
                }

                resp.Assignments.Add(new AiCohortItemAssignment
                {
                    FileIndex = item.FileIndex,
                    FileName = item.OriginalFileName,
                    Destinations = new List<AiDestinationResult>
                    {
                        new() { RelativePath = groupFolder, Score = 0.89, Reason = $"Grouped into {groupFolder} with related batch siblings.", IsProposedNewFolder = true },
                        new() { RelativePath = narrower, Score = 0.71, Reason = $"Narrower product/subtopic option ({narrower}).", IsProposedNewFolder = true }
                    }
                });
            }

            return resp;
        };

        var analyzed = await orch.QueueExplicitFilesAsync(paths);
        Assert.Equal(9, analyzed.Count);

        // 1. First analyzed file received all 8 siblings in its BatchAnalysisContext; later files received pending proposed folders!
        Assert.NotEmpty(aiClient.CapturedBatchContexts);
        var firstCtx = aiClient.CapturedBatchContexts["VSCodeUserSetup-x64-1.98.0.exe"];
        Assert.NotNull(firstCtx);
        Assert.Equal(8, firstCtx!.SiblingFiles.Count);

        var laterCtx = aiClient.CapturedBatchContexts["SourceTreeSetup-3.4.25.exe"];
        Assert.NotNull(laterCtx);
        Assert.Contains(laterCtx!.PendingProposedFolders, p => p.RelativePath == "Git" || p.RelativePath == "GitHub Desktop");

        // 2. Automatic post-batch consolidation ran once for the 8 proposed-folder items (excluding Ready VS Code match)
        Assert.Equal(1, aiClient.ConsolidateCallCount);
        Assert.Equal(8, aiClient.LastConsolidatedItemCount);

        // 3. Existing VS Code match stayed Ready, and per-file planned filenames were preserved untouched
        var vsCodeItem = analyzed.Single(i => i.OriginalFileName == "VSCodeUserSetup-x64-1.98.0.exe");
        Assert.Equal(QueueItemStatus.Ready, vsCodeItem.Status);
        Assert.Equal(vsCodeDir, vsCodeItem.PlannedDestinationFolder);

        foreach (var item in analyzed)
            Assert.Equal($"Clean {item.OriginalFileName}", item.PlannedFileName);

        // 4. All 8 novel items consolidated from 8 fragmented folders down to 3 shared #1 folders, with #2 narrower alternatives intact
        var novelItems = analyzed.Where(i => i.OriginalFileName != "VSCodeUserSetup-x64-1.98.0.exe").ToList();
        Assert.All(novelItems, i =>
        {
            Assert.Equal(QueueItemStatus.NeedsDecision, i.Status);
            Assert.True(i.IsProposedNewFolderSelected);
            Assert.False(i.IsProposedNewFolderAccepted);
            Assert.True(i.DestinationCandidates.Count >= 3); // #1 group folder, #2 narrower option, #3 existing VS Code preserved
        });

        var distinctTopFolders = novelItems
            .Select(i => Path.GetFileName(i.PlannedDestinationFolder!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n)
            .ToList();
        Assert.Equal(new[] { "Code Editors", "Runtimes & SDKs", "Version Control" }, distinctTopFolders);

        // 5. Common Suggested Folders across the 3 VCS items now reports 3/3 match on "Version Control"
        var vcsItems = novelItems.Where(i =>
            i.OriginalFileName.Contains("Git", StringComparison.OrdinalIgnoreCase) ||
            i.OriginalFileName.Contains("SourceTree", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(3, vcsItems.Count);
        var commonVcs = QueueOrchestrator.FindCommonDestinationCandidates(vcsItems);
        Assert.Equal("Version Control", commonVcs[0].RelativePath);
        Assert.Equal(3, commonVcs[0].MatchCount);
        Assert.True(commonVcs[0].IsProposedNewFolder);

        // 6. Proposed folders still do not exist on disk until accepted and filed
        Assert.False(Directory.Exists(Path.Combine(root, "Version Control")));
        int accepted = orch.AcceptProposedNewFoldersBulk(vcsItems.Select(v => v.Id));
        Assert.Equal(3, accepted);
        Assert.False(Directory.Exists(Path.Combine(root, "Version Control")));

        var filed = orch.FileReadyItems(vcsItems.Select(v => v.Id));
        Assert.Equal(3, filed.SucceededCount);
        Assert.True(Directory.Exists(Path.Combine(root, "Version Control")));
    }

    [Fact]
    public async Task NewFolderGroupingMode_Individual_SkipsCohortConsolidation_AndSeedsCohortPromptTemplate()
    {
        var dbPath = Path.Combine(_tempRoot, "individual_mode.db");
        using var db = new AutofilerDatabase(dbPath);

        // Built-in Cohort-Consolidated Destination Ranking template is seeded automatically
        var rankPrompts = db.GetPromptTemplates(PromptTaskType.RankDestinations);
        Assert.Contains(rankPrompts, p =>
            p.Id == "builtin-rank-cohort-consolidated" &&
            p.Name == "Cohort-Consolidated Destination Ranking" &&
            p.Body == DefaultPrompts.CohortConsolidatedRankDestinations);

        // Legacy profile JSON without newFolderGroupingMode deserializes to Consolidated, and Clone() preserves custom mode
        var legacyDeserialized = System.Text.Json.JsonSerializer.Deserialize<FilingProfile>("{\"name\":\"Legacy\"}");
        Assert.NotNull(legacyDeserialized);
        Assert.Equal(NewFolderGroupingMode.Consolidated, legacyDeserialized!.NewFolderGroupingMode);

        var aiClient = new CohortAwareMockAiClient();
        using var orch = new QueueOrchestrator(db, aiClient);
        orch.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-test-individual");

        var profile = orch.GetActiveProfile();
        profile.NewFolderGroupingMode = NewFolderGroupingMode.Individual;
        db.SaveProfile(profile);

        var cloned = profile.Clone("Cloned Individual");
        Assert.Equal(NewFolderGroupingMode.Individual, cloned.NewFolderGroupingMode);

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "IndividualRoot")).FullName;
        var f1 = Path.Combine(root, "CursorSetup.exe");
        var f2 = Path.Combine(root, "WindsurfSetup.exe");
        File.WriteAllText(f1, "a");
        File.WriteAllText(f2, "b");

        aiClient.PerFileResponses["CursorSetup.exe"] = new AiAnalysisResponse
        {
            Understanding = "Cursor",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Cursor", Score = 0.85, IsProposedNewFolder = true }
            }
        };
        aiClient.PerFileResponses["WindsurfSetup.exe"] = new AiAnalysisResponse
        {
            Understanding = "Windsurf",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Windsurf", Score = 0.85, IsProposedNewFolder = true }
            }
        };
        aiClient.ConsolidateHandler = (_, _, _) => new AiCohortConsolidationResponse();

        var items = await orch.QueueExplicitFilesAsync(new[] { f1, f2 });
        Assert.Equal(2, items.Count);
        Assert.Null(aiClient.CapturedBatchContexts["CursorSetup.exe"]);
        Assert.Null(aiClient.CapturedBatchContexts["WindsurfSetup.exe"]);
        Assert.Equal(0, aiClient.ConsolidateCallCount);
        Assert.Equal(Path.Combine(root, "Cursor"), items.Single(i => i.OriginalFileName == "CursorSetup.exe").PlannedDestinationFolder);
        Assert.Equal(Path.Combine(root, "Windsurf"), items.Single(i => i.OriginalFileName == "WindsurfSetup.exe").PlannedDestinationFolder);
    }

    [Fact]
    public async Task CanonicalProposedFolderSnapping_ConvergesSpellingVariants_AcrossSubsequentArrivals()
    {
        var dbPath = Path.Combine(_tempRoot, "canonical_snap.db");
        using var db = new AutofilerDatabase(dbPath);
        var aiClient = new CohortAwareMockAiClient();
        using var orch = new QueueOrchestrator(db, aiClient);
        orch.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-test-snap");

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "SnapRoot")).FullName;
        var f1 = Path.Combine(root, "dotnet-sdk.exe");
        var f2 = Path.Combine(root, "python-3.13.exe");
        var f3 = Path.Combine(root, "cursor.exe");
        var f4 = Path.Combine(root, "windsurf.exe");
        File.WriteAllText(f1, "1");
        File.WriteAllText(f2, "2");
        File.WriteAllText(f3, "3");
        File.WriteAllText(f4, "4");

        aiClient.PerFileResponses["dotnet-sdk.exe"] = new AiAnalysisResponse
        {
            Understanding = ".NET SDK",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Runtimes & SDKs", Score = 0.88, IsProposedNewFolder = true }
            }
        };
        aiClient.PerFileResponses["python-3.13.exe"] = new AiAnalysisResponse
        {
            Understanding = "Python runtime",
            Destinations = new List<AiDestinationResult>
            {
                // Variant spelling: "and" instead of "&", singular "SDK", lowercase
                new() { RelativePath = "runtimes and sdk", Score = 0.86, IsProposedNewFolder = true }
            }
        };
        aiClient.PerFileResponses["cursor.exe"] = new AiAnalysisResponse
        {
            Understanding = "Cursor editor",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Code Editors & IDEs", Score = 0.87, IsProposedNewFolder = true }
            }
        };
        aiClient.PerFileResponses["windsurf.exe"] = new AiAnalysisResponse
        {
            Understanding = "Windsurf editor",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Code Editor and IDE", Score = 0.85, IsProposedNewFolder = true }
            }
        };

        // Queue one by one (simulating separate arrivals over time)
        await orch.QueueExplicitFilesAsync(new[] { f1 });
        await orch.QueueExplicitFilesAsync(new[] { f2 });
        await orch.QueueExplicitFilesAsync(new[] { f3 });
        await orch.QueueExplicitFilesAsync(new[] { f4 });

        var queued = orch.GetQueueItems();
        var expectedRuntimes = Path.Combine(root, "Runtimes & SDKs");
        var expectedEditors = Path.Combine(root, "Code Editors & IDEs");

        Assert.Equal(expectedRuntimes, queued.Single(q => q.OriginalFileName == "dotnet-sdk.exe").PlannedDestinationFolder);
        Assert.Equal(expectedRuntimes, queued.Single(q => q.OriginalFileName == "python-3.13.exe").PlannedDestinationFolder);
        Assert.Equal(expectedEditors, queued.Single(q => q.OriginalFileName == "cursor.exe").PlannedDestinationFolder);
        Assert.Equal(expectedEditors, queued.Single(q => q.OriginalFileName == "windsurf.exe").PlannedDestinationFolder);
    }

    [Fact]
    public async Task ManualConsolidateProposedFolders_SupportsPartialWholes_AnchorsManualChoices_AndResetsChangedAcceptedProposal()
    {
        var dbPath = Path.Combine(_tempRoot, "manual_consolidate.db");
        using var db = new AutofilerDatabase(dbPath);
        var aiClient = new CohortAwareMockAiClient();
        using var orch = new QueueOrchestrator(db, aiClient);
        orch.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-test-manual-consolidate");

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "PartialWholeRoot")).FullName;
        var names = new[] { "Git.exe", "GitHubDesktop.exe", "SourceTree.exe", "Cursor.exe", "Windsurf.exe" };
        foreach (var n in names)
        {
            var p = Path.Combine(root, n);
            File.WriteAllText(p, n);
            var folder = Path.GetFileNameWithoutExtension(n);
            aiClient.PerFileResponses[n] = new AiAnalysisResponse
            {
                Understanding = $"Installer for {folder}",
                Destinations = new List<AiDestinationResult>
                {
                    new() { RelativePath = folder, Score = 0.85, IsProposedNewFolder = true }
                }
            };
        }

        // Queue one-by-one so each starts with its own separate proposed folder
        foreach (var n in names)
            await orch.QueueExplicitFilesAsync(new[] { Path.Combine(root, n) });

        var initial = orch.GetQueueItems();
        var gitItem = initial.Single(q => q.OriginalFileName == "Git.exe");
        var ghItem = initial.Single(q => q.OriginalFileName == "GitHubDesktop.exe");
        var stItem = initial.Single(q => q.OriginalFileName == "SourceTree.exe");
        var cursorItem = initial.Single(q => q.OriginalFileName == "Cursor.exe");
        var windsurfItem = initial.Single(q => q.OriginalFileName == "Windsurf.exe");

        // User accepts "GitHubDesktop" first, and sets a custom anchored folder "AI Editors" on Cursor
        orch.AcceptProposedNewFolder(ghItem.Id);
        Assert.Equal(QueueItemStatus.Ready, orch.GetQueueItem(ghItem.Id)!.Status);

        orch.SetDestinationPathBulk(new[] { cursorItem.Id }, "AI Editors");
        Assert.Equal(QueueItemStatus.Ready, orch.GetQueueItem(cursorItem.Id)!.Status);

        // 1. Explicit partial-whole consolidation on the 3 VCS items (including previously accepted ghItem!)
        List<PendingProposedFolderSnapshot>? capturedAnchors = null;
        aiClient.ConsolidateHandler = (items, anchors, aggressive) =>
        {
            capturedAnchors = anchors;
            Assert.True(aggressive);
            return new AiCohortConsolidationResponse
            {
                CohortFolders = new List<AiCohortFolderDefinition>
                {
                    new() { RelativePath = "Version Control", Purpose = "Git tools" }
                },
                Assignments = items.Select(i => new AiCohortItemAssignment
                {
                    FileIndex = i.FileIndex,
                    FileName = i.OriginalFileName,
                    Destinations = new List<AiDestinationResult>
                    {
                        new() { RelativePath = "Version Control", Score = 0.90, Reason = "Merged VCS tools", IsProposedNewFolder = true }
                    }
                }).ToList()
            };
        };

        var partialResult = await orch.ConsolidateProposedFoldersAsync(new[] { gitItem.Id, ghItem.Id, stItem.Id });
        Assert.Equal(3, partialResult.EligibleItemCount);
        Assert.Equal(3, partialResult.DistinctProposedFoldersBefore);
        Assert.Equal(1, partialResult.DistinctProposedFoldersAfter);

        // Cursor's user-anchored "AI Editors" was passed as an anchor and neither Cursor nor Windsurf was modified!
        Assert.NotNull(capturedAnchors);
        Assert.Contains(capturedAnchors!, a => a.RelativePath == "AI Editors" && a.IsUserAnchored);
        Assert.Equal(Path.Combine(root, "AI Editors"), orch.GetQueueItem(cursorItem.Id)!.PlannedDestinationFolder);
        Assert.Equal(QueueItemStatus.Ready, orch.GetQueueItem(cursorItem.Id)!.Status);
        Assert.Equal(Path.Combine(root, "Windsurf"), orch.GetQueueItem(windsurfItem.Id)!.PlannedDestinationFolder);

        // All 3 VCS items now point to "Version Control", and ghItem reset to NeedsDecision because its proposed folder name changed!
        foreach (var id in new[] { gitItem.Id, ghItem.Id, stItem.Id })
        {
            var reloaded = orch.GetQueueItem(id)!;
            Assert.Equal(Path.Combine(root, "Version Control"), reloaded.PlannedDestinationFolder);
            Assert.False(reloaded.IsProposedNewFolderAccepted);
            Assert.Equal(QueueItemStatus.NeedsDecision, reloaded.Status);
        }
    }

    [Fact]
    public async Task LocalEvidenceEngine_OfflineCohort_ConsolidatesRelatedFilesWithoutApiKey()
    {
        var dbPath = Path.Combine(_tempRoot, "offline_cohort.db");
        using var db = new AutofilerDatabase(dbPath);
        using var orch = new QueueOrchestrator(db); // No API key configured -> uses LocalEvidenceEngine

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "OfflineRoot")).FullName;
        var f1 = Path.Combine(root, "dotnet-sdk-10.0-win-x64.txt");
        var f2 = Path.Combine(root, "dotnet-runtime-9.0-win-x64.txt");
        var f3 = Path.Combine(root, "apiary_hive_inspection.txt");
        var f4 = Path.Combine(root, "apiary_queen_schedule.txt");

        File.WriteAllText(f1, "Dotnet SDK compiler toolchain");
        File.WriteAllText(f2, "Dotnet desktop runtime libraries");
        File.WriteAllText(f3, "Apiary hive inspection notes and frames");
        File.WriteAllText(f4, "Apiary queen rearing schedule and colonies");

        var queued = await orch.QueueExplicitFilesAsync(new[] { f1, f2, f3, f4 });
        Assert.Equal(4, queued.Count);

        var dotnet1 = queued.Single(q => q.OriginalFileName == "dotnet-sdk-10.0-win-x64.txt");
        var dotnet2 = queued.Single(q => q.OriginalFileName == "dotnet-runtime-9.0-win-x64.txt");
        var apiary1 = queued.Single(q => q.OriginalFileName == "apiary_hive_inspection.txt");
        var apiary2 = queued.Single(q => q.OriginalFileName == "apiary_queen_schedule.txt");

        // Each related pair shares the exact same proposed folder instead of 4 separate folders
        Assert.Equal(dotnet1.PlannedDestinationFolder, dotnet2.PlannedDestinationFolder);
        Assert.Equal(apiary1.PlannedDestinationFolder, apiary2.PlannedDestinationFolder);
        Assert.NotEqual(dotnet1.PlannedDestinationFolder, apiary1.PlannedDestinationFolder);
    }

    [Fact]
    public async Task AppSettings_MaxCandidateFoldersForAi_ControlsPerFileAndCohortFolderContext()
    {
        var dbPath = Path.Combine(_tempRoot, "ai_folder_cap.db");
        using var db = new AutofilerDatabase(dbPath);
        var aiClient = new CohortAwareMockAiClient();
        using var orch = new QueueOrchestrator(db, aiClient);
        orch.Credentials.SetApiKey(AiProviderType.OpenAI, "sk-test-folder-cap");

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "LargeMathLibrary")).FullName;
        for (int i = 1; i <= 120; i++)
            Directory.CreateDirectory(Path.Combine(root, $"Topic_{i:D3}"));

        var f1 = Path.Combine(root, "book_a.txt");
        var f2 = Path.Combine(root, "book_b.txt");
        File.WriteAllText(f1, "Category theory monograph");
        File.WriteAllText(f2, "Homotopy type theory notes");

        aiClient.PerFileResponses["book_a.txt"] = new AiAnalysisResponse
        {
            Understanding = "Category theory",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Category Theory", Score = 0.85, IsProposedNewFolder = true }
            }
        };
        aiClient.PerFileResponses["book_b.txt"] = new AiAnalysisResponse
        {
            Understanding = "Homotopy type theory",
            Destinations = new List<AiDestinationResult>
            {
                new() { RelativePath = "Type Theory", Score = 0.85, IsProposedNewFolder = true }
            }
        };
        aiClient.ConsolidateHandler = (items, _, _) => new AiCohortConsolidationResponse
        {
            CohortFolders = new List<AiCohortFolderDefinition>
            {
                new() { RelativePath = "Foundations", Purpose = "Category and type theory" }
            },
            Assignments = items.Select(i => new AiCohortItemAssignment
            {
                FileIndex = i.FileIndex,
                FileName = i.OriginalFileName,
                Destinations = new List<AiDestinationResult>
                {
                    new() { RelativePath = "Foundations", Score = 0.88, IsProposedNewFolder = true }
                }
            }).ToList()
        };

        // 1. Default setting (80)
        await orch.QueueExplicitFilesAsync(new[] { f1, f2 });
        Assert.Equal(80, aiClient.LastAnalyzeFolderCount);
        Assert.Equal(80, aiClient.LastConsolidateFolderCount);

        // 2. Custom numeric limit (105)
        var settings = db.GetSettings();
        settings.MaxCandidateFoldersForAi = 105;
        settings.UnlimitedCandidateFoldersForAi = false;
        db.SaveSettings(settings);

        orch.ClearQueue();
        await orch.QueueExplicitFilesAsync(new[] { f1, f2 });
        Assert.Equal(105, aiClient.LastAnalyzeFolderCount);
        Assert.Equal(105, aiClient.LastConsolidateFolderCount);

        // 3. Unlimited (all 120 discovered subfolders)
        settings.UnlimitedCandidateFoldersForAi = true;
        db.SaveSettings(settings);

        orch.ClearQueue();
        await orch.QueueExplicitFilesAsync(new[] { f1, f2 });
        Assert.Equal(120, aiClient.LastAnalyzeFolderCount);
        Assert.Equal(120, aiClient.LastConsolidateFolderCount);
    }

    [Fact]
    public void ContextMenuHelpers_HideRedundantProposedAction_And_CheckTopFilenameChange()
    {
        var root = Path.Combine(_tempRoot, "CtxMenuHelpers");
        var webBrowsers = Path.Combine(root, "Web Browsers");
        var existingInvoices = Path.Combine(root, "Invoices");
        var proposedTaxes = Path.Combine(root, "Taxes");

        // Single item where #1 candidate is already the pending proposed new folder -> redundant with Accept Top
        var proposedTopItem = new QueueItem
        {
            Id = "item-proposed-top",
            RootPath = root,
            CurrentFolderPath = root,
            CurrentFullPath = Path.Combine(root, "firefox_clip.mp4"),
            OriginalFileName = "firefox_clip.mp4",
            PlannedFileName = "Firefox Screen Recording.mp4",
            PlannedDestinationFolder = webBrowsers,
            IsProposedNewFolderSelected = true,
            IsProposedNewFolderAccepted = false,
            Status = QueueItemStatus.NeedsDecision,
            DestinationCandidates = new List<DestinationCandidate>
            {
                new() { FolderPath = webBrowsers, RelativePath = "Web Browsers", Score = 0.95, IsProposedNewFolder = true }
            },
            FilenameCandidates = new List<FilenameCandidate>
            {
                new() { SuggestedName = "Firefox Screen Recording.mp4", Score = 0.92 }
            }
        };

        Assert.False(QueueOrchestrator.ShouldShowAcceptProposedNewFolders(new[] { proposedTopItem }));
        Assert.False(QueueOrchestrator.CanApplyTopSuggestedFilename(proposedTopItem));

        // Changing PlannedFileName back to original makes top suggested filename actionable again
        proposedTopItem.PlannedFileName = proposedTopItem.OriginalFileName;
        Assert.True(QueueOrchestrator.CanApplyTopSuggestedFilename(proposedTopItem));

        // Single item where #1 is an existing folder and #2 is a proposed new folder -> distinct, so show both
        var existingTopProposedSecond = new QueueItem
        {
            Id = "item-existing-top",
            RootPath = root,
            CurrentFolderPath = root,
            CurrentFullPath = Path.Combine(root, "receipt.pdf"),
            OriginalFileName = "receipt.pdf",
            PlannedFileName = "receipt.pdf",
            Status = QueueItemStatus.NeedsDecision,
            DestinationCandidates = new List<DestinationCandidate>
            {
                new() { FolderPath = existingInvoices, RelativePath = "Invoices", Score = 0.62, IsProposedNewFolder = false },
                new() { FolderPath = proposedTaxes, RelativePath = "Taxes", Score = 0.58, IsProposedNewFolder = true }
            }
        };

        Assert.True(QueueOrchestrator.ShouldShowAcceptProposedNewFolders(new[] { existingTopProposedSecond }));

        // Multi-select mixing proposedTopItem + existing-only NeedsDecision item -> Accept Top acts on 2, Accept Proposed acts on 1
        var existingOnlyUncertain = new QueueItem
        {
            Id = "item-existing-only",
            RootPath = root,
            CurrentFolderPath = root,
            CurrentFullPath = Path.Combine(root, "bill.pdf"),
            OriginalFileName = "bill.pdf",
            PlannedFileName = "bill.pdf",
            Status = QueueItemStatus.NeedsDecision,
            DestinationCandidates = new List<DestinationCandidate>
            {
                new() { FolderPath = existingInvoices, RelativePath = "Invoices", Score = 0.60, IsProposedNewFolder = false }
            }
        };

        Assert.True(QueueOrchestrator.ShouldShowAcceptProposedNewFolders(new[] { proposedTopItem, existingOnlyUncertain }));

        // Item with no filename candidates -> cannot apply top suggested filename
        Assert.False(QueueOrchestrator.CanApplyTopSuggestedFilename(existingOnlyUncertain));
    }

    [Fact]
    public void StoragePathResolver_DetectsStandardAndPortableModes_WithCorrectPriority()
    {
        var baseDir = Path.Combine(_tempRoot, "PortableResolveApp");
        var localAppData = Path.Combine(_tempRoot, "FakeLocalAppData");
        Directory.CreateDirectory(baseDir);
        Directory.CreateDirectory(localAppData);

        // 1. Default -> Standard (%LocalAppData%\AutofilerII\autofiler.db)
        var std = StoragePathResolver.Resolve(Array.Empty<string>(), baseDir, localAppData);
        Assert.False(std.IsPortable);
        Assert.Equal(Path.Combine(localAppData, "AutofilerII", "autofiler.db"), std.DatabasePath);
        Assert.Equal(StoragePathResolver.DefaultMutexName, std.MutexName);
        Assert.Equal(StoragePathResolver.DefaultPipeName, std.PipeName);
        Assert.Null(std.CliOverrideArguments);

        // 2. --portable CLI flag -> Portable in <baseDir>\data\autofiler.db with scoped mutex/pipe
        var cliPortable = StoragePathResolver.Resolve(new[] { "--portable" }, baseDir, localAppData);
        Assert.True(cliPortable.IsPortable);
        Assert.Equal(Path.Combine(baseDir, "data", "autofiler.db"), cliPortable.DatabasePath);
        Assert.NotEqual(StoragePathResolver.DefaultMutexName, cliPortable.MutexName);
        Assert.NotEqual(StoragePathResolver.DefaultPipeName, cliPortable.PipeName);
        Assert.Equal("--portable", cliPortable.CliOverrideArguments);

        // 3. Existing data\autofiler.db -> Auto-detects portable mode even without marker or flag
        Directory.CreateDirectory(Path.Combine(baseDir, "data"));
        File.WriteAllText(Path.Combine(baseDir, "data", "autofiler.db"), string.Empty);
        var existingDb = StoragePathResolver.Resolve(Array.Empty<string>(), baseDir, localAppData);
        Assert.True(existingDb.IsPortable);
        Assert.Equal(Path.Combine(baseDir, "data", "autofiler.db"), existingDb.DatabasePath);
        Assert.Equal(cliPortable.MutexName, existingDb.MutexName);
        Assert.Null(existingDb.CliOverrideArguments);

        // 4. Marker file (portable.txt) takes precedence over existing DB reason
        File.WriteAllText(Path.Combine(baseDir, "portable.txt"), "Portable mode enabled");
        var marker = StoragePathResolver.Resolve(Array.Empty<string>(), baseDir, localAppData);
        Assert.True(marker.IsPortable);
        Assert.Contains("portable.txt", marker.ModeReason);
        Assert.Null(marker.CliOverrideArguments);

        // 5. Explicit --data-dir overrides marker and scopes mutex/pipe to the custom folder
        var customDir = Path.Combine(_tempRoot, "CustomPortableData");
        var custom = StoragePathResolver.Resolve(new[] { "--data-dir", customDir }, baseDir, localAppData);
        Assert.True(custom.IsPortable);
        Assert.Equal(Path.Combine(customDir, "autofiler.db"), custom.DatabasePath);
        Assert.NotEqual(marker.MutexName, custom.MutexName);
        Assert.Equal($"--data-dir \"{customDir}\"", custom.CliOverrideArguments);

        // 6. --data-dir= syntax also works
        var customEq = StoragePathResolver.Resolve(new[] { $"--data-dir={customDir}" }, baseDir, localAppData);
        Assert.True(customEq.IsPortable);
        Assert.Equal(custom.DatabasePath, customEq.DatabasePath);
        Assert.Equal(custom.MutexName, customEq.MutexName);
    }

    [Fact]
    public void StoragePathResolver_ParseOrganizeArgs_IgnoresPortableAndDataDirFlags()
    {
        var dir = Path.Combine(_tempRoot, "ArgParseTest");
        Directory.CreateDirectory(dir);
        var file1 = Path.Combine(dir, "doc1.pdf");
        var file2 = Path.Combine(dir, "doc2.pdf");
        File.WriteAllText(file1, "a");
        File.WriteAllText(file2, "b");

        var args = new[]
        {
            "--portable",
            "--data-dir",
            dir,
            "--minimized",
            "--organize",
            file1,
            file2
        };

        var parsed = StoragePathResolver.ParseOrganizeArgs(args);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(file1, parsed[0]);
        Assert.Equal(file2, parsed[1]);
    }

    [Fact]
    public void CredentialStore_PortableMode_StoresPortableKeys_AndReadsLegacyDpapi()
    {
        var dbPath = Path.Combine(_tempRoot, "portable_creds.db");

        static string? ReadRawCredential(string path, AiProviderType provider)
        {
            using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT EncryptedKey FROM Credentials WHERE Provider = $p";
            cmd.Parameters.AddWithValue("$p", provider.ToString());
            return cmd.ExecuteScalar() as string;
        }

        // First write a DPAPI key in standard mode to verify backward-compatible reading
        using (var standardDb = new AutofilerDatabase(dbPath, isPortableMode: false))
        {
            var standardCreds = new CredentialStore(standardDb);
            standardCreds.SetApiKey(AiProviderType.OpenAI, "sk-legacy-dpapi-key");
            var rawDpapi = ReadRawCredential(dbPath, AiProviderType.OpenAI);
            Assert.NotNull(rawDpapi);
            Assert.DoesNotContain(CredentialStore.PortableKeyPrefix, rawDpapi);
        }

        // Reopen in portable mode: legacy DPAPI key still reads on same machine, and new saves use portable format
        using (var portableDb = new AutofilerDatabase(dbPath, isPortableMode: true))
        {
            var portableCreds = new CredentialStore(portableDb);
            Assert.True(portableCreds.IsPortableMode);
            Assert.Equal("sk-legacy-dpapi-key", portableCreds.GetApiKey(AiProviderType.OpenAI));

            var testKeys = new Dictionary<AiProviderType, string>
            {
                [AiProviderType.OpenAI] = "sk-portable-openai-1234",
                [AiProviderType.Google] = "AIza-portable-google-5678",
                [AiProviderType.Anthropic] = "sk-ant-portable-9012",
                [AiProviderType.OpenRouter] = "sk-or-portable-3456"
            };

            foreach (var (provider, key) in testKeys)
            {
                portableCreds.SetApiKey(provider, key);
                var rawStored = ReadRawCredential(dbPath, provider);
                Assert.NotNull(rawStored);
                Assert.StartsWith(CredentialStore.PortableKeyPrefix, rawStored);
                Assert.True(portableCreds.HasApiKey(provider));
                Assert.Equal(key, portableCreds.GetApiKey(provider));
            }

            portableCreds.SetApiKey(AiProviderType.Anthropic, null);
            Assert.False(portableCreds.HasApiKey(AiProviderType.Anthropic));
            Assert.Null(portableCreds.GetApiKey(AiProviderType.Anthropic));
        }
    }

    [Fact]
    public void StartupAndExplorerServices_IncludeExtraArguments_WhenProvided()
    {
        Assert.Equal(
            "\"C:\\Apps\\AutofilerII.exe\" --minimized",
            StartupRegistrationService.BuildStartupCommand(@"C:\Apps\AutofilerII.exe"));
        Assert.Equal(
            "\"C:\\Apps\\AutofilerII.exe\" --portable --minimized",
            StartupRegistrationService.BuildStartupCommand(@"C:\Apps\AutofilerII.exe", "--portable"));

        Assert.Equal(
            "\"C:\\Apps\\AutofilerII.exe\" --organize \"%1\"",
            ExplorerContextMenuService.BuildOrganizeCommand(@"C:\Apps\AutofilerII.exe"));
        Assert.Equal(
            "\"C:\\Apps\\AutofilerII.exe\" --data-dir \"D:\\Data\" --organize \"%1\"",
            ExplorerContextMenuService.BuildOrganizeCommand(@"C:\Apps\AutofilerII.exe", "--data-dir \"D:\\Data\""));
    }

    [Fact]
    public void InstallersProfileAndPrompts_SeedOnFreshAndExistingDb_AndRespectDeletion()
    {
        var dbPath = Path.Combine(_tempRoot, "installers_seed.db");
        using (var db = new AutofilerDatabase(dbPath))
        {
            var profile = db.GetProfile("default-installers");
            Assert.NotNull(profile);
            Assert.Equal("Installers & Programs", profile!.Name);
            Assert.Equal(FileTypePreset.InstallersAndPrograms, profile.FileTypePreset);
            Assert.Equal(NewFolderGroupingMode.Consolidated, profile.NewFolderGroupingMode);
            Assert.Equal(DefaultPrompts.InstallersRankingInstructions, profile.CustomInstructions);
            Assert.Equal(DefaultPrompts.UnderstandInstallers, profile.UnderstandFilePrompt);
            Assert.Equal(DefaultPrompts.RankInstallersDestinations, profile.RankDestinationsPrompt);
            Assert.Equal(DefaultPrompts.SuggestInstallerFilenames, profile.SuggestFilenamesPrompt);
            Assert.Null(profile.CustomInstructionsLibraryPromptId);
            Assert.Null(profile.UnderstandFileLibraryPromptId);
            Assert.Null(profile.RankDestinationsLibraryPromptId);
            Assert.Null(profile.SuggestFilenamesLibraryPromptId);

            // Profile-specific templates are not pre-seeded into the shared Prompt Library
            Assert.Null(db.GetPromptTemplate("builtin-understand-installers"));
            Assert.Null(db.GetPromptTemplate("builtin-rank-installers"));
            Assert.Null(db.GetPromptTemplate("builtin-filename-installers"));
            Assert.Null(db.GetPromptTemplate("builtin-ranking-instructions-installers"));

            // Delete profile and verify it stays deleted on reopen
            db.DeleteProfile("default-installers");
            Assert.Null(db.GetProfile("default-installers"));
        }

        using (var reopened = new AutofilerDatabase(dbPath))
        {
            Assert.Null(reopened.GetProfile("default-installers"));
        }

        // Simulate an existing DB upgrading from before SeededInstallersProfile existed:
        // it should inherit the active profile's AI provider and model.
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var delFlag = conn.CreateCommand();
            delFlag.CommandText = "DELETE FROM Settings WHERE Key = 'SeededInstallersProfile'";
            delFlag.ExecuteNonQuery();
        }
        using (var db = new AutofilerDatabase(dbPath))
        {
            // First configure active profile to Google / gemini-2.5-flash, clear flag, then reopen
            var general = db.GetProfile("default-general")!;
            general.AiProvider = AiProviderType.Google;
            general.AiModel = "gemini-2.5-flash";
            db.SaveProfile(general);
            db.DeleteProfile("default-installers");
        }
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var delFlag = conn.CreateCommand();
            delFlag.CommandText = "DELETE FROM Settings WHERE Key = 'SeededInstallersProfile'";
            delFlag.ExecuteNonQuery();
        }
        using (var upgraded = new AutofilerDatabase(dbPath))
        {
            var seeded = upgraded.GetProfile("default-installers");
            Assert.NotNull(seeded);
            Assert.Equal(AiProviderType.Google, seeded!.AiProvider);
            Assert.Equal("gemini-2.5-flash", seeded.AiModel);
        }
    }

    [Fact]
    public void FileContentExtractor_ExtractsExecutableMetadataAndZipEntries_AndSanitizerPreservesVersions()
    {
        var extractor = new FileContentExtractor();

        // Real .NET assembly on disk has PE version metadata (Autofiler.Core.dll)
        var coreAssemblyPath = typeof(FileContentExtractor).Assembly.Location;
        Assert.True(File.Exists(coreAssemblyPath));
        var peEvidence = extractor.Extract(coreAssemblyPath, analyzeContents: true);
        Assert.True(peEvidence.ContentExtractionSucceeded);
        Assert.Contains("Executable metadata:", peEvidence.ExtractedText);
        Assert.Contains("Autofiler", peEvidence.ExtractedText, StringComparison.OrdinalIgnoreCase);

        // Synthetic portable program ZIP archive lists entries without decompressing
        var zipPath = Path.Combine(_tempRoot, "ShareX-16.1.0-portable.zip");
        using (var fs = File.Create(zipPath))
        using (var archive = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (archive.CreateEntry("ShareX/ShareX.exe").Open()) { }
            using (archive.CreateEntry("ShareX/README.txt").Open()) { }
        }
        var zipEvidence = extractor.Extract(zipPath, analyzeContents: true);
        Assert.True(zipEvidence.ContentExtractionSucceeded);
        Assert.Contains("Archive contents", zipEvidence.ExtractedText);
        Assert.Contains("ShareX/ShareX.exe", zipEvidence.ExtractedText);

        // Sanitizer preserves trailing numeric version segments when extension is omitted or included
        Assert.Equal(
            "Everything 1.4.1.1030 (x64 Setup).exe",
            FilenameSanitizer.SanitizeSuggestedFileName("Everything 1.4.1.1030 (x64 Setup).exe", "Everything-1.4.1.1030.x64-Setup.exe"));
        Assert.Equal(
            "Everything 1.4.1.1030.exe",
            FilenameSanitizer.SanitizeSuggestedFileName("Everything 1.4.1.1030", "Everything-1.4.1.1030.x64-Setup.exe"));
    }

    [Fact]
    public void ExpandedBuiltInProfiles_SeedOnFreshAndExistingDb_AndRespectDeletion()
    {
        var dbPath = Path.Combine(_tempRoot, "expanded_profiles_seed.db");
        using (var db = new AutofilerDatabase(dbPath))
        {
            // All 8 built-in profiles are present on a fresh DB, with General Filing still active
            Assert.Equal("default-general", db.GetSettings().ActiveProfileId);

            var downloads = db.GetProfile("default-downloads");
            Assert.NotNull(downloads);
            Assert.Equal("Downloads Triage", downloads!.Name);
            Assert.Equal(FileTypePreset.AllFiles, downloads.FileTypePreset);
            Assert.Equal(NewFolderGroupingMode.Consolidated, downloads.NewFolderGroupingMode);
            Assert.True(downloads.AllowNewFolderSuggestions);
            Assert.True(downloads.SuggestFilenames);
            Assert.Equal(DefaultPrompts.DownloadsRankingInstructions, downloads.CustomInstructions);
            Assert.Equal(DefaultPrompts.UnderstandDownloads, downloads.UnderstandFilePrompt);
            Assert.Equal(DefaultPrompts.RankDownloadsDestinations, downloads.RankDestinationsPrompt);
            Assert.Equal(DefaultPrompts.SuggestDownloadsFilenames, downloads.SuggestFilenamesPrompt);
            Assert.Null(downloads.CustomInstructionsLibraryPromptId);
            Assert.Null(downloads.UnderstandFileLibraryPromptId);
            Assert.Null(downloads.RankDestinationsLibraryPromptId);
            Assert.Null(downloads.SuggestFilenamesLibraryPromptId);

            var existingOnly = db.GetProfile("default-existing-only");
            Assert.NotNull(existingOnly);
            Assert.Equal("Existing Folders Only", existingOnly!.Name);
            Assert.Equal(FileTypePreset.AllFiles, existingOnly.FileTypePreset);
            Assert.False(existingOnly.AllowNewFolderSuggestions);
            Assert.False(existingOnly.SuggestFilenames);
            Assert.Equal(DefaultPrompts.ExistingOnlyRankingInstructions, existingOnly.CustomInstructions);
            Assert.Equal(DefaultPrompts.RankExistingOnlyDestinations, existingOnly.RankDestinationsPrompt);
            Assert.Null(existingOnly.CustomInstructionsLibraryPromptId);
            Assert.Null(existingOnly.RankDestinationsLibraryPromptId);

            var ebooks = db.GetProfile("default-ebooks");
            Assert.NotNull(ebooks);
            Assert.Equal("Ebooks & Reference Library", ebooks!.Name);
            Assert.Equal(FileTypePreset.Ebooks, ebooks.FileTypePreset);
            Assert.True(ebooks.IsFileEligible(@"C:\books\dune.epub"));
            Assert.True(ebooks.IsFileEligible(@"C:\books\manual.pdf"));
            Assert.False(ebooks.IsFileEligible(@"C:\books\installer.exe"));
            Assert.Equal(DefaultPrompts.EbooksRankingInstructions, ebooks.CustomInstructions);
            Assert.Equal(DefaultPrompts.UnderstandEbooks, ebooks.UnderstandFilePrompt);
            Assert.Equal(DefaultPrompts.RankEbooksDestinations, ebooks.RankDestinationsPrompt);
            Assert.Equal(DefaultPrompts.SuggestEbooksFilenames, ebooks.SuggestFilenamesPrompt);
            Assert.Null(ebooks.CustomInstructionsLibraryPromptId);
            Assert.Null(ebooks.UnderstandFileLibraryPromptId);
            Assert.Null(ebooks.RankDestinationsLibraryPromptId);
            Assert.Null(ebooks.SuggestFilenamesLibraryPromptId);

            var code = db.GetProfile("default-code-scripts");
            Assert.NotNull(code);
            Assert.Equal("Code, Scripts & Configs", code!.Name);
            Assert.Equal(FileTypePreset.CodeAndData, code.FileTypePreset);
            Assert.False(code.SuggestFilenames);
            Assert.True(code.IsFileEligible(@"C:\scripts\deploy.ps1", @"C:\scripts"));
            Assert.False(code.IsFileEligible(@"C:\scripts\node_modules\pkg\index.js", @"C:\scripts"));
            Assert.False(code.IsFileEligible(@"C:\scripts\bin\Debug\app.cs", @"C:\scripts"));
            Assert.Equal(DefaultPrompts.CodeRankingInstructions, code.CustomInstructions);
            Assert.Equal(DefaultPrompts.UnderstandCode, code.UnderstandFilePrompt);
            Assert.Equal(DefaultPrompts.RankCodeDestinations, code.RankDestinationsPrompt);
            Assert.Null(code.CustomInstructionsLibraryPromptId);
            Assert.Null(code.UnderstandFileLibraryPromptId);
            Assert.Null(code.RankDestinationsLibraryPromptId);

            var research = db.GetProfile("default-research-papers");
            Assert.NotNull(research);
            Assert.Equal("Academic & Research Papers", research!.Name);
            Assert.Equal(FileTypePreset.Custom, research.FileTypePreset);
            Assert.True(research.IsFileEligible(@"C:\papers\2401.12345.pdf"));
            Assert.True(research.IsFileEligible(@"C:\papers\manuscript.tex"));
            Assert.True(research.IsFileEligible(@"C:\papers\references.bib"));
            Assert.False(research.IsFileEligible(@"C:\papers\video.mp4"));
            Assert.Equal(DefaultPrompts.ResearchRankingInstructions, research.CustomInstructions);
            Assert.Equal(DefaultPrompts.UnderstandResearch, research.UnderstandFilePrompt);
            Assert.Equal(DefaultPrompts.RankResearchDestinations, research.RankDestinationsPrompt);
            Assert.Equal(DefaultPrompts.SuggestResearchFilenames, research.SuggestFilenamesPrompt);
            Assert.Null(research.CustomInstructionsLibraryPromptId);
            Assert.Null(research.UnderstandFileLibraryPromptId);
            Assert.Null(research.RankDestinationsLibraryPromptId);
            Assert.Null(research.SuggestFilenamesLibraryPromptId);

            // Prompt Library remains clean with only the 5 core generic baseline templates
            var promptIds = db.GetPromptTemplates().Select(p => p.Id).OrderBy(id => id).ToList();
            Assert.Equal(
                new[]
                {
                    "builtin-filename-default",
                    "builtin-rank-cohort-consolidated",
                    "builtin-rank-default",
                    "builtin-ranking-instructions-default",
                    "builtin-understand-default"
                },
                promptIds);

            // Deleting a newly seeded profile stays deleted on reopen
            db.DeleteProfile("default-ebooks");
            Assert.Null(db.GetProfile("default-ebooks"));
        }

        using (var reopened = new AutofilerDatabase(dbPath))
        {
            Assert.Null(reopened.GetProfile("default-ebooks"));
        }

        // Simulate upgrading an existing DB whose active profile uses Anthropic
        using (var db = new AutofilerDatabase(dbPath))
        {
            var general = db.GetProfile("default-general")!;
            general.AiProvider = AiProviderType.Anthropic;
            general.AiModel = "claude-sonnet-4-20250514";
            db.SaveProfile(general);
            db.DeleteProfile("default-downloads");
            db.DeleteProfile("default-research-papers");
        }
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var delFlag = conn.CreateCommand();
            delFlag.CommandText = "DELETE FROM Settings WHERE Key = 'SeededExpandedBuiltInProfiles'";
            delFlag.ExecuteNonQuery();
        }
        using (var upgraded = new AutofilerDatabase(dbPath))
        {
            foreach (var id in new[] { "default-downloads", "default-ebooks", "default-research-papers" })
            {
                var seeded = upgraded.GetProfile(id);
                Assert.NotNull(seeded);
                Assert.Equal(AiProviderType.Anthropic, seeded!.AiProvider);
                Assert.Equal("claude-sonnet-4-20250514", seeded.AiModel);
            }
        }
    }

    [Fact]
    public void FileContentExtractor_ExtractsEpubMetadata_AndLatexBibtexAndCodeText()
    {
        var extractor = new FileContentExtractor();

        // Synthetic EPUB with META-INF/container.xml and OEBPS/content.opf
        var epubPath = Path.Combine(_tempRoot, "cryptic_book_8391.epub");
        using (var fs = File.Create(epubPath))
        using (var archive = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(archive.CreateEntry("META-INF/container.xml").Open()))
            {
                w.Write(
                    """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                      <rootfiles>
                        <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                      </rootfiles>
                    </container>
                    """);
            }
            using (var w = new StreamWriter(archive.CreateEntry("OEBPS/content.opf").Open()))
            {
                w.Write(
                    """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
                      <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                        <dc:title>Information Theory, Inference, and Learning Algorithms</dc:title>
                        <dc:creator>David J. C. MacKay</dc:creator>
                        <dc:subject>Information Theory</dc:subject>
                        <dc:subject>Machine Learning</dc:subject>
                        <dc:publisher>Cambridge University Press</dc:publisher>
                        <dc:date>2003</dc:date>
                      </metadata>
                    </package>
                    """);
            }
        }

        var epubEvidence = extractor.Extract(epubPath, analyzeContents: true);
        Assert.True(epubEvidence.ContentExtractionSucceeded);
        Assert.Contains("EPUB metadata:", epubEvidence.ExtractedText);
        Assert.Contains("Information Theory, Inference, and Learning Algorithms", epubEvidence.ExtractedText);
        Assert.Contains("David J. C. MacKay", epubEvidence.ExtractedText);
        Assert.Contains("Cambridge University Press", epubEvidence.ExtractedText);
        Assert.Contains("2003", epubEvidence.ExtractedText);

        // LaTeX and BibTeX plain-text extraction
        var texPath = Path.Combine(_tempRoot, "paper.tex");
        File.WriteAllText(texPath, @"\title{Spectral Entropy Bounds} \author{A. Researcher}");
        var texEvidence = extractor.Extract(texPath, analyzeContents: true);
        Assert.True(texEvidence.ContentExtractionSucceeded);
        Assert.Contains("Spectral Entropy Bounds", texEvidence.ExtractedText);

        var bibPath = Path.Combine(_tempRoot, "refs.bib");
        File.WriteAllText(bibPath, "@article{shannon1948, title={A Mathematical Theory of Communication}, year={1948}}");
        var bibEvidence = extractor.Extract(bibPath, analyzeContents: true);
        Assert.True(bibEvidence.ContentExtractionSucceeded);
        Assert.Contains("A Mathematical Theory of Communication", bibEvidence.ExtractedText);
    }

    [Fact]
    public void RestoreBuiltInDefaults_RestoresMissingOrResetsBuiltIns_WithoutTouchingCustomItems()
    {
        var dbPath = Path.Combine(_tempRoot, "restore_defaults.db");
        using var db = new AutofilerDatabase(dbPath);

        // Configure active profile AI provider/model, customize a built-in profile, add a custom profile, and delete two built-ins
        var general = db.GetProfile("default-general")!;
        general.AiProvider = AiProviderType.Google;
        general.AiModel = "gemini-2.5-flash";
        general.CustomInstructions = "My customized general instructions.";
        db.SaveProfile(general);

        var customProfile = new FilingProfile
        {
            Id = "user-custom-1",
            Name = "My Custom Profile",
            CustomInstructions = "Custom user rules."
        };
        db.SaveProfile(customProfile);

        db.DeleteProfile("default-ebooks");
        db.DeleteProfile("default-installers");

        // 1. Restore missing profiles only -> brings back deleted built-ins inheriting active AI config, leaves edited general & custom intact
        var missingOnly = db.RestoreDefaultProfiles(resetExistingBuiltIns: false);
        Assert.Equal(2, missingOnly.RestoredCount);
        Assert.Equal(0, missingOnly.ResetCount);
        Assert.Equal(6, missingOnly.UnchangedCount);

        var restoredEbooks = db.GetProfile("default-ebooks");
        Assert.NotNull(restoredEbooks);
        Assert.Equal(AiProviderType.Google, restoredEbooks!.AiProvider);
        Assert.Equal("gemini-2.5-flash", restoredEbooks.AiModel);
        Assert.Equal("My customized general instructions.", db.GetProfile("default-general")!.CustomInstructions);
        Assert.Equal("Custom user rules.", db.GetProfile("user-custom-1")!.CustomInstructions);

        // 2. Reset existing built-in profiles -> resets modified general back to factory text while keeping its AI provider/model and leaving custom profile untouched
        db.DeleteProfile("default-downloads");
        var resetAll = db.RestoreDefaultProfiles(resetExistingBuiltIns: true);
        Assert.Equal(1, resetAll.RestoredCount);
        Assert.Equal(7, resetAll.ResetCount);
        Assert.Equal(0, resetAll.UnchangedCount);

        var resetGeneral = db.GetProfile("default-general")!;
        Assert.Equal(DefaultPrompts.RankingInstructions, resetGeneral.CustomInstructions);
        Assert.Equal(AiProviderType.Google, resetGeneral.AiProvider);
        Assert.Equal("gemini-2.5-flash", resetGeneral.AiModel);
        Assert.Equal("Custom user rules.", db.GetProfile("user-custom-1")!.CustomInstructions);

        // 3. Core Prompt Library templates: delete 2, edit 1, add 1 custom template
        var customPrompt = new PromptTemplate
        {
            Id = "user-prompt-1",
            Name = "My Custom Prompt",
            TaskType = PromptTaskType.UnderstandFile,
            Body = "Custom understanding body."
        };
        db.SavePromptTemplate(customPrompt);
        db.UpdatePromptTemplateBody("builtin-understand-default", "Modified standard understanding.");
        db.DeletePromptTemplate("builtin-rank-default");
        db.DeletePromptTemplate("builtin-filename-default");

        var missingPrompts = db.RestoreCorePromptTemplates(resetExistingBuiltIns: false);
        Assert.Equal(2, missingPrompts.RestoredCount);
        Assert.Equal(0, missingPrompts.ResetCount);
        Assert.Equal(3, missingPrompts.UnchangedCount);
        Assert.Equal("Modified standard understanding.", db.GetPromptTemplate("builtin-understand-default")!.Body);
        Assert.Equal(DefaultPrompts.RankDestinations, db.GetPromptTemplate("builtin-rank-default")!.Body);
        Assert.Equal("Custom understanding body.", db.GetPromptTemplate("user-prompt-1")!.Body);

        var resetPrompts = db.RestoreCorePromptTemplates(resetExistingBuiltIns: true);
        Assert.Equal(0, resetPrompts.RestoredCount);
        Assert.Equal(5, resetPrompts.ResetCount);
        Assert.Equal(0, resetPrompts.UnchangedCount);
        Assert.Equal(DefaultPrompts.UnderstandFile, db.GetPromptTemplate("builtin-understand-default")!.Body);
        Assert.Equal("Custom understanding body.", db.GetPromptTemplate("user-prompt-1")!.Body);
    }

    private sealed class CohortAwareMockAiClient : IAiProviderClient
    {
        public Dictionary<string, AiAnalysisResponse> PerFileResponses { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, BatchAnalysisContext?> CapturedBatchContexts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Func<List<CohortConsolidationItem>, List<PendingProposedFolderSnapshot>, bool, AiCohortConsolidationResponse?>? ConsolidateHandler { get; set; }
        public int ConsolidateCallCount { get; private set; }
        public int LastConsolidatedItemCount { get; private set; }
        public int LastAnalyzeFolderCount { get; private set; }
        public int LastConsolidateFolderCount { get; private set; }

        public Task<AiAnalysisResponse> AnalyzeAsync(
            AiProviderType provider,
            string apiKey,
            string model,
            FilingProfile profile,
            FileEvidence evidence,
            string rootPath,
            List<DestinationFolderSnapshot> candidateFolders,
            CancellationToken ct = default)
            => AnalyzeAsync(provider, apiKey, model, profile, evidence, rootPath, candidateFolders, null, ct);

        public Task<AiAnalysisResponse> AnalyzeAsync(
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
            LastAnalyzeFolderCount = candidateFolders.Count;
            lock (CapturedBatchContexts)
            {
                CapturedBatchContexts[evidence.FileName] = batchContext;
            }

            if (PerFileResponses.TryGetValue(evidence.FileName, out var resp))
                return Task.FromResult(resp);

            return Task.FromResult(new AiAnalysisResponse { Understanding = "Mock understanding" });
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
            if (ConsolidateHandler is null)
                return Task.FromResult<AiCohortConsolidationResponse?>(null);

            ConsolidateCallCount++;
            LastConsolidatedItemCount = items.Count;
            LastConsolidateFolderCount = existingFolders.Count;
            return Task.FromResult(ConsolidateHandler(items, anchoredNewFolders, aggressiveManualMerge));
        }

        public Task<List<string>> ListModelsAsync(AiProviderType provider, string? apiKey, CancellationToken ct = default)
            => Task.FromResult(new List<string>());
    }
}
