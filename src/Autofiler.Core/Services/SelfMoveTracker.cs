using System.Collections.Concurrent;
using Autofiler.Core.Storage;

namespace Autofiler.Core.Services;

/// <summary>
/// Tracks recently approved moves/corrections/undos performed by Autofiler II
/// so FileSystemWatcher does not re-queue completed work as a new arrival.
/// </summary>
public sealed class SelfMoveTracker
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _suppressedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _ttl = TimeSpan.FromSeconds(15);

    public void RegisterExpectedPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return;

        var norm = AutofilerDatabase.NormalizePath(fullPath);
        _suppressedPaths[norm] = DateTimeOffset.UtcNow.Add(_ttl);
        PruneExpired();
    }

    public bool IsSuppressed(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;

        var norm = AutofilerDatabase.NormalizePath(fullPath);
        if (_suppressedPaths.TryGetValue(norm, out var expiresAt))
        {
            if (expiresAt > DateTimeOffset.UtcNow)
                return true;
            _suppressedPaths.TryRemove(norm, out _);
        }
        return false;
    }

    private void PruneExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in _suppressedPaths)
        {
            if (kvp.Value <= now)
                _suppressedPaths.TryRemove(kvp.Key, out _);
        }
    }
}
