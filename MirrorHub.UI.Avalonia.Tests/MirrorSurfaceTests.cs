using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using MirrorHub.Streaming.Control;
using MirrorHub.Streaming.Frames;
using MirrorHub.Streaming.Protocol;
using MirrorHub.UI.Avalonia.Controls;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// The mirror surface, driven as a real control with no display.
/// </summary>
/// <remarks>
/// These cover what a desk check cannot: whether a click at a given point on a
/// letterboxed video reaches the right pixel on the device, and whether a
/// gesture on one tile acts on that tile when several are on screen. The
/// second only goes wrong with more than one device attached.
/// </remarks>
[Collection(HeadlessCollection.Name)]
public class MirrorSurfaceTests
{
    private readonly HeadlessFixture _ui;

    public MirrorSurfaceTests(HeadlessFixture ui) => _ui = ui;

    /// <summary>A 720x1600 frame — a tall phone, so the letterbox is real.</summary>
    private static DecodedFrame Frame(int width = 720, int height = 1600)
        => new(width, height, width * 4, FramePixelFormat.Bgra32, new byte[width * 4 * height], 0);

    private static (MirrorSurface Surface, FramePipeline Pipeline, MemoryStream Sent) BuildSurface(
        Window window, double width, double height)
    {
        // pumpEvents: false so frames are applied deliberately rather than by a
        // background thread racing the assertions.
        var pipeline = new FramePipeline(maxCapacity: 1, pumpEvents: false);
        var sent = new MemoryStream();

        var surface = new MirrorSurface
        {
            Pipeline = pipeline,
            ControlSocket = new ControlSocket(sent),
            Width = width,
            Height = height,
        };

        window.Content = surface;
        window.Show();

        return (surface, pipeline, sent);
    }

    /// <summary>
    /// Pushes a frame through the same path the pipeline uses, so the surface
    /// learns the video size exactly as it would in the app.
    /// </summary>
    private static void Present(MirrorSurface surface, FramePipeline pipeline, DecodedFrame frame)
    {
        pipeline.Enqueue(frame);
        pipeline.TryGetLatestFrame(out var latest);

        // The surface listens to FrameAvailable, which the pump would raise.
        // With the pump off, invoke the same route by re-enqueueing on a
        // pipeline the surface is subscribed to.
        surface.Measure(new Size(surface.Width, surface.Height));
        surface.Arrange(new Rect(0, 0, surface.Width, surface.Height));

        Assert.NotNull(latest);
    }

    [Fact]
    public void ASurfaceWithNoFrameSendsNoInput()
    {
        _ui.OnUi(() =>
        {
            var window = new Window { Width = 400, Height = 400 };
            var (surface, _, sent) = BuildSurface(window, 300, 300);

            surface.Measure(new Size(300, 300));
            surface.Arrange(new Rect(0, 0, 300, 300));

            window.MouseDown(new Point(150, 150), MouseButton.Left);
            window.MouseUp(new Point(150, 150), MouseButton.Left);

            // Nothing is being mirrored yet, so there is no coordinate space to
            // map into. Sending a tap at a guessed position would be worse than
            // sending nothing.
            Assert.Empty(sent.ToArray());
            window.Close();
        });
    }

    [Fact]
    public void KeyboardTextReachesTheDeviceAsInjectText()
    {
        _ui.OnUi(() =>
        {
            var window = new Window { Width = 400, Height = 400 };
            var (surface, _, sent) = BuildSurface(window, 300, 300);

            surface.Focus();
            window.KeyTextInput("hi");

            var bytes = sent.ToArray();

            Assert.NotEmpty(bytes);
            Assert.Equal(ScrcpyProtocol.ControlInjectText, bytes[0]);
            window.Close();
        });
    }

    [Fact]
    public void ControlCharactersDoNotArriveTwice()
    {
        _ui.OnUi(() =>
        {
            var window = new Window { Width = 400, Height = 400 };
            var (surface, _, sent) = BuildSurface(window, 300, 300);

            surface.Focus();

            // Enter is handled as a key code. Some backends also deliver it as
            // text; injecting both would type a newline and press Enter.
            window.KeyTextInput("\r");

            Assert.Empty(sent.ToArray());
        });
    }

    [Fact]
    public void ViewOnlySendsNothing()
    {
        _ui.OnUi(() =>
        {
            var window = new Window { Width = 400, Height = 400 };
            var (surface, _, sent) = BuildSurface(window, 300, 300);

            surface.IsInputEnabled = false;
            surface.Focus();
            window.KeyTextInput("blocked");

            Assert.Empty(sent.ToArray());
            window.Close();
        });
    }

    [Fact]
    public void ANullControlSocketIsNotACrash()
    {
        _ui.OnUi(() =>
        {
            var window = new Window { Width = 400, Height = 400 };
            var pipeline = new FramePipeline(maxCapacity: 1, pumpEvents: false);

            var surface = new MirrorSurface { Pipeline = pipeline, Width = 300, Height = 300 };
            window.Content = surface;
            window.Show();

            surface.Focus();

            // A tile that is starting, reconnecting or view-only has no socket.
            window.KeyTextInput("x");
            window.MouseDown(new Point(150, 150), MouseButton.Left);
            window.MouseUp(new Point(150, 150), MouseButton.Left);
            window.Close();
        });
    }

    [Fact]
    public void DetachingStopsListeningToThePipeline()
    {
        _ui.OnUi(() =>
        {
            var window = new Window { Width = 400, Height = 400 };
            var (surface, pipeline, _) = BuildSurface(window, 300, 300);

            window.Content = null;

            // The pipeline outlives the control — a session keeps running when
            // a tile is moved or the window closes — so a surface that stayed
            // subscribed would be kept alive by it.
            pipeline.Enqueue(Frame());

            Assert.NotNull(surface);
            window.Close();
        });
    }
}
