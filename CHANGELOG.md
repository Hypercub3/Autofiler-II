# Changelog

All notable changes to **Autofiler II** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- **Reusable Release Build Scripts**: Added `scripts/Build-Release.ps1` (supporting auto-detected `<Version>`, `-Version`, `-PortableOnly`, `-SkipTests`, `-SkipLauncher`, and `-OutputDir`) and the double-click wrapper `scripts/Rebuild Portable Release.bat` to rebuild the portable and standard self-contained releases, root launcher, and `release/SHA256SUMS.txt` on demand.

## [0.2.2] - 2026-12-23

### Added
- **True Portable Mode & Portable Release Package**: Autofiler II can now carry all settings, profiles, Prompt Library templates, monitored folder configs, queue items, history, and AI provider API keys alongside the application in `<AppDir>\data\autofiler.db`.
  - Automatically activates when a `portable.txt` (or `.portable`) marker file or an existing `data\autofiler.db` sits next to `AutofilerII.exe`, or when launched with `--portable` or `--data-dir <folder>` (`StoragePathResolver`).
  - **Portable Credential Storage**: In portable mode, saved API keys are stored portably inside the local SQLite database (`portable-v1:` format) so they travel across Windows PCs without re-entering (while standard `%LocalAppData%` mode continues to use per-user Windows DPAPI encryption, and portable mode remains backward-compatible with DPAPI entries on the same machine).
  - **Scoped Single-Instance Isolation**: Portable and `--data-dir` instances derive per-database single-instance Mutex and Named Pipe names so a portable copy can run alongside a standard installation (or another portable copy) without collision, while still coalescing Explorer `--organize` calls to the right instance.
  - **Settings UI & Window Indicators**: Added a **Storage & Portable Mode** card in **Settings** showing the active storage mode, activation reason, selectable database path, and an **Open Data Folder** button; portable instances also display `(Portable)` in the window title and system tray tooltip, and preserve `--portable` / `--data-dir` flags if Startup or Explorer integration is registered.
  - Added dedicated portable release archive packaging (`AutofilerII-v0.2.2-win-x64-portable.zip` shipping with `portable.txt` pre-configured) alongside the standard self-contained build (`AutofilerII-v0.2.2-win-x64.zip`).

## [0.2.1] - 2026-12-23

### Added
- **Configurable AI Destination Folder Limit**: Added an **AI Destination Context** section in **Settings** (`MaxCandidateFoldersForAi`, default `80`, range `10–5000`, plus a **Send all discovered subfolders (no limit)** toggle `UnlimitedCandidateFoldersForAi`) controlling how many discovered subfolders are sent to cloud AI providers during both per-file destination ranking and cohort folder consolidation—allowing large ebook and document libraries with more than 80 subfolders to expose their entire folder hierarchy to the AI.

### Changed
- **Streamlined Filing Queue Context Menu**: Consolidated related actions into **Set Destination** (now including **Keep in Place**), **Filename** (**Use Top Suggested Filename**, **Keep Original Filename**, **Batch Rename...**), and **Reprocess** (**Active Profile**, **Reset Decisions & Reprocess**, and other saved profiles without duplicating the active profile). Dynamically hides redundant or inapplicable items—including **Accept Proposed New Folder(s)** when identical to **Accept Top Suggested Destination**, **Accept Top Suggested Destination** when nothing needs a destination decision, **Open File** on multi-select, and **Open Planned Destination Folder** when the planned folder does not exist on disk yet—and disables **Use Top Suggested Filename** when the top suggestion is already applied.

## [0.2.0] - 2026-12-22

