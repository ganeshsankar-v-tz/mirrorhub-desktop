using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MirrorHub.App;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Windows has a system setting for motion — "Show animations in Windows" —
/// and people turn it off for real reasons: motion sickness, vestibular
/// disorders, remote desktop over a slow link, or simply preferring a still
/// interface. Nothing in this application was reading it.
///
/// The trap is the obvious implementation. Skipping an animation that fades
/// from 0 to 1 leaves the element at 0, which is invisible. Reduced motion has
/// to mean arriving immediately, not not arriving.
/// </summary>
[Collection(WpfCollection.Name)]
public class MotionTests : IDisposable
{
    public void Dispose() => Motion.FollowSystem();

    private static void OnSta(Action action)
    {
        Exception? captured = null;
        var t = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(30)), "STA thread hung");
        if (captured is not null)
            throw new InvalidOperationException(captured.Message, captured);
    }

    [Fact]
    public void WithMotionOnTheDurationsAreReal()
    {
        Motion.Enabled = true;

        Assert.True(Motion.Fast > TimeSpan.Zero);
        Assert.True(Motion.Normal > Motion.Fast);
        Assert.True(Motion.Slow > Motion.Normal);
    }

    [Fact]
    public void WithMotionOffEveryDurationIsZero()
    {
        Motion.Enabled = false;

        Assert.Equal(TimeSpan.Zero, Motion.Fast);
        Assert.Equal(TimeSpan.Zero, Motion.Normal);
        Assert.Equal(TimeSpan.Zero, Motion.Slow);
    }

    /// <summary>
    /// The contract. A tile that fades in must end up visible whether or not
    /// anybody watched it happen — the naive "skip the animation" leaves it at
    /// the opacity it started from.
    /// </summary>
    [Fact]
    public void WithMotionOffTheDestinationIsStillReached() =>
        OnSta(() =>
        {
            Motion.Enabled = false;

            var element = new Border { Opacity = 0 };
            Motion.Animate(element, UIElement.OpacityProperty, 0, 1, Motion.Normal);

            Assert.Equal(1.0, element.Opacity);
        });

    [Fact]
    public void WithMotionOnTheAnimationTakesOver() =>
        OnSta(() =>
        {
            Motion.Enabled = true;

            var element = new Border { Opacity = 0 };
            Motion.Animate(element, UIElement.OpacityProperty, 0, 1, Motion.Normal);

            Assert.True(element.HasAnimatedProperties);
        });

    /// <summary>
    /// A Forever animation with a zero duration spins as fast as the renderer
    /// allows, which burns a core and looks like a fault. With motion off the
    /// glyph sits still instead.
    /// </summary>
    [Fact]
    public void AnEndlessSpinDoesNotRunAtAllWithMotionOff() =>
        OnSta(() =>
        {
            Motion.Enabled = false;

            var transform = new RotateTransform();
            Motion.Spin(transform);

            Assert.False(transform.HasAnimatedProperties);
            Assert.Equal(0, transform.Angle);
        });

    [Fact]
    public void AnEndlessSpinRunsWithMotionOn() =>
        OnSta(() =>
        {
            Motion.Enabled = true;

            var transform = new RotateTransform();
            Motion.Spin(transform);

            Assert.True(transform.HasAnimatedProperties);
        });

    /// <summary>
    /// Stopping leaves the glyph upright rather than frozen at whatever angle
    /// it happened to reach.
    /// </summary>
    [Fact]
    public void StoppingASpinLeavesItUpright() =>
        OnSta(() =>
        {
            Motion.Enabled = true;

            var transform = new RotateTransform();
            Motion.Spin(transform);
            Motion.StopSpin(transform);

            Assert.False(transform.HasAnimatedProperties);
            Assert.Equal(0, transform.Angle);
        });

    /// <summary>
    /// Re-enabling follows the system again rather than staying wherever a
    /// test left it.
    /// </summary>
    [Fact]
    public void FollowSystemReleasesTheOverride()
    {
        Motion.Enabled = false;
        Assert.False(Motion.Enabled);

        Motion.FollowSystem();

        Assert.Equal(SystemParameters.ClientAreaAnimation, Motion.Enabled);
    }

    /// <summary>
    /// No animation bypasses Motion.
    ///
    /// The reduced-motion contract is only worth anything if everything goes
    /// through the one place that honours it. A BeginAnimation written
    /// directly somewhere else is an animation that plays for a user who asked
    /// for stillness — and, worse, one that can leave its element at the value
    /// it started from.
    /// </summary>
    [Fact]
    public void EveryAnimationGoesThroughMotion()
    {
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(
                     TestPaths.AppDir(), "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "Motion.cs") continue;

            var lines = File.ReadAllLines(file);

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];

                // Clearing an animation is how you hand a property back to its
                // local value, and is not motion.
                if (!line.Contains("BeginAnimation(", StringComparison.Ordinal)) continue;
                if (line.Contains(", null)", StringComparison.Ordinal)) continue;

                offenders.Add($"{Path.GetFileName(file)}:{i + 1}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Animations that do not go through Motion, so they play even when " +
            "the user has asked for no motion: " + string.Join(", ", offenders));
    }
}
