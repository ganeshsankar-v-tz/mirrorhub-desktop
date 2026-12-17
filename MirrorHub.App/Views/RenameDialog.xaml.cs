using System.Windows;

namespace MirrorHub.App.Views;

public partial class RenameDialog : Window
{
    public string Serial { get; }
    public string? Alias => string.IsNullOrWhiteSpace(NameBox.Text) ? null : NameBox.Text.Trim();

    public RenameDialog(string serial, string? existingAlias)
    {
        InitializeComponent();
        Serial = serial;
        SerialText.Text = "Serial: " + serial;
        NameBox.Text = existingAlias ?? "";
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void OnSave(object sender, RoutedEventArgs e)
        => DialogResult = true;

    private void OnCancel(object sender, RoutedEventArgs e)
        => DialogResult = false;
}