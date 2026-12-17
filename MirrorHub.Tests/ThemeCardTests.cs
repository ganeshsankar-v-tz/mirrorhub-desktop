using System.Windows;
using System.Windows.Media;
using MirrorHub.App;
using MirrorHub.App.Controls;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// The picker was a dropdown reading "Nordic Slate (Developer Dark)", which
/// tells you nothing about what you are about to do to your screen. Choosing
/// meant applying all four and comparing from memory.
///
/// A preview only helps if it shows the theme it offers, so these tests are
/// mostly about that: the card must paint from the palette it names, not from
/// whichever one the application happens to be wearing.
/// </summary>
[Collection(WpfCollection.Name)]
public class ThemeCardTests
{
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
        if (captured is not null) throw new InvalidOperationException(captured.Message, captured);
    }

    /// <summary>Every theme offered has a palette behind it.</summary>
    [Fact]
    public void EveryOfferedThemeLoads() =>
        OnSta(() =>
        {
            _ = Application.Current ?? new Application();

            foreach (var choice in Palettes.All)
            {
                var resolved = Palettes.Resolve(choice.Theme, systemIsLight: false);
                var palette = Palettes.Load(resolved);

                Assert.NotNull(palette["SurfaceCanvas"]);
                Assert.NotNull(palette["SurfacePanel"]);
                Assert.NotNull(palette["ActionPrimaryRest"]);
                Assert.NotNull(palette["InvariantVideoBackdrop"]);
            }
        });

    /// <summary>
    /// The thing that makes the preview worth having: two themes must not
    /// paint the same. If Load resolved against the live application, every
    /// card would be identical and the picker would be a dropdown again.
    /// </summary>
    [Fact]
    public void DifferentThemesPaintDifferently() =>
        OnSta(() =>
        {
            _ = Application.Current ?? new Application();

            var dark = (SolidColorBrush)Palettes.Load(AppTheme.Dark)["SurfaceCanvas"]!;
            var light = (SolidColorBrush)Palettes.Load(AppTheme.Light)["SurfaceCanvas"]!;
            var cyber = (SolidColorBrush)Palettes.Load(AppTheme.Cyberpunk)["ActionPrimaryRest"]!;
            var darkAccent = (SolidColorBrush)Palettes.Load(AppTheme.Dark)["ActionPrimaryRest"]!;

            Assert.NotEqual(dark.Color, light.Color);
            Assert.NotEqual(cyber.Color, darkAccent.Color);
        });

    /// <summary>
    /// A theme does not change what a phone screen looks like, so the tile in
    /// the thumbnail is the same in every card. A preview implying otherwise
    /// would be lying about the main thing on screen.
    /// </summary>
    [Fact]
    public void TheDeviceScreenLooksTheSameInEveryTheme() =>
        OnSta(() =>
        {
            _ = Application.Current ?? new Application();

            var colours = Palettes.All
                .Select(c => Palettes.Resolve(c.Theme, false))
                .Select(t => ((SolidColorBrush)Palettes.Load(t)["InvariantVideoBackdrop"]!).Color)
                .Distinct()
                .ToList();

            Assert.Single(colours);
        });

    /// <summary>System is a rule for choosing a palette, not a palette.</summary>
    [Theory]
    [InlineData(true, AppTheme.Light)]
    [InlineData(false, AppTheme.Dark)]
    public void MatchWindowsResolvesToARealTheme(bool systemIsLight, AppTheme expected) =>
        Assert.Equal(expected, Palettes.Resolve(AppTheme.System, systemIsLight));

    [Fact]
    public void AConcreteThemeResolvesToItself() =>
        Assert.Equal(AppTheme.Nordic, Palettes.Resolve(AppTheme.Nordic, systemIsLight: true));

    /// <summary>
    /// Every theme in the enum is offered. A theme that exists but is not in
    /// the picker is a theme nobody can choose.
    /// </summary>
    [Fact]
    public void EveryThemeInTheEnumIsOffered()
    {
        var offered = Palettes.All.Select(c => c.Theme).ToHashSet();

        foreach (AppTheme theme in Enum.GetValues<AppTheme>())
            Assert.Contains(theme, offered);
    }

    /// <summary>
    /// Every card says what the theme is for. "Dark" is a name; "calm surfaces
    /// so the device screens are the brightest thing" is a reason to pick it.
    /// </summary>
    [Fact]
    public void EveryChoiceExplainsItself()
    {
        foreach (var choice in Palettes.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(choice.Name));
            Assert.True(choice.Description.Length > 20, $"{choice.Name} has no reason attached.");
        }
    }

    /// <summary>
    /// The card builds, and announces its state as a word. A ring and a tick
    /// are not readable.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCardAnnouncesWhetherItIsChosen(bool selected) =>
        OnSta(() =>
        {
            var app = Application.Current ?? new Application();
            app.Resources = new ResourceDictionary
            {
                MergedDictionaries =
                {
                    Palettes.Load(AppTheme.Dark),
                    new ResourceDictionary
                    {
                        Source = new Uri(
                            "pack://application:,,,/MirrorHub;component/Resources/Theme.xaml",
                            UriKind.Absolute),
                    },
                },
            };

            var card = new ThemeCard
            {
                Choice = Palettes.All[0],
                IsSelected = selected,
            };

            card.Measure(new Size(200, 200));
            card.Arrange(new Rect(0, 0, 200, 200));

            var name = System.Windows.Automation.AutomationProperties.GetName(card);

            Assert.Contains("Dark", name);
            Assert.Equal(selected, name.Contains("selected"));
        });
}
