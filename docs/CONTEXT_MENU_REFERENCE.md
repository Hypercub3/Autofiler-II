# Autofiler II — Context Menu Reference

This reference documents the exact behavior, visibility rules, enabling conditions, multi-selection semantics, and side effects of the context menus in **Autofiler II**, with primary focus on the **Filing Queue Context Menu** and companion sections for the **History**, **System Tray**, and **Windows File Explorer** context menus.

---

## Core Behavior & Safety Model

1. **Planning vs. Execution**: Every action in the Filing Queue context menu **except** **File This Item / File Selected (`Ctrl+Enter`)** is strictly a planning, inspection, or queue-management action. Files on disk are never moved, renamed, or deleted, and new folders are never created until you explicitly file ready items.
2. **Right-Click Selection Preservation**:
   - **Empty visible queue**: If no rows are currently visible (queue is empty or filtered to zero matches), the context menu does not open.
   - **Right-clicking an unselected row**: Clears the existing selection, selects the clicked row, focuses the queue grid, and opens the menu for that single item.
   - **Right-clicking a selected row**: Keeps the existing selection intact—including multi-item selections—so you can immediately apply bulk actions to all highlighted rows.
3. **Dynamic Menu State**: Every time the menu opens, Autofiler II recomputes item labels (including single vs. plural wording and exact item counts), visibility, tooltips, enabled states, and dynamic submenus based on the current selection and live filesystem checks.

---

## Filing Queue Context Menu

The sections below follow the exact top-to-bottom order and visual separator groups of the Filing Queue right-click menu.

### Quick Reference Summary

| Group | Menu Item | Shortcut | Dynamic Visibility | Touches Disk? |
| :--- | :--- | :---: | :--- | :---: |
| **1. Filing & Approval** | **File This Item** / **File *N* Selected** / **File *M* Ready of *N* Selected** | `Ctrl+Enter` | Always visible | **Yes** (moves/renames/creates folders) |
| | **Accept Top Suggested Destination** *(count)* | — | Shown only when ≥1 selected item can accept its top suggested destination | No |
| | **Accept Proposed New Folder(s)** *(count)* | — | Shown only when ≥1 selected item has a pending proposed new folder **and** the action differs from **Accept Top Suggested Destination** | No |
| | **Consolidate Proposed Folders** *(count)* | — | Shown only when ≥2 eligible proposed-folder items share a root folder | No |
| **2. Destination & Filename** | **Set Destination ▶** *(Browse, Enter New Path, Keep in Place, Common Suggested Folders)* | — | Always visible | No |
| | **Filename ▶** *(Use Top Suggested, Keep Original, Batch Rename...)* | — | Always visible | No |
| **3. Status & Reprocessing** | **Defer (D)** / **Defer *N* Selected** | `D` *(toggle)* | Hidden when 0 selected items are deferrable (if ≥1 selected) | No |
| | **Undefer (D)** / **Undefer *N* Selected** | `D` *(toggle)* | Shown only when ≥1 selected item is deferred | No |
| | **Reprocess ▶** *(Active Profile, Reset Decisions & Reprocess, Custom Rules & Prompts..., Other Profiles)* | — | Always visible | No |
| **4. File, Explorer & Clipboard** | **Open File (O)** | `O` | Shown only on single-item selection | Opens default app |
| | **Reveal in Explorer (E)** / **Reveal Folder(s) in Explorer** | `E` | Always visible | Opens Explorer |
| | **Open Planned Destination Folder(s)** | — | Shown only when ≥1 selected item has a planned destination folder that exists on disk | Opens Explorer |
| | **Copy File Path(s)** | — | Always visible | Copies to clipboard |
| **5. Selection & Queue Management** | **Select ▶** *(submenu)* | — | Always visible | No |
| | **Remove from Queue (Del)** | `Del` | Always visible | No |
| | **Remove Missing File(s)** *(count)* | — | Shown only when ≥1 queued item is missing on disk | No |

---

### 1. Filing & Approval

#### File This Item / File *N* Selected / File *M* Ready of *N* Selected (`Ctrl+Enter`)
- **Styling**: Bold (`SemiBold`) to highlight the primary execution action.
- **Dynamic Label**:
  - 1 item selected (or 0): `File This Item (Ctrl+Enter)`
  - Multi-select where all selected items are ready: `File <readyCount> Selected (Ctrl+Enter)`
  - Multi-select where only a subset is ready: `File <readyCount> Ready of <count> Selected (Ctrl+Enter)`
