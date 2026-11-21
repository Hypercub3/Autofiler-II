using System.Windows;
using Autofiler.Core.Models;

namespace Autofiler.App.Dialogs;

public partial class UndoPreviewDialog : Window
{
    public UndoPreviewDialog(UndoPreview preview)
    {
        InitializeComponent();
        CurrentPathText.Text = preview.CurrentPath;
        RestoreNameText.Text = preview.RestoreFileName;
        RestorePathText.Text = preview.RestorePath;

        if (!preview.CanUndo)
        {
            WarningBanner.Visibility = Visibility.Visible;
            WarningText.Text = preview.ReasonIfCannotUndo;
            RestoreBtn.IsEnabled = false;
        }
    }

    private void RestoreBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
