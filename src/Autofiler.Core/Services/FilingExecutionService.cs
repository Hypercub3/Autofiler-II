using Autofiler.Core.Models;
using Autofiler.Core.Storage;

namespace Autofiler.Core.Services;

public sealed class FilingExecutionService
{
    private readonly AutofilerDatabase _db;
    private readonly SelfMoveTracker _selfMoves;

    public FilingExecutionService(AutofilerDatabase db, SelfMoveTracker selfMoves)
    {
        _db = db;
        _selfMoves = selfMoves;
    }

    public BatchFilingResult FileItems(IEnumerable<QueueItem> items)
    {
        var list = items.ToList();
        var batchId = list.Count > 1 ? Guid.NewGuid().ToString("N") : null;
        var batch = new BatchFilingResult();
        foreach (var item in list)
        {
            batch.Outcomes.Add(FileSingleItem(item, batchId));
        }
        return batch;
    }

    public FilingOutcome FileSingleItem(
        QueueItem item,
        string? batchId = null,
        bool isAutoFiled = false,
        double? autoFileScore = null)
    {
        item.RecalculateStatus();
        if (!item.IsReadyToFile)
        {
            return new FilingOutcome
            {
                QueueItemId = item.Id,
                SourcePath = item.CurrentFullPath,
                Succeeded = false,
                Message = $"Item \"{item.OriginalFileName}\" is not ready to file ({item.StatusMessage})."
            };
        }

        if (!File.Exists(item.CurrentFullPath))
        {
            item.AnalysisError = QueueItem.MissingFileErrorMessage;
            item.Status = QueueItemStatus.Error;
            item.StatusMessage = QueueItem.MissingFileErrorMessage;
            _db.SaveQueueItem(item);

            return new FilingOutcome
            {
                QueueItemId = item.Id,
                SourcePath = item.CurrentFullPath,
                Succeeded = false,
                IsSourceMissing = true,
                Message = $"Source file no longer exists: {item.CurrentFullPath}"
            };
        }

        var targetFileName = string.IsNullOrWhiteSpace(item.PlannedFileName)
            ? item.OriginalFileName
            : FilenameSanitizer.SanitizeSuggestedFileName(item.PlannedFileName, item.OriginalFileName);

        var targetFolder = item.IsKeepInPlace
            ? item.CurrentFolderPath
            : AutofilerDatabase.NormalizePath(item.PlannedDestinationFolder!);

        var targetFullPath = Path.Combine(targetFolder, targetFileName);
        var normSource = AutofilerDatabase.NormalizePath(item.CurrentFullPath);
        var normTarget = AutofilerDatabase.NormalizePath(targetFullPath);

        bool isSamePath = string.Equals(normSource, normTarget, StringComparison.OrdinalIgnoreCase);

        if (!isSamePath)
        {
            // Never overwrite an occupied destination!
            if (File.Exists(normTarget))
            {
                return new FilingOutcome
                {
                    QueueItemId = item.Id,
                    SourcePath = normSource,
                    DestinationPath = normTarget,
                    Succeeded = false,
                    IsDestinationConflict = true,
                    Message = $"Destination already exists and was preserved: {normTarget}"
                };
            }

            try
            {
                // Create accepted new folder / target folder ONLY when filing takes place
                if (!Directory.Exists(targetFolder))
                    Directory.CreateDirectory(targetFolder);

                _selfMoves.RegisterExpectedPath(normTarget);
                File.Move(normSource, normTarget, overwrite: false);
                _selfMoves.RegisterExpectedPath(normTarget);
            }
            catch (Exception ex)
            {
                return new FilingOutcome
                {
                    QueueItemId = item.Id,
                    SourcePath = normSource,
                    DestinationPath = normTarget,
                    Succeeded = false,
                    Message = $"Could not move file: {ex.Message}"
                };
            }
        }

        var actionType = isSamePath
            ? HistoryActionType.KeptInPlace
            : isAutoFiled
                ? HistoryActionType.AutoFiled
                : HistoryActionType.Filed;

        string moveNote = actionType switch
        {
            HistoryActionType.KeptInPlace => isAutoFiled
                ? "Already in target destination (auto-verified by monitored folder)"
                : "Marked reviewed in current location",
            HistoryActionType.AutoFiled => autoFileScore.HasValue
                ? $"Auto-filed by monitored folder ({(int)Math.Round(Math.Clamp(autoFileScore.Value, 0.0, 1.0) * 100)}% confidence)"
                : "Auto-filed by monitored folder",
            _ => "Filed from queue"
        };

        HistoryEntry history;
        if (!string.IsNullOrWhiteSpace(item.HistoryEntryId) && _db.GetHistoryEntry(item.HistoryEntryId) is { } existingHistory)
        {
            history = existingHistory;
            history.CurrentFullPath = normTarget;
            history.CurrentFolderPath = targetFolder;
            history.CurrentFileName = targetFileName;
            history.LastActionType = isSamePath ? HistoryActionType.KeptInPlace : HistoryActionType.Corrected;
            history.LastFilingBatchId = batchId;
            history.DestinationCandidates = item.DestinationCandidates.ToList();
            history.MoveChain.Add(new MoveRecord
            {
                FromPath = normSource,
                ToPath = normTarget,
                ActionType = history.LastActionType,
                Note = isSamePath ? "Reviewed in place after reprocessing" : "Moved after reprocessing"
            });
        }
        else
        {
            history = new HistoryEntry
            {
                OriginalFullPath = normSource,
                OriginalFolderPath = item.CurrentFolderPath,
                OriginalFileName = item.OriginalFileName,
                CurrentFullPath = normTarget,
                CurrentFolderPath = targetFolder,
                CurrentFileName = targetFileName,
                LastActionType = actionType,
                RootPath = item.RootPath,
                ProfileId = item.ProfileId,
                MonitoredFolderId = item.MonitoredFolderId,
                LastFilingBatchId = batchId,
                DestinationCandidates = item.DestinationCandidates.ToList(),
                MoveChain = new List<MoveRecord>
                {
                    new()
                    {
                        FromPath = normSource,
                        ToPath = normTarget,
                        ActionType = actionType,
                        Note = moveNote
                    }
                }
            };
        }

        _db.SaveHistoryEntry(history);
        _db.DeleteQueueItem(item.Id);
        item.Status = QueueItemStatus.Filed;

        return new FilingOutcome
        {
            QueueItemId = item.Id,
            SourcePath = normSource,
            DestinationPath = normTarget,
            Succeeded = true,
            Message = actionType switch
            {
                HistoryActionType.KeptInPlace => $"Marked reviewed in place: {normTarget}",
                HistoryActionType.AutoFiled => $"Auto-filed to {normTarget}",
                _ => $"Filed to {normTarget}"
            },
            HistoryEntry = history
        };
    }

