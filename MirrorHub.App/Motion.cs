using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MirrorHub.App;

/// <summary>
/// Every animation in the application, and the promise that they can all be
/// turned off.
///
/// Windows has a system setting for this — "Show animations in Windows",
/// surfaced as <see cref="SystemParameters.ClientAreaAnimation"/> — and people
/// turn it off for real reasons: motion sickness, vestibular disorders, remote
/// desktop over a slow link, or simply preferring a still interface. Nothing
/// here was reading it.
///
/// The trap this class exists to avoid is the obvious implementation. Skipping
/// an animation that fades from 0 to 1 leaves the element at **0** — invisible.
/// Reduced motion must mean *arriving immediately*, not *not arriving*.
/// </summary>
public static class Motion
{
    private static bool? _override;

    /// <summary>
    /// Whether decorative motion should play.
    ///
    /// Settable so tests can exercise both contracts without changing a system
    /// setting for the whole machine.
    /// </summary>
    public static bool Enabled
    {
        get => _override ?? ReadSystemSetting();
        set => _override = value;
    }

    /// <summary>Returns to following the system setting.</summary>
    public static void FollowSystem() => _override = null;

    private static bool ReadSystemSetting()
    {
        try { return SystemParameters.ClientAreaAnimation; }
        catch { return true; }   // A missing setting is not a reason to be still.
    }

    /// <summary>
    /// The duration for a transition, or zero when motion is off.
    ///
    /// Three speeds, because a system with a dozen ad-hoc durations has no
    /// system: <see cref="Fast"/> for a state change on one control,
    /// <see cref="Normal"/> for something entering or leaving, and
    /// <see cref="Slow"/> for the rare thing that has to be noticed.
    /// </summary>
    public static TimeSpan Fast => Scale(120);

    public static TimeSpan Normal => Scale(220);

    public static TimeSpan Slow => Scale(400);

    private static TimeSpan Scale(int milliseconds) =>
        Enabled ? TimeSpan.FromMilliseconds(milliseconds) : TimeSpan.Zero;

    /// <summary>
    /// Animates a property, or sets it straight to its destination.
    ///
    /// The destination is applied either way. That is the whole contract: an
    /// element that fades in must end up visible whether or not anyone watched
    /// it happen.
    /// </summary>
    /// <param name="target">
    /// A UIElement or a Transform. Both are DependencyObjects that implement
    /// IAnimatable, but they share no common base that says so, which is why
    /// this takes the looser type and casts.
    /// </param>
    public static void Animate(
        DependencyObject target, DependencyProperty property,
        double from, double to, TimeSpan duration, IEasingFunction? easing = null)
    {
        var animatable = (IAnimatable)target;

        if (!Enabled || duration == TimeSpan.Zero)
        {
            animatable.BeginAnimation(property, null);
            target.SetValue(property, to);
            return;
        }

        animatable.BeginAnimation(property, new DoubleAnimation(from, to, duration)
        {
            EasingFunction = easing,
        });
    }

    /// <summary>
    /// Starts an endless spin, or does nothing.
    ///
    /// Deliberately not "runs instantly": a Forever animation with a zero
    /// duration spins as fast as the renderer allows, which burns a core and
    /// looks like a fault. With motion off the glyph simply sits still — which
    /// is why a loading state must also say it is loading in words, and does.
    /// </summary>
    public static void Spin(RotateTransform transform, double seconds = 1.4)
    {
        transform.BeginAnimation(RotateTransform.AngleProperty, null);
        transform.Angle = 0;

        if (!Enabled) return;

        transform.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = new Duration(TimeSpan.FromSeconds(seconds)),
            RepeatBehavior = RepeatBehavior.Forever,
        });
    }

    /// <summary>Stops a spin and leaves the glyph upright.</summary>
    public static void StopSpin(RotateTransform transform)
    {
        transform.BeginAnimation(RotateTransform.AngleProperty, null);
        transform.Angle = 0;
    }
}
