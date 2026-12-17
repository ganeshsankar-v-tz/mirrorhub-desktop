using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using MirrorHub.UI.Avalonia.Controls;
using MirrorHub.UI.Avalonia.ViewModels;

namespace MirrorHub.UI.Avalonia.Views;

public partial class PairWifiDialog : Window
{
    public PairWifiDialog()
    {
        InitializeComponent();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not PairWifiViewModel vm) return;

        vm.StartQrPairing();

        // Rendered here rather than bound, because turning a payload into a
        // bitmap is the view's job and keeps the view model free of any
        // imaging type.
        var host = this.FindControl<Image>("QrImage");
        if (host is not null && vm.QrPayload is { } payload)
            host.Source = QrHelper.Render(payload);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);

        // Stops the mDNS advertisement. Leaving it running would keep answering
        // scans with a code nobody is waiting on.
        if (DataContext is PairWifiViewModel vm)
            _ = vm.DisposeAsync();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
