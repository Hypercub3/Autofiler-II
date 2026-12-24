# Profiles, Prompt Library & AI Guide

This guide documents every setting in **Profiles & Prompts**, how file eligibility and wildcard exclusions work, how Autofiler II extracts evidence and protects stored folder privacy, how the **Prompt Library** manages reusable instructions, and how both cloud **AI Providers** and the offline **Local Evidence Engine** evaluate files.

---

## 1. Profiles Overview

A **Filing Profile** (`FilingProfile`) defines *which* files are eligible, *which* folders or files are excluded, *what* evidence is inspected, *how* destination folders and new-folder cohorts are proposed, and *which* AI provider/model and prompts drive the analysis.

### Built-In Seeded Profiles
On first launch (or upon upgrading an existing database), Autofiler II seeds **8 profiles** in `%LocalAppData%\AutofilerII\autofiler.db` (or `<AppDir>\data\autofiler.db` in Portable Mode):

| Profile Name | ID | Default File Types | Summary |
| :--- | :--- | :--- | :--- |
| **General Filing** *(Active)* | `default-general` | `All files` | Organizes all eligible files with content extraction, deeper destination discovery, consolidated new-folder proposals, and filename suggestions. |
| **Documents Only** | `default-documents` | `Documents` | Focuses exclusively on PDFs, Office documents, text, emails, and spreadsheets. |
| **Downloads Triage** | `default-downloads` | `All files` | Sorts mixed browser downloads into a few clean consolidated top-level buckets while stripping browser copy suffixes and messy URL/hash slugs. |
| **Existing Folders Only** | `default-existing-only` | `All files` | Strictly routes files into existing folders (`AllowNewFolderSuggestions = false`, `SuggestFilenames = false`)—ideal for curated folder trees and monitored auto-filing. |
| **Ebooks & Reference Library** | `default-ebooks` | `Ebooks` | Organizes ebooks, manuals, comics, and reference books into consolidated subject/genre folders with clean `Author - Title (Year).ext` naming. |
| **Code, Scripts & Configs** | `default-code-scripts` | `Code & Data` | Organizes loose code, scripts, SQL queries, and configs by project or language without renaming files (`SuggestFilenames = false`) while excluding repo/build folders (`node_modules`, `.git`, `bin`, `obj`, `dist`, `build`, `__pycache__`, `.venv`, `venv`, `.vs`, `.idea`). |
| **Academic & Research Papers** | `default-research-papers` | `Custom` (`.pdf`, `.docx`, `.doc`, `.md`, `.tex`, `.bib`, `.rtf`, `.txt`) | Organizes scholarly papers, preprints, manuscripts, and bibliographies by research topic/project with citation-style filenames (`FirstAuthor et al. (Year) - Short Paper Title.ext`). |
| **Installers & Programs** | `default-installers` | `Installers & Programs` | Organizes Windows installers, executables, portable archives, scripts, plugins, and packages into consolidated category folders with clean version- and architecture-preserving filenames. |

> Need to bring back a deleted built-in profile (or reset modified built-in profiles / core Prompt Library templates back to factory defaults)? Use the **Built-In Defaults** card in **Settings**—it never deletes custom profiles or custom Prompt Library templates.

### Where Profiles & Custom Overrides Are Used
- **Active Profile (with Optional Global Custom Overrides & "Activate Current")**: Marked `(Active)` in **Saved Profiles** and displayed in the window header bar. Click **Customize...** in the header bar—or click **Activate Current** in the **Profiles & Prompts** editor or `ProfileOverrideDialog`—to activate custom rules, exclusions, AI provider/model, thresholds, or prompts on top of a base profile without modifying it or creating a new profile. While custom overrides are active, every reference to the active profile displays the base profile name with a trailing asterisk (e.g., `General Filing*`, and `General Filing* (Active)` in **Saved Profiles**); click **Reset** or **Set as Active Profile** to return to the unmodified saved profile. Used by default for **Open Folder...**, **Drag-and-Drop**, **File Explorer (`Organize with Autofiler II`)** (unless the file lives inside a monitored folder), and **Reprocess Selected**.
- **Per-Monitored-Folder Profile & Custom Overrides**: Each monitored folder stores its own `ProfileId` plus an optional sparse `ProfileOverride`, allowing different folders (e.g., `Downloads` vs `Work Inbox` vs `Media Drop`) to customize any subset of file types, exclusions, AI models, grouping rules, thresholds, or prompts without creating extra saved profiles. Unchanged settings continue inheriting dynamically from the base profile.
- **One-Time Session & Manual Scan Overrides**: In **Open Folder...** and **Run Manual Scan...**, use the quick controls or click **Customize All Rules & Prompts...** / **Customize for This Scan...** to override any profile setting for that scan only without altering any saved profile or monitored folder configuration.
- **On-Demand Reprocessing**: In the Filing Queue context menu, **Reprocess ▶** lets you re-evaluate selected rows against the active profile, **Custom Rules & Prompts...** (one-off full overrides without creating a profile), or any other saved profile on the fly. The History context menu also includes **Reprocess with Custom Rules...**.

