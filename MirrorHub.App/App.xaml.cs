using System.IO;
using System.Windows;
using System.Windows.Threading;
using MirrorHub.App.Logging;
using MirrorHub.App.ViewModels;
using MirrorHub.App.Views;
using MirrorHub.Core.Access;
using MirrorHub.Core.Adb;
using MirrorHub.Core.Configuration;
using MirrorHub.Core.Scrcpy;
using MirrorHub.Core.Settings;

using Serilog;
using System.Reflection;

namespace MirrorHub.App;

public partial class App : Application
{
    public static string ScrcpyDir { get; } =
        Path.Combine(AppContext.BaseDirectory, "Resources", "scrcpy");

    public static string AdbPath { get; } = Path.Combine(ScrcpyDir, "adb.exe");
    public static string ScrcpyPath { get; } = Path.Combine(ScrcpyDir, "scrcpy.exe");

    public static AdbService Adb { get; } = new AdbService(AdbPath);
    public static AdbDeviceWatcher Watcher { get; } = new AdbDeviceWatcher(Adb);
    public static SettingsStore SettingsStore { get; } = new SettingsStore();
    public static MainViewModel MainVm { get; } = new MainViewModel(Adb, Watcher, ScrcpyPath, SettingsStore);
    public static Version CurrentVersion { get; } =
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);

    private static readonly Dictionary<string, int> _crashCounts = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        AppLog.Configure();

        // Before any window exists, so the blocked / offline / startup-check
        // screens are themed too — they are the first thing some users see.
        ApplyTheme(MainVm.Settings.Ui.Theme);
        ApplyTextScale(MainVm.Settings.Ui.SafeTextScale);

        DispatcherUnhandledException += (_, args) =>
        {
            var msg = args.Exception.Message;
            if (_crashCounts.TryGetValue(msg, out var n) && n > 3)
            {
                // Recurring layout exception — swallow silently, avoid log spam.
                Log.Debug(args.Exception, "Repeat dispatcher exception suppressed: {Message}", msg);
                args.Handled = true;
                return;
            }
            _crashCounts[msg] = n + 1;

            Log.Error(args.Exception, "Unhandled Dispatcher exception");
            AppLog.WriteCrashLine("Dispatcher", args.Exception);
            MessageBox.Show(
                $"Unhandled UI exception:\n\n{msg}\n\nSee log:\n{AppLog.LogDir}",
                "MirrorHub crash", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            Log.Fatal(ex, "Unhandled AppDomain exception (terminating={Terminating})", args.IsTerminating);
            AppLog.WriteCrashLine("AppDomain", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved TaskScheduler exception");
            AppLog.WriteCrashLine("TaskScheduler", args.Exception);
            args.SetObserved();
        };

        Watcher.PollError += ex =>
        {
            Log.Warning(ex, "ADB watcher poll failed");
            AppLog.WriteCrashLine("AdbWatcher", ex);
        };

        base.OnStartup(e);

        OpenMainWindow();

        Log.Information("Startup complete. scrcpyAvailable={ScrcpyAvailable}, scrcpyDir={ScrcpyDir}",
            File.Exists(ScrcpyPath), ScrcpyDir);
    }

    /// <summary>
    /// Base sizes of the interface text scale, in the order the theme declares
    /// them. <see cref="ApplyTextScale"/> multiplies these rather than the
    /// current values, so applying a scale repeatedly cannot compound.
    /// </summary>
    private static readonly (string Key, double Size)[] BaseFontSizes =
    {
        ("FontSizeXs",  11),
        ("FontSizeSm",  12),
        ("FontSizeMd",  13),
        ("FontSizeLg",  15),
        ("FontSizeXl",  18),
        ("FontSizeXxl", 22),
    };

    /// <summary>
    /// Applies the user's interface text size. The theme references these as
    /// DynamicResource, so changing them here re-flows every window that is
    /// already open — no restart, and no second code path for "apply later".
    /// </summary>
    public static void ApplyTextScale(double scale)
    {
        scale = Math.Clamp(scale, 1.0, 1.5);
        foreach (var (key, size) in BaseFontSizes)
            Current.Resources[key] = Math.Round(size * scale, 1);
    }

    // -------------------------------------------------------------------
    //  Theme
    //
    //  The palette lives in its own dictionary, merged at index 0 ahead of
    //  Theme.xaml (see App.xaml). Every colour in the app is referenced with
    //  DynamicResource, so replacing that one entry re-colours every window
    //  that is already open — no restart, and no second code path.
    // -------------------------------------------------------------------

    private const int PaletteDictionaryIndex = 0;

    /// <summary>Resolves <see cref="AppTheme.System"/> against the Windows setting.</summary>
    public static bool IsLightTheme(AppTheme theme) => theme switch
    {
        AppTheme.Light => true,
        AppTheme.Dark => false,
        AppTheme.Nordic => false,
        AppTheme.Cyberpunk => false,
        _ => IsWindowsInLightMode(),
    };

    /// <summary>
    /// Whether Windows is set to light mode for apps. Falls back to dark — the
    /// original MirrorHub look — if the value is missing or unreadable, which
    /// it is on older builds.
    /// </summary>
    internal static bool IsWindowsInLightMode()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not read the Windows app theme preference");
            return false;
        }
    }

    public static void ApplyTheme(AppTheme theme)
    {
        // Resolution and paths live in Palettes, because the theme preview
        // cards have to load these same files without switching to them - and
        // two copies of this mapping would be two places for a theme to go
        // missing from.
        var resolved = Palettes.Resolve(theme, IsWindowsInLightMode());
        var sourcePath = Palettes.SourceFor(resolved);
        var source = new Uri(sourcePath, UriKind.Absolute);

        var merged = Current.Resources.MergedDictionaries;
        if (merged.Count == 0) return;

        // Replaced rather than appended: leaving the old palette in place would
        // keep its keys in the lookup chain, and which one won would depend on
        // merge order rather than on the setting.
        merged[PaletteDictionaryIndex] = new ResourceDictionary { Source = source };
        Log.Information("Theme applied: {Theme} (palette={Palette})", theme, sourcePath);
    }

    /// <summary>
    /// Opens the main window and starts device polling. Also reached from the
    /// blocked / offline screens, whose Retry now recovers in place instead of
    /// relaunching the process.
    /// </summary>
    public static void OpenMainWindow()
    {
        ApplyTheme(MainVm.Settings.Ui.Theme);
        ApplyTextScale(MainVm.Settings.Ui.SafeTextScale);

        var window = new MainWindow();
        Current.MainWindow = window;
        window.Show();

        Watcher.Start(); // no-op if it is already running
    }
    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("MirrorHub shutting down");
        try { MainVm.Shutdown(); }
        catch (Exception ex) { Log.Error(ex, "Error during MainVm.Shutdown"); }
        try { Watcher.DisposeAsync().AsTask().Wait(1000); }
        catch (Exception ex) { Log.Error(ex, "Error disposing AdbDeviceWatcher"); }
        AppLog.Shutdown();
        base.OnExit(e);
    }
}