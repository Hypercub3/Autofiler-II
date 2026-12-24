using System.Security.Cryptography;
using System.Text;

namespace Autofiler.Core.Storage;

public sealed class StorageLocationInfo
{
    public bool IsPortable { get; }
    public string DataDirectory { get; }
    public string DatabasePath { get; }
    public string ModeReason { get; }
    public string MutexName { get; }
    public string PipeName { get; }
    public string? CliOverrideArguments { get; }

    public StorageLocationInfo(
        bool isPortable,
        string dataDirectory,
        string databasePath,
        string modeReason,
        string mutexName,
        string pipeName,
        string? cliOverrideArguments = null)
    {
        IsPortable = isPortable;
        DataDirectory = dataDirectory;
        DatabasePath = databasePath;
        ModeReason = modeReason;
        MutexName = mutexName;
        PipeName = pipeName;
        CliOverrideArguments = cliOverrideArguments;
    }
}

public static class StoragePathResolver
{
    public const string DefaultMutexName = "Local\\AutofilerII_SingleInstance_v1";
    public const string DefaultPipeName = "AutofilerII_IPC_v1";
    public const string PortableDataFolderName = "data";
    public const string DatabaseFileName = "autofiler.db";
    public const string PortableMarkerFileName = "portable.txt";
    public const string AltPortableMarkerFileName = ".portable";

    public static StorageLocationInfo Resolve(
        string[]? args = null,
        string? appBaseDirectory = null,
        string? localAppDataDirectory = null)
    {
        args ??= Array.Empty<string>();
        string baseDir = NormalizeDirectoryPath(
            string.IsNullOrWhiteSpace(appBaseDirectory) ? AppContext.BaseDirectory : appBaseDirectory);
        string localAppData = string.IsNullOrWhiteSpace(localAppDataDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataDirectory;

        // 1. Explicit --data-dir <path> or --data-dir=<path>
        string? customDataDir = TryParseDataDirArg(args);
        if (!string.IsNullOrWhiteSpace(customDataDir))
        {
            string resolvedDir = Path.GetFullPath(
                Path.IsPathRooted(customDataDir) ? customDataDir : Path.Combine(baseDir, customDataDir));
            string dbPath = Path.Combine(resolvedDir, DatabaseFileName);
            string hash = ComputeInstanceScopeHash(dbPath);
            return new StorageLocationInfo(
                isPortable: true,
                dataDirectory: resolvedDir,
                databasePath: dbPath,
                modeReason: "CLI flag (--data-dir)",
                mutexName: $"{DefaultMutexName}_{hash}",
                pipeName: $"{DefaultPipeName}_{hash}",
                cliOverrideArguments: $"--data-dir \"{resolvedDir}\"");
        }

        string portableDataDir = Path.Combine(baseDir, PortableDataFolderName);
        string portableDbPath = Path.Combine(portableDataDir, DatabaseFileName);

        // 2. Explicit --portable CLI flag
        bool hasPortableFlag = args.Any(a => a.Equals("--portable", StringComparison.OrdinalIgnoreCase));
        if (hasPortableFlag)
        {
            string hash = ComputeInstanceScopeHash(portableDbPath);
            bool hasMarker = HasPortableMarker(baseDir) || File.Exists(portableDbPath);
            return new StorageLocationInfo(
                isPortable: true,
                dataDirectory: portableDataDir,
                databasePath: portableDbPath,
                modeReason: "CLI flag (--portable)",
                mutexName: $"{DefaultMutexName}_{hash}",
                pipeName: $"{DefaultPipeName}_{hash}",
                cliOverrideArguments: hasMarker ? null : "--portable");
        }

        // 3. Marker file alongside executable (portable.txt or .portable)
        string? markerFile = FindPortableMarkerFileName(baseDir);
        if (markerFile is not null)
        {
            string hash = ComputeInstanceScopeHash(portableDbPath);
            return new StorageLocationInfo(
                isPortable: true,
                dataDirectory: portableDataDir,
                databasePath: portableDbPath,
                modeReason: $"Marker file ({markerFile})",
                mutexName: $"{DefaultMutexName}_{hash}",
                pipeName: $"{DefaultPipeName}_{hash}");
        }

        // 4. Pre-existing portable database at <AppDir>\data\autofiler.db
        if (File.Exists(portableDbPath))
        {
            string hash = ComputeInstanceScopeHash(portableDbPath);
            return new StorageLocationInfo(
                isPortable: true,
                dataDirectory: portableDataDir,
                databasePath: portableDbPath,
                modeReason: $"Existing portable database ({PortableDataFolderName}\\{DatabaseFileName})",
                mutexName: $"{DefaultMutexName}_{hash}",
                pipeName: $"{DefaultPipeName}_{hash}");
        }

        // 5. Default standard per-user storage (%LocalAppData%\AutofilerII\autofiler.db)
        string standardDir = Path.Combine(localAppData, "AutofilerII");
        string standardDbPath = Path.Combine(standardDir, DatabaseFileName);
        return new StorageLocationInfo(
            isPortable: false,
            dataDirectory: standardDir,
            databasePath: standardDbPath,
            modeReason: "Standard per-user (%LocalAppData%)",
            mutexName: DefaultMutexName,
            pipeName: DefaultPipeName);
    }

    public static List<string> ParseOrganizeArgs(string[]? args, Func<string, bool>? fileExists = null)
    {
        var list = new List<string>();
        if (args is null || args.Length == 0)
            return list;

        fileExists ??= File.Exists;
        bool expectingPath = false;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
                continue;

            if (arg.Equals("--organize", StringComparison.OrdinalIgnoreCase))
            {
                expectingPath = true;
                continue;
            }

            if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                expectingPath = false;
                // Skip the directory value argument that follows --data-dir
                if (i + 1 < args.Length)
                    i++;
                continue;
            }

            if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                expectingPath = false;
                continue;
            }

            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                expectingPath = false;
                continue;
            }

            if (expectingPath || fileExists(arg))
            {
                list.Add(arg);
            }
        }

        return list;
    }

    public static string ComputeInstanceScopeHash(string databasePath)
    {
        string normalized = Path.GetFullPath(databasePath).Trim().ToLowerInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    private static string? TryParseDataDirArg(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
                continue;

            if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]) && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return args[i + 1].Trim().Trim('"');
                return null;
            }

            const string prefix = "--data-dir=";
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var value = arg[prefix.Length..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }
        }

        return null;
    }

    private static bool HasPortableMarker(string baseDir) => FindPortableMarkerFileName(baseDir) is not null;

    private static string? FindPortableMarkerFileName(string baseDir)
    {
        if (File.Exists(Path.Combine(baseDir, PortableMarkerFileName)))
            return PortableMarkerFileName;
        if (File.Exists(Path.Combine(baseDir, AltPortableMarkerFileName)))
            return AltPortableMarkerFileName;
        return null;
    }

    private static string NormalizeDirectoryPath(string path)
    {
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
