using Autofiler.Core.Models;
using Autofiler.Core.Storage;

namespace Autofiler.Core.Services;

public sealed class DestinationFolderSnapshot
{
    public string FullPath { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public int Depth { get; set; }
    /// <summary>
    /// Only the filenames of files already stored in this folder (never their contents).
    /// </summary>
    public List<string> StoredFileNames { get; set; } = new();
}

public sealed class DestinationScanner
{
    private const int MaxStoredFileNamesPerFolder = 60;

    public static int GetRelativeDepth(string rootPath, string folderPath)
    {
        var normRoot = AutofilerDatabase.NormalizePath(rootPath);
        var normFolder = AutofilerDatabase.NormalizePath(folderPath);

        if (string.Equals(normRoot, normFolder, StringComparison.OrdinalIgnoreCase))
            return 0;

        if (!normFolder.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return -1;

        var relative = normFolder[(normRoot.Length + 1)..];
        return relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    public static bool IsWithinDepth(int depth, DepthMode mode, int maxLevels)
    {
        if (depth < 0) return false;
        return mode switch
        {
            DepthMode.RootOnly => depth == 0,
            DepthMode.UpToLevels => depth <= Math.Max(0, maxLevels),
            DepthMode.EntireTree => true,
            _ => depth == 0
        };
    }

    public List<string> EnumerateEligibleFiles(
        string rootPath,
        DepthMode scanDepthMode,
        int scanDepthLevels,
        FilingProfile profile)
    {
        var normRoot = AutofilerDatabase.NormalizePath(rootPath);
        if (!Directory.Exists(normRoot))
            return new List<string>();

        var results = new List<string>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((normRoot, 0));

        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            if (!IsWithinDepth(depth, scanDepthMode, scanDepthLevels))
                continue;

            try
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        continue;

                    if (profile.IsFileEligible(file, normRoot))
                        results.Add(file);
                }
            }
            catch
            {
                // Skip unreadable directories safely
            }

            bool shouldDescend = scanDepthMode switch
            {
                DepthMode.RootOnly => false,
                DepthMode.UpToLevels => depth < Math.Max(0, scanDepthLevels),
                DepthMode.EntireTree => true,
                _ => false
            };

            if (!shouldDescend)
                continue;

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (IsSystemOrHiddenDirectory(sub) || profile.IsFolderExcluded(sub, normRoot))
                        continue;
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch
            {
                // Skip unreadable directories
            }
        }

        return results;
    }

    /// <summary>
    /// Discovers eligible destination folders under rootPath according to the profile.
    /// Independent of scan depth and monitoring depth!
    /// Inspects ONLY folder paths and the names of files already stored in each folder.
    /// </summary>
    public List<DestinationFolderSnapshot> DiscoverDestinationFolders(string rootPath, FilingProfile profile)
    {
        var normRoot = AutofilerDatabase.NormalizePath(rootPath);
        if (!Directory.Exists(normRoot))
            return new List<DestinationFolderSnapshot>();

        var results = new List<DestinationFolderSnapshot>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((normRoot, 0));

        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();

            // Subfolders (depth >= 1) are candidate destinations.
            // Root itself is only included if there are no subfolders or as a fallback.
            if (depth >= 1)
            {
                results.Add(CreateSnapshot(normRoot, dir, depth));
            }

            bool shouldDescend = depth == 0 || profile.AllowDeeperSubfoldersAsDestinations;
            if (!shouldDescend)
                continue;

            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (IsSystemOrHiddenDirectory(sub) || profile.IsFolderExcluded(sub, normRoot))
                        continue;
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch
            {
                // Skip inaccessible folders
            }
        }

        return results;
    }

    private static DestinationFolderSnapshot CreateSnapshot(string normRoot, string dir, int depth)
    {
        var normDir = AutofilerDatabase.NormalizePath(dir);
        var rel = normDir.Length > normRoot.Length
            ? normDir[(normRoot.Length + 1)..]
            : ".";

        var names = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(normDir))
            {
                var name = Path.GetFileName(file);
                if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("~$") && !name.StartsWith("."))
                {
                    names.Add(name);
                    if (names.Count >= MaxStoredFileNamesPerFolder)
                        break;
                }
            }
        }
        catch
        {
            // Ignore errors listing files
        }

        return new DestinationFolderSnapshot
        {
            FullPath = normDir,
            RelativePath = rel,
            Depth = depth,
            StoredFileNames = names
        };
    }

    private static bool IsSystemOrHiddenDirectory(string dirPath)
    {
        try
        {
            var name = Path.GetFileName(dirPath);
            if (name.StartsWith('.') || name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)
                || name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase))
                return true;

            var attrs = File.GetAttributes(dirPath);
            return (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        }
        catch
        {
            return true;
        }
    }
}