    public FilingOutcome MoveHistoryItem(HistoryEntry entry, string newDestinationFolder, string? newFileName = null)
    {
        var currentPath = AutofilerDatabase.NormalizePath(entry.CurrentFullPath);
        if (!File.Exists(currentPath))
        {
            return new FilingOutcome
            {
                SourcePath = currentPath,
                Succeeded = false,
                Message = $"Cannot move file because it was not found at {currentPath}."
            };
        }

        var targetFolder = AutofilerDatabase.NormalizePath(newDestinationFolder);
        var targetName = string.IsNullOrWhiteSpace(newFileName)
            ? entry.CurrentFileName
            : FilenameSanitizer.SanitizeSuggestedFileName(newFileName, entry.CurrentFileName);

        var targetPath = AutofilerDatabase.NormalizePath(Path.Combine(targetFolder, targetName));

        if (string.Equals(currentPath, targetPath, StringComparison.OrdinalIgnoreCase))
        {
            return new FilingOutcome
            {
                SourcePath = currentPath,
                DestinationPath = targetPath,
                Succeeded = false,
                Message = "File is already at that destination."
            };
        }

        if (File.Exists(targetPath))
        {
            return new FilingOutcome
            {
                SourcePath = currentPath,
                DestinationPath = targetPath,
                Succeeded = false,
                Message = $"Cannot move: destination already exists and was preserved ({targetPath})."
            };
        }

        try
        {
            if (!Directory.Exists(targetFolder))
                Directory.CreateDirectory(targetFolder);

            _selfMoves.RegisterExpectedPath(targetPath);
            File.Move(currentPath, targetPath, overwrite: false);
            _selfMoves.RegisterExpectedPath(targetPath);
        }
        catch (Exception ex)
        {
            return new FilingOutcome
            {
                SourcePath = currentPath,
                DestinationPath = targetPath,
                Succeeded = false,
                Message = $"Move failed: {ex.Message}"
            };
        }

        entry.CurrentFullPath = targetPath;
        entry.CurrentFolderPath = targetFolder;
        entry.CurrentFileName = targetName;
        entry.LastActionType = HistoryActionType.Corrected;
        entry.MoveChain.Add(new MoveRecord
        {
            FromPath = currentPath,
            ToPath = targetPath,
            ActionType = HistoryActionType.Corrected,
            Note = "Moved to another destination from history"
        });
        _db.SaveHistoryEntry(entry);

        return new FilingOutcome
        {
            SourcePath = currentPath,
            DestinationPath = targetPath,
            Succeeded = true,
            Message = $"Moved to {targetPath}",
            HistoryEntry = entry
        };
    }

