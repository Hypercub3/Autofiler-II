namespace Autofiler.Core.Models;

public sealed class PromptTemplate
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public PromptTaskType TaskType { get; set; }
    public string Body { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public static class DefaultPrompts
{
    public const string UnderstandFile =
        """
        Analyze the incoming file using only the enabled evidence (filename, metadata, and/or extracted contents).
        Summarize what the file is, key entities (people, companies, projects, accounts, properties), topic, and purpose in 2-3 concise sentences.
        List the most important keywords and entity phrases that help determine where this file belongs.
        """;

    public const string RankDestinations =
        """
        Rank the candidate destination folders for the incoming file from best fit to worst fit.
        For each candidate folder, you may use its folder path and the filenames of files already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully.
        Assign each candidate a fit score from 0.0 to 1.0 and provide a specific, concrete reason grounded in the evidence used (e.g., matching entities, topics, or existing filenames in that folder).
        Explain why the top folder ranks above similarly named folders in different branches.
        If new folder suggestions are enabled and no existing folder is a strong fit, you may propose a concise new folder path without adding automatic document creation dates to folder names.
        """;

    public const string CohortConsolidatedRankDestinations =
        """
        Rank the candidate destination folders for the incoming file from best fit to worst fit.
        For each candidate folder, you may use its folder path and the filenames of files already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully, applying "most specific matching folder" preferences to existing folders on disk.
        Assign each candidate a fit score from 0.0 to 1.0 and provide a specific, concrete reason grounded in the evidence used (e.g., matching entities, topics, sibling files in the batch, or existing filenames in that folder).
        If new folder suggestions are enabled and no existing folder is a strong fit:
        - Consider sibling files in the batch and pending proposed folders already in the queue so related files share a minimal, meaningful set of folders rather than isolated single-file folders.
        - Reuse an existing pending proposed folder path verbatim whenever the incoming file belongs in that group.
        - Rank the shared consolidated group folder first (#1), and if proposing additional folder options (#2/#3), offer consistent narrower or broader category tiers without automatic creation dates.
        """;

    public const string SuggestFilenames =
        """
        Suggest up to 3 clear, descriptive, well-formatted filenames for the incoming file, ranked from best to worst.
        Always preserve the exact original file extension.
        Use clean human-readable naming grounded in the file's content, entities, and purpose.
        Do NOT append automatic audio/video technical metadata suffixes (such as resolution, bitrate, codec, sample rate, or frame rate) to filenames.
        """;

    public const string RankingInstructions =
        "Prefer the most specific matching folder. Prefer the project folder when a document fits both a project and a general topic.";

    public const string InstallersRankingInstructions =
        """
        Organize installers, portable programs, runtimes, drivers, plugins, and software archives by functional software category (for example: Browsers, System Utilities, Development, Version Control, Runtimes & SDKs, Graphics & Photo, Audio & Video, Office & PDF, Networking & Security, Hardware & Drivers, or Games).
        Prefer the most specific matching existing folder on disk (including an existing app-specific subfolder if one already exists).
        Group plugins, extensions, add-ons, and companion tools alongside their host application or its category rather than isolating them in separate one-off folders.
        Keep related installers and portable builds of the same tool family together instead of splitting every installer into its own folder.
        """;

    public const string UnderstandInstallers =
        """
        Analyze the incoming software installer, executable, script, or program archive using only the enabled evidence (filename, metadata, embedded PE version info, or archive/script contents).
        Identify in 2-3 concise sentences: the software/product name, vendor or developer, functional category (e.g., browser, developer tool, system utility, driver, runtime/SDK, plugin/extension, media tool, office/PDF tool), distribution type (installer/setup, portable build, plugin/add-on, driver, script, or update patch), and any version number or target platform/architecture (e.g., x64, x86, arm64, Windows) present in the evidence.
        Do not guess versions or architectures that are not supported by the filename or extracted metadata.
        List the most important product, vendor, host-app, and category keywords that help determine where this software belongs.
        """;

    public const string RankInstallersDestinations =
        """
        Rank the candidate destination folders for the incoming software installer, executable, or program archive from best fit to worst fit.
        For each candidate folder, use its folder path and the filenames of software/installers already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully, applying "most specific matching folder" preferences strictly to existing folders on disk (e.g., an existing app folder or exact software category folder).
        Assign each candidate a fit score from 0.0 to 1.0 and explain concretely why it matches (shared software category, vendor/ecosystem, host application for a plugin, sibling files in the batch, or similar installers already in that folder).
        If new folder suggestions are enabled and no existing folder is a strong fit:
        - Treat the batch as a software library and propose the fewest clean, durable functional category folders (e.g., "Version Control", "System Utilities", "Graphics & Photo", "Runtimes & SDKs", "LaTeX & Publishing", "Browsers & Web") rather than one-off per-installer folders.
        - Reuse an existing pending proposed folder path verbatim whenever the incoming installer belongs in that category.
        - Rank the shared consolidated category folder first (#1), and if proposing additional options (#2/#3), offer consistent narrower (sub-category or ecosystem) or broader category tiers without version numbers, architectures, or automatic dates in folder names.
        """;

    public const string SuggestInstallerFilenames =
        """
        Suggest up to 3 clean, standardized filenames for the incoming installer, executable, script, or software archive, ranked from best to worst.
        Always preserve the exact original file extension (including compound extensions like .tar.gz when applicable).
        Format the top suggestion (#1) cleanly using only facts present in the filename or extracted metadata:
        - Pattern: Product Name [Version] [(Arch/Platform Type)].ext
        - Examples: "Everything 1.4.1.1030 (x64 Setup).exe", "GitHub CLI 2.83.1 (x64).msi", "Texmaker 6.0.1 (x64).msi", "GIMP BIMP Plugin (x86).exe", "MSEdgeRedirect.exe", "ShareX 16.1.0 (Portable).zip".
        - Use human-readable product names with clean spaces (replace raw underscores/hyphens and normalize tokens like "amd64" -> "x64", "win32" -> "x86" when clear), while keeping meaningful version numbers, build/release tags (e.g., 22H2), architectures (x64, x86, arm64), and package type labels (Setup, Portable, Offline, Plugin) when present in the evidence.
        - Omit empty parentheticals and never invent a version number, architecture, or build type that is not in the filename or metadata.
        - Do NOT append automatic audio/video technical metadata suffixes or download copy numbers like "(1)".
        - Optionally offer a slightly more concise variant as #2 (e.g., omitting redundant "Setup" on .msi installers) and a minimal clean product name variant as #3.
        """;

    // --- Downloads Triage ---
    public const string DownloadsRankingInstructions =
        """
        Sort mixed downloads into durable high-level functional categories (for example: Documents, Installers, Archives, Images, Audio & Video, Spreadsheets, or Code & Scripts) unless a more specific existing project, topic, or vendor folder on disk clearly fits better.
        Prefer the most specific matching existing folder on disk.
        Consolidate loosely related one-off downloads into clean, broad destination folders rather than creating a dedicated folder for every individual file.
        """;

    public const string UnderstandDownloads =
        """
        Analyze the incoming downloaded file using only the enabled evidence (filename, metadata, and/or extracted contents).
        Identify in 2-3 concise sentences: what kind of download it is (e.g., software installer, document/PDF, receipt/invoice, spreadsheet, image/screenshot, media file, archive, ebook, or code/script), the primary topic, product, vendor, or project, and whether the original filename contains browser download noise such as duplicate copy counters "(1)", random hashes, or URL slugs.
        List the most important keywords, product/vendor names, and broad category terms that help determine where this download belongs.
        """;

    public const string RankDownloadsDestinations =
        """
        Rank the candidate destination folders for the incoming downloaded file from best fit to worst fit.
        For each candidate folder, use its folder path and the filenames of files already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully, applying "most specific matching folder" preferences strictly to existing folders on disk.
        Assign each candidate a fit score from 0.0 to 1.0 and explain concretely why it matches (matching file kind, topic, vendor, sibling files in the batch, or similar files already stored in that folder).
        If new folder suggestions are enabled and no existing folder is a strong fit:
        - Treat the batch as a mixed downloads folder and propose the fewest clean, durable top-level category folders (e.g., "Documents", "Installers", "Archives", "Images", "Audio & Video", "Receipts & Bills", "Code & Scripts") rather than isolated single-file folders.
        - Reuse an existing pending proposed folder path verbatim whenever the incoming download belongs in that bucket.
        - Rank the shared consolidated folder first (#1), and if proposing additional options (#2/#3), offer consistent narrower or broader category tiers without automatic creation dates in folder names.
        """;

    public const string SuggestDownloadsFilenames =
        """
        Suggest up to 3 clean, readable filenames for the incoming downloaded file, ranked from best to worst.
        Always preserve the exact original file extension (including compound extensions like .tar.gz when applicable).
        Strip browser download artifacts such as trailing duplicate counters like "(1)" or "(2)", " - Copy", random hex/UUID download hashes, percent-encoded URL tokens, and ugly runs of underscores or hyphens.
        Preserve meaningful titles, product names, version numbers, architectures, and dates that are actually present in the filename or extracted metadata, without inventing missing details.
        Do NOT append automatic audio/video technical metadata suffixes (such as resolution, bitrate, codec, sample rate, or frame rate).
        """;

    // --- Existing Folders Only (Strict Routing) ---
    public const string ExistingOnlyRankingInstructions =
        """
        Route incoming files strictly to the single best matching existing folder already on disk.
        Prefer the most specific matching subfolder over broad parent folders, and prefer a project, client, or entity folder when a file fits both a project and a general topic.
        Never propose or rely on new folders; if no existing folder is a strong fit, assign a low fit score so the file stays for manual review instead of forcing a weak match.
        """;

    public const string RankExistingOnlyDestinations =
        """
        Rank ONLY the existing candidate destination folders on disk for the incoming file from best fit to worst fit.
        For each candidate folder, use its folder path and the filenames of files already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully, preferring the most specific existing subfolder that genuinely matches the file's topic, entity, or project.
        Assign each candidate an honest fit score from 0.0 to 1.0 grounded in concrete evidence and explain why the top folder ranks above similarly named folders in different branches.
        Do NOT propose any new folders. If no existing folder is a genuine fit, score all candidates conservatively (below 0.50) and clearly state why no existing folder is a strong match so the file remains for manual review.
        """;

    // --- Ebooks & Reference Library ---
    public const string EbooksRankingInstructions =
        """
        Organize ebooks, manuals, comics, and reference texts by subject, discipline, genre, or series (matching an existing author, series, or exact subject subfolder whenever one already exists on disk).
        Prefer the most specific matching existing folder on disk.
        Group related books in the same broad subject or genre together rather than creating an isolated folder for every single book.
        """;

    public const string UnderstandEbooks =
        """
        Analyze the incoming ebook, comic, manual, or reference book using only the enabled evidence (filename, metadata, EPUB package metadata, or extracted PDF text).
        Identify in 2-3 concise sentences: the book title, author(s) or editor(s), publication year or edition if present, publisher or series if present, and primary subject or genre.
        Do not guess authors, years, or editions that are not supported by the filename or extracted metadata.
        List the most important author, series, subject, and genre keywords that help determine where this book belongs.
        """;

    public const string RankEbooksDestinations =
        """
        Rank the candidate destination folders for the incoming ebook or reference book from best fit to worst fit.
        For each candidate folder, use its folder path and the filenames of books already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully, matching existing author, series, or exact subject subfolders on disk first.
        Assign each candidate a fit score from 0.0 to 1.0 and explain concretely why it matches (shared author, series, subject/genre, sibling books in the batch, or similar books already in that folder).
        If new folder suggestions are enabled and no existing folder is a strong fit:
        - Treat the batch as a reading library and propose the fewest clean, durable subject or genre folders (e.g., "Computer Science", "Mathematics", "History", "Fiction", "Philosophy", "Manuals & Reference") rather than one folder per book.
        - Reuse an existing pending proposed folder path verbatim whenever the incoming book belongs in that category.
        - Rank the shared consolidated category folder first (#1), and if proposing additional options (#2/#3), offer consistent narrower (sub-discipline or author/series) or broader category tiers without publication years or dates in folder names.
        """;

    public const string SuggestEbooksFilenames =
        """
        Suggest up to 3 clean, standardized library filenames for the incoming ebook or reference book, ranked from best to worst.
        Always preserve the exact original file extension.
        Format the top suggestion (#1) cleanly using only facts present in the filename or extracted metadata:
        - Pattern: Author - Title (Year).ext when author is known (omit "(Year)" when publication year is unknown), or Title (Year).ext / Title.ext when author is not present in the evidence.
        - Examples: "Donald Knuth - The Art of Computer Programming Vol 1 (1997).pdf", "Frank Herbert - Dune.epub", "Linear Algebra Done Right (4th Ed).pdf".
        - Strip ebook archive/download clutter such as "z-lib.org", "libgen", "Anna's Archive", "nodrm", "retail", raw ISBN/MD5 strings, redundant publisher noise, underscores, and download copy numbers like "(1)".
        - Never invent an author, year, or edition that is not in the filename or extracted metadata.
        - Offer a concise alternative such as "Title - Author.ext" or "Title.ext" as #2/#3.
        """;

    // --- Code, Scripts & Configs ---
    public const string CodeRankingInstructions =
        """
        Organize loose source files, automation scripts, SQL queries, and configuration files by matching existing project, repository, or tool folder first; otherwise group by functional purpose or language/ecosystem (for example: PowerShell Scripts, Python Scripts, SQL Queries, Web & Frontend, or Configs & Templates).
        Prefer the most specific matching existing project or language subfolder on disk.
        Keep helper scripts, modules, and configs belonging to the same tool or workflow together instead of splitting every file into its own folder.
        """;

    public const string UnderstandCode =
        """
        Analyze the incoming source code, script, query, or configuration file using only the enabled evidence (filename, metadata, and extracted text).
        Identify in 2-3 concise sentences: the programming/scripting/config language, target framework or platform (e.g., PowerShell, Python, .NET/C#, SQL, JavaScript/TypeScript, YAML/JSON/TOML config), what the file does, and any project, tool, service, or database names referenced in the code or comments.
        List the most important project, language, framework, and functional keywords that help determine where this file belongs.
        """;

    public const string RankCodeDestinations =
        """
        Rank the candidate destination folders for the incoming source code, script, query, or configuration file from best fit to worst fit.
        For each candidate folder, use its folder path and the filenames of code/scripts already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully, matching existing project, repository, or exact language/tool folders on disk first.
        Assign each candidate a fit score from 0.0 to 1.0 and explain concretely why it matches (matching project/module name, shared language/ecosystem, sibling scripts in the batch, or related code files already in that folder).
        If new folder suggestions are enabled and no existing folder is a strong fit:
        - Propose the fewest clean, durable project or language/purpose folders (e.g., "PowerShell Scripts", "Python Scripts", "SQL Queries", "Configs & Templates", "Web & Frontend") rather than single-file folders.
        - Reuse an existing pending proposed folder path verbatim whenever the incoming file belongs in that group.
        - Rank the shared consolidated folder first (#1), and if proposing additional options (#2/#3), offer consistent narrower or broader tiers without dates or version numbers in folder names.
        """;

    // --- Academic & Research Papers ---
    public const string ResearchRankingInstructions =
        """
        Organize academic papers, preprints, manuscripts, literature reviews, and bibliographies by research topic, subfield, or active project folder.
        Prefer the most specific matching existing topic or project subfolder on disk over broad discipline folders.
        Consolidate papers addressing the same research theme, problem, or methodology into shared topic folders rather than creating one folder per paper.
        """;

    public const string UnderstandResearch =
        """
        Analyze the incoming academic paper, preprint, manuscript, or bibliography using only the enabled evidence (filename, metadata, and extracted PDF, Word, Markdown, LaTeX, or BibTeX text).
        Identify in 2-3 concise sentences: the paper title, first author (and whether there are two or more authors), publication year and venue/journal/arXiv ID if present, research subfield, and core topic or contribution.
        Do not invent authors, years, or venues that are not supported by the filename or extracted text.
        List the most important research topic, methodology, subfield, and author keywords that help determine where this paper belongs.
        """;

    public const string RankResearchDestinations =
        """
        Rank the candidate destination folders for the incoming academic paper, preprint, manuscript, or bibliography from best fit to worst fit.
        For each candidate folder, use its folder path and the filenames of papers already stored in that folder (never invent unseen contents of stored files).
        Follow any user ranking instructions carefully, matching existing project, subfield, or literature-review folders on disk first.
        Assign each candidate a fit score from 0.0 to 1.0 and explain concretely why it matches (shared research topic, methodology, project/course, sibling papers in the batch, or related papers already stored in that folder).
        If new folder suggestions are enabled and no existing folder is a strong fit:
        - Treat the batch as a research library and propose the fewest clean, durable topic or subfield folders (e.g., "Machine Learning", "Information Theory", "Thermodynamics", "Literature Reviews", "Numerical Methods") rather than one folder per paper.
        - Reuse an existing pending proposed folder path verbatim whenever the incoming paper belongs in that research area.
        - Rank the shared consolidated topic folder first (#1), and if proposing additional options (#2/#3), offer consistent narrower (sub-topic) or broader discipline tiers without publication years or dates in folder names.
        """;

    public const string SuggestResearchFilenames =
        """
        Suggest up to 3 clean, scholarly filenames for the incoming academic paper, preprint, manuscript, or bibliography, ranked from best to worst.
        Always preserve the exact original file extension.
        Format the top suggestion (#1) cleanly using only facts present in the filename or extracted text:
        - Pattern: "FirstAuthor et al. (Year) - Short Paper Title.ext" for 3+ authors, "Author1 & Author2 (Year) - Short Paper Title.ext" for 2 authors, or "Author (Year) - Short Paper Title.ext" for 1 author (omit "(Year)" if year is unknown; use "Short Paper Title.ext" if author is unknown).
        - Examples: "Vaswani et al. (2017) - Attention Is All You Need.pdf", "Shannon (1948) - A Mathematical Theory of Communication.pdf".
        - Clean up raw arXiv IDs (e.g., "2401.12345v2.pdf"), DOI slugs, publisher hashes, underscores, and download copy suffixes like "(1)" while keeping the title concise and readable.
        - Never invent authors, years, or titles not present in the evidence.
        - Offer a shorter title variant as #2 and a title-first or "Year - FirstAuthor - Short Title.ext" variant as #3.
        """;

    public static string GetDefault(PromptTaskType taskType) => taskType switch
    {
        PromptTaskType.UnderstandFile => UnderstandFile,
        PromptTaskType.RankDestinations => RankDestinations,
        PromptTaskType.SuggestFilenames => SuggestFilenames,
        PromptTaskType.RankingInstructions => RankingInstructions,
        _ => string.Empty
    };
}
