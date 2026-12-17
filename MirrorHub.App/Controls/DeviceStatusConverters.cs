using System.Globalization;
using System.Windows.Data;
using MirrorHub.Core.Models;

namespace MirrorHub.App.Controls;

/// <summary>
/// Lifts adb's <see cref="DeviceState"/> to the richer <see cref="DeviceStatus"/>
/// the interface describes, so a list bound to the device model can show a
/// status indicator without the model knowing anything about presentation.
/// </summary>
public sealed class DeviceStateToStatusConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DeviceState state
            ? DeviceStatusInfo.From(state)
            : DeviceStatus.Detecting;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// The word for a device state, for places where the shape is drawn separately
/// and the label sits in a different part of the row.
/// </summary>
public sealed class DeviceStateToWordConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DeviceState state
            ? DeviceStatusInfo.From(state).Word()
            : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// What a screen reader says for one device row.
///
/// Without this, the row's accessible name is whatever the bound object's
/// ToString() returns — for a C# record, that is the whole thing:
/// "AndroidDevice { Serial = KNOVBYIZY95TWS6H, State = Online, Transport =
/// Usb, Model = 2412DPC0AI, Product = rodin_in }". That is what the
/// application was announcing, confirmed against the running window's
/// automation tree.
///
/// The row already shows name, status word and transport. This reads the same
/// three things in the same order, so what is heard matches what is seen.
/// </summary>
public sealed class DeviceAnnouncementConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not AndroidDevice device) return string.Empty;

        // The user's own name for the device when they have set one; the model
        // otherwise. Null at design time, so fall back rather than throw.
        var name = App.MainVm?.DisplayNameFor(device)
                   ?? device.Model
                   ?? device.Serial;

        return StatusLabels.DeviceRow(
            name, device.Serial, DeviceStatusInfo.From(device.State), device.Transport);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
