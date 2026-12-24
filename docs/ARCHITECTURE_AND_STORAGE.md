# Architecture, Storage & Developer Guide

This reference details **Autofiler II**'s internal architecture, threading and IPC concurrency model, SQLite database schema, credential security, Windows Registry footprint, and build/test/release workflows.

---

## 1. Solution Structure

Autofiler II is a multi-project .NET 8 Windows solution (`AutofilerII.sln`):

```text
Autofiler II/
├── Autofiler II.exe                       # Native Windows .exe launcher with embedded app icon
├── AutofilerII.sln                        # Visual Studio / dotnet CLI solution
├── Launch Autofiler II.bat                # Build-on-demand Release launcher script
├── Launch Autofiler II.lnk                # Windows shortcut with custom icon
├── README.md                              # Root project overview
├── CHANGELOG.md                           # Keep a Changelog release history
├── AGENTS.md                              # Repository documentation maintenance rules
├── SYNC.md                                # Repository release & sync workflow
├── scripts/
│   ├── Build-Release.ps1                  # Automated test, launcher, Portable/Standard publish & checksum script
│   └── Rebuild Portable Release.bat       # Double-click wrapper for scripts/Build-Release.ps1
├── docs/                                  # User & technical documentation suite
│   ├── README.md
│   ├── GETTING_STARTED.md
│   ├── USER_GUIDE.md
│   ├── PROFILES_AND_AI_GUIDE.md
│   ├── CONTEXT_MENU_REFERENCE.md
│   ├── ARCHITECTURE_AND_STORAGE.md
│   └── TROUBLESHOOTING.md
├── src/
│   ├── Autofiler.Core/                    # UI-independent domain, services, AI/local engines, SQLite/DPAPI
│   │   ├── Models/
│   │   │   ├── AppSettings.cs
│   │   │   ├── BatchCohortModels.cs
│   │   │   ├── Enums.cs
│   │   │   ├── FilingProfile.cs
│   │   │   ├── HistoryEntry.cs
│   │   │   ├── MonitoredFolder.cs
│   │   │   ├── PromptTemplate.cs
│   │   │   └── QueueItem.cs
│   │   ├── Services/
│   │   │   ├── AiProviderClient.cs        # OpenAI, Gemini, Anthropic, OpenRouter HTTP/JSON client
│   │   │   ├── DestinationScanner.cs      # Depth-bounded file scanner & folder-name-only destination discovery
│   │   │   ├── ExplorerContextMenuService.cs # HKCU File Explorer context menu registration
│   │   │   ├── FileAnalysisService.cs     # Per-file evidence -> AI/local -> canonical path mapping & cohort merge
│   │   │   ├── FileContentExtractor.cs    # PdfPig PDF, OpenXML (.docx/.xlsx/.pptx), HTML/RTF, plain-text reader
│   │   │   ├── FilenameSanitizer.cs       # Extension preservation, A/V tag stripping, batch rename, date-free folders
│   │   │   ├── FilingExecutionService.cs  # Conflict-safe File.Move, history move-chains, LIFO single/batch undo
│   │   │   ├── FolderMonitorService.cs    # FileSystemWatcher lifecycle, copy-stability probe, removal tracking
│   │   │   ├── LocalEvidenceEngine.cs     # Deterministic offline ranking, rule parsing & set-cover cohort clustering
│   │   │   ├── ModelFilter.cs             # Multi-term case-insensitive AND model search
│   │   │   ├── QueueOrchestrator.cs       # Central coordinator for staging, streaming analysis, auto-filing & undo
│   │   │   ├── SelfMoveTracker.cs         # 15-second TTL path suppression for internal moves/undos
│   │   │   ├── SingleInstanceIpcService.cs # Named-pipe server/client with 250 ms multi-file batch coalescing
│   │   │   └── StartupRegistrationService.cs # HKCU Windows Run key registration (--minimized)
│   │   └── Storage/
│   │       ├── AutofilerDatabase.cs       # Thread-safe SQLite WAL persistence & default seeding
│   │       ├── CredentialStore.cs         # Windows DPAPI (standard) & portable-v1 (portable mode) API key storage
│   │       └── StoragePathResolver.cs     # Standard vs Portable storage detection, CLI parsing & scoped IPC naming
│   └── Autofiler.App/                     # WPF desktop UI + WinForms NotifyIcon system tray integration
│       ├── Assets/                        # Multi-resolution autofiler.ico & autofiler.png
│       ├── Dialogs/                       # FolderSetup, BatchRename, MoveDestination, UndoPreview, BatchUndoPreview, TextInput
│       ├── App.xaml / App.xaml.cs         # Single-instance Mutex bootstrap, CLI parser, IPC & Tray wiring
│       ├── MainWindow.xaml / .xaml.cs     # 5-tab master-detail UI, coalesced dispatcher refresh, keyboard shortcuts
│       └── TrayIconManager.cs             # System tray menu, live counts, pause/resume & routed balloon notifications
└── tests/
    └── Autofiler.Tests/                   # xUnit automated test suite
        ├── AcceptanceWalkthroughTests.cs  # End-to-end user workflow verification
        ├── CoreEdgeCaseTests.cs           # Concurrency, auto-filing guards, cohort consolidation, missing files, undo
        └── ModelLoadingAndFilteringTests.cs # Provider pagination, caching, fallback & ModelFilter tests
```

