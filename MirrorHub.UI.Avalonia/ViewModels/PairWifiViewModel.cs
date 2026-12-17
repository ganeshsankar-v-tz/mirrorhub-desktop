using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Adb;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// Android 11+ wireless pairing, both ways round: scan a QR code from the
/// device, or type the six-digit code the device shows.
/// </summary>
public sealed partial class PairWifiViewModel : ObservableObject, IAsyncDisposable
{
    private readonly AdbService _adb;
    private AdbMdnsPairingServer? _mdnsServer;

    [ObservableProperty] private string _pairAddress = string.Empty;
    [ObservableProperty] private string _pairingCode = string.Empty;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isPaired;

    /// <summary>
    /// The payload for the QR code, in the exact shape Android's built-in
    /// scanner recognises.
    /// </summary>
    [ObservableProperty] private string? _qrPayload;

    /// <summary>Service name advertised over mDNS, which the QR code carries.</summary>
    public string ServiceName { get; }

    /// <summary>The six digits the device is told to expect.</summary>
    public string GeneratedCode { get; }

    public PairWifiViewModel(AdbService adb)
    {
        _adb = adb;

        // A fresh random code and service name per dialog: reusing either would
        // let a stale advertisement on the network satisfy a later pairing.
        GeneratedCode = Random.Shared.Next(0, 1_000_000).ToString("D6");
        ServiceName = "MirrorHub-" + Guid.NewGuid().ToString("N")[..8];
    }

    /// <summary>
    /// Starts advertising over mDNS so the device's QR scanner can find us,
    /// and publishes the payload for the view to render.
    /// </summary>
    public void StartQrPairing()
    {
        try
        {
            _mdnsServer = new AdbMdnsPairingServer(ServiceName, GeneratedCode, _adb);
            _mdnsServer.PairSuccess += (_, message) => OnPaired(message);
            _mdnsServer.PairFailed += (_, message) => Error = message;
            _mdnsServer.Start();

            QrPayload = AdbPairingPayloads.AdbPair(ServiceName, GeneratedCode);
            Status = "Scan this with the device: Developer options → Wireless debugging → Pair device with QR code.";
        }
        catch (Exception ex)
        {
            // mDNS needs a UDP socket and a multicast join, both of which a
            // firewall or a locked-down network can refuse. The manual path
            // below still works, so this is a degraded mode rather than a
            // failure.
            Error = $"QR pairing is unavailable ({ex.Message}). Enter the code manually instead.";
        }
    }

    public bool CanPair => !IsBusy
                        && DeviceAddress.IsValid(PairAddress)
                        && PairingCode.Trim().Length == 6;

    partial void OnPairAddressChanged(string value) => PairCommand.NotifyCanExecuteChanged();
    partial void OnPairingCodeChanged(string value) => PairCommand.NotifyCanExecuteChanged();
    partial void OnIsBusyChanged(bool value) => PairCommand.NotifyCanExecuteChanged();

    /// <summary>
    /// The manual path: the address and code the device shows under "Pair
    /// device with pairing code".
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPair))]
    private async Task PairAsync()
    {
        IsBusy = true;
        Error = null;
        Status = "Pairing…";

        try
        {
            if (!DeviceAddress.TryParse(PairAddress, out var address, out var parseError))
            {
                Error = parseError;
                return;
            }

            var (success, output) = await _adb.PairAsync(address.ToString(), PairingCode.Trim());

            if (success)
            {
                // Pairing and connecting are separate steps, and the pairing
                // port is not the connection port — the device shows a
                // different one. Saying so beats leaving the user wondering why
                // a successful pair produced no device.
                OnPaired("Paired. Now connect using the address shown under Wireless debugging.");
            }
            else
            {
                Error = string.IsNullOrWhiteSpace(output)
                    ? "Pairing failed. Check the code and try again — it changes each time the dialog is reopened on the device."
                    : output;
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnPaired(string message)
    {
        IsPaired = true;
        Error = null;
        Status = message;
    }

    public async ValueTask DisposeAsync()
    {
        // Stop advertising as soon as the dialog closes: an mDNS service left
        // running keeps answering scans with a code nobody is watching for.
        if (_mdnsServer is not null)
        {
            await _mdnsServer.DisposeAsync();
            _mdnsServer = null;
        }
    }
}
