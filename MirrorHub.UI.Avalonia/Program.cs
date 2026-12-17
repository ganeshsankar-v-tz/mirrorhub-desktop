using Avalonia;

namespace MirrorHub.UI.Avalonia;

internal static class Program
{
    // Must stay [STAThread] and must not touch Avalonia types before
    // BuildAvaloniaApp(): the Windows backend requires an STA apartment, and
    // any earlier reference initialises the framework before configuration.
    [STAThread]
    public static int Main(string[] args)
        => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // Named exactly this and returning AppBuilder so the Avalonia previewer and
    // designer can find it by convention.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
