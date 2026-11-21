using System.Windows;
using Autofiler.Core.Models;

namespace Autofiler.App.Dialogs;

public partial class BatchUndoPreviewDialog : Window
{
    public List<string> EligibleHistoryEntryIds { get; }

    public BatchUndoPreviewDialog(IReadOnlyList<UndoPreview> previews)
    {
        InitializeComponent();

        EligibleHistoryEntryIds = previews
            .Where(p => p.CanUndo && !string.IsNullOrWhiteSpace(p.HistoryEntryId))
            .Select(p => p.HistoryEntryId)
            .ToList();

        int eligible = EligibleHistoryEntryIds.Count;
        int blocked = previews.Count - eligible;

        SummaryText.Text = $"{eligible} of {previews.Count} selected history entry(ies) can be restored to their previous location.";
        if (blocked > 0)
        {
            WarningBanner.Visibility = Visibility.Visible;
            WarningText.Text = eligible > 0
                ? $"{blocked} entry(ies) cannot be undone (missing file, occupied destination, or no undoable move) and will be skipped."
                : "None of the selected entries can be undone right now.";
        }

        PreviewGrid.ItemsSource = previews.Select(p => new BatchUndoRowVm(p)).ToList();

        RestoreBtn.Content = eligible == 1 ? "Undo 1 Move" : $"Undo {eligible} Moves";
        RestoreBtn.IsEnabled = eligible > 0;
    }

    private void RestoreBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private sealed class BatchUndoRowVm
    {
        public string StatusText { get; }
        public string DisplayFileName { get; }
        public string RestorePathDisplay { get; }
        public string Details { get; }

        public BatchUndoRowVm(UndoPreview preview)
        {
            StatusText = preview.CanUndo ? "Ready" : "Cannot Undo";
            DisplayFileName = string.IsNullOrWhiteSpace(preview.DisplayFileName)
                ? System.IO.Path.GetFileName(preview.CurrentPath)
                : preview.DisplayFileName;
            RestorePathDisplay = string.IsNullOrWhiteSpace(preview.RestorePath) ? "(N/A)" : preview.RestorePath;
            Details = preview.CanUndo
                ? $"Undo {preview.ActionBeingUndone.ToString().ToLowerInvariant()} move"
                : preview.ReasonIfCannotUndo;
        }
    }
}
