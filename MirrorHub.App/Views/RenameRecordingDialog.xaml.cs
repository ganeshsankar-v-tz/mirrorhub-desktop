using System.IO;
using System.Windows;

namespace MirrorHub.App.Views;

public partial class RenameRecordingDialog : Window
{
    public string NewBaseName => NameBox.Text.Trim();

    public RenameRecordingDialog(string currentBaseName, int segmentCount)
    {
        InitializeComponent();
        SubtitleText.Text = segmentCount == 1
            ? "This will rename 1 file."
            : $"This will rename {segmentCount} segment files.";
        NameBox.Text = currentBaseName;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NewBaseName))
        {
            MessageBox.Show(this, "Name cannot be empty.", "MirrorHub",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (NewBaseName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show(this, "Name contains invalid characters.", "MirrorHub",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}