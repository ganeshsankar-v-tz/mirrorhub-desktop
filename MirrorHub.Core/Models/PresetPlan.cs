namespace MirrorHub.Core.Models;

/// <summary>What applying a preset will do to one device.</summary>
public enum PresetAction
{
    /// <summary>In the preset and already mirroring. Left alone.</summary>
    Keep,

    /// <summary>In the preset, connected, not yet mirroring.</summary>
    Start,

    /// <summary>Mirroring now, not in the preset.</summary>
    Stop,

    /// <summary>In the preset, but adb cannot see it, or it is not online.</summary>
    Unavailable,
}

/// <summary>One device's part in applying a preset.</summary>
public readonly record struct PresetStep(string Serial, string Name, PresetAction Action);

/// <summary>
/// What applying a workspace preset will actually do, worked out before it
/// happens.
///
/// This decision used to live inside an async UI method that was already
/// closing tiles and writing settings, so it could not be examined without
/// running it — and applying a preset stops mirrors, which is not a thing to
/// find out about afterwards.
///
/// The important rule is <see cref="PresetAction.Keep"/>. A device that is in
/// the preset and already mirroring must not be torn down and started again:
/// restarting a mirror drops the video for several seconds, loses whatever the
/// user was doing on that phone, and is indistinguishable from a crash.
/// </summary>
public sealed class PresetPlan
{
    private readonly List<PresetStep> _steps = new();

    /// <param name="wanted">Serials the preset names, in its own order.</param>
    /// <param name="mirroring">Serials with a live tile right now.</param>
    /// <param name="online">Serials adb can see and that are online.</param>
    /// <param name="nameOf">Display name for a serial.</param>
    public PresetPlan(
        IEnumerable<string> wanted,
        IEnumerable<string> mirroring,
        IEnumerable<string> online,
        Func<string, string> nameOf)
    {
        var want = wanted.ToList();
        var live = mirroring.ToHashSet();
        var up = online.ToHashSet();

        foreach (var serial in want)
        {
            var action =
                live.Contains(serial) ? PresetAction.Keep
                : up.Contains(serial) ? PresetAction.Start
                : PresetAction.Unavailable;

            _steps.Add(new PresetStep(serial, nameOf(serial), action));
        }

        // Anything running that the preset does not name. Restoring a
        // workspace means ending up with *that* workspace, not that workspace
        // plus whatever was already open.
        foreach (var serial in live.Where(s => !want.Contains(s)))
            _steps.Add(new PresetStep(serial, nameOf(serial), PresetAction.Stop));
    }

    public IReadOnlyList<PresetStep> Steps => _steps;

    public IReadOnlyList<string> Serials(PresetAction action) =>
        _steps.Where(s => s.Action == action).Select(s => s.Serial).ToList();

    public int Count(PresetAction action) => _steps.Count(s => s.Action == action);

    /// <summary>Nothing would change, so applying it is a no-op worth saying so about.</summary>
    public bool IsNoOp =>
        Count(PresetAction.Start) == 0 && Count(PresetAction.Stop) == 0;

    /// <summary>
    /// The plan in a sentence, before it runs.
    ///
    /// Reads "2 already mirroring · 1 to start · 1 to stop · 1 not connected",
    /// omitting the parts that are zero — a summary listing four zeroes reads
    /// as noise and stops being read.
    /// </summary>
    public string Summary()
    {
        var parts = new List<string>(4);

        void Add(PresetAction action, string one, string many)
        {
            var n = Count(action);
            if (n == 0) return;
            parts.Add(n == 1 ? $"1 {one}" : $"{n} {many}");
        }

        Add(PresetAction.Keep, "already mirroring", "already mirroring");
        Add(PresetAction.Start, "to start", "to start");
        Add(PresetAction.Stop, "to stop", "to stop");
        Add(PresetAction.Unavailable, "not connected", "not connected");

        return parts.Count == 0 ? "Nothing to do" : string.Join(" · ", parts);
    }

    /// <summary>
    /// The plan that returns the workspace to how it is right now, for undo.
    ///
    /// Built from the current state rather than from the preset, because undo
    /// has to restore what the user had — including devices that were never in
    /// any preset.
    /// </summary>
    public static IReadOnlyList<string> SnapshotFor(IEnumerable<string> mirroring) =>
        mirroring.ToList();
}
