using System.Windows;
using MirrorHub.Core.Settings;

namespace MirrorHub.App;

/// <summary>A theme as the picker presents it.</summary>
/// <param name="Theme">The value stored in settings.</param>
/// <param name="Name">Its name, as short as it can be.</param>
/// <param name="Description">What it is for — the reason to pick this one.</param>
public readonly record struct ThemeChoice(AppTheme Theme, string Name, string Description);

/// <summary>
/// Where each theme's colours live, and how to read them without switching to
/// it.
///
/// The preview cards need the *other* themes' palettes while the application
/// is still wearing the current one, which is the whole point: a picker that
/// can only show you a theme by applying it makes you try all four to choose
/// one.
/// </summary>
public static class Palettes
{
    /// <summary>
    /// The themes, in the order the picker shows them: the two everyone
    /// expects, then the two with opinions, then the one that defers.
    /// </summary>
    public static readonly IReadOnlyList<ThemeChoice> All = new[]
    {
        new ThemeChoice(AppTheme.Dark, "Dark",
            "The default. Calm surfaces so the device screens are the brightest thing."),
        new ThemeChoice(AppTheme.Light, "Light",
            "For bright rooms. Designed on its own terms, not inverted from Dark."),
        new ThemeChoice(AppTheme.Nordic, "Nordic",
            "Cooler and lower contrast. Easier on long sessions."),
        new ThemeChoice(AppTheme.Cyberpunk, "Cyberpunk",
            "Near-black with a cyan accent. Built for OLED."),
        new ThemeChoice(AppTheme.System, "Match Windows",
            "Follows the system light or dark setting."),
    };

    /// <summary>
    /// System is not a palette; it is a rule for choosing one. Resolving it
    /// here means every caller gets the same answer.
    /// </summary>
    public static AppTheme Resolve(AppTheme theme, bool systemIsLight) =>
        theme == AppTheme.System
            ? (systemIsLight ? AppTheme.Light : AppTheme.Dark)
            : theme;

    /// <summary>
    /// The pack URI of a theme's palette. Unknown values fall back to Dark.
    ///
    /// Assembly-qualified on purpose. The short form
    /// <c>pack://application:,,,/Resources/…</c> resolves against whichever
    /// assembly is asking, which is fine while only the application asks and
    /// silently wrong the moment anything else does — a test, or a designer.
    /// </summary>
    public static string SourceFor(AppTheme theme) => theme switch
    {
        AppTheme.Light => Pack("Light"),
        AppTheme.Nordic => Pack("Nordic"),
        AppTheme.Cyberpunk => Pack("Cyberpunk"),
        _ => Pack("Dark"),
    };

    private static string Pack(string name) =>
        $"pack://application:,,,/MirrorHub;component/Resources/Palette.{name}.xaml";

    /// <summary>
    /// A theme's palette, loaded on its own.
    ///
    /// Not merged into the application: this is for reading colours out of,
    /// so a preview can show Nordic while the window is still Dark.
    /// </summary>
    public static ResourceDictionary Load(AppTheme theme) =>
        new() { Source = new Uri(SourceFor(theme), UriKind.Absolute) };
}
