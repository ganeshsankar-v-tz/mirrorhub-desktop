using System.Windows;
using MirrorHub.App;
using MirrorHub.App.Controls;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// The place where a list would be, when the list is empty, loading or broken.
///
/// These had all been written by hand where they were needed, so they
/// disagreed about everything — and two lists had none at all and simply drew
/// nothing, which reads as a rendering fault rather than as an answer.
/// </summary>
[Collection(WpfCollection.Name)]
public class StateBlockTests
{
    private static void WithTheme(AppTheme theme, Action<StateBlock> body)
    {
        Exception? captured = null;

        var t = new Thread(() =>
        {
            try
            {
                var app = Application.Current ?? new Application();
                app.Resources = new ResourceDictionary
                {
                    MergedDictionaries =
                    {
                        Palettes.Load(theme),
                        new ResourceDictionary
                        {
                            Source = new Uri(
                                "pack://application:,,,/MirrorHub;component/Resources/Theme.xaml",
                                UriKind.Absolute),
                        },
                    },
                };

                var block = new StateBlock();
                body(block);
            }
            catch (Exception ex) { captured = ex; }
        });

        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();

        Assert.True(t.Join(TimeSpan.FromSeconds(30)), "STA thread hung");
        if (captured is not null)
            throw new InvalidOperationException(
                $"{captured.GetType().Name}: {captured.Message}", captured);
    }

    private static void Arrange(StateBlock block)
    {
        block.Measure(new Size(400, 300));
        block.Arrange(new Rect(0, 0, 400, 300));
    }

    /// <summary>Every kind resolves its glyph and colour, in every palette.</summary>
    [Theory]
    [InlineData(AppTheme.Dark, BlockKind.Empty)]
    [InlineData(AppTheme.Dark, BlockKind.Loading)]
    [InlineData(AppTheme.Dark, BlockKind.Problem)]
    [InlineData(AppTheme.Light, BlockKind.Problem)]
    [InlineData(AppTheme.Nordic, BlockKind.Loading)]
    [InlineData(AppTheme.Cyberpunk, BlockKind.Empty)]
    public void EveryKindBuilds(AppTheme theme, BlockKind kind) =>
        WithTheme(theme, block =>
        {
            block.Kind = kind;
            block.Title = "Nothing here";
            Arrange(block);
        });

    /// <summary>
    /// A state with no action shows no button. An empty list waiting on a
    /// recording that does not exist yet has no next step here, and inventing
    /// a button for it would be inventing a way to make one.
    /// </summary>
    [Fact]
    public void NoActionMeansNoButton() =>
        WithTheme(AppTheme.Dark, block =>
        {
            block.Title = "No recordings yet";
            block.ActionLabel = string.Empty;
            Arrange(block);

            var button = (FrameworkElement)block.FindName("ActionButton")!;
            Assert.Equal(Visibility.Collapsed, button.Visibility);
        });

    [Fact]
    public void AnActionShowsAsAButton() =>
        WithTheme(AppTheme.Dark, block =>
        {
            block.Title = "Nothing matches";
            block.ActionLabel = "Clear search";
            Arrange(block);

            var button = (System.Windows.Controls.Button)block.FindName("ActionButton")!;
            Assert.Equal(Visibility.Visible, button.Visibility);
            Assert.Equal("Clear search", button.Content);
        });

    /// <summary>
    /// An empty body is hidden rather than left as a blank line pushing the
    /// action away from the title it belongs to.
    /// </summary>
    [Fact]
    public void AnEmptyBodyTakesNoSpace() =>
        WithTheme(AppTheme.Dark, block =>
        {
            block.Title = "No devices";
            block.Body = string.Empty;
            Arrange(block);

            var body = (FrameworkElement)block.FindName("BodyText")!;
            Assert.Equal(Visibility.Collapsed, body.Visibility);
        });

    /// <summary>
    /// The whole block reads as one thing, in the order it is shown. Three
    /// separate text nodes make a screen reader announce a title, then a
    /// pause, then an unrelated-sounding sentence.
    /// </summary>
    [Fact]
    public void ItAnnouncesItselfAsOneSentence() =>
        WithTheme(AppTheme.Dark, block =>
        {
            block.Title = "No saved workspaces";
            block.Body = "A preset remembers which devices were mirrored.";
            block.ActionLabel = "Save current workspace";
            Arrange(block);

            var name = System.Windows.Automation.AutomationProperties.GetName(block);

            Assert.Equal(
                "No saved workspaces. A preset remembers which devices were mirrored. " +
                "Save current workspace",
                name);
        });

    /// <summary>
    /// Only Loading spins. A spinner on an empty list is a promise that
    /// something is about to arrive, and nothing is.
    /// </summary>
    /// <remarks>
    /// Motion is forced on rather than left to the system. <see cref="Motion"/>
    /// follows <c>SystemParameters.ClientAreaAnimation</c>, which is off on a
    /// headless CI runner — so without this the spin never starts and the test
    /// fails there while passing on a desktop. The override exists for exactly
    /// this; see <see cref="Motion.Enabled"/>.
    /// </remarks>
    [Theory]
    [InlineData(BlockKind.Empty, false)]
    [InlineData(BlockKind.Problem, false)]
    [InlineData(BlockKind.Loading, true)]
    public void OnlyLoadingSpins(BlockKind kind, bool spins)
    {
        Motion.Enabled = true;
        try
        {
            WithTheme(AppTheme.Dark, block =>
            {
                block.Kind = kind;
                block.Title = "x";
                Arrange(block);

                var spin = (System.Windows.Media.RotateTransform)block.FindName("Spin")!;

                Assert.Equal(spins, spin.HasAnimatedProperties);
            });
        }
        finally
        {
            Motion.FollowSystem();
        }
    }

    /// <summary>
    /// With motion off, nothing spins — including Loading.
    /// </summary>
    /// <remarks>
    /// The other half of the contract, and the reason a loading state must also
    /// say it is loading in words: on a machine with animations disabled the
    /// glyph simply sits still, so the spinner cannot be the only signal.
    /// </remarks>
    [Fact]
    public void ReducedMotionStillsEvenTheLoadingSpinner()
    {
        Motion.Enabled = false;
        try
        {
            WithTheme(AppTheme.Dark, block =>
            {
                block.Kind = BlockKind.Loading;
                block.Title = "x";
                Arrange(block);

                var spin = (System.Windows.Media.RotateTransform)block.FindName("Spin")!;

                Assert.False(spin.HasAnimatedProperties);

                // The words still carry it.
                Assert.Contains("x", System.Windows.Automation.AutomationProperties.GetName(block));
            });
        }
        finally
        {
            Motion.FollowSystem();
        }
    }
}
