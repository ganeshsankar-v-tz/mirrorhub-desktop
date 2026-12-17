namespace MirrorHub.Core.Notifications;

/// <summary>
/// How urgent a notification is, which decides its colour, its leading glyph
/// and how long it stays.
/// </summary>
public enum ToastKind
{
    /// <summary>Something finished. "Recording saved".</summary>
    Success,

    /// <summary>Something happened. "Pixel 8 Pro connected".</summary>
    Info,

    /// <summary>Partly worked. "Installed on 3 of 4 devices".</summary>
    Warning,

    /// <summary>Failed. Stays until dismissed.</summary>
    Error,

    /// <summary>Running. Stays until it is replaced by its outcome.</summary>
    Progress,
}

/// <summary>
/// A transient, non-blocking notification.
///
/// A toast is a receipt, not a result. Anything a user might need later must
/// also exist somewhere durable — which is why a toast carrying an action also
/// writes that action to the status rail, and why every error is additionally
/// recorded in the issue log.
/// </summary>
public sealed record Toast(
    ToastKind Kind,
    string Title,
    string? Detail = null,
    string? ActionLabel = null,
    Action? OnAction = null)
{
    /// <summary>
    /// Groups repeats. Four screenshots in two seconds should be one toast
    /// saying "4 screenshots saved", not four toasts pushing each other off
    /// the screen.
    /// </summary>
    public string? CoalesceKey { get; init; }

    /// <summary>
    /// The title once there is more than one, as a format string taking the
    /// count: "{0} screenshots saved". Without it a coalesced toast keeps its
    /// original title and only the badge changes.
    /// </summary>
    public string? CountedTitleFormat { get; init; }

    /// <summary>
    /// How long this kind of toast stays, before any coalescing.
    ///
    /// Errors never expire: the one notification a user most needs to read is
    /// the one they are most likely to miss. Progress ends when the operation
    /// does. Anything carrying an action gets longer, because reading it and
    /// then deciding takes longer than reading it.
    /// </summary>
    public TimeSpan? Dwell => Kind switch
    {
        ToastKind.Error => null,
        ToastKind.Progress => null,
        ToastKind.Warning => TimeSpan.FromSeconds(8),
        _ when ActionLabel is not null => TimeSpan.FromSeconds(8),
        _ => TimeSpan.FromSeconds(4),
    };

    public bool IsSticky => Dwell is null;
}
