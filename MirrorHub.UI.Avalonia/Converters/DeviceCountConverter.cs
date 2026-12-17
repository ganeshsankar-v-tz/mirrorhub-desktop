using System.Globalization;
using Avalonia.Data.Converters;
using MirrorHub.Core.Models;

namespace MirrorHub.UI.Avalonia.Converters;

/// <summary>
/// Renders a device count as words: "1 device", "3 devices".
/// </summary>
/// <remarks>
/// Exists so a binding cannot reach for "device(s)". That shorthand is banned
/// across this codebase and enforced by test, because a user-facing string
/// that cannot decide whether it is singular reads as unfinished.
/// <see cref="StatusLabels"/> is the one place that decides.
/// </remarks>
public sealed class DeviceCountConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is int count ? StatusLabels.Devices(count) : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("Display only.");
}