---

## 2. File Eligibility & Exclusion Rules

### Always-Excluded Files & System Directories
Regardless of preset, Autofiler II automatically skips temporary, hidden, lock, and database files so incomplete downloads or active Office locks are never queued:

- **Hidden or System files/folders**: Any file or directory with `FileAttributes.Hidden` or `FileAttributes.System`, plus `$RECYCLE.BIN` and `System Volume Information`.
- **Prefix exclusions**: Filenames starting with `~$` (Microsoft Office lock files) or `.` (dot-files and dot-directories such as `.git`).
- **Extension exclusions (`DefaultExcludedExtensions`)**:
  `.tmp`, `.temp`, `.part`, `.crdownload`, `.partial`, `.lnk`, `.ini`, `.db`, `.db-wal`, `.db-shm`

### Eligible File-Type Presets (`FileTypePreset`)

Choosing a preset in **Eligible file types** populates the extensions box for transparency. Editing the extensions text box automatically switches the preset to **Custom extensions**.

| Preset | Included Extensions |
| :--- | :--- |
| **All files** | Every extension not listed in the always-excluded system/temp list above. |
| **Documents** | `.pdf`, `.doc`, `.docx`, `.txt`, `.md`, `.rtf`, `.xls`, `.xlsx`, `.csv`, `.ppt`, `.pptx`, `.odt`, `.ods`, `.odp`, `.eml`, `.msg` |
| **Images** | `.jpg`, `.jpeg`, `.png`, `.gif`, `.bmp`, `.webp`, `.tif`, `.tiff`, `.heic`, `.heif`, `.svg`, `.ico`, `.raw`, `.cr2`, `.nef`, `.arw`, `.dng`, `.psd` |
| **Audio** | `.mp3`, `.wav`, `.flac`, `.aac`, `.m4a`, `.ogg`, `.opus`, `.wma`, `.aiff`, `.aif`, `.alac`, `.mid`, `.midi` |
| **Video** | `.mp4`, `.mkv`, `.mov`, `.avi`, `.wmv`, `.webm`, `.m4v`, `.mpg`, `.mpeg`, `.flv`, `.ts`, `.3gp` |
| **Archives** | `.zip`, `.7z`, `.rar`, `.tar`, `.gz`, `.tgz`, `.bz2`, `.xz`, `.iso` |
| **Code & Data** | `.cs`, `.py`, `.js`, `.ts`, `.jsx`, `.tsx`, `.java`, `.cpp`, `.c`, `.h`, `.go`, `.rs`, `.rb`, `.php`, `.html`, `.css`, `.json`, `.xml`, `.yaml`, `.yml`, `.toml`, `.sql`, `.sh`, `.ps1`, `.bat` |
| **Spreadsheets** | `.xls`, `.xlsx`, `.xlsm`, `.csv`, `.tsv`, `.ods`, `.numbers` |
| **Ebooks** | `.epub`, `.mobi`, `.azw`, `.azw3`, `.djvu`, `.cbz`, `.cbr`, `.pdf` |
| **Installers & Programs** | `.exe`, `.msi`, `.msix`, `.msixbundle`, `.appx`, `.appxbundle`, `.msp`, `.mst`, `.cab`, `.inf`, `.reg`, `.bat`, `.cmd`, `.ps1`, `.vbs`, `.ahk`, `.jar`, `.com`, `.scr`, `.iso`, `.img`, `.zip`, `.7z`, `.rar`, `.tar`, `.gz`, `.tgz`, `.xz`, `.vsix`, `.whl`, `.apk`, `.xapk`, `.dmg`, `.pkg`, `.deb`, `.rpm`, `.appimage` |
| **Custom extensions** | User-defined list separated by commas, semicolons, spaces, or newlines (leading `.` optional, e.g., `pdf, mp4, epub`). |

### Exclude Folders / Patterns (`ExcludedFoldersAndPatterns`)

Enter comma- or semicolon-separated folder names, relative paths, or wildcards (`*` matches any sequence of characters; `?` matches any single character; matching is case-insensitive). Exclusions are honored across **scanning**, **background monitoring**, and **destination folder discovery**:

