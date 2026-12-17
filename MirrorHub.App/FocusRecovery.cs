namespace MirrorHub.App;

/// <summary>
/// Where focus goes when the thing that had it is removed.
///
/// WPF's answer is nowhere. Close a tile with the keyboard, or let a device
/// disconnect while its row is focused, and the focus ring simply disappears:
/// the next Tab starts again from the top of the window, and a screen reader
/// announces nothing at all because nothing is focused. A sighted mouse user
/// never notices; anyone else has lost their place.
///
/// The rules are about indices, so they are decidable without a window.
/// </summary>
public static class FocusRecovery
{
    /// <summary>
    /// Nothing left to focus. The caller should focus the container itself, so
    /// there is still somewhere to Tab from.
    /// </summary>
    public const int Container = -1;

    /// <summary>
    /// The index to focus after removing <paramref name="removedIndex"/> from
    /// a list that now has <paramref name="remaining"/> items.
    ///
    /// The item that takes the removed one's place, or the last item when the
    /// removed one was last. Moving *down* the list matches what happens in
    /// every file manager and mail client: you were working through these, and
    /// the next one is where you were going.
    /// </summary>
    public static int After(int removedIndex, int remaining)
    {
        if (remaining <= 0) return Container;
        if (removedIndex < 0) return 0;

        return Math.Min(removedIndex, remaining - 1);
    }

    /// <summary>
    /// Whether focus needs rescuing at all.
    ///
    /// Only when the removed thing actually had it. Stealing focus because a
    /// background device dropped off would yank the caret out of whatever the
    /// user was typing, which is a worse bug than the one being fixed.
    /// </summary>
    public static bool ShouldRecover(bool removedHadFocus) => removedHadFocus;
}
