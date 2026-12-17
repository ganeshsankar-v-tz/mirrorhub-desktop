using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MirrorHub.Core.Models;

namespace MirrorHub.App.Views;

/// <summary>
/// Type once, send to several devices.
///
/// The target set is visible and editable, and every result is per device.
/// Before T23 this dialog sent to every mirroring device with no way to see
/// the list or change it, and reported "Sent to 3 device(s), 1 failed" — which
/// tells you a device failed but not which one, so the only way to find out
/// was to try them one at a time.
/// </summary>
public partial class BroadcastDialog : Window
{
    private readonly BroadcastTargets _targets = new();

    public BroadcastDialog()
    {
        InitializeComponent();

        TargetList.ItemsSource = _targets.Items;

        Loaded += (_, _) =>
        {
            RefreshTargets();
            TextBox.Focus();
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                OnSend(this, new RoutedEventArgs());
                e.Handled = true;
            }
        };
    }

    private void RefreshTargets()
    {
        _targets.Reconcile(App.MainVm.MirroringSerials
            .Select(s => (Serial: s, Name: App.MainVm.DisplayNameFor(s))));

        var any = _targets.Items.Count > 0;
        NoTargets.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        TargetScroll.Visibility = any ? Visibility.Visible : Visibility.Collapsed;

        UpdateScopeLabels();
    }

    /// <summary>
    /// Every button says how many devices it will reach, before it is pressed
    /// rather than in a sentence afterwards.
    /// </summary>
    private void UpdateScopeLabels()
    {
        var n = _targets.SelectedCount;

        SendLabel.Text = StatusLabels.SendTo(n);
        SendBtn.IsEnabled = n > 0;
        System.Windows.Automation.AutomationProperties.SetName(SendBtn, SendLabel.Text);

        TargetsHeading.Text = n == _targets.Items.Count && n > 0
            ? $"Send to all {n} mirroring"
            : $"Send to {n} of {_targets.Items.Count} mirroring";

        foreach (var (button, key) in new[]
                 {
                     (HomeBtn, "Home"), (BackBtn, "Back"),
                     (RecentsBtn, "Recents"), (PowerBtn, "Power"),
                 })
        {
            var label = StatusLabels.KeyTo(key, n);
            button.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.IsEnabled = n > 0;
        }
    }

    private void OnTargetToggled(object sender, RoutedEventArgs e) => UpdateScopeLabels();

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        _targets.SetAll(true);
        UpdateScopeLabels();
    }

    private void OnSelectNone(object sender, RoutedEventArgs e)
    {
        _targets.SetAll(false);
        UpdateScopeLabels();
    }

    private async void OnSend(object sender, RoutedEventArgs e)
    {
        var text = TextBox.Text;
        if (string.IsNullOrEmpty(text))
        {
            Show("Type something first.", "Warn");
            return;
        }

        var targets = _targets.Selected;
        if (targets.Count == 0)
        {
            Show("Choose at least one device.", "Warn");
            return;
        }

        // Old outcomes go first, or a device that failed last time still looks
        // failed while this attempt is in flight.
        _targets.ClearOutcomes();
        foreach (var t in targets) t.Outcome = SendOutcome.Sending;

        SendBtn.IsEnabled = false;
        Show(StatusLabels.BatchProgress(0, targets.Count), "Fg2");

        try
        {
            var results = await App.MainVm.BroadcastTextAsync(
                text, targets.Select(t => t.Serial));

            var succeeded = 0;
            var failed = 0;

            foreach (var t in targets)
            {
                // A device that vanished mid-send has no entry at all, which
                // is a failure the summary must not quietly drop.
                if (!results.TryGetValue(t.Serial, out var outcome))
                {
                    t.Fail("no longer mirroring");
                    failed++;
                }
                else if (outcome == "ok")
                {
                    t.Outcome = SendOutcome.Succeeded;
                    succeeded++;
                }
                else
                {
                    t.Fail(outcome);
                    failed++;
                }
            }

            Show(StatusLabels.BatchResult(succeeded, failed),
                 failed == 0 ? "Success" : "Warn");
        }
        catch (Exception ex)
        {
            foreach (var t in targets) t.Fail(ex.Message);
            Show(ex.Message, "Danger");
        }
        finally
        {
            UpdateScopeLabels();
        }
    }

    private async void OnSendHome(object sender, RoutedEventArgs e) => await SendKeyAsync(3, "Home");
    private async void OnSendBack(object sender, RoutedEventArgs e) => await SendKeyAsync(4, "Back");
    private async void OnSendRecents(object sender, RoutedEventArgs e) => await SendKeyAsync(187, "Recents");
    private async void OnSendPower(object sender, RoutedEventArgs e) => await SendKeyAsync(26, "Power");

    private async Task SendKeyAsync(int keyCode, string keyName)
    {
        var targets = _targets.Selected;
        if (targets.Count == 0)
        {
            Show("Choose at least one device.", "Warn");
            return;
        }

        _targets.ClearOutcomes();

        var succeeded = 0;
        var failed = 0;

        // One at a time so each device gets its own result. Firing them all at
        // once and reporting a single exception is what produced "1 failed"
        // with no name attached.
        foreach (var t in targets)
        {
            try
            {
                await App.MainVm.KeyEventAsync(t.Serial, keyCode);
                t.Outcome = SendOutcome.Succeeded;
                succeeded++;
            }
            catch (Exception ex)
            {
                t.Fail(ex.Message);
                failed++;
            }
        }

        Show($"{keyName}: {StatusLabels.BatchResult(succeeded, failed)}",
             failed == 0 ? "Success" : "Warn");
    }

    private void Show(string text, string brushKey)
    {
        ResultsText.Text = text;
        ResultsText.Foreground = (Brush)FindResource(brushKey);
        ResultsText.Visibility = Visibility.Visible;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
