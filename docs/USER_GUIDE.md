# Autofiler II — User Guide

This guide covers every screen, workflow, dialog, safety rule, and keyboard shortcut in **Autofiler II**.

---

## Main Window Overview

The Autofiler II window is divided into three persistent regions:

1. **Top Header Bar**:
   - Displays the application icon, title, and a live summary of the active profile (`Active Profile: <Name> • <Provider> / <Model>`, shown with a trailing asterisk as `<Name>*` whenever custom active overrides are enabled), along with **Customize...** and **Reset** buttons to enable or clear full custom profile overrides without modifying saved profiles or creating a new profile.
   - Provides two global entry buttons on the right:
     - **Open Folder...** — starts a one-time review session without adding the folder to persistent monitoring.
     - **Monitor Folder...** — adds or updates a continuously watched folder persisted across restarts.
2. **Main Navigation Tabs**:
   - **Filing Queue** — review, adjust, consolidate, rename, and approve pending file plans.
   - **Monitored Folders** — manage watched folders, monitoring depth, pause/resume states, manual scans, and per-folder auto-filing.
   - **History & Undo** — audit past moves, search history, reprocess items, move files to alternative destinations, or undo single/batch moves.
   - **Profiles & Prompts** — configure reusable filing profiles, AI models, exclusions, grouping rules, and the Prompt Library.
   - **Settings** — manage encrypted AI API keys, Windows File Explorer integration, system tray behavior, startup registration, and notifications.
3. **Bottom Status Bar**:
   - Streams live status messages, batch analysis counters (`Analyzing (3/12): invoice.pdf...`), consolidation summaries, and completion counts.

### Window Layout Persistence
Autofiler II automatically remembers your window width, height, screen position (validated against active monitor bounds), maximized state, and the master-detail splitter widths on both the **Filing Queue** and **History & Undo** tabs.

---

## Adding Files to Autofiler II

There are five ways files enter Autofiler II:

| Entry Method | How It Works | Root Folder & Profile Used |
| :--- | :--- | :--- |
| **Open Folder...** | One-time scan at a chosen **Scan depth** (`Root only`, `Up to X levels deep`, `Entire folder tree`) with optional session-only profile tweaks. | Selected folder; selected/tweaked session profile. |
| **Drag and Drop** | Drop any mix of files and/or folders directly onto the Autofiler II window. Dropped folders scan at `Root only` depth; dropped files queue directly. | For dropped folders: that folder + active profile. For dropped files: deepest enclosing monitored folder (and its profile) if one matches, otherwise the file's parent directory + active profile. |
| **File Explorer Right-Click** | Right-click one or more files in Windows File Explorer and click **Organize with Autofiler II** (batches multi-file selections automatically over IPC). | Deepest enclosing monitored folder (even if currently **Paused**!) and its assigned profile; otherwise the file's parent directory + active profile. |
| **Monitored Folder Arrival** | Background `FileSystemWatcher` detects newly created, copied, or renamed files within a running monitored folder's **Monitoring depth** after verifying file-copy completion. | The monitored folder's `RootPath` and assigned profile. |
| **Reprocess from History** | Select previously filed items in **History & Undo** and click **Reprocess Selected** to bring them back into the Filing Queue for fresh analysis without moving them yet. | The history entry's original `RootPath` and the currently active profile. |

> **Re-queuing an already-queued file**: If a file at the same path is already in the Filing Queue, Autofiler II cancels any in-flight analysis for that row and refreshes it in place while preserving any manual destination choice or `Keep in Place` decision you already made.

---

## Tab 1 — Filing Queue

The **Filing Queue** uses a master-detail split view: the left table lists queued files and their planned actions, while the right **File Decision Inspector** displays the evidence, ranked destinations, and filename options for the primary selected row.

### Queue Item Status Lifecycle

