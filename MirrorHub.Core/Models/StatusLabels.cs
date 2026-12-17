using MirrorHub.Core.Models;

namespace MirrorHub.Core.Models;

/// <summary>
/// The wording for counts and scopes.
///
/// Two rules live here, in one place so they cannot be applied unevenly:
///
/// A count is never a bare number. "3 mirroring", not a green 3. A number on
/// its own says nothing to a screen reader and nothing to anyone who has not
/// already learned what that corner of the window means.
///
/// An action states its scope before it runs. "Stop all 4 mirrors", not
/// "Stop all" — the count belongs in the label, not in a confirmation
/// afterwards.
/// </summary>
public static class StatusLabels
{
    /// <summary>"No devices detected" / "1 device" / "7 devices".</summary>
    public static string Devices(int n) => n switch
    {
        0 => "No devices detected",
        1 => "1 device",
        _ => $"{n} devices",
    };

    /// <summary>
    /// The fleet header chip. Reads "7", or "7 · 1 unauthorized" when some of
    /// them need attention, so a problem is visible without reading the list.
    ///
    /// This is the one place a bare number is allowed, because it sits directly
    /// after the word "Devices". Its accessible name is <see cref="Devices"/>,
    /// since a screen reader gets no such context.
    /// </summary>
    public static string DeviceChip(int total, int unauthorized) =>
        unauthorized > 0 ? $"{total} · {unauthorized} unauthorized" : $"{total}";

    /// <summary>"1 active" / "4 active".</summary>
    public static string Active(int n) => $"{n} active";

    /// <summary>"1 mirroring" / "3 mirroring".</summary>
    public static string Mirroring(int n) => $"{n} mirroring";

    /// <summary>"1 issue" / "2 issues".</summary>
    public static string Issues(int n) => n == 1 ? "1 issue" : $"{n} issues";

    /// <summary>
    /// A count of files, for a recording that was paused and so landed as
    /// several.
    /// </summary>
    public static string Files(int n) => n == 1 ? "1 file" : $"{n} files";

    /// <summary>
    /// "Stop 1 mirror" / "Stop all 4 mirrors".
    ///
    /// Zero is not "Stop all 0 mirrors". The item is disabled at that point,
    /// but a disabled control is still read, and a count of nothing reads as a
    /// bug rather than as an empty state.
    /// </summary>
    public static string StopAll(int n) => n switch
    {
        0 => "Stop all mirrors",
        1 => "Stop 1 mirror",
        _ => $"Stop all {n} mirrors",
    };

    /// <summary>"Mirror 1 selected" / "Mirror 4 selected".</summary>
    public static string MirrorSelected(int n) => $"Mirror {n} selected";

    /// <summary>
    /// "3 succeeded", "3 succeeded · 1 failed". A batch reports per-item
    /// outcomes rather than a single verdict, so a partial failure is visible
    /// as a partial failure.
    /// </summary>
    public static string BatchResult(int succeeded, int failed) =>
        failed == 0
            ? $"{succeeded} succeeded"
            : $"{succeeded} succeeded · {failed} failed";

    /// <summary>"Starting 3 of 6…" — progress through a batch, not a spinner.</summary>
    public static string BatchProgress(int done, int total) => $"Starting {done} of {total}…";

    /// <summary>
    /// One device row, spoken. "Pixel 8, Connected, USB, serial 1A2B3C".
    ///
    /// The same three facts the row shows, in the same order, so what is heard
    /// matches what is seen. The serial comes last and is labelled, because a
    /// long opaque string read first buries the useful part.
    /// </summary>
    public static string DeviceRow(
        string name, string serial, DeviceStatus status, DeviceTransport transport)
    {
        // "Usb" and "Tcp" are how adb spells them, not how anyone says them.
        var link = transport == DeviceTransport.Usb ? "USB" : "Wi-Fi";
        return $"{name}, {status.Word()}, {link}, serial {serial}";
    }

    /// <summary>
    /// The broadcast button. "Send to 4 devices", never "Send".
    ///
    /// Typing into every mirrored phone at once is the least reversible thing
    /// this application does, so the button says how many it will reach before
    /// it is pressed rather than afterwards.
    /// </summary>
    public static string SendTo(int n) => n switch
    {
        0 => "Select a device",
        1 => "Send to 1 device",
        _ => $"Send to {n} devices",
    };

    /// <summary>"Home to 4 devices" — the same rule for the key buttons.</summary>
    public static string KeyTo(string key, int n) =>
        n == 1 ? $"{key} to 1 device" : $"{key} to {n} devices";
}
