namespace MirrorHub.Core.Models;

/// <summary>Where a tile sits on the stage.</summary>
public enum StageSlot
{
    /// <summary>One of the equal cells of the grid.</summary>
    Grid,

    /// <summary>The large tile in focus mode.</summary>
    Stage,

    /// <summary>One of the small tiles along the foot of focus mode.</summary>
    Filmstrip,

    /// <summary>Filling the window with every piece of chrome hidden.</summary>
    Fullscreen,
}

/// <summary>
/// Who goes where on the stage, as a value rather than as a pile of
/// reparenting calls.
///
/// Focus mode and fullscreen both move tiles between containers, and the two
/// compose: leaving fullscreen from focus mode must return to focus mode
/// rather than to the grid. Working that out inline, in the middle of a method
/// that is also detaching visual children, is how a tile ends up parented to
/// two things or to nothing.
///
/// Nothing here touches a UI framework. That is the point: the ordering rules,
/// the composition rules and the awkward cases — the focused device going
/// offline, the last tile closing — are decidable without a window, and so are
/// testable without one. Each shell reads the answer and lays itself out to
/// match, which is also why both of them can share this one.
/// </summary>
public sealed class StageLayout
{
    private readonly List<string> _order = new();

    /// <summary>The focused device, or null when the grid is showing.</summary>
    public string? Focused { get; private set; }

    /// <summary>The device filling the window, or null.</summary>
    public string? Fullscreen { get; private set; }

    /// <summary>Tiles in the order the user arranged them.</summary>
    public IReadOnlyList<string> Order => _order;

    public bool IsFocusMode => Focused is not null;

    public void Add(string serial)
    {
        if (!_order.Contains(serial)) _order.Add(serial);
    }

    /// <summary>
    /// A tile has gone — closed, or its device disconnected.
    ///
    /// Focus does not simply evaporate with it. Losing the focused device
    /// would otherwise drop the user back to a grid they did not ask for,
    /// mid-task; focus moves to the next tile along instead, and only ends
    /// when there is nothing left to focus.
    /// </summary>
    public void Remove(string serial)
    {
        var i = _order.IndexOf(serial);
        if (i < 0) return;

        _order.RemoveAt(i);

        if (Fullscreen == serial) Fullscreen = null;
        if (Focused != serial) return;

        Focused = _order.Count == 0
            ? null
            : _order[Math.Min(i, _order.Count - 1)];
    }

    /// <summary>
    /// The user dragged one tile onto another.
    ///
    /// This has to be told. The grid is reordered by moving items in the
    /// visual container, and this list is what rebuilds that container when
    /// focus mode ends - so without it, focusing and unfocusing silently
    /// undoes an arrangement the user made by hand.
    /// </summary>
    public void Move(string serial, string onto)
    {
        var from = _order.IndexOf(serial);
        var to = _order.IndexOf(onto);
        if (from < 0 || to < 0 || from == to) return;

        _order.RemoveAt(from);
        _order.Insert(to, serial);
    }

    /// <summary>Focuses a device. Focusing the focused one leaves focus mode.</summary>
    public void ToggleFocus(string serial)
    {
        if (!_order.Contains(serial)) return;
        Focused = Focused == serial ? null : serial;
    }

    public void ClearFocus() => Focused = null;

    /// <summary>
    /// Expands a device to fill the window, or collapses it again.
    ///
    /// Independent of focus: they compose rather than replace each other, so
    /// leaving fullscreen returns to whichever of grid or focus mode was
    /// underneath it.
    /// </summary>
    public void ToggleFullscreen(string serial)
    {
        if (!_order.Contains(serial)) return;
        Fullscreen = Fullscreen == serial ? null : serial;
    }

    public void ExitFullscreen() => Fullscreen = null;

    /// <summary>
    /// Where this tile belongs right now.
    ///
    /// Fullscreen wins over everything: while one tile fills the window the
    /// rest are not laid out at all, which is why they report Grid rather than
    /// Filmstrip — there is no filmstrip on screen to be part of.
    /// </summary>
    public StageSlot SlotOf(string serial)
    {
        if (Fullscreen == serial) return StageSlot.Fullscreen;
        if (Fullscreen is not null) return StageSlot.Grid;

        if (Focused is null) return StageSlot.Grid;
        return Focused == serial ? StageSlot.Stage : StageSlot.Filmstrip;
    }

    /// <summary>
    /// Focus moves along the order, wrapping. Used by the keyboard so a user
    /// can step through devices without going back to the grid to pick one.
    /// </summary>
    public void FocusNext(int step)
    {
        if (_order.Count == 0 || Focused is null) return;

        var i = _order.IndexOf(Focused);
        if (i < 0) return;

        var n = _order.Count;
        Focused = _order[((i + step) % n + n) % n];
    }
}
