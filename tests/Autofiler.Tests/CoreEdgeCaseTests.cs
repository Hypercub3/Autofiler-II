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

        Assert.True(await WaitUntilAsync(() => orch.GetQueueItems().Count == 3));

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
}
