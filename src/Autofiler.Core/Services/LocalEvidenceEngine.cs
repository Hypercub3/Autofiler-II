using System.Globalization;
using System.Text.RegularExpressions;
using Autofiler.Core.Models;

namespace Autofiler.Core.Services;

/// <summary>
/// Deterministic, transparent evidence-based ranking and filename suggestion engine.
/// Used when no cloud AI API key is configured, and ensures clear evidence-grounded
/// explanations for every candidate folder and filename.
/// </summary>
public sealed class LocalEvidenceEngine
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "from", "this", "that", "your", "our", "are", "was", "were",
        "have", "has", "had", "into", "about", "over", "under", "after", "before", "between",
        "file", "document", "doc", "pdf", "txt", "docx", "xlsx", "pptx", "csv", "copy", "final",
        "new", "old", "draft", "scan", "img", "image", "page", "notes", "misc", "general", "item",
        "folder", "when", "both", "prefer", "fits", "topic", "please", "thank", "regards", "date",
        "total", "amount", "dear", "hello", "attached", "enclosed", "summary", "report"
    };

    private static readonly Regex TokenRegex = new(@"[A-Za-z][A-Za-z0-9]{1,}", RegexOptions.Compiled);
    private static readonly Regex PreferRuleRegex = new(
        @"prefer\s+(?:the\s+)?([A-Za-z0-9_\-\s]{2,32}?)(?:\s+folder|\s+branch|\s+when|\s+over|\.|,|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AvoidRuleRegex = new(
        @"(?:avoid|deprioritize|not)\s+(?:the\s+)?([A-Za-z0-9_\-\s]{2,32}?)(?:\s+folder|\s+branch|\.|,|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public AiAnalysisResponse Analyze(
        FilingProfile profile,
        FileEvidence evidence,
        string rootPath,
        List<DestinationFolderSnapshot> candidateFolders)
    {
        var filenameTokens = profile.UseFilenamesInRanking
            ? ExtractTokens(Path.GetFileNameWithoutExtension(evidence.FileName))
            : new List<string>();
        var contentTokens = profile.AnalyzeFileContents && evidence.ContentExtractionSucceeded
            ? ExtractTokens(evidence.ExtractedText)
            : new List<string>();
        var metadataTokens = profile.UseMetadataInRanking
            ? ExtractMetadataTokens(evidence)
            : new List<string>();

        var allEvidenceTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in filenameTokens) allEvidenceTokens.Add(t);
        foreach (var t in contentTokens) allEvidenceTokens.Add(t);
        foreach (var t in metadataTokens) allEvidenceTokens.Add(t);

        var contentBigrams = profile.AnalyzeFileContents && evidence.ContentExtractionSucceeded
            ? ExtractBigrams(evidence.ExtractedText)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filenameBigrams = profile.UseFilenamesInRanking
            ? ExtractBigrams(Path.GetFileNameWithoutExtension(evidence.FileName))
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allBigrams = new HashSet<string>(contentBigrams, StringComparer.OrdinalIgnoreCase);
        foreach (var b in filenameBigrams) allBigrams.Add(b);

        var preferredTerms = ParseRuleTerms(profile.CustomInstructions, PreferRuleRegex);
        var avoidedTerms = ParseRuleTerms(profile.CustomInstructions, AvoidRuleRegex);

        var understanding = BuildUnderstandingSummary(evidence, profile, filenameTokens, contentTokens);
        var rankedDestinations = new List<AiDestinationResult>();

        foreach (var folder in candidateFolders)
        {
            var pathSegments = folder.RelativePath
                .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            var leafName = pathSegments.Length > 0 ? pathSegments[^1] : folder.RelativePath;

            var matchedPathSegments = new List<string>();
            var matchedStoredFiles = new List<(string FileName, List<string> MatchedTerms)>();
            double rawScore = 0.0;

            // 1. Score path segments (full branch context differentiates e.g. House\Repairs vs Auto\Repairs)
            for (int i = 0; i < pathSegments.Length; i++)
            {
                var seg = pathSegments[i];
                var segTokens = ExtractTokens(seg);
                bool isLeaf = i == pathSegments.Length - 1;
                double weight = isLeaf ? 0.34 : 0.24;

                var segHits = segTokens.Where(t => allEvidenceTokens.Contains(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (segHits.Count > 0)
                {
                    rawScore += weight * Math.Min(1.5, 0.75 + 0.25 * segHits.Count);
                    matchedPathSegments.Add(seg);
                }
            }

            // 2. Score stored filenames in the folder (names only, never contents!)
            foreach (var storedFile in folder.StoredFileNames)
            {
                var storedBase = Path.GetFileNameWithoutExtension(storedFile);
                var storedTokens = ExtractTokens(storedBase);
                var storedBigrams = ExtractBigrams(storedBase);

                var phraseHits = storedBigrams.Where(b => allBigrams.Contains(b)).ToList();
                var tokenHits = storedTokens.Where(t => allEvidenceTokens.Contains(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                if (phraseHits.Count > 0)
                {
                    rawScore += 0.42 * Math.Min(1.5, phraseHits.Count);
                    matchedStoredFiles.Add((storedFile, phraseHits));
                }
                else if (tokenHits.Count > 0)
                {
                    rawScore += 0.18 * Math.Min(2.0, tokenHits.Count);
                    matchedStoredFiles.Add((storedFile, tokenHits));
                }
            }

            // 3. Apply plain-language CustomInstructions preference boosts
            var appliedRuleNotes = new List<string>();
            if (rawScore > 0.05)
            {
                foreach (var pref in preferredTerms)
                {
                    if (pathSegments.Any(s => s.Contains(pref, StringComparison.OrdinalIgnoreCase))
                        || folder.RelativePath.Contains(pref, StringComparison.OrdinalIgnoreCase))
                    {
                        rawScore += 0.28;
                        appliedRuleNotes.Add($"boosted by instruction preferring \"{pref}\"");
                    }
                }
                foreach (var avoid in avoidedTerms)
                {
                    if (pathSegments.Any(s => s.Contains(avoid, StringComparison.OrdinalIgnoreCase)))
                    {
                        rawScore = Math.Max(0.05, rawScore - 0.22);
                        appliedRuleNotes.Add($"lowered by instruction avoiding \"{avoid}\"");
                    }
                }
            }

            // Normalize score into [0.05, 0.98]
            double normalizedScore = rawScore <= 0.0
                ? 0.05
                : Math.Min(0.98, Math.Round(1.0 - Math.Exp(-rawScore * 1.65), 2));

            var reason = BuildFolderReason(folder, matchedPathSegments, matchedStoredFiles, appliedRuleNotes, profile);

            rankedDestinations.Add(new AiDestinationResult
            {
                RelativePath = folder.RelativePath,
                Score = normalizedScore,
                Reason = reason,
                IsProposedNewFolder = false
            });
        }

        rankedDestinations = rankedDestinations
            .OrderByDescending(d => d.Score)
            .ThenByDescending(d => d.RelativePath.Count(c => c == Path.DirectorySeparatorChar)) // prefer more specific folder on tie
            .ThenBy(d => d.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();

        // 4. Propose a new folder when allowed and no existing folder is a strong fit
        double bestExisting = rankedDestinations.Count > 0 ? rankedDestinations[0].Score : 0.0;
        if (profile.AllowNewFolderSuggestions && bestExisting < 0.36)
        {
            var proposedRel = ProposeNewFolderRelativePath(evidence, filenameTokens, contentTokens);
            if (!string.IsNullOrWhiteSpace(proposedRel) &&
                !candidateFolders.Any(f => f.RelativePath.Equals(proposedRel, StringComparison.OrdinalIgnoreCase)))
            {
                rankedDestinations.Insert(0, new AiDestinationResult
                {
                    RelativePath = proposedRel,
                    Score = 0.74,
                    Reason = $"No existing folder strongly matched the file's topic; proposed new folder \"{proposedRel}\" based on key terms in the file.",
                    IsProposedNewFolder = true
                });
            }
        }

        // 5. Suggest filenames if enabled
        var filenames = profile.SuggestFilenames
            ? BuildFilenameSuggestions(evidence, contentTokens, filenameTokens, rankedDestinations.FirstOrDefault())
            : new List<AiFilenameResult>();

        return new AiAnalysisResponse
        {
            Understanding = understanding,
            Destinations = rankedDestinations,
            Filenames = filenames
        };
    }

    private static string BuildUnderstandingSummary(
        FileEvidence evidence,
        FilingProfile profile,
        List<string> filenameTokens,
        List<string> contentTokens)
    {
        var topTerms = contentTokens.Concat(filenameTokens)
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .Take(6)
            .ToList();

        var termList = topTerms.Count > 0 ? string.Join(", ", topTerms) : "no distinct keywords";
        var sourceDesc = profile.AnalyzeFileContents && evidence.ContentExtractionSucceeded && !string.IsNullOrWhiteSpace(evidence.ExtractedText)
            ? "content and filename"
            : "filename and metadata";

        return $"Analyzed {evidence.FileName} ({evidence.Extension}) using {sourceDesc}. Key topics/entities: {termList}.";
    }

    private static string BuildFolderReason(
        DestinationFolderSnapshot folder,
        List<string> matchedPathSegments,
        List<(string FileName, List<string> MatchedTerms)> matchedStoredFiles,
        List<string> appliedRuleNotes,
        FilingProfile profile)
    {
        var reasons = new List<string>();

        if (matchedStoredFiles.Count > 0)
        {
            var topStored = matchedStoredFiles.Take(2)
                .Select(m => $"\"{m.FileName}\" (matched: {string.Join(", ", m.MatchedTerms.Take(3))})");
            reasons.Add($"Matches stored file(s) {string.Join(" and ", topStored)}");
        }

        if (matchedPathSegments.Count > 0)
        {
            reasons.Add($"Matches folder path segment(s): {string.Join(" \\ ", matchedPathSegments)}");
        }

        if (appliedRuleNotes.Count > 0)
        {
            reasons.Add(string.Join("; ", appliedRuleNotes));
        }

        if (reasons.Count == 0)
        {
            return $"Weak match for {folder.RelativePath}: no direct keyword overlap with folder path or stored filenames.";
        }

        var sourceNote = profile.AnalyzeFileContents ? "file evidence" : "filename/metadata";
        return $"{string.Join(". ", reasons)} based on {sourceNote}.";
    }

    private static string ProposeNewFolderRelativePath(
        FileEvidence evidence,
        List<string> filenameTokens,
        List<string> contentTokens)
    {
        // Pick the top 1-2 most frequent meaningful tokens to name a clean topic folder
        var ranked = contentTokens
            .Concat(filenameTokens)
            .Where(t => t.Length >= 3 && !Regex.IsMatch(t, @"^\d+$"))
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => g.Key.Length)
            .Select(g => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(g.Key.ToLowerInvariant()))
            .Take(2)
            .ToList();

        var raw = ranked.Count > 0 ? string.Join(" ", ranked) : "General";
        return FilenameSanitizer.SanitizeProposedRelativeFolder(raw);
    }

    private static List<AiFilenameResult> BuildFilenameSuggestions(
        FileEvidence evidence,
        List<string> contentTokens,
        List<string> filenameTokens,
        AiDestinationResult? topDestination)
    {
        var results = new List<AiFilenameResult>();
        var ti = CultureInfo.InvariantCulture.TextInfo;

        var topContent = contentTokens
            .Where(t => t.Length >= 3 && !Regex.IsMatch(t, @"^\d+$"))
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => ti.ToTitleCase(g.Key.ToLowerInvariant()))
            .Take(4)
            .ToList();

        var cleanOrigTokens = filenameTokens
            .Where(t => !Regex.IsMatch(t, @"^(img|scan|doc|file)\d*$", RegexOptions.IgnoreCase))
            .Select(t => ti.ToTitleCase(t.ToLowerInvariant()))
            .Take(4)
            .ToList();

        // Candidate 1: Content-grounded descriptive title
        if (topContent.Count >= 2)
        {
            var candidate1 = FilenameSanitizer.SanitizeSuggestedFileName(
                string.Join(" ", topContent.Take(3)), evidence.FileName);
            AddUniqueFilename(results, candidate1, 0.91, "Descriptive name derived from primary topics in the file.");
        }

        // Candidate 2: Cleaned original name + top folder/topic context
        var leafFolder = topDestination is not null
            ? Path.GetFileName(topDestination.RelativePath.TrimEnd('\\'))
            : string.Empty;

        if (!string.IsNullOrWhiteSpace(leafFolder) && cleanOrigTokens.Count > 0)
        {
            var combined = $"{leafFolder} - {string.Join(" ", cleanOrigTokens.Take(3))}";
            var candidate2 = FilenameSanitizer.SanitizeSuggestedFileName(combined, evidence.FileName);
            AddUniqueFilename(results, candidate2, 0.82, $"Combines folder topic \"{leafFolder}\" with cleaned original name.");
        }

        // Candidate 3: Cleaned version of original filename (removing underscores/AV metadata suffixes)
        var cleanedOrig = FilenameSanitizer.SanitizeSuggestedFileName(
            Path.GetFileNameWithoutExtension(evidence.FileName).Replace('_', ' ').Replace('-', ' '),
            evidence.FileName);
        AddUniqueFilename(results, cleanedOrig, 0.74, "Cleaned version of original filename with extension preserved.");

        // Ensure at least 2 suggestions when possible
        if (results.Count < 2 && topContent.Count >= 1)
        {
            var fallback = FilenameSanitizer.SanitizeSuggestedFileName(
                $"{string.Join(" ", topContent.Take(2))} Document", evidence.FileName);
            AddUniqueFilename(results, fallback, 0.68, "Concise topic-based filename.");
        }

        return results;
    }

    private static void AddUniqueFilename(List<AiFilenameResult> list, string name, double score, string reason)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        if (list.Any(f => f.SuggestedName.Equals(name, StringComparison.OrdinalIgnoreCase))) return;
        list.Add(new AiFilenameResult { SuggestedName = name, Score = score, Reason = reason });
    }

    private static List<string> ExtractTokens(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new List<string>();

        var list = new List<string>();
        foreach (Match m in TokenRegex.Matches(text))
        {
            var raw = m.Value;
            // Split camelCase
            var split = Regex.Replace(raw, "([a-z])([A-Z])", "$1 $2");
            foreach (var part in split.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var lower = part.ToLowerInvariant();
                if (lower.Length >= 3 && !StopWords.Contains(lower))
                {
                    list.Add(lower);
                    // English plural normalization (e.g. taxes -> tax, utilities -> utility, repairs -> repair)
                    if (lower.EndsWith("ies") && lower.Length > 4)
                        list.Add(lower[..^3] + "y");
                    else if ((lower.EndsWith("xes") || lower.EndsWith("ches") || lower.EndsWith("shes")) && lower.Length > 4)
                        list.Add(lower[..^2]);
                    else if (lower.EndsWith('s') && lower.Length > 4 && !lower.EndsWith("ss"))
                        list.Add(lower[..^1]);
                }
            }
        }
        return list;
    }

    private static HashSet<string> ExtractBigrams(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text))
            return set;

        var words = TokenRegex.Matches(text)
            .Select(m => m.Value.ToLowerInvariant())
            .Where(w => w.Length >= 2 && !StopWords.Contains(w))
            .ToList();

        for (int i = 0; i < words.Count - 1; i++)
        {
            set.Add($"{words[i]} {words[i + 1]}");
        }
        return set;
    }

    private static List<string> ExtractMetadataTokens(FileEvidence evidence)
    {
        var list = new List<string>();
        var ext = evidence.Extension.TrimStart('.').ToLowerInvariant();
        if (ext is "pdf" or "docx" or "doc") list.Add("document");
        if (ext is "xlsx" or "xls" or "csv") list.Add("spreadsheet");
        if (ext is "jpg" or "jpeg" or "png" or "heic") list.Add("photo");
        if (ext is "mp4" or "mov" or "mkv") list.Add("video");
        if (ext is "mp3" or "wav" or "flac") list.Add("audio");
        return list;
    }

    private static List<string> ParseRuleTerms(string? instructions, Regex pattern)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(instructions))
            return results;

        foreach (Match m in pattern.Matches(instructions))
        {
            if (m.Groups.Count > 1)
            {
                var phrase = m.Groups[1].Value.Trim();
                foreach (var tok in ExtractTokens(phrase))
                {
                    if (!results.Contains(tok, StringComparer.OrdinalIgnoreCase))
                        results.Add(tok);
                }
            }
        }
        return results;
    }
}