- **Enabled When**: At least one selected item is **Ready to File** (`IsReadyToFile == true`), which requires:
  - Not deferred (`!IsDeferred`),
  - Status is not `Analyzing`, `Error`, or `Filed`, and
  - Either `Keep in Place` is set, **or** a `PlannedDestinationFolder` is assigned and (if it is a proposed new folder) that proposed folder has been explicitly accepted.
- **Behavior**:
  - Executes filing only for the **ready** items in the current selection (non-ready items in a mixed selection are skipped).
  - Creates accepted new destination folders if needed, moves/renames files safely with conflict handling, records entries in History (grouped under a shared batch ID when filing multiple items), and removes successfully filed items from the queue.
  - If any item in a batch fails, a **Batch Filing Report** warning dialog summarizes `[OK]` and `[FAILED]` outcomes per file.

#### Accept Top Suggested Destination
- **Dynamic Visibility**: **Collapsed (hidden)** when 0 selected items are eligible (e.g., all selected items are already `Ready`).
- **Dynamic Label**:
  - Single selection: `Accept Top Suggested Destination`
  - Multi-selection: `Accept Top Suggested Destination (<eligibleCount>)`
- **Enabled When**: At least one selected item satisfies all of:
  - Not already ready to file (`!IsReadyToFile`),
  - Not deferred (`!IsDeferred`),
  - Status is not `Analyzing` or `Filed`, and
  - Has at least one ranked destination candidate (`DestinationCandidates.Count > 0`).
- **Behavior**:
  - Applies each eligible item's `#1` ranked destination candidate as its planned destination.
  - Marks the item as a manual selection (`IsManualDestinationSelection = true`), clears `Keep in Place`, clears any prior `AnalysisError`, and—if the top candidate is a proposed new folder or does not exist on disk yet—marks the proposed folder as accepted so the item transitions to `Ready`.

