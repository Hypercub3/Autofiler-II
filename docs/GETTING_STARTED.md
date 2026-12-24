# Getting Started with Autofiler II

This guide walks you through installing or building **Autofiler II**, optionally connecting an AI provider, running your first one-time folder cleanup, and enabling continuous folder monitoring.

---

## 1. System Requirements

- **Operating System**: Windows 10 or Windows 11 (64-bit).
- **Runtime**:
  - **Self-contained release package** (`AutofilerII-vX.Y.Z-win-x64`): **No separate .NET runtime installation required.**
  - **Building from source**: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`net8.0-windows` with WPF and Windows Forms desktop workloads).
- **Administrator Privileges**: **Not required.** In standard mode, all data is stored under `%LocalAppData%\AutofilerII` with per-user Windows DPAPI key encryption. In **Portable Mode**, all data and portable API keys live right alongside `AutofilerII.exe` in `data\autofiler.db`. Optional File Explorer / Windows Startup integrations write exclusively to `HKEY_CURRENT_USER` (`HKCU`).

---

## 2. Launching the Application

### Option A — Portable Self-Contained Release (Recommended for USB / Synced Folders)
1. Extract `AutofilerII-v0.2.2-win-x64-portable.zip` to any folder, USB drive, or synced cloud folder.
2. Run `AutofilerII.exe`. Because `portable.txt` is included alongside the executable, Autofiler II automatically starts in **Portable Mode** (`Autofiler II (Portable)`) and stores its database—settings, profiles, Prompt Library, monitored folders, history, and portable API keys—in `data\autofiler.db` inside that folder.
   - *(Prefer standard per-user `%LocalAppData%` storage with Windows DPAPI key encryption? Extract `AutofilerII-v0.2.2-win-x64.zip` instead, or delete `portable.txt` before first launch.)*

### Option B — Repository Quick Launcher
From the repository root:
- Double-click **`Autofiler II.exe`** (native Windows `.exe` launcher with embedded app icon and no console window), **`Launch Autofiler II`** (`Launch Autofiler II.lnk`), or **`Launch Autofiler II.bat`**.
- If the Release binary (`src\Autofiler.App\bin\Release\net8.0-windows\AutofilerII.exe`) has not been compiled yet, the launcher automatically runs `dotnet build -c Release` (or falls back to a `release/` package if present) and starts the application, forwarding any CLI arguments or dropped file paths.

### Option C — Command Line (`.NET 8 SDK`)
```powershell
# Build the entire solution in Release mode
dotnet build AutofilerII.sln -c Release

# Launch the WPF application
dotnet run --project src/Autofiler.App/Autofiler.App.csproj -c Release
```

### Command-Line Arguments

`AutofilerII.exe` enforces a **single-instance** model per Windows user session. Launching it a second time forwards arguments over a local named pipe to the already-running instance.

| Argument | Description |
| :--- | :--- |
| *(no arguments)* | Opens the main Autofiler II window (or activates and restores the existing window if already running in the system tray). |
| `--minimized` | Starts Autofiler II quietly in the Windows system tray without opening the main window. Used automatically by **Start with Windows**. |
| `--organize <file1> [file2 ...]` | Queues one or more explicit file paths for immediate analysis and activates the **Filing Queue** tab. Works even if the file resides inside a paused monitored folder. |
| `--portable` | Runs in **Portable Mode**, storing `autofiler.db` (including portable API keys) in `<AppDir>\data\autofiler.db` alongside the executable, with an isolated single-instance mutex/pipe. |
| `--data-dir <folder>` | Runs in **Portable Mode** using a custom folder for `autofiler.db` (supports `--data-dir <path>` or `--data-dir=<path>`). |

> **Tip**: Any existing file path passed directly as a positional argument (e.g., dragging files onto `AutofilerII.exe`) is also queued automatically.

---

## 3. Optional AI Provider Setup (or Offline Mode)

Autofiler II works immediately with **zero configuration** using its built-in offline **Local Evidence Engine**. If you want richer semantic document understanding, cohort folder naming, and natural-language filename generation, you can configure an API key for one or more cloud AI providers:

1. Open the **Settings** tab.
2. Under **AI Provider Credentials**, paste an API key into **OpenAI**, **Google** (Gemini), **Anthropic**, or **OpenRouter** and click **Save**.
   - In standard mode, keys are encrypted locally with Windows DPAPI (`DataProtectionScope.CurrentUser`). In **Portable Mode**, keys are stored portably inside `data\autofiler.db` so they travel across PCs without re-entering *(protect the portable folder accordingly)*. Status shows `Configured` once saved.
3. Open the **Profiles & Prompts** tab:
   - Select your profile (default: **General Filing**, marked `(Active)`).
   - Choose your **AI Provider & Model**. Type inside the editable model box to filter live provider models (for example, `gemini flash` or `claude sonnet`), or click **Refresh** to reload the provider's model catalog.
   - Click **Save Profile**.

