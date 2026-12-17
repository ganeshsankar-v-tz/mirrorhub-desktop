using MirrorHub.Core.Settings;

namespace MirrorHub.App;

/// <summary>When a setting actually starts applying.</summary>
public enum SettingScope
{
    /// <summary>Visible the moment it changes. Theme, text size.</summary>
    Immediate,

    /// <summary>
    /// Baked into the scrcpy command line, so a running mirror keeps the old
    /// value until it is restarted.
    /// </summary>
    NextMirror,

    /// <summary>Read when a recording starts.</summary>
    NextRecording,

}

/// <summary>One setting that changed, and when it will matter.</summary>
public readonly record struct SettingChange(string Label, SettingScope Scope);

/// <summary>
/// What changed in Settings, and when it takes effect.
///
/// Several of these are baked into the scrcpy command line when a mirror
/// starts: max size, bit rate, codec, audio, clipboard sync. Changing them
/// while devices are mirroring used to do nothing visible at all — the dialog
/// closed, the new value was saved, and every mirror on screen carried on with
/// the old one. The obvious reading is that the setting does not work.
///
/// Comparing before and after is what lets the dialog say which of those
/// happened, and offer to restart the mirrors that are holding stale values.
/// </summary>
public static class SettingsImpact
{
    /// <summary>Everything that differs between two settings objects.</summary>
    public static IReadOnlyList<SettingChange> Between(
        MirrorHubSettings before, MirrorHubSettings after)
    {
        var changes = new List<SettingChange>();

        void Check(bool differs, string label, SettingScope scope)
        {
            if (differs) changes.Add(new SettingChange(label, scope));
        }

        Check(before.Video.MaxSize != after.Video.MaxSize, "Max size", SettingScope.NextMirror);
        Check(before.Video.BitRate != after.Video.BitRate, "Bit rate", SettingScope.NextMirror);
        Check(before.Video.Codec != after.Video.Codec, "Video codec", SettingScope.NextMirror);
        Check(before.Audio.Enabled != after.Audio.Enabled, "Audio", SettingScope.NextMirror);
        Check(before.Mirroring.ClipboardSync != after.Mirroring.ClipboardSync,
            "Clipboard sync", SettingScope.NextMirror);

        Check(before.Recording.OutputFolder != after.Recording.OutputFolder,
            "Recording folder", SettingScope.NextRecording);

        Check(before.Ui.Theme != after.Ui.Theme, "Theme", SettingScope.Immediate);
        Check(Math.Abs(before.Ui.TextScale - after.Ui.TextScale) > 0.001,
            "Text size", SettingScope.Immediate);

        return changes;
    }

    /// <summary>
    /// True when something changed that a running mirror cannot pick up on its
    /// own — and therefore when offering to restart is worth interrupting for.
    /// </summary>
    public static bool NeedsMirrorRestart(IEnumerable<SettingChange> changes) =>
        changes.Any(c => c.Scope == SettingScope.NextMirror);

    /// <summary>
    /// The sentence offering the restart. Names what changed and how many
    /// mirrors are holding the old value, because "some settings require a
    /// restart" is a dialog people dismiss without reading.
    /// </summary>
    public static string RestartPrompt(IEnumerable<SettingChange> changes, int mirrors)
    {
        var names = changes
            .Where(c => c.Scope == SettingScope.NextMirror)
            .Select(c => c.Label)
            .ToList();

        var what = names.Count switch
        {
            0 => "Nothing",
            1 => names[0],
            2 => $"{names[0]} and {names[1]}",
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };

        var devices = mirrors == 1 ? "1 mirror is" : $"{mirrors} mirrors are";

        return $"{what} only applies when a mirror starts, and {devices} " +
               "already running with the old value.";
    }
}