    public UndoPreview PreviewUndo(HistoryEntry entry)
    {
        var activeMove = GetMostRecentUndoableMove(entry);
        if (activeMove is null)
        {
            return new UndoPreview
            {
                HistoryEntryId = entry.Id,
                DisplayFileName = entry.CurrentFileName,
                CanUndo = false,
                ReasonIfCannotUndo = "No previous file move is available to undo.",
                CurrentPath = entry.CurrentFullPath
            };
        }

        var currentPath = AutofilerDatabase.NormalizePath(entry.CurrentFullPath);
        var restorePath = AutofilerDatabase.NormalizePath(activeMove.FromPath);
        bool currentExists = File.Exists(currentPath);
        bool targetOccupied = File.Exists(restorePath) &&
            !string.Equals(currentPath, restorePath, StringComparison.OrdinalIgnoreCase);

        var preview = new UndoPreview
        {
            HistoryEntryId = entry.Id,
            DisplayFileName = entry.CurrentFileName,
            CurrentPath = currentPath,
            RestorePath = restorePath,
            CurrentFileExists = currentExists,
            RestorePathIsOccupied = targetOccupied,
            ActionBeingUndone = activeMove.ActionType,
            CanUndo = currentExists && !targetOccupied
        };

        if (!currentExists)
            preview.ReasonIfCannotUndo = $"Current file was not found at {currentPath}.";
        else if (targetOccupied)
            preview.ReasonIfCannotUndo = $"Cannot restore because another file already exists at {restorePath}.";

        return preview;
    }

    public BatchFilingResult UndoBatch(IEnumerable<HistoryEntry> entries)
    {
        var result = new BatchFilingResult();
        foreach (var entry in entries.ToList())
        {
            result.Outcomes.Add(UndoLastMove(entry));
        }
        return result;
    }

    public FilingOutcome UndoLastMove(HistoryEntry entry)
    {
        var preview = PreviewUndo(entry);
        if (!preview.CanUndo)
        {
            return new FilingOutcome
            {
                SourcePath = preview.CurrentPath,
                DestinationPath = preview.RestorePath,
                Succeeded = false,
                Message = preview.ReasonIfCannotUndo
            };
        }

        try
        {
            var restoreDir = Path.GetDirectoryName(preview.RestorePath);
            if (!string.IsNullOrWhiteSpace(restoreDir) && !Directory.Exists(restoreDir))
                Directory.CreateDirectory(restoreDir);

            _selfMoves.RegisterExpectedPath(preview.RestorePath);
            File.Move(preview.CurrentPath, preview.RestorePath, overwrite: false);
            _selfMoves.RegisterExpectedPath(preview.RestorePath);
        }
        catch (Exception ex)
        {
            return new FilingOutcome
            {
                SourcePath = preview.CurrentPath,
                DestinationPath = preview.RestorePath,
                Succeeded = false,
                Message = $"Undo failed: {ex.Message}"
            };
        }

        entry.CurrentFullPath = preview.RestorePath;
        entry.CurrentFolderPath = Path.GetDirectoryName(preview.RestorePath) ?? string.Empty;
        entry.CurrentFileName = Path.GetFileName(preview.RestorePath);
        entry.LastActionType = HistoryActionType.Undone;
        entry.MoveChain.Add(new MoveRecord
        {
            FromPath = preview.CurrentPath,
            ToPath = preview.RestorePath,
            ActionType = HistoryActionType.Undone,
            Note = preview.ActionBeingUndone == HistoryActionType.AutoFiled
                ? "Undid auto-filed move"
                : $"Undid {preview.ActionBeingUndone.ToString().ToLowerInvariant()} move"
        });
        _db.SaveHistoryEntry(entry);

        return new FilingOutcome
        {
            SourcePath = preview.CurrentPath,
            DestinationPath = preview.RestorePath,
            Succeeded = true,
            Message = $"Restored file to {preview.RestorePath}",
            HistoryEntry = entry
        };
    }

    private static MoveRecord? GetMostRecentUndoableMove(HistoryEntry entry)
    {
        var stack = new Stack<MoveRecord>();
        foreach (var rec in entry.MoveChain)
        {
            if (rec.ActionType is HistoryActionType.Filed or HistoryActionType.AutoFiled or HistoryActionType.Corrected)
            {
                if (!string.Equals(rec.FromPath, rec.ToPath, StringComparison.OrdinalIgnoreCase))
                    stack.Push(rec);
            }
            else if (rec.ActionType == HistoryActionType.Undone)
            {
                if (stack.Count > 0)
                    stack.Pop();
            }
        }
        return stack.Count > 0 ? stack.Pop() : null;
    }
}
