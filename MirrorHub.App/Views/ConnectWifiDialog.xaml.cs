using System.Windows;
using System.Windows.Controls;
using MirrorHub.App.Controls;
using MirrorHub.Core.Adb;

namespace MirrorHub.App.Views;

public partial class ConnectWifiDialog : Window
{
    /// <summary>
    /// The validated address, normalised. Callers get "192.168.1.42:5555" even
    /// if the user typed "192.168.1.42", so adb never sees a half-address.
    /// </summary>
    public string HostPort { get; private set; } = string.Empty;

    private void OnPair(object sender, RoutedEventArgs e)
    {
        new PairWifiDialog { Owner = this }.ShowDialog();
        _ = App.MainVm.RefreshDevicesAsync();
        HostBox.Focus();
    }

    public ConnectWifiDialog()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ShowRecents();
            HostBox.Focus();
        };
    }

    /// <summary>
    /// Lists the addresses this computer has connected to before.
    ///
    /// The age is shown because the question a recents list answers is "is
    /// this still likely to be right", and an address from three weeks ago
    /// probably is not — DHCP will have moved it.
    /// </summary>
    private void ShowRecents()
    {
        var now = DateTime.Now;
        var recents = App.MainVm.Settings.RecentConnections;

        RecentsList.ItemsSource = recents
            .Select(r => new
            {
                r.HostPort,
                Label = RecentConnections.Describe(r),
                Age = RecentConnections.LastUsedText(r, now),
                Announcement = $"Connect to {RecentConnections.Describe(r)}, " +
                               $"last used {RecentConnections.LastUsedText(r, now)}",
                ForgetAnnouncement = $"Forget {RecentConnections.Describe(r)}",
            })
            .ToList();

        RecentsSection.Visibility = recents.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        // With nothing remembered, the address box is the only thing here and
        // does not need a heading telling it apart from a list that is absent.
        ManualHeading.Text = recents.Count > 0 ? "Or type an address" : "Device IP:Port";
    }

    private void OnUseRecent(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string hostPort }) return;

        // Through the same validation as a typed address. A remembered value
        // is not automatically a valid one - settings files get edited.
        HostBox.Text = hostPort;
        if (Validate()) DialogResult = true;
    }

    private void OnForgetRecent(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string hostPort }) return;

        var settings = App.MainVm.Settings;
        settings.RecentConnections = RecentConnections.Forget(settings.RecentConnections, hostPort);
        App.MainVm.SaveSettings(settings);

        ShowRecents();
    }

    /// <summary>
    /// Validate on blur, not on every keystroke: an address is invalid for most
    /// of the time it takes to type one, and flagging it while the user is
    /// mid-word is noise rather than help.
    /// </summary>
    private void OnHostLostFocus(object sender, RoutedEventArgs e) => Validate();

    /// <summary>
    /// Once a field has shown an error it re-validates as the user types, so
    /// the message clears the moment it is fixed rather than waiting for
    /// another blur.
    /// </summary>
    private void OnHostChanged(object sender, TextChangedEventArgs e)
    {
        if (FieldState.GetHasError(HostBox)) Validate();
    }

    private bool Validate()
    {
        if (DeviceAddress.TryParse(HostBox.Text, out var address, out var error))
        {
            HostPort = address.ToString();
            ShowError(null);
            return true;
        }

        HostPort = string.Empty;
        ShowError(error);
        return false;
    }

    private void ShowError(string? message)
    {
        FieldState.SetError(HostBox, message);
        HostError.Text = message ?? string.Empty;
        HostError.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnConnect(object sender, RoutedEventArgs e)
    {
        // The dialog stays open on a bad address with the text intact. Losing a
        // typed address because one character was wrong is the kind of small
        // cruelty that makes people avoid a feature.
        if (!Validate())
        {
            HostBox.Focus();
            HostBox.SelectAll();
            return;
        }

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
