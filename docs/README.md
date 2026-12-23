# Autofiler II Documentation

Welcome to the **Autofiler II** documentation suite. Autofiler II is a Windows desktop application (WPF, .NET 8) that analyzes incoming or existing files, ranks plausible destination folders with transparent evidence-grounded explanations, suggests clean filenames, and moves or renames files only under explicit user approval (or opt-in high-confidence monitored auto-filing).

---

## Core Design Principles

1. **Plan First, Execute on Approval**: Scanning folders, dragging and dropping files, selecting destinations, batch-renaming planned filenames, consolidating proposed folders, and reprocessing are strictly **planning operations**. No files are moved or renamed on disk—and no proposed folders are created—until you explicitly click **File** (`Ctrl+Enter`).
2. **Non-Destructive Conflict Safety**: File operations never overwrite an existing file at the destination (`overwrite: false`). If a destination path is already occupied, both files are preserved and the conflict is surfaced clearly for review.
3. **Strict Privacy & Evidence Boundaries**:
   - For the **incoming file**, Autofiler II inspects only the evidence types enabled by the active profile (filename, basic filesystem metadata, and/or extracted text up to 12,000 characters).
   - For **existing candidate destination folders**, Autofiler II inspects **only folder paths and up to 60 stored filenames per folder**—never the contents of files already stored in those folders.
4. **Offline-Ready & Cloud-Optional**: Works out of the box using the deterministic **Local Evidence Engine**, or connects to **OpenAI**, **Google (Gemini)**, **Anthropic**, or **OpenRouter** using per-user Windows DPAPI-encrypted API keys.
5. **Full Audit Trail & Undo**: Every filing, keep-in-place review, auto-filing, post-filing move correction, and undo is recorded in local SQLite history with single and batch undo previews.

---

## Documentation Guides

| Document | Audience | What It Covers |
| :--- | :--- | :--- |
| **[Getting Started](GETTING_STARTED.md)** | New users | System requirements, launching Autofiler II, command-line options, optional AI provider key setup, and a step-by-step first cleanup walkthrough. |
| **[User Guide](USER_GUIDE.md)** | All users | Complete tour of all five application tabs (**Filing Queue**, **Monitored Folders**, **History & Undo**, **Profiles & Prompts**, **Settings**), cohort folder consolidation, batch rename, opt-in auto-filing, system tray behavior, and keyboard shortcuts. |
| **[Profiles, Prompt Library & AI Guide](PROFILES_AND_AI_GUIDE.md)** | Power users | File-type presets, wildcard folder/file exclusions, cohort grouping modes, filename sanitization rules, the reusable Prompt Library, cloud AI provider configuration, and how the offline Local Evidence Engine works. |
| **[Context Menu Reference](CONTEXT_MENU_REFERENCE.md)** | All users | Exact item-by-item behavior, dynamic visibility/enabling rules, multi-select semantics, and submenus for the Filing Queue, History, System Tray, and Windows File Explorer context menus. |
| **[Architecture, Storage & Developer Guide](ARCHITECTURE_AND_STORAGE.md)** | Developers & admins | Project structure, concurrency and single-instance IPC model, SQLite WAL database schema (`%LocalAppData%\AutofilerII\autofiler.db`), DPAPI credential storage, `HKCU` registry footprint, build/publish commands, and xUnit test suite. |
| **[Troubleshooting & FAQ](TROUBLESHOOTING.md)** | All users | Solutions for skipped files, missing-file or conflict banners, auto-filing threshold fallbacks, AI timeouts, Windows 11 File Explorer menus, and database backup/reset steps. |

---

## Quick Navigation by Task

- **Organize a messy folder once without continuous watching** → [Getting Started: First One-Time Folder Cleanup](GETTING_STARTED.md#3-your-first-one-time-folder-cleanup)
- **Watch a Downloads or Inbox folder continuously** → [User Guide: Monitored Folders](USER_GUIDE.md#tab-2--monitored-folders)
- **Automatically file high-confidence new arrivals** → [User Guide: Opt-In Monitored Folder Auto-Filing](USER_GUIDE.md#opt-in-monitored-folder-auto-filing)
- **Merge fragmented per-file proposed folders into shared group folders** → [User Guide: Cohort-Aware Folder Planning & Consolidation](USER_GUIDE.md#cohort-aware-folder-planning--consolidation)
- **Batch-rename planned filenames with prefix, suffix, or find & replace** → [User Guide: Batch Rename Dialog](USER_GUIDE.md#batch-rename-dialog)
- **Undo a single move or an entire filing batch** → [User Guide: History & Undo](USER_GUIDE.md#tab-3--history--undo)
- **Customize AI prompts, ranking rules, or excluded folders** → [Profiles, Prompt Library & AI Guide](PROFILES_AND_AI_GUIDE.md)
- **Inspect where data, encrypted keys, and registry entries live** → [Architecture, Storage & Developer Guide: Local Storage & Registry Footprint](ARCHITECTURE_AND_STORAGE.md#local-storage-security--registry-footprint)