| Status Badge | Meaning | Included When Clicking **File**? |
| :--- | :--- | :---: |
| **`Analyzing`** | Either `Queued for analysis...` (waiting its turn in a batch) or `Analyzing...` (currently extracting content / querying AI or local engine). | No |
| **`Ready`** | Has an approved destination plan (`Ready (clear match)`, `Ready (manual selection)`, `Ready (create accepted new folder)`, `Ready (keep in place)`, or `Ready (rename in place)`). | **Yes** |
| **`Needs Decision`** | Either top existing folder candidates were uncertain/close in confidence (`Needs destination decision`), or the top recommendation is an unaccepted proposed new folder (`Proposed new folder awaits approval`). | No |
| **`Deferred`** | Temporarily set aside by the user (`Deferred by user`). Preserves its destination and filename state while sitting out batch filings. | No |
| **`Error`** | Encountered an analysis error/timeout, a vanished source file (`File could not be found on disk.`), or a monitored auto-file destination conflict (`Auto-file skipped...`). | No |

### Automatic Preselection vs. Explicit Decision Rules
When analysis finishes for a file (without an existing manual override):
1. **Proposed New Folders Never Auto-Approve**: If the `#1` ranked candidate does not exist on disk yet (`IsProposedNewFolder == true`), Autofiler II preselects the path for visibility (`[Proposed new folder] ...`) but leaves `IsProposedNewFolderAccepted = false` so the item stays **`Needs Decision`** until you explicitly accept it.
2. **Clear Existing Match Preselection**: If the `#1` candidate is an existing folder on disk, it is automatically preselected as **`Ready`** only when **both** conditions hold:
   - **Minimum score**: `TopScore >= ClearMatchMinScore` (default `0.58` / `58%`).
   - **Minimum margin over `#2` existing folder**: `(TopScore - SecondExistingScore) >= ClearMatchMinMargin` (default `0.12` / `12` percentage points).
3. **Uncertain Match**: If an existing folder falls below the minimum score or sits too close to a competing existing folder, `PlannedDestinationFolder` is left blank (`(Choose destination)`) and the item enters **`Needs Decision`** so you can pick from the ranked cards.

### Queue Toolbar Actions

- **Reprocess Selected**: Re-runs content extraction and AI/local ranking on the selected rows using the active profile while **preserving** manual destination choices and `Keep in Place`.
- **Consolidate Folders**: Dynamically enabled (showing target count, e.g., `Consolidate Folders (14)`) whenever 2 or more eligible proposed-folder items share a root folder across the selection (if 2+ rows are selected) or across the whole queue (if 0–1 rows are selected). Merges fragmented per-file folder proposals into cohesive group folders without re-extracting file contents or altering planned filenames.
- **Set Destination...**: Opens a folder picker to assign one destination folder to all selected rows and marks them `Ready`.
- **Keep in Place**: Marks all selected items to stay in their `CurrentFolderPath` and resets `PlannedFileName` to `OriginalFileName` (you can still apply a rename in place afterwards).
- **Keep Original Name**: Resets `PlannedFileName` back to `OriginalFileName` for all selected rows without touching destination choices.
- **Defer / Undefer**: Toggles `Deferred` status on all selected rows (`D`).
- **Remove**: Removes selected rows from the Filing Queue without touching files on disk (`Del`). Cancels any in-flight AI request for removed rows immediately.
- **Remove Missing (*N*)**: Appears automatically whenever one or more queued files no longer exist on disk; prunes all missing non-analyzing rows in one click.
- **Clear Queue**: Empties the entire Filing Queue (after cancelling any active analyses) without touching files on disk.
- **File *N* files** *(primary right-aligned button)*: Displays the exact count of `Ready` items across the queue and executes all of them as a single batch (sharing a `LastFilingBatchId` in History).

### Search & Status Filter Bar
- **Search Box (`Ctrl+F`)**: Filters the queue live (case-insensitive) across **Original Filename**, **Planned Filename**, **Planned Destination**, and **Current Folder**.
- **Status Dropdown**: Filters by `All statuses`, `Ready`, `Needs Decision`, `Deferred`, `Error`, or `Analyzing`.
- **Clear**: Resets both the text filter and status filter, and the right-hand summary always shows live totals (`X queued • Y ready • Z need decision`).

