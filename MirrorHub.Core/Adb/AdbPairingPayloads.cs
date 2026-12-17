using System.Text;

namespace MirrorHub.Core.Adb;

/// <summary>
/// The text that goes inside a pairing QR code.
/// </summary>
/// <remarks>
/// Moved out of the WPF control because these are a protocol contract, not
/// presentation: Android's built-in scanner recognises ADB pairing by an exact
/// prefix and field order, and gets no second chance to tell us we got it
/// wrong — a malformed payload simply does nothing when scanned. Sharing one
/// copy between the WPF and Avalonia shells keeps the two from drifting, and
/// puts it somewhere it can be tested on every OS.
/// </remarks>
public static class AdbPairingPayloads
{
    /// <summary>
    /// The shape Android's "Pair device with QR code" scanner expects. The
    /// scanner starts TLS pairing when it sees this exact prefix.
    /// </summary>
    public static string AdbPair(string serviceName, string code)
        => $"WIFI:T:ADB;S:{serviceName};P:{code};;";

    /// <summary>
    /// Human-readable fallback, for scanning with any generic QR reader and
    /// typing the details in by hand.
    /// </summary>
    public static string Info(string pairHostPort, string code, string? connectHostPort)
    {
        var text = new StringBuilder();
        text.Append("MirrorHub pair\n");
        text.Append("pair: ").Append(pairHostPort).Append('\n');
        text.Append("code: ").Append(code);

        if (!string.IsNullOrWhiteSpace(connectHostPort))
            text.Append('\n').Append("connect: ").Append(connectHostPort);

        return text.ToString();
    }
}