#### Accept Proposed New Folder(s)
- **Dynamic Visibility**: **Collapsed (hidden)** unless at least one selected item has a pending proposed new folder **and** accepting proposed new folders would not produce the exact same result as **Accept Top Suggested Destination** (for example, it is hidden when a single item's `#1` candidate is already that pending proposed new folder, and shown when `#1` is an existing folder or in a mixed multi-select).
- **Dynamic Label**:
  - 1 eligible item: `Accept Proposed New Folder`
  - Multiple eligible items: `Accept Proposed New Folders (<proposedCount>)`
- **Eligibility**: An item has a pending proposed new folder when it is not deferred, analyzing, or filed, and either:
  - A proposed new folder is already selected but not yet accepted, **or**
  - The item is not yet ready and has at least one candidate flagged as `IsProposedNewFolder`.
- **Behavior**:
  - Accepts the pending proposed new folder path (preferring the already-selected proposed path, otherwise the first proposed candidate), clears `Keep in Place` and `AnalysisError`, marks the item as manually selected and accepted, and recalculates status to `Ready`.
  - **Does not create the folder on disk**; folder creation happens only when you click **File**.

#### Consolidate Proposed Folders
- **Dynamic Visibility**: **Collapsed (hidden)** unless at least 2 eligible proposed-folder items share a root folder within the current scope.
- **Dynamic Label**:
  - Multi-selection (`≥2` rows selected): `Consolidate Proposed Folders (<eligibleCount>)` — consolidates across the selected rows ("partial whole").
  - Single selection (`1` row selected): `Consolidate Proposed Folders in Root (<eligibleCount>)` — consolidates across all pending non-manual proposed-folder items in that item's `RootPath`.
- **Eligibility**:
  - Excludes items that are `Deferred`, `Keep in Place`, `Analyzing`, `Filed`, or missing on disk.
  - For single-row root-wide consolidation, includes unaccepted non-manual items with pending proposed new folders.
  - For multi-row selection, includes selected items with proposed new folders (even if previously accepted) as well as uncertain items not yet locked to an existing folder on disk, grouped by `RootPath` (at least 2 eligible items in the same `RootPath`).
- **Behavior**:
  - Evaluates the target items as a cohesive group using their file understandings, existing folders on disk, and any user-anchored new folders in the queue to merge synonymous or overly granular per-file folder proposals into a smaller set of shared `#1` proposed folders (while preserving narrower/broader `#2`/`#3` alternatives and leaving `PlannedFileName` untouched).
  - If an item with a previously accepted proposed folder was explicitly included in a multi-select consolidation and its top proposed folder path changes, resets `IsProposedNewFolderAccepted` to `false` (`Needs Decision`) so the new merged folder name awaits explicit user approval before filing.
  - **Does not create folders or move files on disk**.

---

### 2. Destination & Filename

#### Set Destination ▶ *(Submenu)*
- **Dynamic Label**: `Set Destination` (single) or `Set Destination (<count> Selected)` (multi).
- **Enabled When**: At least 1 item is selected.
- **Submenu Contents**:
  1. **Browse Folder...**
     - Opens the Windows folder browser dialog (starting at the first selected item's root folder if it exists, otherwise its current folder).
     - Assigns the chosen folder to all selected items.
  2. **Enter New Path...**
     - Opens a text input dialog pre-filled with the first selected item's root path.
     - Accepts either an **absolute path** (applied identically to all selected items) or a **relative subfolder path** (resolved relative to each item's own `RootPath`, or `CurrentFolderPath` if `RootPath` is empty).
     - If the target folder does not exist on disk yet, it is marked as an accepted new folder and created only when filed.
  3. **Keep in Place** / **Keep *N* Selected in Place**
     - Marks all selected items with `IsKeepInPlace = true` and `IsManualDestinationSelection = true`, sets `PlannedDestinationFolder` to each item's `CurrentFolderPath`, resets `PlannedFileName` back to `OriginalFileName`, clears proposed-new-folder flags and `AnalysisError`, and recalculates status (`Ready (keep in place)` for non-deferred items).
  4. **Common Suggested Folders** *(below a separator; up to 8 entries)*
     - Aggregates destination candidates across all selected items using `FindCommonDestinationCandidates`.
     - Ranked by:
       1. Number of selected items that share the candidate (descending),
       2. Average confidence score across matching items (descending),
       3. Relative path alphabetically (case-insensitive).
     - **Label Format**:
       - Single selection: `<RelativePath>[ [New]] (<ScorePercent>%)`
       - Multi-selection: `<RelativePath>[ [New]] (<MatchCount>/<TotalSelected> files • <AvgScorePercent>%)`
     - Hovering any candidate displays its full normalized path in a tooltip.
     - If none of the selected items have destination candidates, displays a disabled `(No suggested folders available)` placeholder.
- **Effect on Selected Items**: Choosing any destination via Browse, Enter New Path, or a Common Suggested Folder sets `PlannedDestinationFolder`, clears `Keep in Place` and `AnalysisError`, marks `IsManualDestinationSelection = true`, marks new folders as accepted, and recalculates status (typically transitioning non-deferred items to `Ready`).

#### Filename ▶ *(Submenu)*
- **Dynamic Label**: `Filename` (single) or `Filename (<count> Selected)` (multi).
- **Enabled When**: At least 1 item is selected.
- **Submenu Contents**:
  1. **Use Top Suggested Filename(s)**
     - **Dynamic Label**: `Use Top Suggested Filename` (single) or `Use Top Suggested Filenames (<applicableCount>)` (multi).
     - **Enabled When**: At least one selected item has a top `FilenameCandidate` whose sanitized result differs from its current `PlannedFileName`.
     - **Behavior**: Applies each eligible item's `#1` filename candidate through `FilenameSanitizer.SanitizeSuggestedFileName`, which strips invalid filename characters and automatic audio/video technical suffixes (e.g., `1080p`, `x265`, `320kbps`), caps the base name at 120 characters, and **always preserves the exact original file extension**.
  2. **Keep Original Filename(s)**
     - **Dynamic Label**: `Keep Original Filename` (single) or `Keep Original Filenames (<count>)` (multi).
     - **Behavior**: Resets `PlannedFileName` to `OriginalFileName` for every selected item and recalculates status.
  3. **Batch Rename...**
     - **Dynamic Label**: `Batch Rename...` (single) or `Batch Rename <count> Selected...` (multi).
     - **Behavior**: Opens the **Batch Rename Planned Filenames** dialog (`BatchRenameDialog`) with live preview:
       - **Start from**: Choose whether rules operate on the **Current planned filename** *(default)* or the **Original filename**.
       - **Transformation Order** (applied to the base name, excluding extension):
         1. **Find** / **Replace with** (case-insensitive by default; enable **Match case for Find & Replace** for exact-case matching; leave **Replace with** empty to delete matches).
         2. **Prefix** (prepended to the start of the base name).
         3. **Suffix** (appended immediately before the file extension).
         4. **Sanitization & Extension Preservation**: Passes through `FilenameSanitizer.SanitizeSuggestedFileName`, guaranteeing the original extension is preserved and invalid characters are cleaned.
       - **Live Preview**: Displays `Status` (`Changed` / `Unchanged`), `Current Planned Name`, and `New Planned Name` for every selected item, along with a summary count.
       - **Apply**: The **Apply *N* Rename(s)** button is enabled only when at least one filename will actually change. Files on disk remain untouched until filed.

---

### 3. Status & Reprocessing

#### Defer (D) & Undefer (D)
- **Eligibility**: Items in `Analyzing` or `Filed` status cannot be deferred or undeferred.
- **Dynamic Visibility & Labels**:
  - **Defer**:
    - Single selection: `Defer (D)`
    - Multi-selection: `Defer <deferrableCount> Selected`
    - Visible when `count == 0` or `deferrableCount > 0`; collapsed (hidden) when all selected items are already deferred (or ineligible).
  - **Undefer**:
    - Single selection: `Undefer (D)`
    - Multi-selection: `Undefer <undeferrableCount> Selected`
    - Visible only when `undeferrableCount > 0`; collapsed (hidden) otherwise.
  - **Mixed multi-selection**: When your selection contains both deferred and non-deferred items, **both** `Defer <X> Selected` and `Undefer <Y> Selected` appear simultaneously so you can explicitly apply either state without accidentally toggling the rest.
- **Behavior**:
  - **Defer** sets `IsDeferred = true` (`Status = Deferred`, `IsReadyToFile = false`), preventing the item from being filed in single or batch filing operations.
  - **Undefer** sets `IsDeferred = false` and recalculates status (restoring `Ready`, `Needs Decision`, or `Error` based on the item's existing destination plan).
  - *Note on keyboard shortcut `D`*: Pressing `D` toggles the deferred state on each selected item (`SetDeferredBulk(..., toggle: true)`), whereas the context menu commands set the explicit target state.

#### Reprocess ▶ *(Submenu)*
- **Dynamic Label**: `Reprocess` (single) or `Reprocess (<count> Selected)` (multi).
- **Enabled When**: At least 1 item is selected.
- **Submenu Contents**:
  1. **Active Profile (*Name*)** *(bold; shown as `<Name>*` when custom active overrides are enabled)*
     - Re-extracts evidence and re-runs AI/local analysis for all selected items using the currently active profile (`preserveManualDestination: true`).
     - **Preserves**: Any manual destination selection (`IsManualDestinationSelection`), `Keep in Place` state, accepted proposed new folder flags, and any non-empty `PlannedFileName` (when filename suggestions are enabled by the profile).
     - **Refreshes**: Understanding summary, available evidence summary, destination candidate rankings/reasons, and filename candidate suggestions.
  2. **Reset Decisions & Reprocess** *(or `Reset Decisions & Reprocess (<count>)`)*
     - Re-runs analysis using the currently active profile with `preserveManualDestination: false`.
     - **Clears** manual destination selections, `Keep in Place`, and proposed-new-folder selection/acceptance flags, and replaces `PlannedFileName` with the top fresh filename suggestion (or `OriginalFileName` if none / disabled).
  3. **Custom Rules & Prompts...**
     - Opens `ProfileOverrideDialog` (auto-sized to fit all expanded prompt and threshold sections on screen, with an in-dialog **Base profile** dropdown and an **Activate Current** button to promote the current settings to the active `<BaseProfile>*` profile), letting you temporarily override any file-type filter, exclusions, AI provider/model, evidence toggles, grouping mode, thresholds, or prompts—and optionally clear manual decisions—for this reprocess without creating or modifying a saved profile.
  4. **Other Saved Profiles** *(below a separator; also includes the unmodified base profile when custom active overrides are active)*
     - Lists every other saved profile in the database (tooltip shows `AI Provider / Model`).
     - Updates each selected item's `ProfileId` to the chosen profile and re-analyzes it with `preserveManualDestination: true`.

---

### 4. File, Explorer & Clipboard Utilities

#### Open File (O)
- **Dynamic Visibility & Enabled State**:
  - Single item selected: visible as `Open File (O)` — enabled **only** if `File.Exists(item.CurrentFullPath)` is `true`.
  - Multiple items selected (or none): **collapsed (hidden)** to avoid accidentally launching many external apps at once.
- **Behavior**: Launches the file using its Windows default associated application (`UseShellExecute = true`).

#### Reveal in Explorer (E) / Reveal Folder(s) in Explorer
- **Dynamic Label & Enabled State**:
  - **Single item selected**: `Reveal in Explorer (E)` — enabled if the file exists **or** its parent folder (`CurrentFolderPath`) exists.
    - If the file exists on disk, launches `explorer.exe /select,"<CurrentFullPath>"` to highlight the file directly.
    - If the file is missing but its parent folder still exists, opens the parent folder in Explorer.
  - **Multiple items selected**:
    - Label: `Reveal Folder in Explorer (E)` (if all selected items share 1 existing current folder) or `Reveal Folders in Explorer (<uniqueCount>)`.
    - Enabled when at least 1 distinct current folder exists on disk.
    - Opens each distinct existing current folder in Explorer. If more than **3** separate Explorer windows would be opened, a confirmation prompt asks before proceeding.

#### Open Planned Destination Folder(s)
- **Dynamic Visibility**: **Collapsed (hidden)** when none of the selected items have a planned destination folder (or `CurrentFolderPath` when `Keep in Place` is active) that already exists on disk (e.g., proposed new folders not yet created).
- **Dynamic Label**:
  - 1 distinct existing planned destination folder: `Open Planned Destination Folder`
  - Multiple distinct existing planned destination folders: `Open Planned Destination Folders (<uniqueCount>)`
- **Behavior**: Opens each distinct existing planned destination folder in File Explorer (prompts for confirmation if more than **3** windows would open).

#### Copy File Path(s)
- **Dynamic Label**: `Copy File Path` (single) or `Copy <count> File Paths` (multi).
- **Enabled When**: At least 1 item is selected.
- **Behavior**: Copies the full path (`CurrentFullPath`) of each selected item to the Windows clipboard, separated by newlines (`\r\n`).

---

### 5. Selection & Queue Management

#### Select ▶ *(Submenu)*

All helpers in the **Select** submenu operate exclusively on the **currently visible** rows in the Queue grid (respecting any active search query or status filter). Each item displays its live match count `(N)` and is disabled when the count is `0`.

| Submenu Item | Selection Rule |
| :--- | :--- |
| **Select All Visible (*N*)** | Selects every row currently displayed in the queue table. |
| **All Ready (*N*)** | Selects visible items where `IsReadyToFile == true`. |
| **All Needs Decision (*N*)** | Selects visible items with `Status == NeedsDecision`. |
| **All Deferred (*N*)** | Selects visible items with `Status == Deferred`. |
| **All Errors (*N*)** | Selects visible items with `Status == Error`. |
| **Same Current Folder (*N*)** | Selects all visible items in the same normalized `CurrentFolderPath` (case-insensitive) as the primary selected row. Tooltip shows the matched folder path. |
| **Same Planned Destination (*N*)** | Selects all visible items sharing the same effective planned destination folder (using `CurrentFolderPath` for `Keep in Place` items) as the primary selected row. Disabled if the primary item has no planned destination. Tooltip shows the matched destination path. |

#### Remove from Queue (Del)
- **Dynamic Label**: `Remove from Queue (Del)` (single) or `Remove <count> Selected from Queue (Del)` (multi).
- **Enabled When**: At least 1 item is selected.
- **Behavior**: Removes the selected item(s) from the Filing Queue database. **Files on disk are completely untouched.**

#### Remove Missing File(s)
- **Dynamic Visibility**: Shown only when at least one item in the Filing Queue has a missing-file error or no longer exists on disk.
- **Dynamic Label**: `Remove Missing File (1)` or `Remove Missing Files (<count>)`.
- **Behavior**: Prunes all non-analyzing queue items whose source file no longer exists on disk. **Files on disk are completely untouched.**

---

## Why Is a Menu Item Disabled or Hidden?

| Menu Item | Why It May Be Disabled or Hidden |
| :--- | :--- |
| **File This Item / File Selected** *(disabled)* | Selected item(s) are `Deferred`, `Needs Decision`, `Error`, `Analyzing`, or have an unaccepted proposed new folder. |
| **Accept Top Suggested Destination** *(hidden)* | Selected item(s) are already `Ready`, `Deferred`, `Analyzing`, `Filed`, or have no ranked destination candidates. |
| **Accept Proposed New Folder(s)** *(hidden)* | None of the selected items have a pending (unaccepted) proposed new folder, **or** the action would produce the exact same update as **Accept Top Suggested Destination**. |
| **Consolidate Proposed Folders** *(hidden)* | Fewer than 2 eligible proposed-folder items share a `RootPath` in the current selection (or root folder). |
| **Filename ▶ Use Top Suggested Filename** *(disabled)* | Selected item(s) have no filename candidates or already use the top suggested filename. |
| **Defer** *(hidden)* | All selected items are already `Deferred` (or are `Analyzing` / `Filed`). |
| **Undefer** *(hidden)* | None of the selected items are `Deferred`. |
| **Open File (O)** *(hidden or disabled)* | Hidden on multi-select; disabled on single-select if the source file no longer exists on disk at `CurrentFullPath`. |
| **Reveal in Explorer (E)** *(disabled)* | Neither the file nor its current parent folder exists on disk. |
| **Open Planned Destination Folder** *(hidden)* | No destination is planned yet, or the planned destination folder does not exist on disk yet (e.g., a proposed new folder awaiting filing). |
| **Select ▶ Same Planned Destination** *(disabled)* | The primary selected row has no planned destination folder yet. |

---

## Related Filing Queue Keyboard Shortcuts

Keyboard shortcuts work when the **Filing Queue** tab is active and focus is **not** inside an editable text box or password box:

| Shortcut | Action |
| :---: | :--- |
| `Ctrl+Enter` | File the selected ready item(s) (equivalent to **File This Item / File Selected**). |
| `D` | Toggle deferred state for selected item(s). |
| `O` | Open the primary selected file in its default application. |
| `E` | Reveal the selected file (or distinct folders for multi-select) in File Explorer. |
| `Del` | Remove selected item(s) from the queue (files on disk untouched). |
| `1`, `2`, `3` *(top row or NumPad)* | Select the 1st, 2nd, or 3rd ranked destination candidate for the active inspector item. |
| `Ctrl+F` | Focus and select all text in the Queue (or History) search box. |

---

## Other Context Menus in Autofiler II

### History Tab Context Menu
Right-clicking a row in the **History & Undo** table provides:
- **Open File**: Opens the history entry's file at its `CurrentFullPath` in its default application.
- **Reveal in Explorer**: Highlights the file at `CurrentFullPath` in File Explorer (or opens its parent folder if missing).
- **Reprocess Selected**: Brings all selected history entries back into the Filing Queue for fresh analysis with the active profile (files remain in place until explicitly filed).
- **Reprocess with Custom Rules...**: Opens `ProfileOverrideDialog` so you can reprocess the selected history entries with one-off custom rules, AI model, or prompts without creating a new profile.
- **Move to Another Destination...**: Opens `MoveDestinationDialog` for the primary selected entry to move it to an alternative destination immediately.
- **Select Same Batch**: Highlights all visible history entries sharing the primary entry's `LastFilingBatchId`.
- **Undo Selected...**: Opens `UndoPreviewDialog` (single selection) or `BatchUndoPreviewDialog` (multi-selection) to preview and safely restore files back to their previous/original locations with overwrite checks.
- **Remove from History (Del)**: Confirms and deletes the selected history record(s) from the database without touching files on disk.

### System Tray Context Menu
Right-clicking the **Autofiler II** icon in the Windows system tray rebuilds dynamically on open:
- **Open Filing Queue** *(bold)*: Shows live queue and decision counts (e.g., `Open Filing Queue (4 queued, 2 need decision)`) and restores/focuses the main window.
- **Pause All Monitored Folders** / **Resume All Monitored Folders**: Shown dynamically whenever at least one monitored folder is running or paused, respectively.
- **Monitored Folders list**: Displays each configured root folder as `[Running] Pause "<folder>"` or `[Paused] Resume "<folder>"` (or `[Running • Auto]` / `[Paused • Auto]` when auto-filing is enabled, with full path and filing mode in the tooltip); clicking toggles that folder's monitoring state.
- **Exit Autofiler II**: Cleanly shuts down the application and stops background monitoring.

### Windows File Explorer Context Menu
When **File Explorer right-click command** is enabled in the **Settings** tab (`ExplorerContextMenuService`):
- **Menu Label**: `Organize with Autofiler II` (with the Autofiler II application icon).
- **Registry Scope**: `HKCU\Software\Classes\*\shell\AutofilerII` (per-user; no administrator elevation required).
- **Command Invoked**: `"<AutofilerII.exe>" --organize "%1"` with `MultiSelectModel = Player`.
- **Behavior**: Queues the right-clicked file(s) for immediate analysis and review—forwarding via single-instance IPC if Autofiler II is already running, and working even for files inside paused monitored folders.
