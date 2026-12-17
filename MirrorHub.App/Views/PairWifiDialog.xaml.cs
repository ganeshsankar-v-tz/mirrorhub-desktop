using System.Windows;
using System.Windows.Media;
using MirrorHub.App.Controls;
using MirrorHub.Core.Adb;

namespace MirrorHub.App.Views;

/// <summary>
/// Pairing, four steps at a time.
///
/// The sequencing and the validation live in <see cref="PairingFlow"/>, which
/// has no window and is therefore testable. This class moves panels around and
/// talks to adb.
/// </summary>
public partial class PairWifiDialog : Window
{
    private static readonly Random _rng = new();

    private readonly PairingFlow _flow = new();
    private AdbMdnsPairingServer? _pairingServer;

    public PairWifiDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => Render();
        Closed += async (_, _) => await StopPairingServerAsync();
    }

    // ----- Step machinery ---------------------------------------------------

    private void Render()
    {
        PositionText.Text = _flow.Position;
        TitleText.Text = PairingFlow.TitleOf(_flow.Step);

        var qr = _flow.Step == PairingStep.Pair && _flow.Route == PairingRoute.Qr;
        var code = _flow.Step == PairingStep.Pair && _flow.Route == PairingRoute.Code;

        StepPrepare.Visibility = Vis(_flow.Step == PairingStep.Prepare);
        StepChoose.Visibility = Vis(_flow.Step == PairingStep.Choose);
        StepQr.Visibility = Vis(qr);
        StepCode.Visibility = Vis(code);
        StepDone.Visibility = Vis(_flow.Step == PairingStep.Done);

        BackBtn.Visibility = Vis(_flow.Step != PairingStep.Prepare
                                 && _flow.Step != PairingStep.Done);

        // The choice step has no Next: its two buttons *are* the choice, and a
        // disabled Next beside them would just be a thing to wonder about.
        NextBtn.Visibility = Vis(_flow.Step != PairingStep.Choose);
        NextBtn.IsEnabled = _flow.Step == PairingStep.Done || _flow.CanAdvance;

        NextLabel.Text = _flow.Step switch
        {
            PairingStep.Prepare => "It's on — next",
            PairingStep.Pair when code => "Pair",
            PairingStep.Done => "Done",
            _ => "Next",
        };

        // The button's content is a panel, so WPF derives no name from it. The
        // markup declares "Next" as the rest name; this keeps it true as the
        // label changes with the step.
        System.Windows.Automation.AutomationProperties.SetName(NextBtn, NextLabel.Text);

        CloseBtn.Visibility = Vis(_flow.Step != PairingStep.Done);

        // A complaint about a field the user has not reached yet is noise; one
        // about a field they have left empty and not touched is nagging.
        ResultText.Visibility = Visibility.Collapsed;

        if (qr) _ = StartQrAsync();
        else _ = StopPairingServerAsync();
    }

    private static Visibility Vis(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private void OnBack(object sender, RoutedEventArgs e)
    {
        _flow.Back();
        Render();
    }

    private void OnChooseQr(object sender, RoutedEventArgs e)
    {
        _flow.Choose(PairingRoute.Qr);
        Render();
    }

    private void OnChooseCode(object sender, RoutedEventArgs e)
    {
        _flow.Choose(PairingRoute.Code);
        Render();
    }

    private void OnFieldChanged(object sender, RoutedEventArgs e)
    {
        _flow.Address = PairHostBox.Text.Trim();
        _flow.Code = CodeBox.Text.Trim();
        NextBtn.IsEnabled = _flow.CanAdvance;
    }

    private async void OnNext(object sender, RoutedEventArgs e)
    {
        if (_flow.Step == PairingStep.Done)
        {
            DialogResult = true;
            return;
        }

        if (_flow.Step == PairingStep.Pair && _flow.Route == PairingRoute.Code)
        {
            await PairWithCodeAsync();
            return;
        }

        _flow.Advance();
        Render();
    }

    // ----- The manual route -------------------------------------------------

    private async Task PairWithCodeAsync()
    {
        if (_flow.Problem is { } problem)
        {
            Show(problem, "Warn");
            return;
        }

        var connect = ConnectHostBox.Text.Trim();

        NextBtn.IsEnabled = false;
        Show("Pairing…", "Fg2");

        try
        {
            var (ok, output) = await App.MainVm.PairWifiAsync(
                _flow.Address, _flow.Code,
                string.IsNullOrWhiteSpace(connect) ? null : connect);

            if (ok)
            {
                Succeed(_flow.Address, connect);
                return;
            }

            // adb's own words. They are usually specific, and paraphrasing
            // them would lose the part that says what went wrong.
            Show(output, "Danger");
        }
        catch (Exception ex)
        {
            Show(ex.Message, "Danger");
        }
        finally
        {
            NextBtn.IsEnabled = _flow.CanAdvance;
        }
    }

    private void Succeed(string address, string? connect)
    {
        _flow.Advance();
        Render();

        DoneTitle.Text = $"Paired with {address}";
        DoneDetail.Text = string.IsNullOrWhiteSpace(connect)
            ? "The device is paired. Use Connect over Wi-Fi to start mirroring it — " +
              "pairing is remembered, so this only has to be done once per device."
            : $"Paired and connected to {connect}. It should appear in the device list.";
    }

    // ----- The QR route -----------------------------------------------------

    private async Task StartQrAsync()
    {
        if (_pairingServer is not null) return;

        // MirrorHub chooses the code in this route, which is exactly why the
        // manual route must not offer to generate one: there, the phone
        // chooses it.
        var code = _rng.Next(0, 1_000_000).ToString("D6");
        var service = $"MirrorHub_{Guid.NewGuid().ToString("N")[..8]}";

        try
        {
            QrImage.Source = QrHelper.Render(QrHelper.AdbPairPayload(service, code));
            QrHint.Text = "Waiting for the phone to scan…";

            _pairingServer = new AdbMdnsPairingServer(service, code, App.Adb);

            _pairingServer.PairSuccess += (_, hostPort) => Dispatcher.Invoke(() =>
            {
                Succeed(hostPort, hostPort);
            });

            _pairingServer.PairFailed += (_, err) => Dispatcher.Invoke(() =>
            {
                QrHint.Text = "That did not work. Go back and try typing the code instead.";
                Show(err, "Danger");
            });

            _pairingServer.Start();
        }
        catch (Exception ex)
        {
            QrImage.Source = null;
            QrHint.Text = "The QR code could not be prepared: " + ex.Message;
        }

        await Task.CompletedTask;
    }

    private async Task StopPairingServerAsync()
    {
        if (_pairingServer is null) return;

        var server = _pairingServer;
        _pairingServer = null;
        await server.DisposeAsync();
    }

    // ----- Shared -----------------------------------------------------------

    private void Show(string text, string brushKey)
    {
        ResultText.Text = text;
        ResultText.Foreground = (Brush)FindResource(brushKey);
        ResultText.Visibility = Visibility.Visible;
    }

    private async void OnClose(object sender, RoutedEventArgs e)
    {
        await StopPairingServerAsync();
        DialogResult = false;
    }
}
