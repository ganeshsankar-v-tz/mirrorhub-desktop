using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace MirrorHub.UI.Avalonia.Converters;

/// <summary>
/// Looks a design token up by name and returns its brush.
/// </summary>
/// <remarks>
/// For the places a colour is decided in a view model rather than in markup —
/// a status glyph, a toast's accent. Those could carry a hex literal, and then
/// they would be a fifth palette that no theme switch reaches, in a shell that
/// has four.
/// </remarks>
public static class TokenBrush
{
    /// <summary>
    /// The brush for <paramref name="token"/>, or a visible fallback.
    /// </summary>
    /// <remarks>
    /// Falls back to something legible rather than to null or transparent. A
    /// missing token is a bug to find, and an invisible glyph hides it where a
    /// grey one does not.
    /// </remarks>
    public static IBrush Resolve(string token)
    {
        if (Application.Current is { } app
            && app.TryGetResource(token, app.ActualThemeVariant, out var found)
            && found is IBrush brush)
        {
            return brush;
        }

        return Brushes.Gray;
    }
}

/// <summary>Binds a token name from a view model to its brush.</summary>
public sealed class TokenBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => TokenBrush.Resolve(value as string ?? string.Empty);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
