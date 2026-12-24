using System.Collections.Concurrent;
using Autofiler.Core.Models;
using Autofiler.Core.Storage;

namespace Autofiler.Core.Services;

public sealed class FileArrivedEventArgs : EventArgs
{
    public MonitoredFolder MonitoredFolder { get; }
    public string FilePath { get; }

    public FileArrivedEventArgs(MonitoredFolder monitoredFolder, string filePath)
    {
        MonitoredFolder = monitoredFolder;
        FilePath = filePath;
    }
}

public sealed class FileRemovedEventArgs : EventArgs
{
    public MonitoredFolder MonitoredFolder { get; }
    public string FilePath { get; }

    public FileRemovedEventArgs(MonitoredFolder monitoredFolder, string filePath)
    {
        MonitoredFolder = monitoredFolder;
        FilePath = filePath;
    }
}

public sealed class FolderMonitorService : IDisposable
{
    private readonly AutofilerDatabase _db;
    private readonly SelfMoveTracker _selfMoves;
    private readonly ConcurrentDictionary<string, WatcherEntry> _watchers = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pendingFiles = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event EventHandler<FileArrivedEventArgs>? FileArrived;
    public event EventHandler<FileRemovedEventArgs>? FileRemoved;

    public FolderMonitorService(AutofilerDatabase db, SelfMoveTracker selfMoves)
    {
        _db = db;
        _selfMoves = selfMoves;
    }

    public void ReloadAll()
    {
        var folders = _db.GetMonitoredFolders();
        var activeIds = new HashSet<string>(folders.Select(f => f.Id));

        // Remove watchers for deleted folders
        foreach (var existingId in _watchers.Keys.ToList())
        {
            if (!activeIds.Contains(existingId))
                StopFolder(existingId);
        }

        foreach (var folder in folders)
        {
            StartOrUpdateFolder(folder);
        }
    }

    public void StartOrUpdateFolder(MonitoredFolder folder)
    {
        StopFolder(folder.Id);

        if (folder.IsPaused || !Directory.Exists(folder.RootPath))
            return;

        try
        {
            var watcher = new FileSystemWatcher(folder.RootPath)
            {
                IncludeSubdirectories = folder.MonitoringDepthMode != DepthMode.RootOnly,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 65536
            };

            watcher.Created += (_, e) => OnFsEvent(folder.Id, e.FullPath);
            watcher.Deleted += (_, e) => OnFsRemoved(folder.Id, e.FullPath);
            watcher.Renamed += (_, e) =>
            {
                OnFsRemoved(folder.Id, e.OldFullPath);
                OnFsEvent(folder.Id, e.FullPath);
            };
            watcher.EnableRaisingEvents = true;

            _watchers[folder.Id] = new WatcherEntry(folder, watcher);
        }
        catch
        {
            // Folder may be temporarily unavailable
        }
    }

    public void StopFolder(string monitoredFolderId)
    {
        if (_watchers.TryRemove(monitoredFolderId, out var entry))
        {
            try
            {
                entry.Watcher.EnableRaisingEvents = false;
                entry.Watcher.Dispose();
            }
            catch
            {
                // Ignore disposal errors
            }
        }
    }

    public bool IsWatching(string monitoredFolderId) => _watchers.ContainsKey(monitoredFolderId);

    private void OnFsRemoved(string monitoredFolderId, string fullPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(fullPath))
            return;

        if (!_watchers.TryGetValue(monitoredFolderId, out var entry))
            return;

        var folder = entry.Folder;
        if (folder.IsPaused)
            return;

        var normPath = AutofilerDatabase.NormalizePath(fullPath);

        if (_pendingFiles.TryRemove(normPath, out var pending))
        {
            try { pending.Cancel(); pending.Dispose(); } catch { }
        }

        FileRemoved?.Invoke(this, new FileRemovedEventArgs(folder, normPath));
    }

    private void OnFsEvent(string monitoredFolderId, string fullPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(fullPath))
            return;

        if (!_watchers.TryGetValue(monitoredFolderId, out var entry))
            return;

        var folder = entry.Folder;
        if (folder.IsPaused)
            return;

        // Suppress self-moves (approved filings, corrections, undos)
        if (_selfMoves.IsSuppressed(fullPath))
            return;

        // Check depth relative to monitored root
        var dir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(dir))
            return;

        int depth = DestinationScanner.GetRelativeDepth(folder.RootPath, dir);
        if (!DestinationScanner.IsWithinDepth(depth, folder.MonitoringDepthMode, folder.MonitoringDepthLevels))
            return;

        // Debounce and wait for copy completion
        var normPath = AutofilerDatabase.NormalizePath(fullPath);
        var cts = new CancellationTokenSource();
        if (_pendingFiles.TryGetValue(normPath, out var existing))
        {
            try { existing.Cancel(); existing.Dispose(); } catch { }
        }
        _pendingFiles[normPath] = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await WaitForFileReadyAsync(normPath, cts.Token);
                if (cts.IsCancellationRequested || _disposed)
                    return;

                // Re-verify folder is still active and not paused, and path is not suppressed
                if (!_watchers.TryGetValue(monitoredFolderId, out var latest) || latest.Folder.IsPaused)
                    return;

                if (_selfMoves.IsSuppressed(normPath))
                    return;

                if (!File.Exists(normPath))
                    return;

                var baseProfile = _db.GetProfile(latest.Folder.ProfileId);
                var profile = baseProfile is not null ? latest.Folder.ResolveEffectiveProfile(baseProfile) : null;
                if (profile is not null && !profile.IsFileEligible(normPath, latest.Folder.RootPath))
                    return;

                FileArrived?.Invoke(this, new FileArrivedEventArgs(latest.Folder, normPath));
            }
            catch (OperationCanceledException)
            {
                // Debounced by a newer event
            }
            catch
            {
                // Ignore transient errors
            }
            finally
            {
                _pendingFiles.TryRemove(normPath, out _);
                cts.Dispose();
            }
        });
    }

    /// <summary>
    /// Waits for a newly arrived file to finish copying (size stable and readable without lock).
    /// </summary>
    public static async Task<bool> WaitForFileReadyAsync(string fullPath, CancellationToken ct)
    {
        // Initial short debounce
        await Task.Delay(180, ct);

        long? lastLength = null;
        int stableChecks = 0;

        for (int attempt = 0; attempt < 60; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            if (!File.Exists(fullPath))
                return false;

            try
            {
                var info = new FileInfo(fullPath);
                long length = info.Length;

                // Try opening exclusively to confirm writer has closed the handle
                using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    // Handle acquired cleanly
                }

                if (lastLength.HasValue && lastLength.Value == length)
                {
                    stableChecks++;
                    if (stableChecks >= 1)
                        return true;
                }
                else
                {
                    stableChecks = 0;
                    lastLength = length;
                }
            }
            catch (IOException)
            {
                // Still being written/copied
                stableChecks = 0;
            }
            catch (UnauthorizedAccessException)
            {
                stableChecks = 0;
            }

            await Task.Delay(150, ct);
        }

        return File.Exists(fullPath);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var id in _watchers.Keys.ToList())
            StopFolder(id);

        foreach (var kvp in _pendingFiles)
        {
            try { kvp.Value.Cancel(); kvp.Value.Dispose(); } catch { }
        }
        _pendingFiles.Clear();
    }

    private sealed record WatcherEntry(MonitoredFolder Folder, FileSystemWatcher Watcher);
}
