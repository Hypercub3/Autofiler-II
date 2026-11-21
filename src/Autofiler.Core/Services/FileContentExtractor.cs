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
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml",
        ".log", ".ini", ".cfg", ".conf", ".html", ".htm", ".eml", ".rtf",
        ".cs", ".py", ".js", ".ts", ".sql", ".ps1", ".bat", ".sh"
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

        if (PlainTextExtensions.Contains(ext))
        {
            var raw = ReadTextPrefix(filePath, 65536);
            if (ext is ".html" or ".htm")
                raw = Regex.Replace(raw, "<[^>]+>", " ");
            else if (ext == ".rtf")
                raw = StripRtf(raw);
            return raw;
        }

        return string.Empty;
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