---

## 2. Component & Data-Flow Architecture

```mermaid
flowchart TD
    subgraph Inputs["Entry Channels"]
        UI["Open Folder / Drag & Drop / Reprocess"]
        EXP["File Explorer Right-Click (--organize)"]
        FSW["FolderMonitorService (FileSystemWatcher)"]
    end

    subgraph Bootstrap["Single-Instance Host (Autofiler.App)"]
        IPC["SingleInstanceIpcService (Named Pipe + 250ms Coalescer)"]
        MW["MainWindow (WPF Tabs & Dialogs)"]
        TRAY["TrayIconManager (System Tray & Notifications)"]
    end

    subgraph Core["Core Engine (Autofiler.Core)"]
        ORCH["QueueOrchestrator"]
        SCAN["DestinationScanner"]
        EXT["FileContentExtractor (PdfPig / OpenXML / Text)"]
        ANL["FileAnalysisService"]
        AI["AiProviderClient (OpenAI / Google / Anthropic / OpenRouter)"]
        LOC["LocalEvidenceEngine (Offline Fallback)"]
        EXEC["FilingExecutionService"]
        SELF["SelfMoveTracker (15s TTL)"]
    end

    subgraph Persistence["Local Persistence (%LocalAppData%\\AutofilerII or <AppDir>\\data)"]
        DB[("SQLite WAL (autofiler.db)")]
        DPAPI["CredentialStore (DPAPI / Portable)"]
    end

    EXP --> IPC --> ORCH
    UI --> MW --> ORCH
    FSW --> ORCH
    ORCH <--> MW
    ORCH --> TRAY
    ORCH --> SCAN
    ORCH --> ANL
    ANL --> EXT
    ANL --> SCAN
    ANL --> DPAPI
    ANL --> AI
    ANL --> LOC
    ORCH --> EXEC
    EXEC --> SELF --> FSW
    ORCH --> DB
    EXEC --> DB
    DPAPI --> DB
```

---

## 3. Concurrency, Streaming Analysis & Single-Instance IPC