### Right-Hand File Decision Inspector
All text fields in the inspector (filenames, paths, errors, understanding summaries, candidate paths, and candidate reasons) use a selectable read-only style so you can highlight and copy text freely—even while background analysis updates stream in for other rows.

1. **File Header & Quick Open**:
   - Shows the original filename and current folder path.
   - **Open File** (`O`) launches the file in its default Windows application.
   - **Reveal in Explorer** (`E`) opens File Explorer with the file highlighted (`explorer.exe /select,"..."`).
2. **Error Banner** *(shown only when `AnalysisError` is present)*:
   - Displays the exact error or conflict reason, with one-click **Remove from Queue** and **Retry Analysis** buttons.
3. **Evidence & Understanding**:
   - Summarizes what the file is, key entities/topics, and which evidence channels contributed (e.g., `Filename: ... | Metadata: .pdf (148,220 bytes, modified 2026-11-18) | Content extracted (6,410 chars)`).
4. **1. Destination Ranking**:
   - Shows the current planned destination state and a card list of ranked destination candidates.
   - Each card displays its relative path, full folder path, confidence score badge (`%`), optional **`PROPOSED NEW FOLDER`** badge, concrete evidence explanation, and an action button (**Select**, **Selected**, **Accept New Folder**, or **Accepted**).
   - Below the cards:
     - **Browse Folder...** — pick any existing (or newly created via dialog) folder on disk.
     - **Enter New Path...** — type either an **absolute path** or a **subfolder path relative to the item's root folder**. If the folder does not exist yet, it is marked as an accepted new folder and created only when filed.
     - **Keep in Place** — keep the file in its current folder (`Ready (keep in place)`).
5. **2. Filename Choice *(Separate from Destination)***:
   - Changing a filename **never** resets or alters your chosen destination, and changing destinations (other than clicking **Keep in Place**, which resets to original name as a clean baseline) preserves your planned filename.
   - Click **Use** on any suggested filename card, type a custom name in the text box and press **`Enter`** (or click **Apply Name**), or click **Keep Original**.
   - Every filename change passes through `FilenameSanitizer`, which strips invalid Windows path characters, removes automatic audio/video technical suffixes (e.g. `1080p`, `x265`, `320kbps`), limits base length to 120 characters, and **always preserves the exact original extension**.
6. **Single-Item Footer Actions**:
   - **File This Item** (`Ctrl+Enter`), **Defer** / **Undefer** (`D`), **Reprocess**, and **Remove from Queue** (`Del`).

> **Concurrent Decision Protection**: You do not need to wait for an entire batch to finish analyzing before making decisions. If you manually choose a destination, rename a file, or defer an item while analysis or cohort consolidation is running, Autofiler II merges and preserves your manual choices.

### Batch Rename Dialog
Right-click one or more rows in the Filing Queue and choose **Batch Rename...** to open **Batch Rename Planned Filenames**:
- **Start from**: Apply rules either to each item's **Current planned filename** *(default, building on AI/local suggestions)* or **Original filename**.
- **Rule Pipeline** *(applied to the filename base, excluding extension)*:
  1. **Find** / **Replace with** (case-insensitive by default, or exact-case when **Match case for Find & Replace** is checked; leave **Replace with** blank to strip text).
  2. **Prefix** (inserted at the beginning).
  3. **Suffix** (appended immediately before the extension).
  4. **Automatic Sanitization & Extension Lock**: Cleans illegal characters and re-attaches the exact original extension.
- **Live Preview Table**: Shows `Changed` vs `Unchanged`, `Current Planned Name`, and `New Planned Name` for every selected row before you click **Apply *N* Rename(s)**.

### Cohort-Aware Folder Planning & Consolidation
When organizing a batch of files that share a `RootPath`—especially in a folder without pre-existing subfolders (such as a fresh `Downloads` directory of installers, documents, or media)—evaluating files one by one can lead to overly narrow, 1-file folder proposals. Autofiler II prevents folder fragmentation at three levels:

