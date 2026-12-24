using Autofiler.Core.Models;
using Autofiler.Core.Services;
using Autofiler.Core.Storage;
using Xunit;

namespace Autofiler.Tests;

public sealed class AcceptanceWalkthroughTests : IDisposable
{
    private readonly string _tempRoot;

    public AcceptanceWalkthroughTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "AutofilerTests_" + Guid.NewGuid().ToString("N"));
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
            // Best-effort cleanup
        }
    }

    private (AutofilerDatabase Db, QueueOrchestrator Orchestrator) CreateEnv(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var db = new AutofilerDatabase(dbPath);
        var orch = new QueueOrchestrator(db);
        return (db, orch);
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

    /// <summary>
    /// Acceptance Walkthrough Steps 1, 2, 3, and 4 end-to-end.
    /// </summary>
    [Fact]
    public async Task Walkthrough_1_To_4_TenFiles_BatchFile_Correction_Undo_And_Reprocess()
    {
        using var env = new DisposableEnv(CreateEnv("wt1_4"));
        var orch = env.Orchestrator;

        var root = Path.Combine(_tempRoot, "InboxRoot");
        Directory.CreateDirectory(root);

        // Create destination folders with existing stored filenames (names only inspected!)
        var roofDir = Directory.CreateDirectory(Path.Combine(root, "House", "Repairs", "Roof")).FullName;
        var autoRepairsDir = Directory.CreateDirectory(Path.Combine(root, "Auto", "Repairs")).FullName;
        var taxDir = Directory.CreateDirectory(Path.Combine(root, "Finance", "Taxes")).FullName;
        var medicalDir = Directory.CreateDirectory(Path.Combine(root, "Health", "Medical")).FullName;
        var insuranceDir = Directory.CreateDirectory(Path.Combine(root, "Finance", "Insurance")).FullName;
        var travelDir = Directory.CreateDirectory(Path.Combine(root, "Personal", "Travel")).FullName;
        var projectAlphaDir = Directory.CreateDirectory(Path.Combine(root, "Projects", "Apollo")).FullName;
        var utilitiesDir = Directory.CreateDirectory(Path.Combine(root, "House", "Utilities")).FullName;

        File.WriteAllText(Path.Combine(roofDir, "Acme Roofing estimate.pdf"), "ignored stored content");
        File.WriteAllText(Path.Combine(autoRepairsDir, "Civic brake service receipt.pdf"), "ignored");
        File.WriteAllText(Path.Combine(taxDir, "2025 W2 tax return.pdf"), "ignored");
        File.WriteAllText(Path.Combine(medicalDir, "Dr Patel dental checkup.pdf"), "ignored");
        File.WriteAllText(Path.Combine(insuranceDir, "Geico policy renewal.pdf"), "ignored");
        File.WriteAllText(Path.Combine(travelDir, "Delta flight itinerary.pdf"), "ignored");
        File.WriteAllText(Path.Combine(projectAlphaDir, "Apollo architecture spec.txt"), "ignored");
        File.WriteAllText(Path.Combine(utilitiesDir, "Pacific Gas electric bill.pdf"), "ignored");

        // Create 10 eligible files in root:
        // 8 clear matches, 1 uncertain match (ties between two folders), 1 novel topic (proposes new folder)
        File.WriteAllText(Path.Combine(root, "scan_01.txt"), "Invoice from Acme Roofing for roof shingle repair and flashing.");
        File.WriteAllText(Path.Combine(root, "scan_02.txt"), "Auto shop Civic brake service and rotor replacement receipt.");
        File.WriteAllText(Path.Combine(root, "scan_03.txt"), "Federal W2 tax return filing statement and deductions.");
        File.WriteAllText(Path.Combine(root, "scan_04.txt"), "Dr Patel dental checkup and medical clinic summary.");
        File.WriteAllText(Path.Combine(root, "scan_05.txt"), "Geico insurance policy renewal coverage schedule.");
        File.WriteAllText(Path.Combine(root, "scan_06.txt"), "Delta flight itinerary and boarding pass for travel.");
        File.WriteAllText(Path.Combine(root, "scan_07.txt"), "Project Apollo architecture spec and milestone timeline.");
        File.WriteAllText(Path.Combine(root, "scan_08.txt"), "Pacific Gas monthly electric bill for house utilities.");
        // File 9: Uncertain (equally plausible fit between Travel and Utilities)
        File.WriteAllText(Path.Combine(root, "scan_09.txt"), "Travel itinerary and electric utility summary.");
        // File 10: Novel topic -> proposes new folder
        File.WriteAllText(Path.Combine(root, "scan_10.txt"), "Beekeeping apiary hive inspection notes and honeycombs.");

        var activeProfile = orch.GetActiveProfile();

        // STEP 1: Monitor setup with Review existing files enabled -> Scan folder
        var (monitored, queued) = await orch.SetupMonitoredFolderAsync(
            root,
            activeProfile.Id,
            DepthMode.RootOnly,
            1,
            reviewExistingFiles: true,
            DepthMode.RootOnly,
            1);

        Assert.Equal(10, queued.Count);
        // All 10 files still intact in root (scanning never moves or renames!)
        for (int i = 1; i <= 10; i++)
            Assert.True(File.Exists(Path.Combine(root, $"scan_{i:D2}.txt")));

        // Verify evidence-grounded explanation for scan_01 (House\Repairs\Roof vs Auto\Repairs)
        var roofItem = queued.Single(q => q.OriginalFileName == "scan_01.txt");
        Assert.Equal(roofDir, roofItem.DestinationCandidates[0].FolderPath);
        Assert.Contains("Acme Roofing estimate.pdf", roofItem.DestinationCandidates[0].Reason);

        // STEP 2: 8 ready, 1 uncertain, 1 proposed new folder
        var readyBefore = orch.GetQueueItems().Where(q => q.IsReadyToFile).ToList();
        Assert.Equal(8, readyBefore.Count);

        var uncertainItem = orch.GetQueueItems().Single(q => q.OriginalFileName == "scan_09.txt");
        Assert.Equal(QueueItemStatus.NeedsDecision, uncertainItem.Status);
        Assert.False(uncertainItem.IsReadyToFile);
        Assert.True(uncertainItem.DestinationCandidates.Count >= 2);

        var proposedItem = orch.GetQueueItems().Single(q => q.OriginalFileName == "scan_10.txt");
        Assert.True(proposedItem.DestinationCandidates[0].IsProposedNewFolder);
        Assert.False(proposedItem.IsReadyToFile);
        var proposedFolderPath = proposedItem.DestinationCandidates[0].FolderPath;
        Assert.False(Directory.Exists(proposedFolderPath)); // NOT created before filing!

        // Select destination and second-ranked filename for uncertain file
        var chosenUncertainDest = uncertainItem.DestinationCandidates[0].FolderPath;
        orch.SelectDestinationCandidate(uncertainItem.Id, chosenUncertainDest);
        Assert.True(uncertainItem.FilenameCandidates.Count >= 2);
        var secondRankedName = uncertainItem.FilenameCandidates[1].SuggestedName;
        var updatedUncertain = orch.SetPlannedFilename(uncertainItem.Id, secondRankedName)!;
        Assert.Equal(chosenUncertainDest, updatedUncertain.PlannedDestinationFolder); // destination preserved!
        Assert.Equal(secondRankedName, updatedUncertain.PlannedFileName);
        Assert.EndsWith(".txt", updatedUncertain.PlannedFileName);

        // Action now reads File 9 files
        var readyAfterUncertain = orch.GetQueueItems().Where(q => q.IsReadyToFile).ToList();
        Assert.Equal(9, readyAfterUncertain.Count);

        // Apply batch filing for the 9 ready files
        var batchResult = orch.FileReadyItems();
        Assert.Equal(9, batchResult.SucceededCount);
        Assert.Equal(0, batchResult.FailedCount);

        // Verify all 9 files exist at their displayed paths with displayed names
        foreach (var outcome in batchResult.Outcomes)
        {
            Assert.True(File.Exists(outcome.DestinationPath!));
            Assert.False(File.Exists(outcome.SourcePath));
        }

        // Verify 10th file stays queued and proposed folder STILL does not exist
        var remainingQueue = orch.GetQueueItems();
        Assert.Single(remainingQueue);
        Assert.Equal(proposedItem.Id, remainingQueue[0].Id);
        Assert.False(Directory.Exists(proposedFolderPath));

        // Accept proposed new folder and file the 10th individually
        orch.AcceptProposedNewFolder(proposedItem.Id);
        var tenthOutcome = orch.FileSingleItem(proposedItem.Id);
        Assert.True(tenthOutcome.Succeeded);
        Assert.True(Directory.Exists(proposedFolderPath));
        Assert.True(File.Exists(tenthOutcome.DestinationPath!));
        Assert.Empty(orch.GetQueueItems());

        // STEP 3: From history, move one of the 9 files directly to its runner-up folder, inspect correction, then undo it
        var roofHistory = orch.GetHistoryEntries().Single(h => h.OriginalFileName == "scan_01.txt");
        var beforeCorrectionPath = roofHistory.CurrentFullPath;
        var runnerUpFolder = roofHistory.DestinationCandidates
            .First(c => !string.Equals(c.FolderPath, roofHistory.CurrentFolderPath, StringComparison.OrdinalIgnoreCase))
            .FolderPath;

        var correctionOutcome = orch.MoveHistoryItem(roofHistory.Id, runnerUpFolder);
        Assert.True(correctionOutcome.Succeeded);
        Assert.True(File.Exists(correctionOutcome.DestinationPath!));
        Assert.False(File.Exists(beforeCorrectionPath));

        var correctedEntry = orch.Database.GetHistoryEntry(roofHistory.Id)!;
        Assert.Equal(HistoryActionType.Corrected, correctedEntry.LastActionType);
        Assert.Equal(2, correctedEntry.MoveChain.Count); // Filed + Corrected

        // Undo preview & execute
        var undoPreview = orch.PreviewUndo(roofHistory.Id);
        Assert.True(undoPreview.CanUndo);
        Assert.Equal(beforeCorrectionPath, undoPreview.RestorePath);

        var undoOutcome = orch.UndoHistoryEntry(roofHistory.Id);
        Assert.True(undoOutcome.Succeeded);
        Assert.True(File.Exists(beforeCorrectionPath));
        Assert.False(File.Exists(correctionOutcome.DestinationPath!));

        var undoneEntry = orch.Database.GetHistoryEntry(roofHistory.Id)!;
        Assert.Equal(HistoryActionType.Undone, undoneEntry.LastActionType);
        Assert.Equal(3, undoneEntry.MoveChain.Count); // Filed + Corrected + Undone (explains both!)

        // STEP 4: Change ranking instructions, select 3 history entries, Reprocess selected
        activeProfile.CustomInstructions = "Prefer the Apollo project folder when a document fits both a project and a general topic.";
        orch.Database.SaveProfile(activeProfile);

        var threeHistory = orch.GetHistoryEntries().Take(3).ToList();
        var originalLocations = threeHistory.ToDictionary(h => h.Id, h => h.CurrentFullPath);

        var reprocessed = await orch.ReprocessHistoryEntriesAsync(threeHistory.Select(h => h.Id), activeProfile);
        Assert.Equal(3, reprocessed.Count);

        // Manually choose destinations for two files
        var manualDest1 = travelDir;
        var manualDest2 = taxDir;
        orch.SelectDestinationCandidate(reprocessed[0].Id, manualDest1);
        orch.SelectDestinationCandidate(reprocessed[1].Id, manualDest2);

        // Reprocess all 3 together again with different instructions
        activeProfile.CustomInstructions = "Prefer the Utilities folder.";
        orch.Database.SaveProfile(activeProfile);

        var reprocessedAgain = await orch.ReprocessQueueItemsAsync(reprocessed.Select(r => r.Id), activeProfile);
        Assert.Equal(3, reprocessedAgain.Count);

        // Both manual choices survive!
        Assert.Equal(manualDest1, reprocessedAgain[0].PlannedDestinationFolder);
        Assert.True(reprocessedAgain[0].IsManualDestinationSelection);
        Assert.Equal(manualDest2, reprocessedAgain[1].PlannedDestinationFolder);
        Assert.True(reprocessedAgain[1].IsManualDestinationSelection);

        // All 3 files are STILL in their original places on disk!
        foreach (var kv in originalLocations)
            Assert.True(File.Exists(kv.Value));

        // Leave the 3rd pending (defer it so it's not ready) and click "File 2 files"
        orch.SetDeferred(reprocessedAgain[2].Id, true);
        var readyCount = orch.GetQueueItems().Count(q => q.IsReadyToFile);
        Assert.Equal(2, readyCount);

        var twoMoves = orch.FileReadyItems();
        Assert.Equal(2, twoMoves.SucceededCount);
        Assert.Single(orch.GetQueueItems()); // 3rd stays in queue!
    }

    /// <summary>
    /// Acceptance Walkthrough Step 5: Pause one monitored folder, another continues under its own profile,
    /// Explorer command works on a file in the paused folder while folder stays paused.
    /// </summary>
    [Fact]
    public async Task Walkthrough_5_PausedFolder_OtherFolderContinues_And_ExplorerCommand()
    {
        using var env = new DisposableEnv(CreateEnv("wt5"));
        var orch = env.Orchestrator;

        var folderA = Directory.CreateDirectory(Path.Combine(_tempRoot, "MonA")).FullName;
        var folderAInvoices = Directory.CreateDirectory(Path.Combine(folderA, "Invoices")).FullName;
        File.WriteAllText(Path.Combine(folderAInvoices, "Acme invoice.txt"), "existing");

        var folderB = Directory.CreateDirectory(Path.Combine(_tempRoot, "MonB")).FullName;
        var folderBReports = Directory.CreateDirectory(Path.Combine(folderB, "Reports")).FullName;
        File.WriteAllText(Path.Combine(folderBReports, "Quarterly report.txt"), "existing");

        var profA = orch.Database.GetProfile("default-general")!;
        var profB = orch.Database.GetProfile("default-documents")!; // Documents Only

        var (monA, _) = await orch.SetupMonitoredFolderAsync(folderA, profA.Id, DepthMode.RootOnly, 1, false, DepthMode.RootOnly, 1);
        var (monB, _) = await orch.SetupMonitoredFolderAsync(folderB, profB.Id, DepthMode.RootOnly, 1, false, DepthMode.RootOnly, 1);

        // Pause Folder A
        orch.SetMonitoredFolderPaused(monA.Id, true);
        Assert.True(orch.Database.GetMonitoredFolder(monA.Id)!.IsPaused);
        Assert.False(orch.Monitor.IsWatching(monA.Id));
        Assert.True(orch.Monitor.IsWatching(monB.Id));

        // Drop a new document into Folder B -> enters queue automatically under Folder B's profile
        var arrivalB = Path.Combine(folderB, "q3_report.txt");
        File.WriteAllText(arrivalB, "Quarterly sales report summary.");
        bool bArrived = await WaitUntilAsync(() =>
            orch.GetQueueItems().Any(q => q.OriginalFileName == "q3_report.txt"));
        Assert.True(bArrived);
        Assert.Equal(profB.Id, orch.GetQueueItems().Single(q => q.OriginalFileName == "q3_report.txt").ProfileId);

        // Drop a file into paused Folder A -> should NOT automatically enter queue
        var ignoredInA = Path.Combine(folderA, "paused_ignored.txt");
        File.WriteAllText(ignoredInA, "Invoice while paused.");
        await Task.Delay(500);
        Assert.DoesNotContain(orch.GetQueueItems(), q => q.OriginalFileName == "paused_ignored.txt");

        // Now use the Explorer right-click command on a file in paused Folder A
        var explicitFileA = Path.Combine(folderA, "explicit_acme_invoice.txt");
        File.WriteAllText(explicitFileA, "Acme invoice for repair work.");
        var queuedExplicit = await orch.QueueExplicitFilesAsync(new[] { explicitFileA });

        Assert.Single(queuedExplicit);
        Assert.Equal(QueueItemSource.ExplorerCommand, queuedExplicit[0].SourceType);
        Assert.Equal(folderAInvoices, queuedExplicit[0].PlannedDestinationFolder);

        // Review and file it
        var filed = orch.FileSingleItem(queuedExplicit[0].Id);
        Assert.True(filed.Succeeded);
        Assert.True(File.Exists(filed.DestinationPath!));

        // Verify Folder A is STILL paused!
        Assert.True(orch.Database.GetMonitoredFolder(monA.Id)!.IsPaused);
        Assert.False(orch.Monitor.IsWatching(monA.Id));
    }

    /// <summary>
    /// Acceptance Walkthrough Step 6: Open Folder one-time scan at depth 1 queues levels 0 & 1,
    /// discovers level 2 destination, files one item to history, and folder stays unmonitored.
    /// </summary>
    [Fact]
    public async Task Walkthrough_6_OpenFolder_OneTime_Depth1_With_Level2_Destination()
    {
        using var env = new DisposableEnv(CreateEnv("wt6"));
        var orch = env.Orchestrator;

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "OneTimeTree")).FullName;
        var lvl1 = Directory.CreateDirectory(Path.Combine(root, "House")).FullName;
        var lvl2 = Directory.CreateDirectory(Path.Combine(lvl1, "Roof")).FullName;

        File.WriteAllText(Path.Combine(root, "lvl0_roof_bill.txt"), "Roofing shingle bill for house roof.");
        File.WriteAllText(Path.Combine(lvl1, "lvl1_house_note.txt"), "House maintenance checklist.");
        File.WriteAllText(Path.Combine(lvl2, "lvl2_existing_roof_doc.txt"), "Roof warranty document.");

        var profile = orch.GetActiveProfile();
        var queued = await orch.OpenOneTimeFolderScanAsync(root, profile, DepthMode.UpToLevels, 1);

        // Only level 0 and level 1 files are queued; level 2 file is excluded
        Assert.Equal(2, queued.Count);
        Assert.Contains(queued, q => q.OriginalFileName == "lvl0_roof_bill.txt");
        Assert.Contains(queued, q => q.OriginalFileName == "lvl1_house_note.txt");
        Assert.DoesNotContain(queued, q => q.OriginalFileName == "lvl2_existing_roof_doc.txt");

        // Yet level 2 folder (House\Roof) IS discovered as a destination!
        var lvl0Item = queued.Single(q => q.OriginalFileName == "lvl0_roof_bill.txt");
        Assert.Contains(lvl0Item.DestinationCandidates, c =>
            string.Equals(c.FolderPath, lvl2, StringComparison.OrdinalIgnoreCase));

        // File one item, verify in history, and confirm folder is NOT in monitored list
        orch.SelectDestinationCandidate(lvl0Item.Id, lvl2);
        var outcome = orch.FileSingleItem(lvl0Item.Id);
        Assert.True(outcome.Succeeded);
        Assert.Contains(orch.GetHistoryEntries(), h => h.OriginalFileName == "lvl0_roof_bill.txt");
        Assert.Empty(orch.GetMonitoredFolders());
    }

    /// <summary>
    /// Acceptance Walkthrough Step 7: Root-only monitoring + Entire-tree manual scan +
    /// move across branches + keep in place + monitoring stays Root-only -> change to depth 1 -> change to Entire tree.
    /// </summary>
    [Fact]
    public async Task Walkthrough_7_ManualEntireTreeScan_And_MonitoringDepthProgression()
    {
        using var env = new DisposableEnv(CreateEnv("wt7"));
        var orch = env.Orchestrator;

        var root = Directory.CreateDirectory(Path.Combine(_tempRoot, "DepthProgression")).FullName;
        var branchA = Directory.CreateDirectory(Path.Combine(root, "House")).FullName;
        var branchALvl2 = Directory.CreateDirectory(Path.Combine(branchA, "Roof")).FullName;
        var branchB = Directory.CreateDirectory(Path.Combine(root, "Taxes")).FullName;

        // Place a misplaced tax doc inside House\Roof and a correctly placed roof doc inside House\Roof
        var misplacedTax = Path.Combine(branchALvl2, "tax_return_2025.txt");
        var correctRoof = Path.Combine(branchALvl2, "roof_warranty.txt");
        File.WriteAllText(misplacedTax, "Annual federal tax return filing.");
        File.WriteAllText(correctRoof, "House roof warranty certificate.");

        var profile = orch.GetActiveProfile();
        var (mon, _) = await orch.SetupMonitoredFolderAsync(
            root, profile.Id, DepthMode.RootOnly, 1, reviewExistingFiles: false, DepthMode.RootOnly, 1);

        // Run an Entire folder tree manual scan
        var scanned = await orch.RunManualScanOnMonitoredFolderAsync(mon.Id, DepthMode.EntireTree, 0);
        Assert.Equal(2, scanned.Count);

        // Move misplaced tax doc to Taxes branch and keep roof doc in place
        var taxItem = scanned.Single(q => q.OriginalFileName == "tax_return_2025.txt");
        var roofItem = scanned.Single(q => q.OriginalFileName == "roof_warranty.txt");

        orch.SelectDestinationCandidate(taxItem.Id, branchB);
        orch.SetKeepInPlace(roofItem.Id);

        var moveResult = orch.FileSingleItem(taxItem.Id);
        var keepResult = orch.FileSingleItem(roofItem.Id);
        Assert.True(moveResult.Succeeded);
        Assert.True(keepResult.Succeeded);
        Assert.True(File.Exists(Path.Combine(branchB, taxItem.PlannedFileName)));
        Assert.True(File.Exists(correctRoof));

        // Verify monitoring depth is STILL Root only!
        var refreshedMon = orch.Database.GetMonitoredFolder(mon.Id)!;
        Assert.Equal(DepthMode.RootOnly, refreshedMon.MonitoringDepthMode);

        // Change monitoring to depth 1 -> file at level 1 enters queue, file at level 2 stays out
        refreshedMon.MonitoringDepthMode = DepthMode.UpToLevels;
        refreshedMon.MonitoringDepthLevels = 1;
        orch.UpdateMonitoredFolder(refreshedMon);

        File.WriteAllText(Path.Combine(branchA, "lvl1_arrival.txt"), "New arrival at level 1.");
        File.WriteAllText(Path.Combine(branchALvl2, "lvl2_ignored.txt"), "New arrival at level 2 while depth is 1.");

        bool lvl1Queued = await WaitUntilAsync(() =>
            orch.GetQueueItems().Any(q => q.OriginalFileName == "lvl1_arrival.txt"));
        Assert.True(lvl1Queued);

        await Task.Delay(450);
        Assert.DoesNotContain(orch.GetQueueItems(), q => q.OriginalFileName == "lvl2_ignored.txt");

        // Switch monitoring to Entire folder tree -> subsequent arrival at level 2 enters queue!
        refreshedMon.MonitoringDepthMode = DepthMode.EntireTree;
        orch.UpdateMonitoredFolder(refreshedMon);

        File.WriteAllText(Path.Combine(branchALvl2, "lvl2_arrival_entire.txt"), "New arrival at level 2 in entire-tree mode.");
        bool lvl2Queued = await WaitUntilAsync(() =>
            orch.GetQueueItems().Any(q => q.OriginalFileName == "lvl2_arrival_entire.txt"));
        Assert.True(lvl2Queued);
    }

    private sealed class DisposableEnv : IDisposable
    {
        public AutofilerDatabase Db { get; }
        public QueueOrchestrator Orchestrator { get; }

        public DisposableEnv((AutofilerDatabase db, QueueOrchestrator orch) tuple)
        {
            Db = tuple.db;
            Orchestrator = tuple.orch;
        }

        public void Dispose()
        {
            Orchestrator.Dispose();
            Db.Dispose();
        }
    }
}
