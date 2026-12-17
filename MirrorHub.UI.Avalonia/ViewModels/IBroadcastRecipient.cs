using MirrorHub.Streaming.Control;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// A device a broadcast can be sent to.
/// </summary>
/// <remarks>
/// Narrower than <see cref="MirrorTileViewModel"/> on purpose. Broadcasting is
/// the least reversible thing the app does, and its dispatch rules — every
/// device is attempted, one failure does not stop the rest, each result is
/// recorded against the device it belongs to — are worth testing directly.
/// A tile view model drags in an adb service, a decoder and a live session;
/// this needs a serial, a name and a socket.
/// </remarks>
public interface IBroadcastRecipient
{
    string Serial { get; }
    string Title { get; }

    /// <summary>Null when the device is not mirroring, or input is disabled.</summary>
    ControlSocket? ControlSocket { get; }
}
