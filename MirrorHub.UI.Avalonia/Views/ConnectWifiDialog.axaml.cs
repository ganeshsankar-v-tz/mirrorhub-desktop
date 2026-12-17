using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace MirrorHub.UI.Avalonia.Views;

public partial class ConnectWifiDialog : Window
{
    public ConnectWifiDialog()
    {
        InitializeComponent();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private async void OnPair(object? sender, RoutedEventArgs e)
    {
        if (App.Adb is null) return;
        await new PairWifiDialog { DataContext = new ViewModels.PairWifiViewModel(App.Adb) }
            .ShowDialog(this);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
