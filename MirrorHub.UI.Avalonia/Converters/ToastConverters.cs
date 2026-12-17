using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using MirrorHub.Core.Notifications;

namespace MirrorHub.UI.Avalonia.Converters;

/// <summary>
/// The accent colour down the edge of a toast.
/// </summary>
/// <remarks>
/// Colour is never the only signal. Every kind also has a distinct glyph, so
/// the eight percent of men with a colour vision deficiency can tell an error
/// from a success — which is the one distinction here that matters.
/// </remarks>
public sealed class ToastKindToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => TokenBrush.Resolve(value switch
        {
            ToastKind.Success => "StatusSuccessIndicator",
            ToastKind.Warning => "StatusWarningIndicator",
            ToastKind.Error => "StatusDangerIndicator",
            ToastKind.Progress => "StatusInfoIndicator",
            _ => "TextTertiary",
        });

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>The leading glyph, which carries the same meaning as the colour.</summary>
public sealed class ToastKindToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value switch
        {
            ToastKind.Success => "✓",
            ToastKind.Warning => "!",
            ToastKind.Error => "✕",
            ToastKind.Progress => "…",
            _ => "•",
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// The badge on a coalesced toast: "×4", or nothing when there is only one.
/// </summary>
/// <remarks>
/// Four screenshots in two seconds are one toast saying so, not four pushing
/// each other off the screen.
/// </remarks>
public sealed class ToastCountToBadgeConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is int count && count > 1 ? $"×{count}" : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