1. **Streaming Batch Context & Canonical Snapping**:
   - As each file in a batch is analyzed, Autofiler II supplies sibling filenames/summaries from the same root folder plus any pending or user-anchored new folders already in the queue.
   - Near-duplicate folder spellings (e.g., `Code Editors & IDEs`, `Code Editors and IDEs`, `Code Editor IDE`, or `.NET SDKs` vs `Dotnet SDK`) are canonically normalized and snapped to the established folder path automatically.
2. **Automatic Post-Batch Consolidation**:
   - Whenever a multi-file scan, drop, Explorer command, or reprocess batch finishes with 2+ pending proposed folders in the same root (and the profile's **New folder grouping** is `Consolidated groups` or `Balanced cohorts`), Autofiler II runs a cohort consolidation pass across those items.
   - Related items receive a shared `#1` group folder (for example, `Version Control` or `Runtimes & SDKs`) while keeping narrower per-topic or broader alternatives in `#2`/`#3` and leaving planned filenames untouched.
3. **On-Demand Manual Consolidation ("Whole & Partial Wholes")**:
   - **Whole Queue / Root**: With 0 or 1 row selected, click **Consolidate Folders** in the toolbar (or right-click a row and choose **Consolidate Proposed Folders in Root**) to aggressively merge pending non-manual proposed folders sharing a root folder.
   - **Selected Subset ("Partial Whole")**: Select 2 or more specific rows and click **Consolidate Folders** (or right-click → **Consolidate Proposed Folders (*N*)**) to consolidate just those selected items into shared group folders. If an item in your explicit multi-selection had a previously accepted proposed folder whose top path changes during consolidation, Autofiler II resets its acceptance flag to `Needs Decision` so you can verify the newly merged folder name before filing.

---

## Tab 2 — Monitored Folders

The **Monitored Folders** tab manages folders watched continuously across launches using Windows `FileSystemWatcher`.

### Understanding the Three Independent Depth Concepts

Autofiler II strictly separates **where files are picked up** from **where files can be filed**:

| Setting | Configured Where | What It Controls |
| :--- | :--- | :--- |
| **Monitoring Depth** | Monitored Folder (`Root only`, `Up to X levels deep`, `Entire folder tree`) | How deep under the monitored root Autofiler II watches for **newly arriving** files. Setting `Root only` on `Downloads` watches new files dropped at the top level without reacting to files inside organized subfolders. |
| **Scan Depth** | `Open Folder`, `Monitor Folder` setup, or `Run Manual Scan...` | How deep an **immediate scan of existing files** searches. Running a manual scan at `Entire folder tree` never alters the folder's saved `Monitoring Depth`. |
| **Destination Discovery** | Profile (`Allow deeper subfolders as destinations`) | Which existing subfolders under the root can be suggested as **filing destinations**. Even when Scan Depth and Monitoring Depth are `Root only`, deeper subfolders (e.g., `Taxes\2026\Federal`) are still discovered as candidate destinations when enabled by the profile. |

### Copy Stability, Self-Move Suppression & Deletion Tracking
- **Copy Stability (`WaitForFileReadyAsync`)**: When a large download or file copy arrives, Autofiler II debounces rapid filesystem events and waits until the file's byte length stabilizes and an exclusive read handle (`FileShare.None`) succeeds before analyzing or auto-filing it.
- **Self-Move Suppression (`SelfMoveTracker`)**: Every approved filing, auto-filing, history correction, and undo registers its destination path for 15 seconds so moving or restoring a file inside an active monitored tree never re-queues completed work as a "new arrival."
- **External Deletion & Rename Tracking**: If a queued monitored file is deleted, moved away, or renamed outside Autofiler II, its stale queue entry is cancelled and removed automatically (and if renamed in place within monitoring depth, the renamed path is analyzed fresh).

### Managing Monitored Folders
- **Toolbar**:
  - **+ Monitor Folder...** — configure a new watched root folder.
  - **Pause / Resume** — pause or resume the selected folder.
  - **Pause All** / **Resume All** — pause or resume all watched folders at once (also available from the system tray icon).
  - **Run Manual Scan...** — scan existing files in the selected monitored folder at any one-time scan depth; all discovered files go to the **Filing Queue** for review.
  - **Remove** — stop watching the selected folder and remove it from the monitored list (queued items, history, and files on disk remain untouched).
- **Inline Edit Card**: Select any row in the Monitored Folders grid to change its **Profile**, customize per-folder rules/prompts via **Customize Rules & Prompts...** / **Reset Overrides** (displayed as `<Profile> (Custom: N)` in the **Profile** column without creating a new saved profile), adjust **Monitoring Depth**, or configure **Auto-file** settings and click **Save Folder Settings**.

### Opt-In Monitored Folder Auto-Filing

By default, every monitored folder uses **`Queue for review`** mode. You can opt in per folder to **`Auto-file newly arriving files`** (displayed in the **Filing Mode** column as `Auto-file (≥75%, rename)` or `Auto-file (≥75%, keep name)`).

#### Eight-Point Auto-Filing Safety Gate
A monitored file is auto-filed **only** when **every single condition** below is satisfied:
1. **Opt-in enabled**: `AutoFileEnabled` is checked on that specific monitored folder, and the folder is `Running` (not paused).
2. **Newly arriving file only**: Triggered by a live filesystem arrival event. Existing files queued via *Review existing files* during setup, **Run Manual Scan...**, **Open Folder...**, drag-and-drop, or File Explorer **always** go to the Filing Queue for human review.
3. **Clean analysis**: File analysis completed with no `AnalysisError`.
4. **Existing destination folder only**: The `#1` ranked candidate is an **existing folder already present on disk** (`!IsProposedNewFolder` and `Directory.Exists`). **Proposed new folders are never auto-created by auto-filing.**
5. **Meets per-folder confidence threshold**: The `#1` candidate's score is at or above the folder's **Minimum confidence** slider (`50%–99%`, default **`75%`**).
6. **Meets clear-match margin**: The score gap between `#1` and the `#2` existing folder candidate is at least the profile's `ClearMatchMinMargin` (default **`12%`**), preventing auto-moves when two folders are nearly tied.
7. **Filename preference honored**: Uses the top sanitized filename suggestion if **Rename with top suggestion** is checked (and `SuggestFilenames` is enabled on the profile); otherwise preserves `OriginalFileName`.
8. **No destination filename conflict**: No file already exists at the target path. If occupied, neither file is overwritten—the arriving file stays in place and appears in the **Filing Queue** with an `Error` status banner (`Auto-file skipped — a file already exists at ...`) that clears automatically as soon as you rename it or pick another destination.

When an item is auto-filed:
- It is recorded in **History & Undo** with action **`Auto-filed`** (and confidence percentage in its move note).
- Single or batch **Undo** restores auto-filed files cleanly without re-triggering auto-filing.
- If **Show Windows tray notifications when monitored folders auto-file arriving files** is enabled, clicking the toast opens **History & Undo** directly.

---

## Tab 3 — History & Undo

Every completed filing operation creates or updates a `HistoryEntry` shown in the **History & Undo** master-detail view.

### Recorded History Actions

| Last Action | Meaning |
| :--- | :--- |
| **`Filed`** | Moved and/or renamed from the Filing Queue upon explicit user approval. |
| **`Auto-filed`** | Automatically moved (and optionally renamed) on arrival in an opt-in monitored folder. |
| **`Kept in place`** | Approved in the queue with `Keep in Place` (or already matched its exact current path/name). |
| **`Corrected`** | Subsequently moved to a different folder via **Move to Another Destination...** or re-filed after **Reprocess Selected**. |
| **`Undone`** | Restored to its previous path and filename via **Undo Selected...**. |

### History Toolbar & Detail Pane
- **Search (`Ctrl+F`)**: Filters history entries live by original filename, current filename, current folder, original folder, or action type.
- **Detail Pane** *(right side)*:
  - Displays original path, current path, **Open File**, and **Reveal in Explorer** buttons.
  - **Sequence of Moves**: Chronological chain of every `FromPath -> ToPath` transition, action type, and note.
  - **Alternative Destinations Considered**: Preserves the ranked destination candidates and confidence scores from when the file was analyzed.
- **Reprocess Selected**: Queues the selected history item(s) back into the **Filing Queue** at their current disk locations using the active profile. Files stay where they are until you approve a new plan; filing updates the same history record's move chain as `Corrected`.
- **Move to Another Destination...**: Opens `MoveDestinationDialog`, listing the entry's saved alternative destinations (with scores and reasons) alongside a folder browser/path box so you can relocate the file immediately.
- **Select Same Batch**: Selects every visible history item that was filed together in the same batch (`LastFilingBatchId`) as the primary selected row.
- **Undo Selected...**:
  - **Single item**: Opens `UndoPreviewDialog` showing current file path, exact restore filename and folder, and any blocking warning.
  - **Multiple items**: Opens `BatchUndoPreviewDialog` previewing `Status`, `File`, `Restore To`, and `Details` across all selected items.
  - **Undo Stack & Safety**: Uses a LIFO move stack across `Filed`, `Auto-filed`, and `Corrected` records (so multiple sequential moves can be undone step by step), recreates the restore parent folder if needed, registers the path in `SelfMoveTracker`, and refuses to overwrite if another file now occupies the restore path.
- **Remove from History (`Del`)**: Confirms and deletes the selected history database record(s) without touching any files on disk.

---

## Tab 4 — Profiles & Prompts

Profiles bundle file eligibility filters, exclusions, evidence switches, AI model selection, cohort grouping mode, and editable prompts into reusable configurations.

- **Left Sidebar (`Saved Profiles`)**:
  - Displays all profiles with an `(Active)` tag on the default profile used for one-time scans, drag-and-drop, File Explorer commands, and reprocessing.
  - **New Profile...**, **Duplicate Profile**, **Set as Active Profile**, and **Delete Profile** (with confirmation; prevents deleting the last remaining profile).
- **Right Editor (`Profile Settings & Rules`)**:
  - Configure **Profile name**, **Eligible file types** (10 presets + live editable extensions box), **AI Provider & Model** (with live multi-word filter & **Refresh**), **Exclude folders / patterns**, six evidence/destination checkboxes, **New folder grouping** (`Consolidated groups`, `Balanced cohorts`, `Individual per-file`), **Plain-language ranking instructions**, and the three **Task Prompts** backed by the **Prompt Library**.
  - Click **Activate Current** to immediately activate the current editor settings as `<Name>*` without overwriting the saved profile or creating a new one, or click **Save Profile** to persist changes to the profile itself.

*(See the dedicated **[Profiles, Prompt Library & AI Guide](PROFILES_AND_AI_GUIDE.md)** for full details on every setting, exclusion syntax, and AI/local scoring rule.)*

---

## Tab 5 — Settings, System Tray & Windows Integration

### AI Provider Credentials
- Configure per-provider API keys for **OpenAI**, **Google**, **Anthropic**, and **OpenRouter**.
- In **Standard Mode**, keys are encrypted via Windows DPAPI (`CurrentUser`), never written in plaintext, and can be cleared individually with **Clear**.
- In **Portable Mode**, keys are stored portably inside the local database (`data\autofiler.db`) so they travel seamlessly across PCs with zero friction *(anyone with read access to the portable folder can read stored keys)*.

### AI Destination Context
- Configure **Max discovered folders sent to AI** (`MaxCandidateFoldersForAi`, default `80`, range `10–5000`) or enable **Send all discovered subfolders (no limit)** (`UnlimitedCandidateFoldersForAi`) to control how many existing destination folders are included during per-file ranking and cohort folder consolidation (useful for large libraries with hundreds of subfolders).

### Windows File Explorer Integration
- **Register Explorer Command**: Creates `HKCU\Software\Classes\*\shell\AutofilerII` (`Organize with Autofiler II`) with the Autofiler II icon and `MultiSelectModel = Player` so right-clicking multiple files in Explorer sends them as a single batch to Autofiler II.
- **Unregister**: Cleanly removes the registry key tree.

### System Tray, Startup & Notifications
- **Keep Autofiler II running quietly in the Windows system tray when the main window is closed** *(enabled by default)*: Closing the window hides it to the tray while background folder monitoring continues. Use **Exit Autofiler II** in the tray menu to quit completely.
- **Start Autofiler II automatically minimized to the system tray when Windows starts**: Registers `"<AutofilerII.exe>" --minimized` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (`AutofilerII`).
- **Show Windows tray notifications when monitored folders need a decision or hit an auto-file conflict** *(enabled by default)*: Alerts you when a newly arrived monitored file requires a decision, falls below the auto-file threshold, or hits a destination conflict. Clicking the notification opens the **Filing Queue** tab.
- **Show Windows tray notifications when monitored folders auto-file arriving files** *(enabled by default)*: Displays a concise confirmation (`"filename.pdf" -> Taxes (91% confidence). Click to view in History.`). Clicking the notification opens the **History & Undo** tab directly.

### Built-In Defaults
- Recover any deleted built-in profiles (8 defaults) or core Prompt Library templates (5 generic defaults) without affecting your custom profiles, custom Prompt Library templates, monitored folders, or history:
  - **Restore Default Profiles** — restores missing built-in profiles (inheriting the active profile's AI provider and model).
  - **Restore Core Prompt Templates** — restores missing generic Prompt Library templates.
  - **Restore Both** — restores missing built-in profiles and core Prompt Library templates together.
  - **Also reset existing built-in profiles or core templates back to factory defaults** *(unchecked by default)* — when checked, prompts for confirmation before resetting modified built-in items back to their factory rules/prompts (preserving each existing built-in profile's configured AI provider and model), then unchecks itself automatically after completion.

### Storage & Portable Mode
- Displays the active storage mode (**Portable** vs **Standard (per-user AppData)**), how it was activated (`portable.txt`, existing `data\autofiler.db`, `--portable`, `--data-dir`, or default `%LocalAppData%`), and the active `autofiler.db` path with an **Open Data Folder** button.
- Portable instances also show **`(Portable)`** in the window title and system tray tooltip, and preserve `--portable` / `--data-dir` arguments if **Start with Windows** or **Register Explorer Command** is enabled.

---

## Complete Keyboard Shortcuts Reference

Shortcuts that use single letters or `Delete` automatically pause whenever focus is inside an editable text box, password box, or editable model combo box so normal typing is never interrupted.

| Context | Shortcut | Action |
| :--- | :---: | :--- |
| **Filing Queue & History Tabs** | `Ctrl+F` | Focus and select all text in the tab's search box |
| **Filing Queue Tab** | `Ctrl+Enter` | File selected ready item (single) or all ready items in the current multi-selection |
| **Filing Queue Tab** | `1` / `NumPad 1` | Select the `#1` ranked destination candidate for the active inspector item |
| **Filing Queue Tab** | `2` / `NumPad 2` | Select the `#2` ranked destination candidate for the active inspector item |
| **Filing Queue Tab** | `3` / `NumPad 3` | Select the `#3` ranked destination candidate for the active inspector item |
| **Filing Queue Tab** | `D` | Toggle `Deferred` / `Undeferred` state on selected queue item(s) |
| **Filing Queue Tab** | `O` | Open the selected file in its default Windows application |
| **Filing Queue Tab** | `E` | Reveal the selected file (or distinct folders for multi-select) in File Explorer |
| **Filing Queue Tab** | `Delete` | Remove selected item(s) from the Filing Queue (files on disk untouched) |
| **Filing Queue Inspector** | `Enter` *(inside Planned Filename box)* | Apply the edited custom planned filename immediately |
| **History & Undo Tab** | `Delete` | Prompt and remove selected record(s) from History (files on disk untouched) |
