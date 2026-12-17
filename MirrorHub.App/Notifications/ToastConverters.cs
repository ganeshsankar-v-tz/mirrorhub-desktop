using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace MirrorHub.App.Notifications;

// Toast and ToastStack moved to MirrorHub.Core.Notifications so both shells
// share one implementation; the converters and the host stay here because
// they are WPF.
using MirrorHub.Core.Notifications;

/// <summary>The status role a toast kind draws from.</summary>
public sealed class ToastKindToBrushConverter : IValueConverter
{
    /// <summary>"Bar" for the leading edge, "Fg" for the glyph.</summary>
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var role = value is ToastKind kind ? kind switch
        {
            ToastKind.Success => "StatusSuccess",
            ToastKind.Warning => "StatusWarning",
            ToastKind.Error => "StatusDanger",
            _ => "StatusInfo",
        } : "StatusInfo";

        var part = (parameter as string) == "Fg" ? "Fg" : "Indicator";
        return Application.Current?.TryFindResource(role + part) ?? DependencyProperty.UnsetValue;
    }

    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) =>
        throw new NotSupportedException();
}

/// <summary>
/// The leading glyph. Shape as well as colour, for the same reason the device
/// status indicator has one.
/// </summary>
public sealed class ToastKindToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ToastKind kind ? kind switch
        {
            ToastKind.Success => "✓",   // check
            ToastKind.Warning => "⚠",   // warning triangle
            ToastKind.Error => "✕",     // cross
            ToastKind.Progress => "⋯",  // ellipsis
            _ => "ℹ",                   // information
        } : string.Empty;

    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) =>
        throw new NotSupportedException();
}

/// <summary>Hides a row whose text is absent, so the card has no empty gaps.</summary>
public sealed class EmptyToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) =>
        throw new NotSupportedException();
}

/// <summary>Shows the overflow line only when something is actually held back.</summary>
public sealed class PositiveToVisibleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int n && n > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) =>
        throw new NotSupportedException();
}
