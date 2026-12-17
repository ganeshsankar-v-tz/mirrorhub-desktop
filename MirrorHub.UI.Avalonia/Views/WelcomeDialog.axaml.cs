using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using MirrorHub.UI.Avalonia.ViewModels;

namespace MirrorHub.UI.Avalonia.Views;

public partial class WelcomeDialog : Window
{
    public WelcomeDialog()
    {
        InitializeComponent();
    }

    public WelcomeDialog(WelcomeViewModel vm) : this()
    {
        DataContext = vm;

        // The view model decides when it is done — it has the Finish rules and
        // the settings to write. The window only obeys.
        vm.Finished += Close;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
