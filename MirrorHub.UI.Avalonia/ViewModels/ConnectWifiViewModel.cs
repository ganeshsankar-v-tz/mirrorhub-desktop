using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Adb;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// "Connect over Wi-Fi": takes a host:port and runs <c>adb connect</c>.
/// </summary>
public sealed partial class ConnectWifiViewModel : ObservableObject
{
    private readonly AdbService _adb;

    [ObservableProperty] private string _address = string.Empty;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isConnected;

    public ConnectWifiViewModel(AdbService adb) => _adb = adb;

    /// <summary>
    /// Validated as the user types, using the same parser the device list uses.
    /// </summary>
    /// <remarks>
    /// The old dialog accepted any non-empty string and handed it to adb, so a
    /// typo came back several seconds later as a generic connection failure —
    /// indistinguishable from a phone that was simply switched off.
    /// </remarks>
    public bool CanConnect => !IsBusy && DeviceAddress.IsValid(Address);

    partial void OnAddressChanged(string value)
    {
        IsConnected = false;

        // Validated as you type, and only once you have typed something —
        // scolding an empty box the moment the dialog opens is noise.
        // TryParse's message is specific ("an address cannot contain spaces"),
        // which is the whole reason for validating here rather than letting adb
        // fail generically several seconds later.
        Error = value.Length == 0 || DeviceAddress.TryParse(value, out _, out var error)
            ? null
            : error;

        ConnectCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value) => ConnectCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        IsBusy = true;
        Error = null;

        try
        {
            // Re-parsed rather than reusing the raw text: adb is particular
            // about the form, and the parser has already applied the default
            // port and stripped the decoration people paste in from a wiki.
            if (!DeviceAddress.TryParse(Address, out var address, out var parseError))
            {
                Error = parseError;
                return;
            }

            var hostPort = address.ToString();
            IsConnected = await _adb.ConnectAsync(hostPort);

            if (!IsConnected)
                Error = $"Could not connect to {hostPort}. Check that the device is on the same network and has wireless debugging on.";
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
}
