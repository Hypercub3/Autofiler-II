# Troubleshooting & FAQ

This guide answers common questions and explains how to diagnose and resolve issues in **Autofiler II**.

---

## 1. Scanning & Folder Monitoring

### Why weren't some files in my folder added to the Filing Queue?
Check these four filters in order:
1. **Scan Depth / Monitoring Depth**:
   - By default, **Open Folder...** and **Monitor Folder...** use **`Root only`** depth (level `0`), which intentionally scans only loose files sitting directly in the root folder while leaving files already inside subfolders alone.
   - To include files inside subfolders, choose **`Up to X levels deep`** or **`Entire folder tree`**.
2. **Profile Eligible File Types**:
   - Check the active profile (or the monitored folder's assigned profile) under **Profiles & Prompts → Eligible file types**. For example, if set to **`Documents`**, `.mp4`, `.zip`, or `.jpg` files will be skipped. Switch to **`All files`** or add the extensions to **`Custom extensions`**.
3. **Excluded Folders / Patterns**:
   - Check **Exclude folders / patterns** in the profile editor for matching folder names or wildcards (such as `Archive`, `*.bak`, or `draft_*`).
4. **System, Hidden, Lock & Temp Safety Exclusions**:
   - Autofiler II always ignores hidden/system files, Microsoft Office lock files (`~$*`), dot-files (`.gitignore`, `.env`), shortcuts (`.lnk`), browser partial downloads (`.crdownload`, `.part`, `.tmp`), and SQLite files (`.db`).

### A large download arrived in a monitored folder—why didn't it queue immediately?
Autofiler II waits for active downloads and file copies to finish completely (`FolderMonitorService.WaitForFileReadyAsync`). Until the writer application closes its file lock and the byte size stops growing, Autofiler II holds back analysis so it never reads half-written PDFs or moves a file mid-download.

### Why did a file disappear from the Filing Queue on its own?
If a file inside an active monitored folder is **deleted, moved away, or renamed externally** in File Explorer or another app, `FolderMonitorService` detects the removal, cancels any in-flight analysis for the old path, and automatically removes the stale entry from the queue (re-analyzing the new path if it was renamed inside the monitored depth).

---

## 2. Queue Statuses, Proposed Folders & Conflicts

### Why is the **File** button disabled for my selected item?
An item can only be filed when its status is **`Ready`**. Check the item's status badge and **Planned Destination** column:
- **`Needs Decision` (`[Proposed new folder] ...`)**: Proposed new folders **never** auto-approve. Click **Accept New Folder** in the right-hand inspector (or right-click → **Accept Top Suggested Destination**, or **Accept Proposed New Folder(s)** when a proposed folder isn't `#1`) to transition it to **`Ready`**.
- **`Needs Decision` (`(Choose destination)`)**: Top existing folder candidates were either below the clear-match score (`58%`) or within `12%` of a competing folder. Pick a candidate card (`1` / `2` / `3`), right-click → **Accept Top Suggested Destination**, browse to a folder, or choose **Keep in Place**.
- **`Deferred`**: Undefer the item first (`D` or right-click → **Undefer**).
- **`Analyzing`**: Wait a moment for analysis to finish (or manually assign a destination—your choice will be preserved when analysis completes).
- **`Error`**: Inspect the red banner at the top of the right-hand inspector (see below).

### How do I resolve `File could not be found on disk.`?
The source file was deleted or moved outside Autofiler II (in a non-monitored session or while Autofiler II was closed).
- Click **Remove from Queue** inside the red inspector banner, **or**
- Click **Remove Missing (*N*)** in the Filing Queue toolbar (or right-click → **Remove Missing File(s)**) to prune every missing item at once.

### Too many narrow 1-file folders were proposed for a batch—how do I merge them?
1. Click **Consolidate Folders** in the Filing Queue toolbar (or select a specific subset of rows and right-click → **Consolidate Proposed Folders (*N*)**).
2. For future scans, open **Profiles & Prompts**, select your profile, ensure **New folder grouping** is set to **`Consolidated groups (fewest meaningful folders)`**, and click **Save Profile**.
   - *Tip*: You can also load the built-in **`Cohort-Consolidated Destination Ranking`** template in the **Rank destination folders** Prompt Library dropdown!

---

## 3. Monitored Folder Auto-Filing

### I enabled Auto-Filing on a monitored folder—why did a file still land in the Filing Queue?
Auto-filing intentionally falls back to the **Filing Queue** whenever **any** safety guard triggers:

| Situation | Queue Status Shown | Why Auto-Filing Skipped It |
| :--- | :--- | :--- |
| File was already in the folder during setup (*Review existing files*) or **Run Manual Scan...** | `Ready` or `Needs Decision` | Auto-filing applies **strictly to newly arriving files**, never bulk scans of pre-existing files. |
| Top candidate is a **`PROPOSED NEW FOLDER`** | `Needs Decision` | Auto-filing **only** files into folders that already exist on disk; it never auto-creates new directories. |
| Status says `Ready (68% — below 75% auto-file threshold)` | `Ready` | The match cleared the normal `58%` queue preselection threshold, so it is preselected and ready for 1-click filing, but fell below your folder's auto-file confidence slider (e.g., `75%`). Lower the folder's **Min confidence** slider on the **Monitored Folders** tab if desired. |
| Two existing folders scored very close together (e.g., `80%` vs `74%`) | `Needs Decision` | The gap between `#1` and `#2` (`6%`) is smaller than the profile's `12%` clear-match margin (`ClearMatchMinMargin`). |
| Red banner: `Auto-file skipped — a file already exists at ...` | `Error` | A file with the exact same target filename already exists in the destination folder. Neither file was overwritten; edit the **Planned Filename** (or choose another destination) in the inspector and click **File This Item**. |

### If I undo an auto-filed item, will the monitored folder immediately auto-file it again?
**No.** Undoing a single or batch history item registers the restored path in `SelfMoveTracker`, suppressing monitor arrival events for that path so the restored file remains safely in its original folder.

---

## 4. AI Providers & Content Extraction

### How can I tell whether Cloud AI or the Local Evidence Engine was used?
- Check **Profiles & Prompts** (next to the **Refresh** button) or **Settings → AI Provider Credentials**:
  - If the profile's selected provider shows **`API key configured`**, Autofiler II queries that cloud provider and model.
  - If it shows **`No API key (using local evidence engine)`**, Autofiler II uses the offline `LocalEvidenceEngine` (whose understanding summaries start with `"Analyzed <filename> (<ext>) using ..."`).

### What happens if an AI request times out or fails?
- Requests have a **60-second timeout**. If a network error, invalid API key (`401`), quota error (`429`), or model error occurs, the item displays `Analysis failed (<Provider>/<Model>): ...` in the red inspector banner.
- You can either:
  - Fix the key/model in **Settings** / **Profiles & Prompts** and click **Retry Analysis** (or **Reprocess Selected**),
  - Clear the API key in **Settings** and reprocess offline with the **Local Evidence Engine**, **or**
  - Manually assign a destination via **Browse Folder...**, **Enter New Path...**, or **Keep in Place**—manual decisions immediately clear the blocking analysis error so you can still file the item.

### Why did a scanned PDF show `No text content found`?
`PdfPig` extracts embedded digital text layers from PDFs. Image-only scanned PDFs without an OCR text layer contain no embedded text characters; Autofiler II still evaluates them using their filename, metadata, and sibling batch context (or you can run OCR on scanned PDFs beforehand).

---

## 5. Windows Integration, Tray & Data Management

### Where is `Organize with Autofiler II` on Windows 11 File Explorer?
Autofiler II registers a classic per-user shell verb under `HKCU\Software\Classes\*\shell\AutofilerII` (requiring no administrator rights or MSIX package signing).
- **Windows 10**: Appears directly on the primary right-click menu for any selected file(s).
- **Windows 11**: Click **Show more options** (or press **`Shift+F10`** on selected files) to open the full context menu containing **Organize with Autofiler II**.
- *Note*: If you move `AutofilerII.exe` to a new folder after registering, open **Settings → Windows File Explorer Integration** and click **Register Explorer Command** again (and re-toggle **Start with Windows** if enabled) so the registry paths point to the new executable location.

### Closing the window didn't quit Autofiler II—how do I exit completely?
By default, closing the main window minimizes Autofiler II to the Windows system tray so monitored folders stay active.
- To quit completely: Right-click the **Autofiler II** tray icon and click **Exit Autofiler II**.
- To make the window's `X` button exit instead of minimizing to tray: Uncheck **Keep Autofiler II running quietly in the Windows system tray when the main window is closed** in the **Settings** tab.

### How do I back up, move, or reset Autofiler II's database and settings?
All profiles, prompts, monitored folder configs, queue items, history records, credentials, and UI settings live in a single SQLite database (you can also view and open its exact folder from **Settings → Storage & Portable Mode**):
- **Standard Mode**: `%LocalAppData%\AutofilerII\autofiler.db`
- **Portable Mode**: `<AppDir>\data\autofiler.db` *(or `<custom-dir>\autofiler.db` when launched with `--data-dir`)*

*(alongside temporary SQLite WAL files `autofiler.db-wal` and `autofiler.db-shm` while running).*

1. **To back up or move a portable copy**: Exit Autofiler II completely from the system tray (**Exit Autofiler II**), then copy the portable folder (or `data\autofiler.db` alone). In **Portable Mode**, settings, profiles, history, and portable API keys travel across PCs automatically. *(In **Standard Mode**, DPAPI-encrypted API keys inside `Credentials` are bound to your Windows user account and must be re-entered on another PC.)*
2. **To convert an existing standard setup to Portable Mode**: Exit Autofiler II, create a `portable.txt` file and `data\` folder next to `AutofilerII.exe`, copy `%LocalAppData%\AutofilerII\autofiler.db` into `data\autofiler.db`, launch `AutofilerII.exe`, and re-save your API keys once in **Settings** so they are stored in portable format before moving to another PC.
3. **To factory-reset**: Exit Autofiler II completely, optionally click **Unregister** under File Explorer Integration and uncheck **Start with Windows** first, and delete `autofiler.db` (plus any `-wal`/`-shm` files). Launching Autofiler II again will create a fresh database with the default profiles and Prompt Library templates.
