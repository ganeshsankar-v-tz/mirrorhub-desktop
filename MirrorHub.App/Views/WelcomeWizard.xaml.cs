using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using MirrorHub.Core.Access;

namespace MirrorHub.App.Views;

public partial class WelcomeWizard : Window
{
    private readonly StackPanel[] _pages;
    private int _index;

    /// <summary>Devices detected on Page 3, so it can display them without touching the main VM.</summary>
    public ObservableCollection<object> DetectedDevices { get; } = new();

    public WelcomeWizard()
    {
        InitializeComponent();
        _pages = new[] { Page1, Page2, Page3, Page4 };
        DetectList.ItemsSource = DetectedDevices;
        Show(0);
    }

    private void Show(int i)
    {
        _index = Math.Clamp(i, 0, _pages.Length - 1);
        for (var p = 0; p < _pages.Length; p++)
            _pages[p].Visibility = p == _index ? Visibility.Visible : Visibility.Collapsed;

        StepText.Text  = $"Step {_index + 1} of {_pages.Length}";
        BackBtn.IsEnabled = _index > 0;
        NextBtn.Content   = _index == _pages.Length - 1 ? "Finish" : "Next";
    }

    private void OnBack(object sender, RoutedEventArgs e) => Show(_index - 1);

    private void OnNext(object sender, RoutedEventArgs e)
    {
        if (_index < _pages.Length - 1) { Show(_index + 1); return; }

        // Finish
        var settings = App.MainVm.Settings;
        settings.FirstRunCompleted = DontShowAgainBox.IsChecked == true;
        App.MainVm.SaveSettings(settings);
        DialogResult = true;
    }

    private async void OnDetect(object sender, RoutedEventArgs e)
    {
        DetectStatus.Text = "Refreshing…";
        try
        {
            await App.MainVm.RefreshDevicesAsync();
            DetectedDevices.Clear();
            foreach (var d in App.MainVm.Devices) DetectedDevices.Add(d);

            DetectStatus.Text = App.MainVm.Devices.Count switch
            {
                0     => "No devices found yet.",
                1     => "1 device detected.",
                var n => $"{n} devices detected.",
            };
        }
        catch (Exception ex)
        {
            DetectStatus.Text = "adb error: " + ex.Message;
        }
    }
}