### Single-Instance Mutex & Named-Pipe Batching
- On startup, `StoragePathResolver.Resolve` determines whether the app runs in **Standard Mode** (`%LocalAppData%\AutofilerII\autofiler.db`) or **Portable Mode** (`<AppDir>\data\autofiler.db` or `--data-dir <folder>`).
- In **Standard Mode**, `App.OnStartup` acquires `Local\AutofilerII_SingleInstance_v1` and listens on `AutofilerII_IPC_v1`. In **Portable Mode**, the mutex and pipe names are suffixed with a 12-character SHA-256 hash of the normalized database path (`Local\AutofilerII_SingleInstance_v1_<hash>` / `AutofilerII_IPC_v1_<hash>`) so a portable copy can run alongside a standard installation (or another portable copy) without colliding.
- When a secondary process starts for the same instance (for example, Windows File Explorer invoking `AutofilerII.exe --organize "%1"` across multiple selected files), it detects the existing mutex, sends its paths over the matching named pipe, and exits immediately with code `0`.
- `SingleInstanceIpcService` buffers incoming pipe messages behind a **250 ms sliding debounce timer** so multi-file Explorer selections arrive at `QueueOrchestrator.QueueExplicitFilesAsync` as a single cohesive cohort batch (enabling sibling context and post-batch folder consolidation!).

### Non-Blocking Staging & Coalesced UI Refresh
1. **Immediate Queue Staging (`StageFileForAnalysis`)**:
   - File enumeration runs off the UI thread (`Task.Run`). Discovered files are immediately inserted into SQLite with `Status = Analyzing` (`"Queued for analysis..."`) so all rows appear in the **Filing Queue** right away.
2. **Sequential Serialized Analysis with Per-Item Cancellation**:
   - `_analysisLock` (`SemaphoreSlim(1, 1)`) processes staged items one by one on background worker threads so later items in a batch automatically benefit from pending proposed folders established by earlier items (`BuildBatchAnalysisContext`), while avoiding cloud API rate-limit bursts.
   - Each active item registers a linked `CancellationTokenSource` in `_activeItemAnalysisCts`. Removing an item (`Del`), clearing the queue, re-analyzing the item, or deleting a monitored file on disk cancels its in-flight HTTP/extraction task immediately so deleted rows are never resurrected.
3. **Concurrent User Decision Merging**:
   - Before running `AnalyzeItemAsync` (or `ConsolidateCohortItemsAsync`), `QueueOrchestrator` snapshots the item's manual decision flags (`PlannedDestinationFolder`, `IsManualDestinationSelection`, `IsKeepInPlace`, `IsProposedNewFolderAccepted`, `PlannedFileName`, `IsDeferred`).
   - When background work completes, `_enqueueGate` reloads the latest row from SQLite and merges any manual edits the user made while analysis was in flight.
4. **Coalesced WPF Dispatcher Updates**:
   - `MainWindow` marshals `QueueChanged` and `AnalysisProgressChanged` events via non-blocking `Dispatcher.BeginInvoke`, preserves `QueueGrid` vertical scroll offset and multi-selection, preserves active text selection inside read-only inspector `TextBox` controls, and defers grid rebinding while the right-click context menu is open so menus never flicker or close mid-click.
5. **Interrupted Session Recovery**:
   - On startup, `ResumeIncompleteQueueItemsAsync()` automatically finds any `QueueItems` left in `Analyzing` status from a prior session/shutdown and resumes analyzing them.

---

## 4. Local Storage, Security & Registry Footprint

### SQLite Database (`%LocalAppData%\AutofilerII\autofiler.db` or `<AppDir>\data\autofiler.db`)
`StoragePathResolver` activates **Portable Mode** in priority order:
1. `--data-dir <folder>` / `--data-dir=<folder>` CLI argument
2. `--portable` CLI argument
3. `portable.txt` or `.portable` marker file next to `AutofilerII.exe`
4. Pre-existing `<AppDir>\data\autofiler.db`
5. Otherwise defaults to **Standard Mode** at `%LocalAppData%\AutofilerII\autofiler.db`.

