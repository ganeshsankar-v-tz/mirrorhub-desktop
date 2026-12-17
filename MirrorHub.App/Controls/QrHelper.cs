using System.IO;
using System.Windows.Media.Imaging;
using QRCoder;

namespace MirrorHub.App.Controls;

internal static class QrHelper
{
    /// <summary>
    /// Renders the given text as a QR code PNG loaded into a WPF BitmapImage.
    /// </summary>
    public static BitmapImage Render(string payload, int pixelsPerModule = 8)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        var bytes = png.GetGraphic(pixelsPerModule);

        var img = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    /// <summary>
    /// Formats a payload in the shape Android's built-in "Pair with QR code"
    /// scanner expects. The scanner triggers ADB TLS pairing when it sees
    /// this exact prefix.
    /// </summary>
    public static string AdbPairPayload(string serviceName, string code)
        => $"WIFI:T:ADB;S:{serviceName};P:{code};;";

    /// <summary>
    /// Human-readable payload for generic QR readers.
    /// </summary>
    public static string InfoPayload(string pairHostPort, string code, string? connectHostPort)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("MirrorHub pair\n");
        sb.Append("pair: ").Append(pairHostPort).Append('\n');
        sb.Append("code: ").Append(code);
        if (!string.IsNullOrWhiteSpace(connectHostPort))
            sb.Append('\n').Append("connect: ").Append(connectHostPort);
        return sb.ToString();
    }
}