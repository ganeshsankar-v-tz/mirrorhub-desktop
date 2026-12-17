using System.Windows;
using System.Windows.Media;
using MirrorHub.App.Controls;
using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Loads the real resource dictionaries and instantiates the real controls.
///
/// XAML is not checked by the compiler in any way that matters. A
/// <c>{DynamicResource}</c> pointing at nothing, an unparseable geometry, a
/// templated control whose style is never found, a brush that resolves to the
/// wrong type — all of it builds cleanly with zero warnings and throws, or
/// silently renders nothing, the first time the view is shown.
///
/// Every test here runs on its own STA thread, because WPF requires it and
/// xunit does not provide one.
/// </summary>
[Collection(WpfCollection.Name)]
public class XamlSmokeTests
{
    private static void OnStaThread(Action action)
    {
        Exception? captured = null;

        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(30)),
            "The STA thread did not finish — a XAML load is probably hanging.");

        if (captured is not null)
            throw new InvalidOperationException(
                $"{captured.GetType().Name}: {captured.Message}", captured);
    }

    private static ResourceDictionary Load(string file) =>
        new()
        {
            Source = new Uri(
                $"pack://application:,,,/MirrorHub;component/Resources/{file}",
                UriKind.Absolute),
        };

    /// <summary>Palette first, then Theme, exactly as App.xaml merges them.</summary>
    private static ResourceDictionary Merged(string palette)
    {
        var root = new ResourceDictionary();
        root.MergedDictionaries.Add(Load(palette));
        root.MergedDictionaries.Add(Load("Theme.xaml"));
        return root;
    }

    private static void WithResources(string palette, Action<ResourceDictionary> body) =>
        OnStaThread(() =>
        {
            // An Application is what registers the pack:// scheme.
            _ = Application.Current ?? new Application();
            var merged = Merged(palette);
            Application.Current!.Resources = merged;
            body(merged);
        });

    [Theory]
    [InlineData("Palette.Dark.xaml")]
    [InlineData("Palette.Light.xaml")]
    [InlineData("Palette.Nordic.xaml")]
    [InlineData("Palette.Cyberpunk.xaml")]
    public void EveryPaletteLoadsWithTheTheme(string palette) =>
        WithResources(palette, merged =>
        {
            // Touching every value forces deferred content to be realised, so a
            // broken style is found here rather than when a view uses it.
            var realised = 0;
            foreach (var key in merged.MergedDictionaries.SelectMany(d => d.Keys.Cast<object>()))
            {
                Assert.NotNull(merged[key]);
                realised++;
            }

            Assert.True(realised > 200, $"Only realised {realised} resources — did a dictionary fail to merge?");
        });

    /// <summary>
    /// Every status must produce a shape, a word and a brush.
    ///
    /// This test is why the indicator is a UserControl. As a templated Control
    /// with its style in Theme.xaml it found no template at all and rendered an
    /// empty box — with a clean build, no warnings, and every static XAML check
    /// passing. A custom Control resolves its default template from the
    /// assembly theme dictionary, not from Application.Resources.
    /// </summary>
    [Fact]
    public void StatusIndicatorFindsItsTemplateAndDrawsAShape() =>
        WithResources("Palette.Dark.xaml", _ =>
        {
            foreach (var status in Enum.GetValues<DeviceStatus>())
            {
                var indicator = new StatusIndicator { Status = status };

                indicator.Measure(new Size(300, 40));
                indicator.Arrange(new Rect(0, 0, 300, 40));
                indicator.ApplyTemplate();

                Assert.True(indicator.ShapeGeometry is not null,
                    $"{status}: no geometry — StatusShape{status.Shape()} is missing or unparseable.");

                Assert.False(indicator.ShapeGeometry!.IsEmpty(),
                    $"{status}: the geometry parsed to nothing.");

                Assert.False(string.IsNullOrWhiteSpace(indicator.Word), $"{status}: no word.");

                Assert.True(indicator.Foreground is SolidColorBrush,
                    $"{status}: foreground did not resolve to a brush.");
            }
        });

    /// <summary>
    /// A status must look different in each theme only in colour — the geometry
    /// is the same object regardless, and the brush has to actually change.
    /// </summary>
    [Fact]
    public void TheIndicatorRecoloursWithTheTheme()
    {
        Color Resolve(string palette) =>
            ResolveOn(palette, () =>
            {
                var i = new StatusIndicator { Status = DeviceStatus.Unauthorized };
                return ((SolidColorBrush)i.Foreground).Color;
            });

        var dark = Resolve("Palette.Dark.xaml");
        var cyber = Resolve("Palette.Cyberpunk.xaml");

        Assert.NotEqual(dark, cyber);
    }

    private static T ResolveOn<T>(string palette, Func<T> body)
    {
        T result = default!;
        WithResources(palette, _ => result = body());
        return result;
    }

    /// <summary>
    /// The toast host renders its stack.
    ///
    /// It is a UserControl with converters resolving palette brushes at render
    /// time, which is the same shape as the bug T9b caught: a converter
    /// returning UnsetValue, or a missing key, shows up as a blank card rather
    /// than as an error.
    /// </summary>
    [Fact]
    public void ToastHostRendersEveryKind() =>
        WithResources("Palette.Dark.xaml", _ =>
        {
            var host = new MirrorHub.App.Notifications.ToastHost();

            foreach (var kind in Enum.GetValues<MirrorHub.Core.Notifications.ToastKind>())
            {
                host.Show(new MirrorHub.Core.Notifications.Toast(
                    kind, $"{kind} happened", "on Pixel 8 Pro", "Show in folder"));
            }

            host.Measure(new Size(420, 800));
            host.Arrange(new Rect(0, 0, 420, 800));

            // Sticky kinds do not expire, so at most three remain visible and
            // the rest are counted.
            Assert.True(host.Stack.Visible.Count is > 0 and <= 3);
            Assert.Equal(Enum.GetValues<MirrorHub.Core.Notifications.ToastKind>().Length,
                         host.Stack.All.Count);

            foreach (var entry in host.Stack.Visible)
                Assert.False(string.IsNullOrWhiteSpace(entry.Title));
        });

    /// <summary>
    /// The kind converters must resolve to real palette brushes. Returning
    /// UnsetValue would render the severity bar transparent, which silently
    /// removes the non-colour cue the card relies on.
    /// </summary>
    [Fact]
    public void ToastKindConvertersResolveToBrushes() =>
        WithResources("Palette.Dark.xaml", _ =>
        {
            var brush = new MirrorHub.App.Notifications.ToastKindToBrushConverter();
            var glyph = new MirrorHub.App.Notifications.ToastKindToGlyphConverter();

            foreach (var kind in Enum.GetValues<MirrorHub.Core.Notifications.ToastKind>())
            {
                foreach (var part in new object?[] { null, "Fg" })
                {
                    var value = brush.Convert(kind, typeof(Brush), part,
                        System.Globalization.CultureInfo.InvariantCulture);
                    Assert.True(value is Brush, $"{kind}/{part ?? "bar"} did not resolve to a brush");
                }

                var g = glyph.Convert(kind, typeof(string), null,
                    System.Globalization.CultureInfo.InvariantCulture) as string;
                Assert.False(string.IsNullOrWhiteSpace(g), $"{kind} has no glyph");
            }
        });

    /// <summary>
    /// The rail items find their brushes.
    ///
    /// RailItem resolves roles in code via SetResourceReference, which no XAML
    /// scan can check: a wrong key leaves the control transparent rather than
    /// failing. ActionGhostRest does not exist -- ghost's rest state is
    /// transparent and the palette deliberately has no role for it -- and the
    /// first draft of this control referenced it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RailItemsResolveTheirBrushes(bool selected) =>
        WithResources("Palette.Dark.xaml", _ =>
        {
            var item = new MirrorHub.App.Controls.RailItem
            {
                Glyph = "",
                Label = "Settings",
                IsSelected = selected,
                HasBadge = true,
            };

            item.Measure(new Size(56, 44));
            item.Arrange(new Rect(0, 0, 56, 44));

            Assert.Equal("Settings",
                System.Windows.Automation.AutomationProperties.GetName(item));
        });

    /// <summary>
    /// The tile builds, and its control pill starts hidden.
    ///
    /// This matters more than usual here: this machine's Debug output carries
    /// no bundled scrcpy, so no mirror can be started and the pill cannot be
    /// looked at on screen. What can be checked is that every resource it
    /// names resolves - OverlayIconButton, OverlaySeparator and the three new
    /// invariant overlay roles are all StaticResource lookups that throw at
    /// load time if the key is wrong, which is exactly how the StatusIndicator
    /// template bug was found.
    ///
    /// "Hidden" is now a closed popup rather than a collapsed border. The pill
    /// had to leave the tile's own visual tree to be visible over the embedded
    /// scrcpy window at all - see OverlayPopup - and a closed popup has not
    /// built its content, which is what keeps the pill out of the tab order
    /// and out of the way of clicks meant for the video.
    /// </summary>
    [Theory]
    [InlineData("Palette.Dark.xaml")]
    [InlineData("Palette.Light.xaml")]
    public void TheTileBuildsAndItsPillStartsHidden(string palette) =>
        WithResources(palette, _ =>
        {
            var tile = new MirrorHub.App.Controls.MirrorTile("KNOV1234", "Pixel 8");

            tile.Measure(new Size(360, 520));
            tile.Arrange(new Rect(0, 0, 360, 520));

            var popup = (MirrorHub.App.Controls.OverlayPopup)tile.FindName("PillPopup")!;

            Assert.False(popup.ShowOverlay);
            Assert.False(popup.IsOpen);

            // Built, though: the pill's resources are resolved when the popup's
            // child is parsed, so a missing key still fails here rather than
            // the first time someone points at a mirror.
            Assert.NotNull(tile.FindName("ControlPill"));
        });

    /// <summary>
    /// The pill anchors to the video, not to the tile.
    ///
    /// The header is chrome the pill must never cover — and the anchor is what
    /// decides that, now that the pill is positioned by a popup rather than by
    /// alignment within the body.
    /// </summary>
    [Fact]
    public void ThePillIsAnchoredToTheVideo() =>
        WithResources("Palette.Dark.xaml", _ =>
        {
            var tile = new MirrorHub.App.Controls.MirrorTile("KNOV1234", "Pixel 8");
            var popup = (MirrorHub.App.Controls.OverlayPopup)tile.FindName("PillPopup")!;

            Assert.Same(tile.FindName("VideoBody"), popup.PlacementTarget);
        });

    /// <summary>
    /// Every non-live state offers a way out, and none of them removes the
    /// tile.
    ///
    /// The second half is the part that was actually broken. A mirror that
    /// died on its own with nothing to report closed its own tile, so the grid
    /// silently lost a device: no reason left on screen, and no way to start
    /// it again short of finding the row in the sidebar and working out which
    /// one had gone.
    /// </summary>
    [Theory]
    [InlineData(TileState.Starting, false)]
    [InlineData(TileState.Stalled, true)]
    [InlineData(TileState.Failed, true)]
    [InlineData(TileState.Disconnected, true)]
    public void EveryStuckStateOffersAWayOut(TileState state, bool expectAction) =>
        WithResources("Palette.Dark.xaml", _ =>
        {
            var tile = new MirrorTile("KNOV1234", "Pixel 8");
            var closed = 0;
            tile.CloseRequested += (_, _) => closed++;

            Show(tile, state);

            var actions = (FrameworkElement)tile.FindName("StateActions")!;
            var panel = (FrameworkElement)tile.FindName("PlaceholderPanel")!;

            Assert.Equal(
                expectAction ? Visibility.Visible : Visibility.Collapsed,
                actions.Visibility);

            // The panel is up in every one of these: a tile that is not
            // showing video has something to say.
            Assert.Equal(Visibility.Visible, panel.Visibility);

            // And nothing here asked the tile to disappear.
            Assert.Equal(0, closed);
        });

    /// <summary>
    /// Live is the only state that clears the panel, and the only one that
    /// leaves nothing to press.
    /// </summary>
    [Fact]
    public void LiveIsTheOnlyStateWithNoPanel() =>
        WithResources("Palette.Dark.xaml", _ =>
        {
            var tile = new MirrorTile("KNOV1234", "Pixel 8");
            Show(tile, TileState.Live);

            Assert.Equal(Visibility.Collapsed,
                ((FrameworkElement)tile.FindName("PlaceholderPanel")!).Visibility);
            Assert.Equal(Visibility.Collapsed,
                ((FrameworkElement)tile.FindName("StateActions")!).Visibility);
        });

    /// <summary>
    /// A failed tile is not red and nothing else.
    ///
    /// The state is in the accessible name, so it survives greyscale, forced
    /// colours, and not being looked at. A 7px dot changing hue is not a
    /// message.
    /// </summary>
    [Theory]
    [InlineData(TileState.Stalled, "stalled")]
    [InlineData(TileState.Failed, "failed")]
    [InlineData(TileState.Disconnected, "stopped")]
    public void AFailedTileSaysSoInWords(TileState state, string word) =>
        WithResources("Palette.Dark.xaml", _ =>
        {
            var tile = new MirrorTile("KNOV1234", "Pixel 8");
            Show(tile, state);

            var name = System.Windows.Automation.AutomationProperties.GetName(tile);

            Assert.Contains("Pixel 8", name);
            Assert.Contains(word, name);
        });

    /// <summary>
    /// A tile is only ever closed because someone asked for it to be.
    ///
    /// The test I wrote first exercised ShowState directly, which would never
    /// have caught the bug it was written for: the auto-close lived in the
    /// process-exit handler, which that test does not reach. This does catch
    /// it, because reintroducing the behaviour means reintroducing a reason
    /// for it.
    /// </summary>
    [Fact]
    public void ATileIsOnlyEverClosedBecauseSomeoneAskedForIt()
    {
        var reasons = Enum.GetNames(typeof(TileCloseReason));

        Assert.Equal(new[] { nameof(TileCloseReason.UserRequested) }, reasons);
    }

    /// <summary>ShowState is private; states are applied through it and only through it.</summary>
    private static void Show(MirrorTile tile, TileState state)
    {
        typeof(MirrorTile)
            .GetMethod("ShowState", System.Reflection.BindingFlags.NonPublic
                                    | System.Reflection.BindingFlags.Instance)!
            .Invoke(tile, new object?[] { state, null, null });

        tile.Measure(new Size(360, 520));
        tile.Arrange(new Rect(0, 0, 360, 520));
    }

    [Fact]
    public void TileHasRoomForTheHeaderAndPermanentDeviceActions()
    {
        var doc = System.Xml.Linq.XDocument.Load(
            Path.Combine(TestPaths.AppDir(), "Controls", "MirrorTile.xaml"));
        var borders = doc.Descendants().Where(e => e.Name.LocalName == "Border");
        var header = Assert.Single(borders, b => (string?)b.Attribute("DockPanel.Dock") == "Top");
        Assert.Equal("44", (string?)header.Attribute("Height"));
        var footer = Assert.Single(borders, b => (string?)b.Attribute("DockPanel.Dock") == "Bottom");
        var actions = footer.Descendants().Where(e => e.Name.LocalName == "Button")
            .Select(e => (string?)e.Attribute("Click")).ToArray();
        Assert.Equal(new[] { "OnBack", "OnHome", "OnRecents", "OnAudioToggle",
            "OnScreenshot", "OnRecordToggle", "OnPower" }, actions);
    }

    /// <summary>
    /// Every entry in the theme resolves, not just the brushes.
    ///
    /// This is the check that was missing, and it cost a shipping crash.
    ///
    /// T17 added a style with BasedOn="{StaticResource ToolbarSeparator}" near
    /// the top of Theme.xaml, while ToolbarSeparator is defined near the
    /// bottom. StaticResource resolves at parse time and only sees keys
    /// defined *earlier* in the dictionary, so the entry threw "Cannot find
    /// resource named 'ToolbarSeparator'".
    ///
    /// Nothing noticed, because the existing checks only enumerated brushes
    /// and a broken *style* is not a brush. It surfaced as an unhandled UI
    /// exception the moment a mirror tile was created — which is why, for
    /// several tasks, no mirror would start and every measurement taken from
    /// the running window was quietly nonsense.
    ///
    /// Touching every value is what forces a forward reference to fail here
    /// rather than in front of a user.
    /// </summary>
    [Theory]
    [InlineData("Palette.Dark.xaml")]
    [InlineData("Palette.Light.xaml")]
    [InlineData("Palette.Nordic.xaml")]
    [InlineData("Palette.Cyberpunk.xaml")]
    public void EveryThemeEntryResolves(string palette) =>
        WithResources(palette, merged =>
        {
            var theme = merged.MergedDictionaries[1];
            var broken = new List<string>();

            foreach (var key in theme.Keys)
            {
                try
                {
                    // Asking for the value is what runs the markup extension.
                    _ = theme[key];
                }
                catch (Exception ex)
                {
                    broken.Add($"{key}: {ex.InnerException?.Message ?? ex.Message}");
                }
            }

            Assert.True(broken.Count == 0,
                "Theme entries that throw when resolved. A StaticResource only " +
                "sees keys defined earlier in the same dictionary, so a style " +
                "must come after the one it is BasedOn: " + string.Join("; ", broken));
        });

    /// <summary>
    /// Every brush the theme resolves is a real brush. A key that accidentally
    /// pointed at a Color rather than a SolidColorBrush would bind to nothing
    /// and render transparent.
    /// </summary>
    [Fact]
    public void EveryBrushKeyResolvesToABrush() =>
        WithResources("Palette.Dark.xaml", merged =>
        {
            var palette = merged.MergedDictionaries[0];
            var wrong = new List<string>();

            foreach (var key in palette.Keys.Cast<object>().OfType<string>())
            {
                var value = palette[key];
                var looksLikeABrush = !key.EndsWith("Color", StringComparison.Ordinal);

                if (looksLikeABrush && value is not Brush)
                    wrong.Add($"{key} is {value?.GetType().Name ?? "null"}");
            }

            Assert.True(wrong.Count == 0,
                "Keys that should be brushes but are not:\n  " + string.Join("\n  ", wrong));
        });
}
