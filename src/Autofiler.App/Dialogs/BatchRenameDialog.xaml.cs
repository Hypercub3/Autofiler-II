using System.Windows;
using Autofiler.Core.Models;
using Autofiler.Core.Services;

namespace Autofiler.App.Dialogs;

public partial class BatchRenameDialog : Window
{
    private readonly IReadOnlyList<QueueItem> _items;

    public string PrefixText => PrefixBox.Text;
    public string SuffixText => SuffixBox.Text;
    public string FindText => FindBox.Text;
    public string ReplaceText => ReplaceBox.Text;
    public bool IsCaseSensitive => CaseSensitiveCheck.IsChecked == true;
    public bool UseOriginalNameAsBase => UseOriginalRadio.IsChecked == true;

    public BatchRenameDialog(IReadOnlyList<QueueItem> items)
    {
        _items = items;
        InitializeComponent();

        SubtitleText.Text =
            $"Adjust planned filenames for {items.Count} selected item(s). Original file extensions are always preserved, and files on disk are not renamed until you click File.";

        Loaded += (_, _) =>
        {
            UpdatePreview();
            PrefixBox.Focus();
        };
    }

    private void RuleInput_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var rows = new List<BatchRenameRowVm>(_items.Count);
        int changedCount = 0;

        foreach (var item in _items)
        {
            var nextName = FilenameSanitizer.ApplyBatchRename(
                item.PlannedFileName,
                item.OriginalFileName,
                PrefixBox.Text,
                SuffixBox.Text,
                FindBox.Text,
                ReplaceBox.Text,
                caseSensitive: CaseSensitiveCheck.IsChecked == true,
                useOriginalNameAsBase: UseOriginalRadio.IsChecked == true);

            bool changed = !string.Equals(nextName, item.PlannedFileName, StringComparison.Ordinal);
            if (changed)
                changedCount++;

            rows.Add(new BatchRenameRowVm(item.PlannedFileName, nextName, changed));
        }

        PreviewGrid.ItemsSource = rows;
        PreviewSummaryText.Text = $"{changedCount} of {_items.Count} filename(s) will change";
        ApplyBtn.Content = changedCount == 1 ? "Apply 1 Rename" : $"Apply {changedCount} Renames";
        ApplyBtn.IsEnabled = changedCount > 0;
    }

    private void ApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private sealed class BatchRenameRowVm
    {
        public string StatusText { get; }
        public string CurrentName { get; }
        public string NewName { get; }

        public BatchRenameRowVm(string currentName, string newName, bool changed)
        {
            StatusText = changed ? "Changed" : "Unchanged";
            CurrentName = currentName;
            NewName = newName;
        }
    }
}
