namespace MirrorHub.Core.Models;

/// <summary>
/// Applies a freshly polled adb device list onto the live collection the UI is
/// bound to, touching only what actually changed.
///
/// The obvious implementation — clear the collection and re-add everything —
/// raises a Reset notification on every poll, and WPF answers that by dropping
/// the ListBox selection. Plugging in a second phone would therefore clear the
/// first one out of the sidebar selection, and "Add Selected" would come back
/// with "Select a device first". Devices that did not change are left as the
/// very same instance here, so their selection survives untouched.
///
/// <see cref="AndroidDevice"/> is an immutable record, so a device whose state
/// changed still has to be swapped for a new instance; that one selection is
/// restored by serial in the view.
/// </summary>
public static class DeviceListSync
{
    /// <summary>
    /// Makes <paramref name="target"/> match <paramref name="fresh"/> — same
    /// devices, same order — with the fewest possible collection changes.
    /// </summary>
    public static void Apply(IList<AndroidDevice> target, IReadOnlyList<AndroidDevice> fresh)
    {
        // 1. Drop devices that are no longer connected.
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (IndexOfSerial(fresh, target[i].Serial) < 0)
                target.RemoveAt(i);
        }

        // 2. Walk the fresh list and make position i hold the right device.
        for (var i = 0; i < fresh.Count; i++)
        {
            var device = fresh[i];
            var existing = IndexOfSerial(target, device.Serial);

            if (existing < 0)
            {
                target.Insert(i, device);
                continue;
            }

            // adb reordered the list (it sorts by serial, so this is rare).
            if (existing != i)
            {
                var item = target[existing];
                target.RemoveAt(existing);
                target.Insert(i, item);
            }

            // Same serial, different details (state flipped, model resolved).
            // Replacing is unavoidable for a record, but it is scoped to the
            // one row that changed instead of the whole list.
            if (target[i] != device) target[i] = device;
        }
    }

    private static int IndexOfSerial(IList<AndroidDevice> list, string serial)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i].Serial == serial) return i;
        return -1;
    }

    private static int IndexOfSerial(IReadOnlyList<AndroidDevice> list, string serial)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i].Serial == serial) return i;
        return -1;
    }
}
