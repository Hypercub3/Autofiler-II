using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Autofiler.Core.Models;
using UglyToad.PdfPig;

namespace Autofiler.Core.Services;

public sealed class FileContentExtractor
{
    private const int MaxExtractedChars = 12000;
    private static readonly HashSet<string> PlainTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".toml",
        ".log", ".ini", ".cfg", ".conf", ".html", ".htm", ".css", ".eml", ".rtf",
        ".tex", ".bib",
        ".cs", ".py", ".js", ".ts", ".jsx", ".tsx", ".java", ".cpp", ".c", ".h",
        ".go", ".rs", ".rb", ".php", ".sql", ".ps1", ".bat", ".cmd", ".sh",
        ".vbs", ".ahk", ".reg", ".inf"
    };

    private static readonly HashSet<string> PeVersionExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".dll"
    };

    private static readonly HashSet<string> ZipPackageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".vsix", ".msix", ".appx", ".jar", ".whl", ".apk", ".xapk"
    };

    public FileEvidence Extract(string filePath, bool analyzeContents)
    {
        var fi = new FileInfo(filePath);
        var evidence = new FileEvidence
        {
            FullPath = filePath,
            FileName = fi.Name,
            Extension = fi.Extension.ToLowerInvariant(),
            ParentFolder = fi.DirectoryName ?? string.Empty,
            FileSizeBytes = fi.Exists ? fi.Length : 0,
            CreatedAt = fi.Exists ? fi.CreationTimeUtc : DateTimeOffset.UtcNow,
            ModifiedAt = fi.Exists ? fi.LastWriteTimeUtc : DateTimeOffset.UtcNow
        };

        if (!fi.Exists)
        {
            evidence.ContentExtractionAttempted = analyzeContents;
            evidence.ContentExtractionSucceeded = false;
            evidence.ContentReadError = "File no longer exists at its expected path.";
            return evidence;
        }

        if (!analyzeContents)
            return evidence;

        evidence.ContentExtractionAttempted = true;
        try
        {
            var text = ExtractByExtension(filePath, evidence.Extension);
            if (!string.IsNullOrWhiteSpace(text))
            {
                text = NormalizeWhitespace(text);
                if (text.Length > MaxExtractedChars)
                    text = text[..MaxExtractedChars];
                evidence.ExtractedText = text;
                evidence.ContentExtractionSucceeded = true;
            }
            else
            {
                evidence.ContentExtractionSucceeded = true;
                evidence.ExtractedText = string.Empty;
            }
        }
        catch (Exception ex)
        {
            evidence.ContentExtractionSucceeded = false;
            evidence.ContentReadError = $"Could not read file contents: {ex.Message}";
        }

        return evidence;
    }

    private static string ExtractByExtension(string filePath, string ext)
    {
        if (ext == ".pdf")
            return ExtractPdf(filePath);

        if (ext is ".docx" or ".xlsx" or ".pptx")
            return ExtractOpenXml(filePath, ext);

        if (ext == ".epub")
            return ExtractEpubMetadata(filePath);

        if (PlainTextExtensions.Contains(ext))
        {
            var raw = ReadTextPrefix(filePath, 65536);
            if (ext is ".html" or ".htm")
                raw = Regex.Replace(raw, "<[^>]+>", " ");
            else if (ext == ".rtf")
                raw = StripRtf(raw);
            return raw;
        }

        if (PeVersionExtensions.Contains(ext))
            return ExtractPeVersionInfo(filePath);

        if (ZipPackageExtensions.Contains(ext))
            return ExtractZipEntryListing(filePath);

        return string.Empty;
    }

    private static string ExtractPeVersionInfo(string filePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(filePath);
            var parts = new List<string>();

            static void AddField(List<string> list, string label, string? value)
            {
                var trimmed = value?.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed))
                    list.Add($"{label}: {trimmed}");
            }

            AddField(parts, "Product Name", info.ProductName);
            AddField(parts, "File Description", info.FileDescription);
            AddField(parts, "Company", info.CompanyName);
            AddField(parts, "Product Version", info.ProductVersion);
            if (!string.IsNullOrWhiteSpace(info.FileVersion) &&
                !string.Equals(info.FileVersion.Trim(), info.ProductVersion?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                AddField(parts, "File Version", info.FileVersion);
            }
            AddField(parts, "Original Filename", info.OriginalFilename);
            if (!string.IsNullOrWhiteSpace(info.InternalName) &&
                !string.Equals(info.InternalName.Trim(), info.OriginalFilename?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                AddField(parts, "Internal Name", info.InternalName);
            }
            AddField(parts, "Comments", info.Comments);
            AddField(parts, "Copyright", info.LegalCopyright);

            return parts.Count == 0 ? string.Empty : "Executable metadata: " + string.Join("; ", parts);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ExtractZipEntryListing(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
            var entries = archive.Entries
                .Select(e => e.FullName)
                .Where(n => !string.IsNullOrWhiteSpace(n) && !n.EndsWith('/'))
                .Take(40)
                .ToList();

            if (entries.Count == 0)
                return string.Empty;

            var suffix = archive.Entries.Count > entries.Count
                ? $" (+{archive.Entries.Count - entries.Count} more entries)"
                : string.Empty;
            return $"Archive contents ({archive.Entries.Count} entries): {string.Join(", ", entries)}{suffix}";
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadTextPrefix(string filePath, int maxBytes)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var len = (int)Math.Min(fs.Length, maxBytes);
        var buffer = new byte[len];
        var read = fs.Read(buffer, 0, len);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    private static string ExtractPdf(string filePath)
    {
        var sb = new StringBuilder();
        using var doc = PdfDocument.Open(filePath);
        foreach (var page in doc.GetPages())
        {
            sb.AppendLine(page.Text);
            if (sb.Length >= MaxExtractedChars)
                break;
        }
        return sb.ToString();
    }

    private static string ExtractOpenXml(string filePath, string ext)
    {
        var sb = new StringBuilder();
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read);

        IEnumerable<ZipArchiveEntry> entries = ext switch
        {
            ".docx" => archive.Entries.Where(e => e.FullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase)),
            ".xlsx" => archive.Entries.Where(e => e.FullName.Equals("xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase)),
            ".pptx" => archive.Entries.Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase)
                                                  && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)),
            _ => Enumerable.Empty<ZipArchiveEntry>()
        };

        foreach (var entry in entries)
        {
            using var stream = entry.Open();
            var xdoc = XDocument.Load(stream);
            foreach (var node in xdoc.Descendants().Where(n => n.Name.LocalName is "t" or "v"))
            {
                if (!string.IsNullOrWhiteSpace(node.Value))
                {
                    sb.Append(node.Value).Append(' ');
                    if (sb.Length >= MaxExtractedChars)
                        return sb.ToString();
                }
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string ExtractEpubMetadata(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read);

            // Locate OPF package path via META-INF/container.xml, or fall back to first .opf entry
            string? opfPath = null;
            var containerEntry = archive.Entries.FirstOrDefault(e =>
                e.FullName.Equals("META-INF/container.xml", StringComparison.OrdinalIgnoreCase));
            if (containerEntry is not null)
            {
                using var cStream = containerEntry.Open();
                var containerDoc = XDocument.Load(cStream);
                opfPath = containerDoc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName.Equals("rootfile", StringComparison.OrdinalIgnoreCase))
                    ?.Attribute("full-path")?.Value;
            }

            var opfEntry = !string.IsNullOrWhiteSpace(opfPath)
                ? archive.Entries.FirstOrDefault(e => e.FullName.Equals(opfPath, StringComparison.OrdinalIgnoreCase))
                : null;
            opfEntry ??= archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith(".opf", StringComparison.OrdinalIgnoreCase));

            if (opfEntry is null)
                return string.Empty;

            using var opfStream = opfEntry.Open();
            var opfDoc = XDocument.Load(opfStream);
            var metadata = opfDoc.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("metadata", StringComparison.OrdinalIgnoreCase));
            if (metadata is null)
                return string.Empty;

            var parts = new List<string>();
            void AddValues(string label, string localName)
            {
                var values = metadata.Descendants()
                    .Where(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))
                    .Select(e => Regex.Replace(e.Value ?? string.Empty, "<[^>]+>", " ").Trim())
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(5)
                    .ToList();
                if (values.Count > 0)
                    parts.Add($"{label}: {string.Join(", ", values)}");
            }

            AddValues("Title", "title");
            AddValues("Author", "creator");
            AddValues("Subject", "subject");
            AddValues("Publisher", "publisher");
            AddValues("Date", "date");
            AddValues("Language", "language");
            AddValues("Description", "description");

            return parts.Count == 0 ? string.Empty : "EPUB metadata: " + string.Join("; ", parts);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string StripRtf(string rtf)
    {
        var text = Regex.Replace(rtf, @"\\[a-z]+\d* ?", " ");
        text = text.Replace("{", " ").Replace("}", " ");
        return text;
    }

    private static string NormalizeWhitespace(string input)
    {
        return Regex.Replace(input, @"\s+", " ").Trim();
    }
}