`AutofilerDatabase` stores all application state in a single local SQLite database configured with `PRAGMA journal_mode = WAL` (Write-Ahead Logging) and `SqliteCacheMode.Shared`, serialized cleanly behind an internal lock (`_gate`) using camelCase `System.Text.Json` payloads.

| Table | Primary Key | Columns | Purpose |
| :--- | :--- | :--- | :--- |
| **`Profiles`** | `Id` (`TEXT`) | `Id`, `Name`, `Json`, `UpdatedAt` | Saved `FilingProfile` definitions. |
| **`PromptLibrary`** | `Id` (`TEXT`) | `Id`, `Name`, `TaskType`, `Json`, `UpdatedAt` | Built-in and user-saved `PromptTemplate` entries across all 4 `PromptTaskType` categories. |
| **`MonitoredFolders`** | `Id` (`TEXT`) | `Id`, `RootPath` (`UNIQUE`), `Json`, `UpdatedAt` | Persistent `MonitoredFolder` configurations (profile link, monitoring depth, paused state, auto-file settings, `LastScanAt`). |
| **`QueueItems`** | `Id` (`TEXT`) | `Id`, `CurrentFullPath`, `Status`, `Json`, `QueuedAt` | Active `QueueItem` plans, evidence summaries, and ranked destination/filename candidates. |
| **`HistoryEntries`** | `Id` (`TEXT`) | `Id`, `OriginalFullPath`, `CurrentFullPath`, `Json`, `CreatedAt`, `UpdatedAt` | Full `HistoryEntry` audit records, batch IDs, candidate snapshots, and `MoveChain` history. |
| **`Credentials`** | `Provider` (`TEXT`) | `Provider`, `EncryptedKey`, `UpdatedAt` | Base64-encoded DPAPI ciphertext blobs (standard mode) or `portable-v1:` Base64 payloads (portable mode) per `AiProviderType`. |
| **`Settings`** | `Key` (`TEXT`) | `Key`, `Value` | `AppSettings` JSON (`ActiveProfileId`, tray/startup/notification flags, window geometry/splitters) plus one-time migration flags (`SeededRankingInstructionsDefault`, `SeededCohortRankPrompt`, `SeededInstallersProfile`, `SeededExpandedBuiltInProfiles`). |

### API Key Security (`CredentialStore`)
- **Standard Mode**: API keys are encrypted via `System.Security.Cryptography.ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)` before writing to the `Credentials` table. Only the same Windows user account on the same Windows machine can decrypt stored keys; copying a standard `autofiler.db` to another machine or account renders DPAPI credentials unreadable (`GetApiKey` safely returns `null`).
- **Portable Mode**: API keys are stored with a `portable-v1:` prefix inside the `Credentials` table of `<AppDir>\data\autofiler.db` so they travel across Windows PCs without re-entering (and legacy DPAPI entries remain readable on the originating Windows account). Anyone with read access to the portable folder can read stored keys.

### Windows Registry Footprint (Optional Per-User Integrations)
Autofiler II never touches `HKEY_LOCAL_MACHINE` and writes registry entries **only** when explicitly toggled in the **Settings** tab:

| Feature | Registry Path (`HKEY_CURRENT_USER`) | Values Written |
| :--- | :--- | :--- |
| **File Explorer Context Menu** (`ExplorerContextMenuService`) | `Software\Classes\*\shell\AutofilerII`<br>`Software\Classes\*\shell\AutofilerII\command` | `(Default)` = `"Organize with Autofiler II"`<br>`Icon` = `"\"<exePath>\",0"`<br>`MultiSelectModel` = `"Player"`<br>`command\(Default)` = `"\"<exePath>\" --organize \"%1\""` |
| **Start with Windows** (`StartupRegistrationService`) | `Software\Microsoft\Windows\CurrentVersion\Run` | `AutofilerII` = `"\"<exePath>\" --minimized"` |

---

## 5. Building, Testing & Packaging

