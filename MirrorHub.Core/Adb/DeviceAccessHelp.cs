using MirrorHub.Core.Models;

namespace MirrorHub.Core.Adb;

/// <summary>
/// What to tell someone whose device is visible but unusable, and what they
/// can do about it.
/// </summary>
/// <remarks>
/// <para>
/// Missing udev rules are the single biggest first-run obstacle on Linux, and
/// the failure is quiet: the phone appears in the list and simply refuses to
/// work. The unhelpful version of this message says "unknown" and leaves the
/// user to search. The useful one names the cause and gives the command.
/// </para>
/// <para>
/// Kept out of the UI so both shells say the same thing, and so the wording is
/// covered by tests — advice that is subtly wrong is worse than none, because
/// the user runs it.
/// </para>
/// </remarks>
public static class DeviceAccessHelp
{
    /// <summary>Whether this state is something the user can act on.</summary>
    public static bool NeedsAttention(DeviceState state)
        => state is DeviceState.Unauthorized or DeviceState.NoPermissions or DeviceState.Offline;

    /// <summary>One line naming what is wrong.</summary>
    public static string? Describe(DeviceState state) => state switch
    {
        DeviceState.Unauthorized =>
            "This computer has not been authorised on the device.",

        DeviceState.NoPermissions =>
            "This computer is not allowed to access the device over USB.",

        DeviceState.Offline =>
            "The device is listed but not responding.",

        _ => null,
    };

    /// <summary>
    /// What to do about it, in words, for the platform this is running on.
    /// </summary>
    /// <remarks>
    /// The advice differs per platform for <see cref="DeviceState.NoPermissions"/>
    /// alone, because only Linux gates USB access on udev rules — pointing a
    /// macOS user at <c>/etc/udev</c> would send them somewhere that does not
    /// exist.
    /// </remarks>
    public static string? Remedy(DeviceState state, string? platform = null)
    {
        platform ??= Access.PlatformIdentity.Platform;

        return state switch
        {
            DeviceState.Unauthorized =>
                "Unlock the device and accept the \"Allow USB debugging\" prompt. "
                + "Tick \"Always allow from this computer\" so it does not ask again.",

            DeviceState.NoPermissions when platform == "linux" =>
                "Linux needs a udev rule before it will let a program talk to the device. "
                + "Install the Android rules and reconnect the cable:\n\n"
                + UdevCommand,

            DeviceState.NoPermissions =>
                "Reconnect the cable, and close anything else using the device.",

            DeviceState.Offline =>
                "Unplug and reconnect the cable. If it persists, turn USB debugging off and on again.",

            _ => null,
        };
    }

    /// <summary>
    /// The commands that install Android's udev rules on a typical Linux
    /// distribution.
    /// </summary>
    /// <remarks>
    /// Deliberately the distribution's own package rather than a hand-written
    /// rules file: <c>android-sdk-platform-tools-common</c> is maintained,
    /// covers every vendor id, and survives an upgrade. Telling people to paste
    /// a vendor id into <c>/etc/udev/rules.d</c> works once and rots.
    /// </remarks>
    public const string UdevCommand =
        "sudo apt install android-sdk-platform-tools-common\n"
        + "sudo usermod -aG plugdev $USER\n"
        + "# then log out and back in, and reconnect the device";

    /// <summary>
    /// Whether this platform can hit <see cref="DeviceState.NoPermissions"/>
    /// from missing udev rules at all.
    /// </summary>
    public static bool UsesUdevRules(string? platform = null)
        => (platform ?? Access.PlatformIdentity.Platform) == "linux";
}
