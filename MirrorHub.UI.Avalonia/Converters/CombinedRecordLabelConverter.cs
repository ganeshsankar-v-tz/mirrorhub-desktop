using System.Globalization;
using Avalonia.Data.Converters;

namespace MirrorHub.UI.Avalonia.Converters;

/// <summary>
/// The label on the combined-recording button: what pressing it will do.
/// </summary>
/// <remarks>
/// A toggle's label names the action, not the state. "Recording…" beside a
/// button that stops the recording leaves the user guessing whether pressing
/// it starts another one; the recording itself is shown in the status bar,
/// which is where a state belongs.
/// </remarks>
public sealed class CombinedRecordLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? "Stop recording all" : "Record all";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
