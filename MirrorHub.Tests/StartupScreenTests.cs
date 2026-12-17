using System.Windows;
using MirrorHub.App;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Tests;

[Collection(WpfCollection.Name)]
public class StartupScreenTests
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
        if (captured is not null)
            throw new InvalidOperationException(
                $"{captured.GetType().Name}: {captured.Message}", captured);
    }

    /// <summary>Palette first, then Theme, exactly as App.xaml merges them.</summary>
    private static void WithTheme(AppTheme theme, Action body) =>
        OnSta(() =>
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

            body();
        });

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Nordic)]
    [InlineData(AppTheme.Cyberpunk)]
    public void TheWelcomeWizardBuilds(AppTheme theme) =>
        WithTheme(theme, () =>
        {
            var w = new MirrorHub.App.Views.WelcomeWizard();

            w.Measure(new Size(640, 480));
            w.Arrange(new Rect(0, 0, 640, 480));
        });
}
