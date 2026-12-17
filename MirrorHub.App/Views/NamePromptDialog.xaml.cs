using System.Windows;

namespace MirrorHub.App.Views;

/// <summary>
/// A single-line name prompt with validation, used wherever the app needs a
/// user-supplied label (workspace presets, device groups).
/// </summary>
public partial class NamePromptDialog : Window
{
    /// <summary>Names already taken, rejected as duplicates. Case-insensitive.</summary>
    private readonly IReadOnlyCollection<string> _existingNames;

    /// <summary>The trimmed name the user entered.</summary>
    public string EnteredName => NameBox.Text.Trim();

    public NamePromptDialog(
        string title,
        string prompt,
        string initialValue = "",
        IReadOnlyCollection<string>? existingNames = null)
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        NameBox.Text = initialValue;
        _existingNames = existingNames ?? Array.Empty<string>();

        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(EnteredName))
        {
            ShowError("Enter a name.");
            return;
        }

        // Caught here rather than silently overwriting, which is what the
        // InputBox this replaces used to do.
        if (_existingNames.Any(n => string.Equals(n, EnteredName, StringComparison.OrdinalIgnoreCase)))
        {
            ShowError($"'{EnteredName}' already exists. Pick another name.");
            return;
        }

        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        NameBox.Focus();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