### Added
- **Root Windows Executable Launcher (`Autofiler II.exe`)**: Added a native, zero-dependency Windows GUI launcher (`Autofiler II.exe`, built from `src/Autofiler.Launcher/Program.cs`) in the repository root with the embedded Windows 11 Fluent app icon. It launches the Release binary (`src/Autofiler.App/bin/Release/net8.0-windows/AutofilerII.exe`) without a console window flash, builds `Autofiler.App` in `Release` mode on demand if missing (falling back to a `release/` package if available), and forwards all CLI arguments (`--minimized`, `--organize`, or dropped file paths).
- **Comprehensive Documentation Suite (`docs/`) & Sync Workflow (`SYNC.md`)**: Added a full set of user and developer guides in `docs/`—including a documentation hub (`docs/README.md`), first-run walkthrough (`docs/GETTING_STARTED.md`), complete desktop user guide (`docs/USER_GUIDE.md`), profile/Prompt Library/AI & local engine guide (`docs/PROFILES_AND_AI_GUIDE.md`), technical architecture/SQLite/DPAPI/registry reference (`docs/ARCHITECTURE_AND_STORAGE.md`), and troubleshooting & FAQ guide (`docs/TROUBLESHOOTING.md`) alongside `docs/CONTEXT_MENU_REFERENCE.md`—plus a portable repository maintenance and release workflow (`SYNC.md`).
- **Cohort-Aware Folder Planning & Proposed Folder Consolidation**:
  - Added batch-aware folder planning so files organized from the same root folder (via File Explorer's **Organize with Autofiler II**, **Open Folder**, drag-and-drop, monitored folder scans, or reprocessing) are evaluated as a cohesive group ("whole and partial wholes") rather than isolated single files.
  - Added a per-profile **New folder grouping** setting (`NewFolderGroupingMode`: **Consolidated groups** *(default — fewest meaningful folders)*, **Balanced cohorts** *(shared categories for singletons + dedicated folders for multi-file topics)*, and **Individual per-file** *(legacy isolated analysis)*) in **Profiles & Prompts**.
  - Streaming per-file analysis now injects sibling files from the current batch plus pending proposed/user-anchored new folders already in the Filing Queue for the same root folder, with canonical path snapping so spelling, conjunction, and singular/plural variants (e.g., `Runtimes and SDK` vs. `Runtimes & SDKs`) automatically converge on the established folder path.
  - Automatic post-batch **Cohort Folder Consolidation** pass across all four cloud AI providers (`OpenAI`, `Google`, `Anthropic`, `OpenRouter`) and the offline `LocalEvidenceEngine` merges synonymous or fragmented per-app proposed folders into shared `#1` group folders while preserving consistent narrower/broader `#2`/`#3` alternatives, existing clear folder matches, manual destination selections, and suggested filenames.
  - Added an on-demand **Consolidate Folders** toolbar button and **Consolidate Proposed Folders** right-click context menu action in the Filing Queue to consolidate either all pending proposed-folder items in a root folder or any multi-selected subset ("partial whole") without re-extracting file contents or altering planned filenames.
  - Seeded a built-in **Cohort-Consolidated Destination Ranking** template (`builtin-rank-cohort-consolidated`) in the **Rank destination folders** Prompt Library for both new and existing databases.
- **Reusable Templates for Plain-Language Ranking Instructions**: Added full Prompt Library template support (`PromptTaskType.RankingInstructions`) to the **Plain-language ranking instructions** editor in **Profiles & Prompts**, matching the other customizable instruction cards with a saved-template selector dropdown, **Load**, **Update**, **Rename...**, **Save to Library...**, **Delete**, and **Restore default** controls, per-profile saved template link (`CustomInstructionsLibraryPromptId`), and a built-in **Standard Ranking Instructions** template seeded automatically for both new and existing databases.
- **Monitored Folder Auto-Filing**: Opt-in per-folder auto-filing for newly arriving files (`AutoFileEnabled`), configurable in both the **Monitor Folder** setup dialog and the **Monitored Folders** edit panel, with a live **Filing Mode** column (`Queue for review` vs `Auto-file (≥X%, rename/keep name)`).
  - Restricts auto-filing strictly to **existing destination folders** meeting both the per-folder minimum confidence threshold (default `75%`, adjustable `50–99%`) and the profile's clear-match margin (`ClearMatchMinMargin`); uncertain matches, below-threshold matches, and proposed new folders always fall back to the Filing Queue for review.
  - Triggers **only on newly arriving monitored files**—existing files scanned during folder setup (*Review existing files*) or on-demand manual scans always go to the Filing Queue for review.
  - Per-folder filename control (`AutoFileRenameWithSuggestion`) to either rename using the top suggested filename (when enabled by the profile) or keep the original filename.
  - Non-destructive conflict handling: if a file with the same name already exists at the destination, both files are preserved and the arriving item remains in the Filing Queue with a clear conflict error banner (`Auto-file skipped...`) that clears automatically when renamed or reassigned.
  - Dedicated `Auto-filed` history action (`HistoryActionType.AutoFiled`) searchable in **History & Undo** and fully supported by single and batch **Undo** (with self-move suppression so undoing an auto-filed file back into an active auto-file folder does not re-queue or re-auto-file it).
  - Separate **Auto-file tray notifications** toggle (`ShowAutoFileNotifications`) in **Settings**, clicking an auto-filed toast opens **History & Undo** directly, conflict alerts open the **Filing Queue**, and the System Tray monitored folders menu shows `[Running • Auto]` / `[Paused • Auto]` indicators.
- Detailed context menu reference documentation (`docs/CONTEXT_MENU_REFERENCE.md`) covering the Filing Queue right-click menu (dynamic labels, visibility/enabling rules, multi-select behavior, submenus, Batch Rename rules, and troubleshooting matrix) plus History, System Tray, and Windows File Explorer context menus.
- Git repository configuration (`.gitignore` and `.gitattributes`) for .NET/WPF builds, release packages, and consistent line endings.
- Assembly version and product metadata (`0.1.0`, `Autofiler II`) in `Autofiler.App` and `Autofiler.Core` project files, plus self-contained Windows x64 release packaging instructions in `README.md`.
- Per-task **Update**, **Rename...**, and **Delete** buttons on all three task prompt rows (**Understand the incoming file**, **Rank destination folders**, and **Suggest filenames**) in the **Profiles & Prompts** tab to manage saved Prompt Library entries directly in place.
- **Open File** and **Reveal in Explorer** actions in the Filing Queue inspector, Queue right-click context menu (including **Open Planned Destination Folder**), History detail pane, and History right-click context menu.
- **Queue Search & Status Filter** bar to filter the Filing Queue by filename/folder and status (`Ready`, `Needs Decision`, `Deferred`, `Error`, `Analyzing`).
- **Drag-and-Drop** support for dropping files or folders directly onto the Autofiler II window to analyze and queue them immediately.
- **Bulk Queue Actions & Context Menu**: Expanded the Filing Queue right-click context menu into a dynamic, selection-aware bulk action menu supporting **File Selected Ready**, **Accept Top Suggested Destination**, **Accept Proposed New Folders**, **Set Destination** (with **Browse Folder...**, **Enter New Path...**, and **Common Suggested Folders** submenu), **Keep in Place**, **Use Top Suggested Filename**, **Keep Original Filename**, **Batch Rename...** (`BatchRenameDialog` with live preview for prefix, suffix, and find & replace), explicit **Defer / Undefer Selected**, **Reprocess with Profile** submenu, **Reset Decisions & Reprocess**, multi-select **Reveal / Open Planned Destination Folders**, **Copy File Paths**, **Select** helpers (by status, current folder, or planned destination), and **Remove from Queue**, while preserving multi-selection on right-click and across queue refreshes.
- **Bulk Queue Actions** (**Set Destination...**, **Keep in Place**, **Keep Original Name**, **Clear Queue**) for multi-selected queue items.
- **Keyboard Shortcuts** (`Ctrl+F` to focus search, `Enter` in the filename box to apply, `Ctrl+Enter` to file selected ready items, `Delete` to remove from queue, `D` to defer/undefer, `O` to open file, `E` to reveal in Explorer, and `1`/`2`/`3` to pick top destination candidates).
- Per-profile **Exclude folders / patterns** setting (`ExcludedFoldersAndPatterns`) supporting folder names and wildcard patterns (e.g. `Archive, node_modules, .git, *.bak`) honored across scanning, monitoring, and destination discovery.
- Custom multi-resolution Windows 11 Fluent application icon (`Assets/autofiler.ico` and `Assets/autofiler.png`) applied to the executable (`ApplicationIcon`), main window, all dialogs, top header bar, File Explorer context menu, Windows system tray, and the `Launch Autofiler II.lnk` desktop/folder launcher shortcut.
- Expanded **Eligible file types** presets in both the Profile Editor and Open Folder dialog with **Images**, **Audio**, **Video**, **Archives**, **Code & Data**, **Spreadsheets**, and **Ebooks** (in addition to **All files**, **Documents**, and **Custom extensions**).
- Made the **Eligible file types** extensions field always editable and full-width: choosing a preset populates its extensions for easy inspection or tweaking, and editing the list automatically switches to **Custom extensions**.
- Confirmation dialog on **Delete Profile** and an `(Active)` badge in the Saved Profiles list.
- **Start with Windows (minimized to tray)** registration (`StartupRegistrationService`) and **Windows tray notifications** toggle in the **Settings** tab.
- Persistent **Window size, position, maximized state, and pane splitter widths** across restarts.
- System tray live **queued/decision count** in the menu and tooltip, **Windows tray notifications** when monitored folders queue files needing a decision, and **Pause All / Resume All** controls in both the tray menu and Monitored Folders tab.
- **History Search** bar, **Select Same Batch** button, and **Batch Undo** (`BatchUndoPreviewDialog`) for previewing and restoring multiple selected history entries together.
- **Missing-File Cleanup & History Removal**: Added **Remove from Queue** buttons directly in the inspector error banner and inspector action bar, a dynamic **Remove Missing (N)** toolbar button and Queue right-click menu action to prune all queue entries whose source files no longer exist on disk, one-click prompts to remove missing files when single or batch filing encounters vanished sources, and a **Remove from History** button/context menu action (`Delete` key) on the **History & Undo** tab.

### Changed
- Monitored folders (`FolderMonitorService`) now watch file deletions and external renames (`OldFullPath`), automatically removing stale entries from the Filing Queue when a monitored file is deleted, moved away, or renamed outside Autofiler II.
- Made text in the Filing Queue right-hand inspector pane (filename, current folder, analysis errors, evidence & understanding, destination ranking paths/reasons, and filename suggestions) selectable and copyable, while preserving active text selections during background queue refreshes.
- Prompt Library dropdowns now preserve their selected entries across refreshes, prompt before overwriting when saving a duplicate entry name, confirm before deleting saved prompts, and disable row action buttons when no entry is selected.

### Removed
- Removed the redundant **Saved Prompt Library Entries** table below the task prompt editors in the **Profiles & Prompts** tab now that each task prompt row provides its own dropdown, **Load**, **Update**, **Save to Library...**, and **Delete** controls.

### Fixed
- **Live Filing Queue Analysis Refresh & Race-Safe Background Updates**:
  - Fixed multi-file folder scans, drag-and-drop batches, File Explorer commands, and queue/history reprocessing not refreshing the Filing Queue UI until the entire batch finished or the user manually clicked a decision button. Discovered items now populate immediately as `Queued...` / `Analyzing...` and stream live `QueueChanged` and status-bar progress updates (`Analyzing (X/Y)...`) as each individual file completes.
  - Moved file enumeration, PDF/Office text extraction, and destination folder discovery off the WPF UI thread during analysis, and replaced blocking `Dispatcher.Invoke` calls with coalesced `Dispatcher.BeginInvoke` refreshes that preserve `QueueGrid` scroll position and defer rebinding while the right-click context menu is open.
  - Preserved concurrent user decisions (manual destination selection, Keep in Place, custom planned filename, and defer toggles) made while an item is mid-analysis, cancelled in-flight AI requests immediately when items are removed or cleared so deleted items are never re-inserted, hardened `FileAnalysisService` against timeouts/null AI fields/invalid path characters, and added automatic startup recovery (`ResumeIncompleteQueueItemsAsync`) for items left in `Analyzing` state across restarts.
- Fixed missing source files remaining stuck in `Ready` state when filing fails or after manually selecting a destination/keep-in-place, and prevented newly arrived monitored files that vanish before analysis finishes from leaving orphaned error items in the queue.
- Fixed selected rows in the Filing Queue and History tables losing their highlight color when opening the right-click context menu or moving focus to another pane.
- Fixed header layout alignment on the task prompt rows so action buttons align cleanly to the right without colliding with labels.

## [0.1.0] - 2026-11-20

### Added
- **WPF Desktop Application (`Autofiler.App`)**:
  - Filing queue UI with status indicators, evidence-backed destination ranking, independent filename selection, batch filing counts, and explicit approval workflow.
  - Dialogs for folder setup, moving history entries to alternative destinations, text input, and undo previews.
  - System tray integration (`TrayIconManager`) with per-folder pause/resume controls and background monitoring when the main window is closed.
  - Single-instance enforcement and IPC forwarding supporting `--minimized` and `--organize` command-line arguments.
  - `Launch Autofiler II.bat` helper script to build and launch the Release binary.
- **Core Filing Engine (`Autofiler.Core`)**:
  - Folder monitoring (`FolderMonitorService`) with independent scan depth and monitoring depth (`RootOnly`, `UpToLevels`, `EntireTree`), file-copy stability checks, and self-move tracking (`SelfMoveTracker`).
  - Destination discovery (`DestinationScanner`) inspecting folder paths and stored filenames only.
  - File content extraction (`FileContentExtractor`) for PDF (via PdfPig), OpenXML Office documents (`.docx`, `.xlsx`, `.pptx`), and plain-text/source files.
  - AI provider client (`AiProviderClient`) supporting OpenAI, Google, Anthropic, and OpenRouter with live model listing, model search/filtering (`ModelFilter`), and local evidence fallback (`LocalEvidenceEngine`).
  - Filing execution (`FilingExecutionService`) with conflict-safe moves, keep-in-place handling, corrections, reprocessing, and verified undo.
  - File Explorer right-click context menu registration (`ExplorerContextMenuService`).
  - SQLite WAL persistence (`AutofilerDatabase`) in `%LocalAppData%\AutofilerII\autofiler.db` and Windows DPAPI credential encryption (`CredentialStore`).
- **Automated Tests (`Autofiler.Tests`)**:
  - xUnit test suite covering the end-to-end acceptance walkthrough, core edge cases, and AI model loading/filtering.
