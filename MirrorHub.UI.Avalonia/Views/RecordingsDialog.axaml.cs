using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using MirrorHub.UI.Avalonia.ViewModels;

namespace MirrorHub.UI.Avalonia.Views;

public partial class RecordingsDialog : Window
{
    public RecordingsDialog()
    {
        InitializeComponent();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is RecordingsViewModel vm)
            vm.RevealRequested += Reveal;
    }

    /// <summary>
    /// Opens the containing folder, selecting the file where the platform can.
    /// </summary>
    /// <remarks>
    /// Revealing rather than playing: MirrorHub has no video player, and
    /// handing the file to the system's own is both less code and what the
    /// user would have done next anyway.
    /// </remarks>
    private static void Reveal(string path)
    {
        try
        {
            var isFile = File.Exists(path);
            var directory = isFile ? Path.GetDirectoryName(path) : path;

            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe",
                    isFile ? $"/select,\"{path}\"" : $"\"{path}\"")
                { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start(new ProcessStartInfo("open", isFile ? $"-R \"{path}\"" : $"\"{path}\""));
            }
            else if (directory is not null)
            {
                Process.Start(new ProcessStartInfo("xdg-open", $"\"{directory}\""));
            }
        }
        catch
        {
            // Nothing useful to say: the folder is named in the dialog, and a
            // failed file-manager launch is not worth an error box.
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
