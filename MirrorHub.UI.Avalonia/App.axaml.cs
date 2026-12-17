using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using MirrorHub.Core.Access;
using MirrorHub.Core.Adb;
using MirrorHub.Core.Configuration;
using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;
using MirrorHub.Streaming.Decoder;
using MirrorHub.Streaming.Server;
using MirrorHub.UI.Avalonia.Themes;
using MirrorHub.UI.Avalonia.ViewModels;
using MirrorHub.UI.Avalonia.Views;

namespace MirrorHub.UI.Avalonia;

public partial class App : Application
{
    public static string AdbPath { get; private set; } = BundledTools.AdbFileName;
    public static string? ServerJarPath { get; private set; }

    public static AdbService? Adb { get; private set; }
    public static SettingsStore SettingsStore { get; } = new();

    /// <summary>
    /// Tracks the adb forwards this process opens, so ones orphaned by a crash
    /// can be swept on the next launch.
    /// </summary>
    public static ForwardRegistry ForwardRegistry { get; } = new(
        Path.Combine(AppEnvironment.LocalStateDir, "adb-forwards.tsv"));

    /// <summary>
    /// Why the decoder could not be prepared, or null if it was. Held rather
    /// than thrown: a missing FFmpeg should surface in the window as a sentence
    /// the user can act on, not as a crash before anything is drawn.
    /// </summary>
    public static string? DecoderProblem { get; private set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // Before any window. A window built without a palette resolves every
        // brush to nothing, which is not a degraded window but an unreadable
        // one.
        ThemeManager.Apply(SettingsStore.Load().Ui.Theme);

        AdbPath = BundledTools.ResolveAdbPath();
        ServerJarPath = BundledTools.ResolveServerPath();
        Adb = new AdbService(AdbPath);

        // Point FFmpeg at the bundled natives once, before any session starts.
        // Each decoder instance shares the process-wide search path.
        if (!FFmpegVideoDecoder.TryConfigureSearchPath(BundledTools.ResourceRoot, out var problem))
            DecoderProblem = problem;

        _ = SweepOrphanedForwardsAsync();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            OpenMainWindow(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Removes adb forwards left behind by a previous run that died without
    /// cleaning up.
    /// </summary>
    /// <remarks>
    /// Only forwards recorded against a process that is no longer running are
    /// touched. Sweeping by name would be unsafe: a
    /// <c>localabstract:scrcpy_*</c> forward is indistinguishable from one
    /// belonging to a running scrcpy or QtScrcpy, and tearing theirs down would
    /// break a session we know nothing about.
    /// </remarks>
    private static async Task SweepOrphanedForwardsAsync()
    {
        if (Adb is null) return;

        var stale = ForwardRegistry.StaleEntries();
        if (stale.Count == 0) return;

        foreach (var entry in stale)
        {
            try { await Adb.RemoveForwardAsync(entry.Serial, entry.Local); }
            catch { /* the device may be long gone; the record still goes */ }
        }

        ForwardRegistry.Remove(stale);
    }

    /// <summary>
    /// Everything the first-run check needs to know about this machine.
    /// </summary>
    /// <remarks>
    /// Gathering is separated from judging: the rules live in
    /// <see cref="SetupReport"/> in Core, where every combination is tested,
    /// including the ones that need a Linux box with no udev rules and a phone
    /// plugged into it.
    /// </remarks>
    public static async Task<SetupFacts> ProbeSetupAsync(CancellationToken token = default)
    {
        var adbWorks = false;
        IReadOnlyList<AndroidDevice> devices = Array.Empty<AndroidDevice>();

        if (Adb is not null)
        {
            try
            {
                devices = await Adb.ListDevicesAsync(token);
                adbWorks = true;
            }
            catch
            {
                // Not being able to run adb is the finding, not an error to
                // propagate — the check page is where it gets explained.
            }
        }

        // Asked, not assumed. The bundles genuinely differ — scrcpy's is built
        // --disable-everything with no encoders at all, a general LGPL build
        // has every codec — so which features exist is a runtime fact about
        // this install, not a compile-time one.
        var ffmpeg = DecoderProblem is null
            ? FFmpegProbe.Current
            : new FFmpegCapabilities(null, false, false, DecoderProblem);

        return new SetupFacts(
            ServerJarPath,
            DecoderProblem,
            adbWorks,
            devices,
            PlatformIdentity.Platform,
            ffmpeg.CanRecordCombined,
            ffmpeg.CanInspectRecordings);
    }

    public static Version CurrentVersion { get; } =
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
    private void OpenMainWindow(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var vm = new MainViewModel(Adb!, SettingsStore);
        var window = new MainWindow { DataContext = vm };

        vm.Start();

        desktop.MainWindow = window;
        desktop.ShutdownRequested += (_, e) => OnShutdownRequested(desktop, vm, e);

    }

    private bool _cleanedUp;

    /// <summary>
    /// Stops every session before letting the process exit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Sessions own state that outlives us — a server process on the device and
    /// an adb forward on this machine — and neither is released by the process
    /// simply ending. Leaked forwards accumulate one per run.
    /// </para>
    /// <para>
    /// Cancelling the shutdown and restarting it once the cleanup finishes,
    /// rather than blocking here. Waiting synchronously on the UI thread
    /// deadlocks: the awaits inside the teardown capture Avalonia's
    /// synchronisation context and need this very thread to resume, so it hangs
    /// forever and every forward leaks anyway. Measured before the fix: the
    /// window closed and the process never exited.
    /// </para>
    /// </remarks>
    private async void OnShutdownRequested(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainViewModel vm,
        ShutdownRequestedEventArgs e)
    {
        if (_cleanedUp) return;

        e.Cancel = true;

        try
        {
            // Bounded: an unresponsive adb must not leave a window-less process
            // behind that the user can only end from Task Manager.
            await vm.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException) { }
        catch (Exception) { }

        _cleanedUp = true;
        desktop.Shutdown();
    }
}