### Build & Run
```powershell
# Restore and build Debug
dotnet build AutofilerII.sln

# Build optimized Release binaries
dotnet build AutofilerII.sln -c Release

# Run the WPF desktop app
dotnet run --project src/Autofiler.App/Autofiler.App.csproj
```

### Automated Test Suite (`Autofiler.Tests`)
```powershell
dotnet test AutofilerII.sln
```
All tests use isolated temporary directories and temporary SQLite database paths (never touching `%LocalAppData%\AutofilerII\autofiler.db` or live registry keys when parameterized):
- **`AcceptanceWalkthroughTests`**: Verifies the end-to-end user workflow—profile creation, one-time scan vs monitored folder setup, depth isolation, candidate ranking explanations, filename sanitization, explicit filing approval, history recording, move corrections, and verified undo.
- **`CoreEdgeCaseTests`**: Covers copy-lock stability (`WaitForFileReadyAsync`), destination overwrite refusal, self-move suppression (`SelfMoveTracker`), missing-file cleanup, external monitored file deletion/rename tracking, opt-in auto-filing safety guards and undo, live streaming analysis cancellation/race safety, startup incomplete-item recovery, and cohort-aware folder consolidation (canonical snapping, streaming sibling reuse, AI/local post-batch consolidation, and manual partial-whole consolidation).
- **`ModelLoadingAndFilteringTests`**: Tests OpenAI, Gemini (multi-page `nextPageToken`), Anthropic (multi-page `after_id`), and OpenRouter model listing, caching, fallback defaults, and multi-term `ModelFilter` search.

### Publishing Self-Contained Standard & Portable Releases (`win-x64`)

Run the automated release script from the repository root (or double-click **`scripts\Rebuild Portable Release.bat`**):

```powershell
# Build & test, rebuild Autofiler II.exe, publish Portable & Standard ZIPs, and update release/SHA256SUMS.txt
.\scripts\Build-Release.ps1

# Optional flags:
.\scripts\Build-Release.ps1 -PortableOnly -SkipTests
.\scripts\Build-Release.ps1 -Version v0.2.3
```

Equivalent manual PowerShell commands:
```powershell
# 1. Publish self-contained Windows x64 binaries without PDB symbols
dotnet publish src/Autofiler.App/Autofiler.App.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o release/AutofilerII-v0.2.2-win-x64

# 2. Stage Portable package (same binaries + portable.txt marker)
Copy-Item -Path "release/AutofilerII-v0.2.2-win-x64" `
  -Destination "release/AutofilerII-v0.2.2-win-x64-portable" -Recurse -Force
Set-Content -Path "release/AutofilerII-v0.2.2-win-x64-portable/portable.txt" -Encoding utf8 -Value @"
Autofiler II Portable Mode
When this file exists next to AutofilerII.exe, all settings, profiles, Prompt Library entries,
monitored folders, queue state, history, and portable AI provider API keys are stored locally
in .\data\autofiler.db alongside the application.
"@

# 3. Create ZIP archives
Compress-Archive -Path "release/AutofilerII-v0.2.2-win-x64-portable/*" `
  -DestinationPath "release/AutofilerII-v0.2.2-win-x64-portable.zip" -Force
Compress-Archive -Path "release/AutofilerII-v0.2.2-win-x64/*" `
  -DestinationPath "release/AutofilerII-v0.2.2-win-x64.zip" -Force

# 4. Generate SHA-256 checksums
@(
  "$((Get-FileHash 'release/AutofilerII-v0.2.2-win-x64-portable.zip' -Algorithm SHA256).Hash.ToLowerInvariant())  AutofilerII-v0.2.2-win-x64-portable.zip"
  "$((Get-FileHash 'release/AutofilerII-v0.2.2-win-x64.zip' -Algorithm SHA256).Hash.ToLowerInvariant())  AutofilerII-v0.2.2-win-x64.zip"
) | Set-Content -Path "release/SHA256SUMS.txt" -Encoding ascii
```
