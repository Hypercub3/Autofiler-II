# Autofiler II

A Windows desktop application (WPF, .NET 8) that helps you decide where files belong. Autofiler II analyzes incoming or existing files, ranks plausible destination folders with evidence-backed explanations, suggests clean filenames, and only moves or renames files when you explicitly approve the plan.

## Key Features

- **Filing Queue & Explicit Approval**
  - Displays each queued file's current folder, original filename, planned filename, planned destination, and live status (`Queued...`, `Analyzing...`, `Ready`, `Needs Decision`, `Deferred`, `Error`), streaming per-file analysis updates in real time with live search and status filtering.
  - Supports drag-and-drop of files or folders onto the window, toolbar bulk actions (**Consolidate Folders**, **Set Destination...**, **Keep in Place**, **Keep Original Name**, **Remove**, **Remove Missing**, **Clear Queue**), a streamlined, selection-aware right-click **Batch Context Menu** (**File Selected Ready**, **Accept Top Suggested Destination**, **Accept Proposed New Folders**, **Consolidate Proposed Folders**, **Set Destination** with **Browse**, **Enter New Path**, **Keep in Place**, and **Common Suggested Folders**, **Filename** with **Use Top Suggested**, **Keep Original**, and **Batch Rename...** with live preview, explicit **Defer / Undefer Selected**, **Reprocess** with **Active Profile**, **Reset Decisions & Reprocess**, **Custom Rules & Prompts...**, and saved profiles, **Open File / Reveal / Open Planned Destination / Copy File Paths**, **Select** helpers, **Remove from Queue**, and **Remove Missing Files** — see the full [Context Menu Reference](docs/CONTEXT_MENU_REFERENCE.md)), **Open File** / **Reveal in Explorer**, and keyboard shortcuts (`Ctrl+F`, `Ctrl+Enter`, `Delete`, `D`, `O`, `E`, `1`/`2`/`3`, `Enter` to apply filename).
  - Preselects clear existing matches, leaves uncertain matches and proposed new folders pending until approved, and shows exact batch counts (e.g., `File 8 files`) before applying.
  - Scanning, selecting destinations, and reprocessing are strictly planning actions—files are never moved or renamed until you click **File**.
- **One-Time Cleanup & Continuous Folder Monitoring**
  - **Open Folder** starts a one-time session with selectable scan depth without adding the folder to the monitored list.
  - **Monitor Folder** persists monitored roots, assigned profiles (plus optional per-folder custom profile overrides), monitoring depth, auto-filing settings, and paused/running state across launches, with **Pause All / Resume All** controls and an optional **Review existing files** toggle.
  - **Optional Per-Folder Auto-Filing**: Opt in per monitored folder to automatically file **newly arriving** files matching an **existing destination folder** above a configurable confidence threshold (default `75%`, adjustable `50–99%`) and clear-match margin, with per-folder choice to rename using the top suggested filename or keep the original filename. Existing files scanned during setup/manual scans, uncertain matches, proposed new folders, and filename conflicts safely fall back to the Filing Queue without overwriting files.
  - Independent **Scan depth** and **Monitoring depth** controls (`Root only`, `Up to X levels deep`, `Entire folder tree`) separate from destination folder discovery.
  - Waits for newly arrived files to finish copying before queuing or auto-filing, tracks approved/auto-filed self-moves (and undos) so filed or restored items are not re-queued, and automatically removes queued entries if monitored files are deleted or renamed externally.
- **Evidence-Based Destination Ranking, Cohort Folder Consolidation & Filename Suggestions**
  - Explains why each candidate destination ranked where it did using folder paths, names of files already stored in candidate folders (names only), sibling files in the current batch/queue, and the incoming file's name, metadata, and extracted text/metadata content (`.pdf` via PdfPig, `.docx`/`.xlsx`/`.pptx` OpenXML, `.epub` OPF package metadata, Windows PE version info from `.exe`/`.com`/`.scr`/`.dll`, central-directory entry listings from `.zip`/`.vsix`/`.msix`/`.appx`/`.jar`/`.whl`/`.apk`, and plain-text/LaTeX/BibTeX/script/code formats).
  - Treats batches of files from the same root folder as a cohesive group ("whole and partial wholes") when proposing new folders—reusing pending proposed folders in the queue, canonically snapping near-duplicate spellings, automatically consolidating fragmented per-file proposals into a minimal set of meaningful shared folders (with narrower/broader `#2`/`#3` alternatives), and supporting one-click manual consolidation of the whole queue or any selected subset.
  - Supports choosing lower-ranked destinations, browsing to any folder, proposing/creating new folders, or keeping files in place.
  - Treats filename suggestions independently of destination choices while preserving file extensions.
