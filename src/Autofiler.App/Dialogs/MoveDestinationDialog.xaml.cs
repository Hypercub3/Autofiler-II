using System.IO;
using System.Windows;
using System.Windows.Controls;
using Autofiler.Core.Models;
using WinForms = System.Windows.Forms;

namespace Autofiler.App.Dialogs;

public partial class MoveDestinationDialog : Window
{
    public string SelectedDestinationFolder => DestinationBox.Text.Trim();

    public MoveDestinationDialog(HistoryEntry entry)
    {
        InitializeComponent();
        CurrentFileText.Text = $"Current location: {entry.CurrentFullPath}";

        var alternatives = entry.DestinationCandidates
            .Where(c => !string.Equals(c.FolderPath, entry.CurrentFolderPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        CandidatesList.ItemsSource = alternatives;
        if (alternatives.Count > 0)
            CandidatesList.SelectedIndex = 0;
    }

    private void CandidatesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CandidatesList.SelectedItem is DestinationCandidate cand)
        {
            DestinationBox.Text = cand.FolderPath;
        }
    }

    private void BrowseBtn_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new WinForms.FolderBrowserDialog
        {
            Description = "Choose a destination folder",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (Directory.Exists(DestinationBox.Text))
            dlg.SelectedPath = DestinationBox.Text;

        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
            DestinationBox.Text = dlg.SelectedPath;
    }

    private void ConfirmBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SelectedDestinationFolder))
        {
            System.Windows.MessageBox.Show(this, "Please select or enter a destination folder.", "Destination Required",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }
}
