using Avalonia.Media.Imaging;
using QRCoder;

namespace MirrorHub.UI.Avalonia.Controls;

/// <summary>
/// Renders QR payloads for ADB Wi-Fi pairing.
/// </summary>
/// <remarks>
/// The plan called this port trivial and it is: <c>PngByteQRCode</c> already
/// produces plain PNG bytes, so only the image wrapper differs between WPF and
/// Avalonia, and <see cref="Bitmap"/> takes the same stream. The payload
/// formats themselves live in <see cref="MirrorHub.Core.Adb.AdbPairingPayloads"/>
/// because they are strings with a protocol contract, not pictures.
/// </remarks>
internal static class QrHelper
{
    public static Bitmap Render(string payload, int pixelsPerModule = 8)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);

        using var stream = new MemoryStream(png.GetGraphic(pixelsPerModule));
        return new Bitmap(stream);
    }
}
