using System.Text.RegularExpressions;

namespace Autofiler.Core.Services;

public static class FilenameSanitizer
{
    private static readonly Regex AvMetadataSuffixRegex = new(
        @"[\s_\-\.\(\[]+(2160p|1440p|1080p|720p|480p|4k|8k|uhd|hdr|hdr10|60fps|30fps|24fps|120fps|h264|h265|x264|x265|hevc|av1|aac|mp3|flac|wav|opus|ac3|dts|320kbps|256kbps|192kbps|128kbps|24bit|16bit|44\.?1khz|48khz|96khz|stereo|mono|5\.1|7\.1)[\)\]]*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FolderDateRegex = new(
        @"(^|[\s_\-/\\])(\d{4}[-_]\d{2}[-_]\d{2}|\d{4}[-_]\d{2}|\d{2}[-_]\d{2}[-_]\d{4})($|[\s_\-/\\])",
        RegexOptions.Compiled);

    /// <summary>
    /// Cleans a suggested filename, strips automatic audio/video technical metadata suffixes,
    /// and guarantees the exact original file extension is preserved.
    /// </summary>
    public static string SanitizeSuggestedFileName(string suggested, string originalFileName)
    {
        var origExt = Path.GetExtension(originalFileName);
        if (string.IsNullOrWhiteSpace(suggested))
            return originalFileName;

        var baseName = Path.GetFileName(suggested.Trim());
        // Strip any extension the model may have included if it matches origExt or looks like a real file extension
        // (avoids stripping trailing numeric version components like ".1030" when the model omits the extension)
        var currentExt = Path.GetExtension(baseName);
        if (!string.IsNullOrEmpty(currentExt) &&
            (string.Equals(currentExt, origExt, StringComparison.OrdinalIgnoreCase) || currentExt.Any(char.IsLetter)))
        {
            baseName = baseName[..^currentExt.Length];
        }

        // Remove automatic audio/video metadata suffixes
        baseName = AvMetadataSuffixRegex.Replace(baseName, "");

        // Remove invalid filename characters
        foreach (var c in Path.GetInvalidFileNameChars())
            baseName = baseName.Replace(c, ' ');

        baseName = Regex.Replace(baseName, @"\s+", " ").Trim(' ', '.', '-', '_');

        if (string.IsNullOrWhiteSpace(baseName))
            return originalFileName;

        if (baseName.Length > 120)
            baseName = baseName[..120].Trim();

        return baseName + origExt;
    }

    /// <summary>
    /// Applies a batch rename rule (find/replace, prefix, suffix) to a file's base name
    /// while preserving the exact original extension and sanitizing invalid characters.
    /// </summary>
    public static string ApplyBatchRename(
        string currentPlannedFileName,
        string originalFileName,
        string? prefix,
        string? suffix,
        string? findText,
        string? replaceText,
        bool caseSensitive = false,
        bool useOriginalNameAsBase = false)
    {
        var sourceName = useOriginalNameAsBase || string.IsNullOrWhiteSpace(currentPlannedFileName)
            ? originalFileName
            : currentPlannedFileName;

        var baseName = Path.GetFileNameWithoutExtension(sourceName);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = Path.GetFileNameWithoutExtension(originalFileName);

        if (!string.IsNullOrEmpty(findText))
        {
            var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            baseName = baseName.Replace(findText, replaceText ?? string.Empty, comparison);
        }

        if (!string.IsNullOrEmpty(prefix))
            baseName = prefix + baseName;

        if (!string.IsNullOrEmpty(suffix))
            baseName += suffix;

        return SanitizeSuggestedFileName(baseName, originalFileName);
    }

    /// <summary>
    /// Cleans a proposed relative folder path and omits automatic document creation dates.
    /// </summary>
    public static string SanitizeProposedRelativeFolder(string relativeFolder)
    {
        if (string.IsNullOrWhiteSpace(relativeFolder))
            return "Unsorted";

        var segments = relativeFolder
            .Replace('/', '\\')
            .Split('\\', StringSplitOptions.RemoveEmptyEntries)
            .Select(seg =>
            {
                var cleaned = FolderDateRegex.Replace(seg, " ");
                foreach (var c in Path.GetInvalidFileNameChars())
                    cleaned = cleaned.Replace(c, ' ');
                cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim(' ', '.', '-', '_');
                return cleaned;
            })
            .Where(s => !string.IsNullOrWhiteSpace(s) && s != "." && s != "..")
            .ToList();

        return segments.Count == 0 ? "Unsorted" : string.Join(Path.DirectorySeparatorChar, segments);
    }
}
