using Avalonia;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Platform;
using Avalonia.Styling;
using MirrorHub.Core.Settings;

namespace MirrorHub.UI.Avalonia.Themes;

/// <summary>
/// Loads a colour palette and swaps it without restarting.
/// </summary>
/// <remarks>
/// <para>
/// The palettes are generated from <c>docs/design/tokens/tokens.json</c> by
/// the same script that generates the WPF ones, so a token means one thing in
/// both shells. Editing the AXAML by hand is a mistake — the next run
/// overwrites it.
/// </para>
/// <para>
/// One dictionary in, one out. A palette is only colours, and every view
/// refers to them by key, so switching is replacing the dictionary rather than
/// rebuilding anything.
/// </para>
/// </remarks>
public static class ThemeManager
{
    /// <summary>Where the swapped palette sits in the application's resources.</summary>
    private static ResourceInclude? _current;

    /// <summary>The theme in effect, after <see cref="AppTheme.System"/> is resolved.</summary>
    public static AppTheme Effective { get; private set; } = AppTheme.Dark;

    /// <summary>The palettes that exist, in the order a picker should list them.</summary>
    public static IReadOnlyList<AppTheme> Choices { get; } =
        [AppTheme.System, AppTheme.Dark, AppTheme.Light, AppTheme.Nordic, AppTheme.Cyberpunk];

    /// <summary>
    /// Resolves <see cref="AppTheme.System"/> against the desktop's own
    /// preference.
    /// </summary>
    /// <remarks>
    /// Dark when the platform will not say. Every other palette in this
    /// application is dark, so guessing light on an unknown desktop would be
    /// the more surprising of the two.
    /// </remarks>
    public static AppTheme Resolve(AppTheme requested)
    {
        if (requested != AppTheme.System) return requested;

        var platform = Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant;

        return platform == PlatformThemeVariant.Light ? AppTheme.Light : AppTheme.Dark;
    }

    /// <summary>The resource URI of a palette.</summary>
    public static Uri UriFor(AppTheme theme)
        => new($"avares://MirrorHub.UI.Avalonia/Themes/Palette.{Resolve(theme)}.axaml");

    /// <summary>
    /// Applies <paramref name="theme"/> to the running application.
    /// </summary>
    /// <returns>False when the palette could not be loaded, leaving the current one in place.</returns>
    /// <remarks>
    /// A failure here must not clear what is already loaded. A window with no
    /// palette is not a degraded window, it is an unreadable one — every
    /// brush resolves to nothing and the result is black text on black.
    /// </remarks>
    public static bool Apply(AppTheme theme)
    {
        if (Application.Current is not { } app) return false;

        var effective = Resolve(theme);

        try
        {
            var next = new ResourceInclude((Uri?)null) { Source = UriFor(effective) };

            // Touch it before swapping: a ResourceInclude loads lazily, so a
            // broken palette would otherwise be discovered after the old one
            // had already been removed.
            _ = next.Loaded;

            if (_current is not null) app.Resources.MergedDictionaries.Remove(_current);

            app.Resources.MergedDictionaries.Add(next);
            _current = next;
            Effective = effective;

            // The built-in controls follow too, or a light palette leaves
            // every scrollbar and text box dark.
            app.RequestedThemeVariant =
                effective == AppTheme.Light ? ThemeVariant.Light : ThemeVariant.Dark;

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>What to call a theme in a picker.</summary>
    public static string NameOf(AppTheme theme) => theme switch
    {
        AppTheme.System => "Match the system",
        AppTheme.Dark => "Dark",
        AppTheme.Light => "Light",
        AppTheme.Nordic => "Nordic",
        AppTheme.Cyberpunk => "Cyberpunk",
        _ => theme.ToString(),
    };
}