- **Profiles, Custom Overrides, Rules & Prompt Library**
  - Save, load, edit, and delete (with confirmation) named profiles reusable across monitored folders and one-time sessions, or apply **full custom profile overrides without creating a new profile**—on the active profile (**Customize...** in the header bar or **Activate Current** in the Profile Editor / Custom Profile dialog, displayed everywhere as `<BaseProfile>*`), per monitored folder (**Monitor Folder...** and **Monitored Folders** edit panel), per one-time/manual scan (**Open Folder...** and **Run Manual Scan...**), or per reprocess (**Reprocess ▶ Custom Rules & Prompts...** in the Queue and History menus)—with sparse inheritance from the base profile.
  - Configurable file-type filters (**All files**, **Documents**, **Images**, **Audio**, **Video**, **Archives**, **Code & Data**, **Spreadsheets**, **Ebooks**, **Installers & Programs**, and always-editable **Custom extensions**), 8 built-in seeded profiles (**General Filing**, **Documents Only**, **Downloads Triage**, **Existing Folders Only**, **Ebooks & Reference Library**, **Code, Scripts & Configs**, **Academic & Research Papers**, and **Installers & Programs**), per-profile **Exclude folders / patterns** (folder names and wildcards), content-analysis toggles, filename/metadata weighting, subfolder eligibility, new-folder suggestions, and per-profile **New folder grouping** (**Consolidated groups**, **Balanced cohorts**, or **Individual per-file**).
  - Editable **Plain-language ranking instructions** and task prompts (**Understand the incoming file**, **Rank destination folders**, **Suggest filenames**) with per-section **Load**, **Update**, **Rename...**, **Save to Library...**, **Delete**, and **Restore default** controls backed by a reusable **Prompt Library**, plus a **Built-In Defaults** recovery card in **Settings** to restore deleted built-in profiles or core Prompt Library templates (or optionally reset modified built-ins without touching custom profiles or templates).
- **AI Providers & Local Evidence Engine**
  - Supports **OpenAI**, **Google (Gemini)**, **Anthropic**, and **OpenRouter** with live provider model listing, search/filtering, encrypted per-user API key storage, and a configurable **AI Destination Context** folder limit (default `80`, adjustable `10–5000` or **Send all discovered subfolders** for large libraries).
  - Includes a built-in local evidence engine for offline or fallback ranking.
- **History, Corrections & Undo**
  - Records original and current locations, alternative destinations considered, batch groupings, `Auto-filed` actions, and full move chains, with live history search and **Open File** / **Reveal in Explorer** actions.
  - Supports **Move to another destination**, **Reprocess selected** (preserving manual destination selections), **Select Same Batch**, single or **Batch Undo** (including auto-filed items, with self-move suppression and overwrite protection), and **Remove from History** (`Delete`) to forget old or deleted-file records.
- **Portable Mode & Flexible Storage**
  - Supports **Portable Mode** (carrying settings, profiles, Prompt Library, monitored folders, queue state, history, and API keys alongside `AutofilerII.exe` in `data\autofiler.db`) via a `portable.txt` marker file, an existing `data\autofiler.db`, or the `--portable` / `--data-dir <folder>` CLI flags, with isolated per-instance single-instance IPC and a **Storage & Portable Mode** panel in **Settings**.
- **System Tray, Startup & File Explorer Integration**
  - Runs quietly in the Windows system tray with live queue counts, `[Running • Auto]` / `[Paused • Auto]` folder indicators, separate Windows notifications for decisions/auto-file conflicts and completed auto-filings, **Pause All / Resume All**, and a **Start with Windows (minimized to tray)** setting.
  - Remembers window size, position, maximized state, and pane splitter widths across restarts.
  - Single-instance architecture with IPC forwarding and a File Explorer right-click command to organize selected files on demand (even inside paused monitored folders).

## Requirements

- Windows 10 or Windows 11 (64-bit)
- No separate .NET runtime is required when using a self-contained release package (`release/AutofilerII-v0.2.2-win-x64-portable/` or `release/AutofilerII-v0.2.2-win-x64/`)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (only required for building from source)

## Getting Started

### Quick Launch

Run **[Autofiler II.exe](Autofiler%20II.exe)** (native Windows `.exe` launcher with the embedded app icon and no console window), **Launch Autofiler II** ([Launch Autofiler II.lnk](Launch%20Autofiler%20II.lnk)), or [Launch Autofiler II.bat](Launch%20Autofiler%20II.bat) from the repository root. If the Release executable is not yet built, the launcher automatically builds `Autofiler.App` in `Release` mode (or falls back to an existing `release/` package) and launches `AutofilerII.exe`, forwarding any CLI arguments (`--minimized`, `--organize`, or dropped file paths).

### Build and Run via CLI

```powershell
# Build the solution
dotnet build AutofilerII.sln -c Release

# Run the desktop application
dotnet run --project src/Autofiler.App/Autofiler.App.csproj

# Publish self-contained Portable & Standard Windows x64 releases + SHA256SUMS.txt
.\scripts\Build-Release.ps1
# (Or double-click "scripts\Rebuild Portable Release.bat"; supports -PortableOnly, -SkipTests, -SkipLauncher, -Version)
```

### Command-Line Options