> If no API key is configured for the profile's selected provider, Autofiler II seamlessly falls back to the **Local Evidence Engine** without errors.

---

## 4. Your First One-Time Folder Cleanup

Suppose you have a cluttered folder (such as `Downloads` or `Documents\Inbox`) that already contains sub-folders like `Taxes`, `Receipts`, `Projects`, or `Manuals`—or even a flat folder with no sub-folders yet.

### Step 1: Scan the Folder (Planning Only)
1. Click **Open Folder...** in the top-right header bar.
2. Click **Browse...** and pick the root folder you want to organize.
3. Choose a **Profile** (e.g., **General Filing** or **Documents Only**) and optionally tweak session-only settings (**Eligible file types**, **Analyze incoming file contents**, **Allow deeper subfolders as destinations**, **Allow suggesting new folders**, **Suggest filenames**).
   - *One-time session tweaks never overwrite your saved profile.*
4. Choose a **Scan depth (for existing files)**:
   - **Root only** *(default)* — inspects loose files sitting directly in the selected root folder while still discovering existing subfolders underneath as candidate destinations.
   - **Up to X levels deep** — inspects files down to level *X*.
   - **Entire folder tree** — inspects eligible files across every subfolder.
5. Click **Scan folder**.

*(Alternative: You can also drag and drop files or folders directly from File Explorer onto the Autofiler II window!)*

### Step 2: Watch Live Analysis Stream In
- Discovered files appear immediately in the **Filing Queue** table as `Queued...` → `Analyzing...` while the bottom status bar tracks progress (`Analyzing (X/Y)...`).
- As each file finishes:
  - **Clear matches to existing folders** automatically become **`Ready`**.
  - **Uncertain matches** or **proposed new folders** become **`Needs Decision`** so nothing uncertain or newly created happens behind your back.
- If multiple files in the batch need new folders, Autofiler II automatically runs a **Cohort Folder Consolidation** pass at the end of the batch so related files converge on shared category folders rather than fragmented single-file folders.

### Step 3: Review & Refine in the Inspector
Click any row in the **Filing Queue** to inspect it in the right-hand pane:
- **Evidence & Understanding**: See a plain-language summary of what the file is and exactly which evidence sources (filename, metadata, extracted text length) were used.
- **1. Destination Ranking**:
  - Review ranked candidate folders, confidence percentages, `[PROPOSED NEW FOLDER]` badges, and concrete evidence explanations.
  - Click a candidate's **Select** / **Accept New Folder** button (or press `1`, `2`, or `3` on your keyboard), or click **Browse Folder...**, **Enter New Path...**, or **Keep in Place**.
- **2. Filename Choice** *(independent of destination)*:
  - Pick any suggested filename card, edit the planned name manually and press `Enter` (or click **Apply Name**), or click **Keep Original**.
  - File extensions are always preserved automatically.
- **Bulk Actions**: Select multiple rows (`Shift+Click` or `Ctrl+Click`) and right-click to open the bulk context menu—accept top destinations, accept or consolidate proposed new folders, batch-rename with live preview, or defer items for later.

### Step 4: Approve & File
- Look at the primary action button in the top-right of the Filing Queue toolbar (for example, **`File 8 files`**) to file every `Ready` item in one batch, or click **`File This Item`** (`Ctrl+Enter`) to file only your current selection.
- Accepted new folders are created on disk at this moment, files are moved/renamed safely without overwriting existing files, and every operation is logged to **History & Undo**.

---

## 5. Enabling Continuous Folder Monitoring

Once you are comfortable with one-time cleanup, you can watch folders continuously across app launches:

1. Click **Monitor Folder...** in the top header bar (or `+ Monitor Folder...` on the **Monitored Folders** tab).
2. Choose the folder, select an assigned **Profile**, and pick a **Monitoring depth** (`Root only` is ideal for `Downloads` or `Desktop` drop zones so organized subfolders underneath serve as destinations without triggering re-scans).
3. Decide whether to check **Review existing files** for an initial scan.
4. *(Optional)* Enable **Auto-file newly arriving files automatically** if you want high-confidence arrivals matching **existing** folders (default `≥ 75%` confidence) to be filed hands-free while uncertain items and proposed new folders continue to wait in the **Filing Queue**.
5. Click **Scan folder**.

By default, closing the main window keeps Autofiler II watching quietly in the Windows system tray. Enable **Register Explorer Command** and **Start Autofiler II automatically minimized to the system tray when Windows starts** in the **Settings** tab for an always-available background workflow.

---

## Next Steps

- Read the **[User Guide](USER_GUIDE.md)** for full details on every tab, dialog, cohort consolidation workflow, auto-filing safety rule, and keyboard shortcut.
- Read the **[Profiles, Prompt Library & AI Guide](PROFILES_AND_AI_GUIDE.md)** to customize rules, exclusions, and task prompts.
- Keep the **[Context Menu Reference](CONTEXT_MENU_REFERENCE.md)** handy for fast multi-select operations.