- **Segment / Filename pattern** *(no `/` or `\`)*:
  - Matches any folder segment anywhere under the root (e.g., `Archive`, `node_modules`, `temp*`) and skips both files inside it and the folder itself as a destination candidate.
  - Also matches individual filenames (e.g., `*.bak`, `draft_*`, `*_old.*`).
- **Relative path pattern** *(contains `/` or `\`)*:
  - Matches against the path relative to the root folder (and any nested children underneath it), such as `Projects/Archive` or `2024/*`.

---

## 3. Evidence Extraction & Privacy Model

### Incoming File Evidence
Controlled per profile by three independent toggles:

1. **Use filenames in destination ranking** (`UseFilenamesInRanking`, default `true`):
   - When unchecked, the incoming file's base name is withheld from destination ranking prompts (only its file extension is shown) so misleading or generic filenames like `scan0042.pdf` do not bias folder selection when content is available.
2. **Use file metadata in destination ranking** (`UseMetadataInRanking`, default `true`):
   - Includes file extension, byte size, and last-modified date (`yyyy-MM-dd`).
3. **Analyze incoming file contents** (`AnalyzeFileContents`, default `true`):
   - Opens files safely with shared read access (`FileShare.ReadWrite`) and extracts normalized text up to **12,000 characters** locally (sending up to the first **4,000 characters** in cloud AI prompts):
     - **PDF (`.pdf`)**: Page-by-page text extraction via `PdfPig` (`UglyToad.PdfPig`).
     - **Word (`.docx`)**: XML text nodes from `word/document.xml`.
     - **Excel (`.xlsx`)**: Shared string table values from `xl/sharedStrings.xml`.
     - **PowerPoint (`.pptx`)**: Slide text nodes across `ppt/slides/slide*.xml`.
     - **EPUB (`.epub`)**: OPF package metadata (`Title`, `Author`, `Subject`, `Publisher`, `Date`, `Language`, `Description`) via `META-INF/container.xml` and `.opf`.
     - **HTML (`.html`, `.htm`) & RTF (`.rtf`)**: Tag/control-word stripped plain text (reads up to 64 KB prefix).
     - **Plain-Text, LaTeX/BibTeX, Scripts, Email & Source Code**: `.txt`, `.md`, `.markdown`, `.csv`, `.tsv`, `.json`, `.xml`, `.yaml`, `.yml`, `.toml`, `.log`, `.ini`, `.cfg`, `.conf`, `.css`, `.eml`, `.tex`, `.bib`, `.cs`, `.py`, `.js`, `.ts`, `.jsx`, `.tsx`, `.java`, `.cpp`, `.c`, `.h`, `.go`, `.rs`, `.rb`, `.php`, `.sql`, `.ps1`, `.bat`, `.cmd`, `.sh`, `.vbs`, `.ahk`, `.reg`, `.inf`.
     - **Windows Executables (`.exe`, `.com`, `.scr`, `.dll`)**: Embedded PE version metadata via `FileVersionInfo` (`Product Name`, `File Description`, `Company`, `Product Version`, `File Version`, `Original Filename`, `Internal Name`, `Comments`, `Copyright`) without executing the file.
     - **ZIP-Based Packages & Portable Archives (`.zip`, `.vsix`, `.msix`, `.appx`, `.jar`, `.whl`, `.apk`, `.xapk`)**: Central-directory listing of up to 40 entry paths without decompressing archive contents.
   - Other binary/media formats without an embedded extractor (such as `.mp4`, `.jpg`, or `.7z`) gracefully report `No text content found` and rank using filename, metadata, and sibling cohort context.

### Candidate Destination Folder Inspection Boundary
When discovering existing subfolders under a root folder (`DestinationScanner.DiscoverDestinationFolders`):
- Autofiler II inspects **only**:
  1. Each candidate subfolder's relative path, and
  2. Up to **60 stored filenames** inside each folder (excluding hidden/lock files; up to 80 folders / 20 stored filenames per folder are included in cloud prompts).
- **Autofiler II never opens or reads the contents of files already stored in candidate destination folders.**

---

## 4. Destination Rules, Cohort Grouping & Filename Sanitization

### Subfolder Eligibility & New Folder Grouping
- **Allow deeper subfolders as destinations** (`AllowDeeperSubfoldersAsDestinations`, default `true`):
  - When checked, all non-excluded subfolders at depth `≥ 1` under the root are eligible destinations.
  - When unchecked, only immediate top-level subfolders (depth `1`) under the root are considered.
- **Allow suggesting new folders** (`AllowNewFolderSuggestions`, default `true`):
  - Permits proposing a clean new relative folder path when no existing folder on disk is a strong fit.
  - Proposed new folders **never** include automatic document creation dates (`YYYY-MM-DD`, `YYYY-MM`, `MM-DD-YYYY` are stripped by `FilenameSanitizer.SanitizeProposedRelativeFolder`) and **always** require explicit user approval before creation.
- **New folder grouping** (`NewFolderGroupingMode`):

| Mode | Behavior | Best For |
| :--- | :--- | :--- |
| **Consolidated groups** *(default)* | Treats files sharing a root folder as a single collection and designs the **fewest meaningful category folders** (e.g., grouping Git, GitHub Desktop, and Sourcetree into `Version Control`). Runs both streaming pending-folder reuse and post-batch cohort consolidation. | Cleaning `Downloads`, desktop dumps, installer collections, or mixed unorganized folders. |
| **Balanced cohorts** | Rolls isolated 1-file proposals into shared category folders while allowing dedicated narrower folders whenever **2 or more files** in the batch share a specific product, project, or subtopic. | Project archives or document inboxes with a mix of recurring multi-file clients and one-off items. |
| **Individual per-file** | Disables batch sibling context, canonical pending-folder snapping, and automatic post-batch cohort consolidation so each file is evaluated strictly in isolation. | Single-document workflows where every unmatched item intentionally warrants its own distinct folder. |

### Filename Suggestions & Sanitization
When **Suggest filenames** (`SuggestFilenames`, default `true`) is enabled:
- Up to **3 ranked filename candidates** are generated per file, and `#1` is pre-filled into `PlannedFileName` (while keeping `OriginalFileName` visible and restorable in one click).
- Every suggested, custom, or batch-renamed filename passes through `FilenameSanitizer.SanitizeSuggestedFileName`:
  - **Exact extension lock**: Always preserves the original file's exact extension (`Path.GetExtension(originalFileName)`), even if an AI model omits or alters the extension.
  - **Strips automatic A/V technical suffixes**: Automatically removes resolution, framerate, codec, bitrate, sample-rate, and channel tags (`2160p`, `1440p`, `1080p`, `720p`, `480p`, `4k`, `8k`, `uhd`, `hdr`, `hdr10`, `60fps`, `30fps`, `24fps`, `120fps`, `h264`, `h265`, `x264`, `x265`, `hevc`, `av1`, `aac`, `mp3`, `flac`, `wav`, `opus`, `ac3`, `dts`, `320kbps`, `256kbps`, `192kbps`, `128kbps`, `24bit`, `16bit`, `44.1khz`, `48khz`, `96khz`, `stereo`, `mono`, `5.1`, `7.1`).
  - **Windows path safety**: Replaces invalid filename characters, collapses whitespace, trims leading/trailing punctuation, and caps base length at **120 characters**.

---

## 5. Task Prompts & Reusable Prompt Library

Each profile stores **four** distinct editable instruction blocks, each backed by its own category in the **Prompt Library** (`PromptLibrary` SQLite table). Built-in specialized profiles store their tailored prompts inline on the profile itself (so deleting a profile leaves no leftover library entries behind; click **Save to Library...** on any prompt card if you want to save a reusable template):

| Editor Card | `PromptTaskType` | Built-In Seeded Library Template(s) | Purpose |
| :--- | :--- | :--- | :--- |
| **Plain-language ranking instructions** | `RankingInstructions` | `Standard Ranking Instructions` | High-level domain rules (e.g., *"Prefer the most specific matching folder. Prefer the project folder when a document fits both a project and a general topic."*). Also parsed directly by the offline `LocalEvidenceEngine` for `Prefer ...` / `Avoid ...` boosts! |
| **Understand the incoming file** | `UnderstandFile` | `Standard File Understanding` | Guides how the 2–3 sentence file summary, entities, and keywords are extracted. |
| **Rank destination folders** | `RankDestinations` | `Standard Destination Ranking`, `Cohort-Consolidated Destination Ranking` | Controls how candidate folders are scored (`0.0–1.0`), explained, and how new folders are proposed. |
| **Suggest filenames** | `SuggestFilenames` | `Clean Descriptive Filenames` | Controls naming style, formatting, and conciseness for up to 3 filename suggestions. |

### Prompt Library Controls (Per Card)
Every prompt card provides the same in-place template management bar:
- **Template Dropdown**: Lists all saved library entries for that specific `PromptTaskType`. Profiles remember which library template ID (`*LibraryPromptId`) is linked to each card.
- **Load**: Copies the selected library template's text into the profile's editor box and links it.
- **Update**: Writes your current editor text back into the selected library template in place.
- **Rename...**: Renames the selected library template without changing its ID or body.
- **Save to Library...**: Saves the editor text as a new named template (prompting for confirmation before overwriting if a template with the same name already exists in that category).
- **Delete**: Confirms and deletes the selected template from the library.
- **Restore default**: Resets the editor text back to the compiled-in `DefaultPrompts` baseline for that task.

> Remember to click **Save Profile** at the top of the Profile Editor after changing a profile's prompt text or settings so the profile itself persists your edits.

---

## 6. Cloud AI Providers vs. Local Evidence Engine

### Supported Cloud AI Providers

| Provider | API Endpoint(s) | Default Fallback Models | Notes |
| :--- | :--- | :--- | :--- |
| **OpenAI** | `GET /v1/models`<br>`POST /v1/chat/completions` (`api.openai.com`) | `gpt-4o-mini`, `gpt-4o`, `gpt-4.1-mini`, `gpt-4.1` | Uses `temperature: 0.2` and structured `response_format: { type: "json_object" }`. |
| **Google** *(Gemini)* | `GET /v1beta/models` *(paginated)*<br>`POST /v1beta/models/{model}:generateContent` | `gemini-2.5-flash`, `gemini-2.5-pro`, `gemini-2.0-flash` | Uses `system_instruction`, `temperature: 0.2`, and `responseMimeType: "application/json"`. |
| **Anthropic** | `GET /v1/models` *(paginated)*<br>`POST /v1/messages` (`anthropic-version: 2023-06-01`) | `claude-sonnet-4-20250514`, `claude-3-5-haiku-latest`, `claude-3-7-sonnet-latest` | Uses `temperature: 0.2` and automatic JSON object extraction if wrapped in markdown fences. |
| **OpenRouter** | `GET /api/v1/models`<br>`POST /api/v1/chat/completions` (`openrouter.ai`) | `openai/gpt-4o-mini`, `anthropic/claude-3.5-sonnet`, `google/gemini-2.5-flash` | Public model catalog can be browsed even before entering an OpenRouter API key. |

#### Live Model Search & Caching
- Opening or refreshing the **AI Model** combo box fetches and caches the provider's live catalog in memory for the session (invalidated automatically whenever you click **Refresh** or save/clear that provider's API key).
- Typing space-separated terms into the editable **AI Model** combo box filters the virtualized dropdown using case-insensitive **AND** matching (`ModelFilter`)—for example, typing `gemini 2.5 flash` matches any model ID containing all three tokens in any order.

### Offline Local Evidence Engine (`LocalEvidenceEngine`)
Whenever no API key is configured for the active profile's provider, Autofiler II runs its deterministic `LocalEvidenceEngine` locally with zero network traffic:

1. **Token & Bigram Extraction**:
   - Splits `camelCase`, punctuation, and whitespace; filters stop words; normalizes common English plurals (`taxes` → `tax`, `utilities` → `utility`, `repairs` → `repair`); and builds two-word phrase bigrams across enabled evidence sources (filename, metadata type tokens, and extracted document text).
2. **Branch-Aware Folder Scoring**:
   - Scores every path segment in a folder's relative path (`0.34` base weight on leaf folder name, `0.24` on ancestor branch segments—differentiating e.g. `House\Repairs` from `Auto\Repairs`).
   - Scores overlap with stored filenames inside each folder (`0.42` weight for multi-word phrase bigram hits, `0.18` weight for token hits).
   - Parses plain-language `Prefer <term>...` (`+0.28` boost) and `Avoid / Deprioritize / Not <term>...` (`-0.22` penalty) phrases directly from the profile's **Plain-language ranking instructions**.
   - Maps raw scores smoothly onto `[0.05, 0.98]` via $1 - e^{-1.65 \cdot \text{rawScore}}$, breaking ties in favor of deeper/more specific subfolder paths.
3. **Cohort Folder Reuse, Proposal & Set-Cover Consolidation**:
   - When the best existing folder scores below `0.36` and `AllowNewFolderSuggestions` is enabled, checks pending proposed folders in the queue (boosting user-anchored folders), checks tokens shared with batch siblings, or proposes a clean 1–2 word title-cased topic folder (filtering installer/platform noise words like `setup`, `win64`, `x64`, `portable`).
   - During post-batch or manual **Cohort Folder Consolidation**, runs a deterministic **greedy set-cover clustering** algorithm over shared document tokens (plus extension-family fallback during aggressive manual merges) to group related files under shared `#1` folders while preserving file-specific `#2` alternatives.
4. **Local Filename Generation**:
   - Generates up to 3 sanitized candidates combining primary content topics, `<TopFolder> - <CleanedName>`, and a cleaned underscore/hyphen-free version of the original filename.