- `--minimized` — Start directly in the Windows system tray without showing the main window.
- `--organize <path1> [path2 ...]` — Queue one or more files for immediate review (forwards to the running instance if already open).
- `--portable` — Store all settings, profiles, history, and portable API keys alongside the executable in `<AppDir>\data\autofiler.db`.
- `--data-dir <folder>` — Store the portable database (`autofiler.db`) in a specific custom folder.

## Project Structure

```text
Autofiler II/
├── Autofiler II.exe             # Native Windows .exe launcher with embedded app icon
├── AutofilerII.sln              # .NET solution file
├── Launch Autofiler II.bat      # Convenience build-and-launch script
├── Launch Autofiler II.lnk      # Windows launcher shortcut with custom app icon
├── README.md                    # Project documentation
├── CHANGELOG.md                 # Version and change history
├── AGENTS.md                    # Workspace automation rules for keeping docs updated
├── SYNC.md                      # Portable repository sync and release workflow
├── scripts/
│   ├── Build-Release.ps1        # PowerShell script to test, publish, zip & checksum releases
│   └── Rebuild Portable Release.bat # Double-click wrapper for Build-Release.ps1
├── docs/
│   ├── README.md                # Documentation hub & quick task index
│   ├── GETTING_STARTED.md       # Installation, CLI flags, AI setup & first cleanup walkthrough
│   ├── USER_GUIDE.md            # Complete guide to all 5 tabs, dialogs, auto-filing & shortcuts
│   ├── PROFILES_AND_AI_GUIDE.md # Profiles, wildcard exclusions, Prompt Library & AI/local engines
│   ├── CONTEXT_MENU_REFERENCE.md # Detailed behavior reference for all context menus
│   ├── ARCHITECTURE_AND_STORAGE.md # Architecture, concurrency/IPC, SQLite schema & developer guide
│   └── TROUBLESHOOTING.md       # Common questions, auto-file diagnostics & database backup/reset
├── src/
│   ├── Autofiler.App/           # WPF desktop UI, custom icon assets, dialogs, tray icon, single-instance bootstrap
│   ├── Autofiler.Core/          # Models, services, AI/local analysis, folder monitor, SQLite storage
│   └── Autofiler.Launcher/      # Source code for the root Autofiler II.exe Windows launcher
└── tests/
    └── Autofiler.Tests/         # xUnit acceptance walkthrough, edge case, and model filtering tests
```

## Documentation

Full user and technical guides are available in the [`docs/`](docs/README.md) directory:

- **[Documentation Hub](docs/README.md)** — Core safety principles and task-based navigation
- **[Getting Started](docs/GETTING_STARTED.md)** — Requirements, launching, CLI flags, optional AI keys, and first cleanup walkthrough
- **[User Guide](docs/USER_GUIDE.md)** — Filing Queue, cohort folder consolidation, batch rename, Monitored Folders, opt-in auto-filing, History & Undo, Settings, and keyboard shortcuts
- **[Profiles, Prompt Library & AI Guide](docs/PROFILES_AND_AI_GUIDE.md)** — File-type presets, wildcard exclusions, privacy boundaries, cohort grouping modes, Prompt Library, cloud AI providers, and the offline Local Evidence Engine
- **[Context Menu Reference](docs/CONTEXT_MENU_REFERENCE.md)** — Complete item-by-item reference for Queue, History, System Tray, and File Explorer context menus
- **[Architecture, Storage & Developer Guide](docs/ARCHITECTURE_AND_STORAGE.md)** — Component data flow, single-instance IPC & concurrency model, SQLite WAL schema, DPAPI security, `HKCU` registry footprint, and build/test/publish commands
- **[Troubleshooting & FAQ](docs/TROUBLESHOOTING.md)** — Diagnostics for skipped files, queue statuses, auto-file fallbacks, AI errors, Windows 11 Explorer menus, and database backup/reset

## Storage & Security

- **Standard Mode (default)**: Stores the SQLite WAL database in `%LocalAppData%\AutofilerII\autofiler.db` and encrypts AI provider API keys at rest using Windows DPAPI (`System.Security.Cryptography.ProtectedData`) scoped to the current Windows user.
- **Portable Mode**: Activated automatically by placing a `portable.txt` (or `.portable`) file next to `AutofilerII.exe` (included in `AutofilerII-v0.2.2-win-x64-portable.zip`), by an existing `data\autofiler.db`, or via `--portable` / `--data-dir <folder>`. Stores all settings, profiles, Prompt Library templates, monitored folders, queue state, history, and portable API keys in `<AppDir>\data\autofiler.db` (or the chosen `--data-dir`) so the entire app can travel across Windows PCs without re-entering keys. *(Note: in portable mode, anyone with read access to the portable folder can read stored API keys.)*

## Running Tests

```powershell
dotnet test AutofilerII.sln
```

The test suite covers end-to-end acceptance workflows, core edge cases (file stability, conflict handling, undo/corrections, self-move tracking), and AI model loading/filtering.

## Changelog

See [CHANGELOG.md](CHANGELOG.md) for a history of notable changes.
