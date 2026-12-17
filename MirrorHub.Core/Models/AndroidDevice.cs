namespace MirrorHub.Core.Models;

public enum DeviceTransport { Usb, Tcp }

public enum DeviceState
{
    Online,
    Offline,

    /// <summary>Seen, but this computer has not been authorised on the phone.</summary>
    Unauthorized,

    /// <summary>
    /// Seen, but this computer is not allowed to talk to it.
    /// </summary>
    /// <remarks>
    /// Distinct from <see cref="Unauthorized"/> because the fix is somewhere
    /// else entirely: unauthorised is answered by tapping a prompt on the
    /// phone, whereas this is a udev rule missing on the host and the phone
    /// will never ask anything. Telling a Linux user to check their phone when
    /// the problem is on their laptop is the single most common way to lose an
    /// hour here.
    /// </remarks>
    NoPermissions,

    Unknown,
}

public sealed record AndroidDevice(
    string Serial,
    DeviceState State,
    DeviceTransport Transport,
    string? Model,
    string? Product)
{
    public string ConnectionLabel => Transport == DeviceTransport.Usb ? "USB" : "Wi-Fi";
    public string DisplayModel => string.IsNullOrWhiteSpace(Model) ? Serial : Model;
}