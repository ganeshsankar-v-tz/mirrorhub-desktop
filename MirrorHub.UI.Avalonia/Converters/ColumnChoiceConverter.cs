using System.Globalization;
using Avalonia.Data.Converters;

namespace MirrorHub.UI.Avalonia.Converters;

/// <summary>
/// Labels the column picker's values.
/// </summary>
/// <remarks>
/// The stored value is <c>UiSettings.GridColumns</c>, where 0 means automatic —
/// so the list is a list of ints and only the label needs to differ. Showing a
/// literal "0" would read as "no columns".
/// </remarks>
public sealed class ColumnChoiceConverter : IValueConverter
{
    public static readonly ColumnChoiceConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is int columns && columns > 0 ? columns.ToString(culture) : "Auto";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException("The picker binds SelectedItem directly; only display is converted.");
}
