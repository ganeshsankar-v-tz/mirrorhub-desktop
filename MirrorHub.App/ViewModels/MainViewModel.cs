using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using MirrorHub.Core.Adb;
using MirrorHub.Core.Models;
using MirrorHub.Core.Scrcpy;
using MirrorHub.Core.Settings;
using Serilog;

// The shared rules, aliased because this view model already exposes a
// DeviceGroups property and the two would otherwise shadow each other.
using GroupRules = MirrorHub.Core.Models.DeviceGroups;

namespace MirrorHub.App.ViewModels;

public sealed class MainViewModel
{
    private readonly AdbService _adb;
    private readonly AdbDeviceWatcher _watcher;
    private readonly string _scrcpyPath;
    private readonly SettingsStore _settingsStore;
    private readonly Dictionary<string, ScrcpyProcess> _processes = new();
    private readonly Dictionary<string, ScrcpyRecorder> _recorders = new();
    // Session-only per-device max-size override (px). Not persisted — resets
    // when the app restarts. Populated by the tile's Resolution menu.
    // A key mapping to null means "device native" (clears any Settings value).
    private readonly Dictionary<string, string?> _sessionMaxSize = new();

    public ObservableCollection<AndroidDevice> Devices { get; } = new();
    public MirrorHubSettings Settings { get; private set; }

    public event Action? DevicesChanged;
    public event Action? SettingsChanged;

    public MainViewModel(AdbService adb, AdbDeviceWatcher watcher, string scrcpyPath, SettingsStore settingsStore)
    {
        _adb = adb;
        _watcher = watcher;
        _scrcpyPath = scrcpyPath;
        _settingsStore = settingsStore;
        Settings = _settingsStore.Load();
        _watcher.DevicesChanged += OnDevicesChanged;
    }

    public void SaveSettings(MirrorHubSettings newSettings)
    {
        Settings = newSettings;
        _settingsStore.Save(newSettings);
        SettingsChanged?.Invoke();
    }

    public void SavePreset(string name, ViewMode viewMode, int gridColumns, IEnumerable<string> serials)
    {
        var existing = Settings.Presets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.ViewMode = viewMode;
            existing.GridColumns = gridColumns;
            existing.DeviceSerials = serials.ToList();
            existing.CreatedAt = DateTime.Now;
        }
        else
        {
            Settings.Presets.Add(new WorkspacePreset
            {
                Name = name,
                ViewMode = viewMode,
                GridColumns = gridColumns,
                DeviceSerials = serials.ToList(),
                CreatedAt = DateTime.Now
            });
        }
        _settingsStore.Save(Settings);
        SettingsChanged?.Invoke();
    }

    // ----- Device groups -----

    public IReadOnlyList<DeviceGroup> DeviceGroups => Settings.DeviceGroups;

    /// <summary>
    /// Creates or replaces a group. An empty group is not stored.
    /// </summary>
    /// <remarks>
    /// The rules are <see cref="DeviceGroups"/> in Core, shared with the
    /// Avalonia build. They were here, and the other shell ignored the setting
    /// entirely — a setting one build writes and the other drops is worse than
    /// one neither supports.
    /// </remarks>
    public void SaveDeviceGroup(string name, IEnumerable<string> serials)
    {
        if (!GroupRules.Save(Settings.DeviceGroups, name, serials)) return;

        SaveSettings(Settings);
        Log.Information("Device group saved: {Name}", name);
    }

    public void DeleteDeviceGroup(string name)
    {
        if (GroupRules.Delete(Settings.DeviceGroups, name)) SaveSettings(Settings);
    }

    public void DeletePreset(string name)
    {
        Settings.Presets.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        _settingsStore.Save(Settings);
        SettingsChanged?.Invoke();
    }

    public string SettingsFilePath => _settingsStore.FilePath;

    public bool ScrcpyAvailable => File.Exists(_scrcpyPath);
    public string ScrcpyPath => _scrcpyPath;

    private void OnDevicesChanged(IReadOnlyList<AndroidDevice> devices)
    {
        // Watcher fires on a background thread — marshal to the UI thread
        // before touching ObservableCollection (WPF binds it to the UI thread).
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            ApplyDevices(devices);
        else
            dispatcher.Invoke(() => ApplyDevices(devices));
    }

    private void ApplyDevices(IReadOnlyList<AndroidDevice> devices)
    {
        // Reconciled rather than rebuilt: a Clear()/re-add cycle resets the
        // ListBox selection on every poll that changes anything, so plugging in
        // one device used to deselect another. See DeviceListSync.
        DeviceListSync.Apply(Devices, devices);
        DevicesChanged?.Invoke();
    }

    public async Task RefreshDevicesAsync()
    {
        var list = await _adb.ListDevicesAsync();
        OnDevicesChanged(list);
    }

    public Task<bool> ConnectWifiAsync(string hostPort) => _adb.ConnectAsync(hostPort);

    /// <summary>
    /// Pairs then optionally connects on the device's normal debug port.
    /// Returns success flag and adb's raw output for display in the dialog.
    /// </summary>
    public async Task<(bool Success, string Output)> PairWifiAsync(
        string pairHostPort, string code, string? connectHostPort)
    {
        var result = await _adb.PairAsync(pairHostPort, code);
        if (result.Success && !string.IsNullOrWhiteSpace(connectHostPort))
        {
            var connected = await _adb.ConnectAsync(connectHostPort);
            var extra = connected
                ? $"\nConnected to {connectHostPort}"
                : $"\nPaired, but failed to connect to {connectHostPort}";
            return (connected, result.Output + extra);
        }
        return result;
    }

    public ScrcpyProcess StartMirror(string serial, ScrcpyOptions? options = null)
    {
        if (_processes.TryGetValue(serial, out var existing) && existing.IsRunning)
            return existing;

        var opts = options ?? BuildOptions(serial);
        var proc = new ScrcpyProcess(_scrcpyPath, serial, opts);
        var throttle = new StderrThrottle();
        proc.ErrorReceived += line =>
        {
            if (throttle.ShouldLog(line))
                Log.Warning("scrcpy[{Serial}] stderr: {Line}", serial, line);
        };
        // scrcpy reports almost everything (including why it is quitting) on
        // stdout, so it has to be logged as well or every failure reads as a
        // silent exit.
        var outThrottle = new StderrThrottle();
        proc.OutputReceived += line =>
        {
            if (outThrottle.ShouldLog(line))
                Log.Information("scrcpy[{Serial}] stdout: {Line}", serial, line);
        };
        proc.WindowReady += hwnd =>
            Log.Information(
                "Mirror window ready: {Serial} hwnd={Hwnd} after={Elapsed} firstFrame={FirstFrame}",
                serial, hwnd, proc.WindowFoundAfter, proc.FirstFrameSeen);
        proc.WindowSearchTimedOut += () =>
            Log.Warning("Mirror window never appeared: {Serial} (waited {Timeout})",
                serial, ScrcpyProcess.WindowSearchTimeout);
        proc.Exited += () => Log.Information(
            "Mirror stopped: {Serial} exitCode={ExitCode} windowReady={WindowReady}",
            serial, proc.ExitCode, proc.WindowHandle != IntPtr.Zero);
        proc.Start();
        _processes[serial] = proc;
        Log.Information("Mirror started: {Serial} codec={Codec} bitrate={BitRate} maxSize={MaxSize}",
            serial, opts.VideoCodec, opts.VideoBitRate, opts.MaxSize);
        return proc;
    }

    /// <summary>
    /// The scrcpy options for a device: global settings, overlaid with any
    /// per-device override, and finally
    /// the session-only resolution picked from the tile's toolbar. Shared by
    /// the mirror and the recorder so a recording can't quietly use different
    /// video settings from the stream it was started next to.
    /// </summary>
    private ScrcpyOptions BuildOptions(string serial)
    {
        var opts = ScrcpyOptions.FromSettings(Settings, serial);
        if (_sessionMaxSize.TryGetValue(serial, out var sessionSize))
            opts = opts.WithMaxSize(sessionSize);
        if (_sessionAudio.TryGetValue(serial, out var audioOn))
            opts = opts.WithAudio(audioOn);
        if (_sessionControl.TryGetValue(serial, out var controlOn))
            opts = opts.WithControl(controlOn);
        return opts;
    }

    // Session-only per-device audio switch. Not persisted, like the resolution
    // override next to it: mirroring five phones at once means five audio
    // streams, and the fix has to be reachable per tile rather than only as a
    // global setting.
    private readonly Dictionary<string, bool> _sessionAudio = new();

    /// <summary>
    /// Whether this device's audio is currently forwarded. Falls back to the
    /// global Audio setting when the tile has not overridden it.
    /// </summary>
    public bool IsAudioEnabled(string serial)
        => _sessionAudio.TryGetValue(serial, out var v) ? v : Settings.Audio.Enabled;

    /// <summary>
    /// Sets this device's audio for the rest of the session. Takes effect on
    /// the next mirror start — call <see cref="RestartMirror"/> to apply now.
    /// </summary>
    public void SetSessionAudio(string serial, bool enabled) => _sessionAudio[serial] = enabled;

    // Session-only per-device input lock. Useful when a phone is showing
    // something you must not disturb — a running test, a demo, a device being
    // observed — where a stray click on the tile would interfere.
    private readonly Dictionary<string, bool> _sessionControl = new();

    /// <summary>Whether clicks and keys on this tile reach the device.</summary>
    public bool IsControlEnabled(string serial)
        => !_sessionControl.TryGetValue(serial, out var v) || v;

    /// <summary>
    /// Allows or refuses input for this device. Takes effect on the next mirror
    /// start — call <see cref="RestartMirror"/> to apply now.
    /// </summary>
    public void SetSessionControl(string serial, bool enabled) => _sessionControl[serial] = enabled;

    /// <summary>The live scrcpy session for a device, if one is running.</summary>
    public ScrcpyProcess? TryGetProcess(string serial)
        => _processes.TryGetValue(serial, out var p) && p.IsRunning ? p : null;

    public void StopMirror(string serial)
    {
        if (_processes.Remove(serial, out var proc))
        {
            proc.Dispose();
            Log.Information("Mirror disposed: {Serial}", serial);
        }
    }

    /// <summary>
    /// Session-scoped max-size override for a device. <paramref name="maxSize"/>
    /// null or empty means "device native". Takes effect on the next mirror
    /// start (call <see cref="RestartMirror"/> to apply immediately).
    /// </summary>
    public void SetSessionMaxSize(string serial, string? maxSize)
    {
        if (maxSize is null)
            _sessionMaxSize.Remove(serial);
        else
            _sessionMaxSize[serial] = string.IsNullOrWhiteSpace(maxSize) ? null : maxSize.Trim();
    }

    /// <summary>Current session max-size for a device, or null if none set.</summary>
    public string? GetSessionMaxSize(string serial)
        => _sessionMaxSize.TryGetValue(serial, out var v) ? v : null;

    /// <summary>
    /// Stops the current scrcpy process for the device (synchronously, so the
    /// device is free before the new instance grabs it) and starts a fresh
    /// one using the current settings + session overrides.
    /// </summary>
    public ScrcpyProcess RestartMirror(string serial)
    {
        if (_processes.Remove(serial, out var old))
        {
            try { old.StopSync(2000); } catch { }
            Log.Information("Mirror restarting: {Serial}", serial);
        }
        return StartMirror(serial);
    }

    public void Shutdown()
    {
        foreach (var r in _recorders.Values) try { r.Dispose(); } catch { }
        _recorders.Clear();
        foreach (var p in _processes.Values) try { p.StopSync(1500); } catch { }
        _processes.Clear();
    }

    // --- Device controls (per-tile) ---

    public bool SyncControlsEnabled { get; set; }

    public Task KeyEventAsync(string serial, int keyCode)
        => _adb.KeyEventAsync(serial, keyCode);

    /// <summary>
    /// Sends the specified key event to every currently-mirroring device in parallel.
    /// Common keycodes: 3=HOME, 4=BACK, 24=VOL+, 25=VOL-, 26=POWER, 187=RECENTS.
    /// </summary>
    public async Task BroadcastKeyEventAsync(int keyCode)
    {
        var serials = _processes.Keys.ToList();
        if (serials.Count == 0) return;

        var tasks = serials.Select(s => _adb.KeyEventAsync(s, keyCode));
        await Task.WhenAll(tasks);
        Log.Information("Broadcast key event {KeyCode} sent to {Count} device(s)", keyCode, serials.Count);
    }

    /// <summary>Screenshot path convention: %USERPROFILE%\Pictures\MirrorHub\model_yyyyMMdd_HHmmss.png.</summary>
    public string BuildScreenshotPath(string serial, string? model)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "MirrorHub");
        var safe = SanitizeFileName((string.IsNullOrWhiteSpace(model) ? serial : model!) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        return Path.Combine(dir, safe + ".png");
    }

    public Task ScreenshotAsync(string serial, string savePath)
        => _adb.ScreenshotAsync(serial, savePath);

    public async Task<(bool Success, string Output)> InstallApkAsync(string serial, string apkPath)
    {
        Log.Information("Install APK started: {Serial} {Apk}", serial, apkPath);
        var res = await _adb.InstallApkAsync(serial, apkPath);
        if (res.Success) Log.Information("Install APK ok: {Serial} {Apk}", serial, apkPath);
        else            Log.Warning("Install APK failed: {Serial} {Apk} :: {Output}", serial, apkPath, res.Output);
        return res;
    }

    /// <summary>
    /// Copies a file to the device's Downloads folder. Returns the remote path
    /// on success, or adb's complaint on failure.
    /// </summary>
    public async Task<(bool Success, string Output)> PushFileAsync(string serial, string localPath)
    {
        Log.Information("Push started: {Serial} {File}", serial, localPath);
        var res = await _adb.PushFileAsync(serial, localPath);
        if (res.Success) Log.Information("Push ok: {Serial} -> {Remote}", serial, res.Output);
        else             Log.Warning("Push failed: {Serial} {File} :: {Output}", serial, localPath, res.Output);
        return res;
    }

    public IReadOnlyCollection<string> MirroringSerials => _processes.Keys.ToList();

    /// <summary>
    /// Sends the same text to every currently-mirroring device in parallel.
    /// Returns per-serial success/error so the caller can show a summary.
    /// </summary>
    public Task<Dictionary<string, string>> BroadcastTextAsync(string text)
        => BroadcastTextAsync(text, _processes.Keys.ToList());

    /// <summary>
    /// Sends to a chosen subset.
    ///
    /// The broadcast dialog lets the user take devices out of the blast
    /// radius, and without this overload that choice had no effect: the send
    /// went to every mirroring device regardless, while the interface showed
    /// the excluded ones sitting quietly unticked. An editable target set that
    /// is not honoured is worse than no target set at all.
    ///
    /// A serial that stopped mirroring between choosing and sending is dropped
    /// here rather than attempted; the caller reports it as a failure for that
    /// device, because silently sending to fewer devices than the button said
    /// is its own defect.
    /// </summary>
    public async Task<Dictionary<string, string>> BroadcastTextAsync(
        string text, IEnumerable<string> serials)
    {
        var results = new Dictionary<string, string>();
        var live = serials.Where(_processes.ContainsKey).ToList();
        var tasks = live.Select(async serial =>
        {
            try { await _adb.InputTextAsync(serial, text); return (serial, "ok"); }
            catch (Exception ex) { return (serial, "error: " + ex.Message); }
        });
        foreach (var (serial, status) in await Task.WhenAll(tasks))
            results[serial] = status;
        Log.Information("Broadcast text sent to {Count} device(s), length={Length}", results.Count, text.Length);
        return results;
    }

    // ----- Device aliases -----

    /// <summary>Alias if set, else model, else serial.</summary>
    public string DisplayNameFor(AndroidDevice d)
    {
        if (Settings.DeviceAliases.TryGetValue(d.Serial, out var alias) && !string.IsNullOrWhiteSpace(alias))
            return alias;
        return string.IsNullOrWhiteSpace(d.Model) ? d.Serial : d.Model!;
    }

    public string DisplayNameFor(string serial, string? fallbackModel = null)
    {
        if (Settings.DeviceAliases.TryGetValue(serial, out var alias) && !string.IsNullOrWhiteSpace(alias))
            return alias;
        return string.IsNullOrWhiteSpace(fallbackModel) ? serial : fallbackModel!;
    }

    public void SetAlias(string serial, string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            Settings.DeviceAliases.Remove(serial);
        else
            Settings.DeviceAliases[serial] = alias.Trim();
        SaveSettings(Settings);
    }

    public Task DisconnectAsync(string hostPort) => _adb.DisconnectAsync(hostPort);

    // ----- Per-device overrides -----

    public DeviceOverride? GetOverride(string serial)
        => Settings.DeviceOverrides.TryGetValue(serial, out var ov) ? ov : null;

    public void SetOverride(string serial, DeviceOverride? ov)
    {
        if (ov is null || ov.IsEmpty)
            Settings.DeviceOverrides.Remove(serial);
        else
            Settings.DeviceOverrides[serial] = ov;
        SaveSettings(Settings);
    }

    // --- Screen recording ---

    public bool IsRecording(string serial)
        => _recorders.TryGetValue(serial, out var r) && r.IsRunning;

    public string BuildRecordingPath(string serial, string? model)
    {
        var dir = string.IsNullOrWhiteSpace(Settings.Recording.OutputFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MirrorHub")
            : Settings.Recording.OutputFolder;

        var safe = SanitizeFileName((string.IsNullOrWhiteSpace(model) ? serial : model!)
                                    + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        return Path.Combine(dir, safe + ".mp4");
    }

    /// <summary>
    /// Path for a whole-grid recording (every device in one video). Lands in the
    /// same folder as per-device recordings so the gallery lists them together.
    /// </summary>
    public string BuildPageRecordingPath()
    {
        var dir = string.IsNullOrWhiteSpace(Settings.Recording.OutputFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MirrorHub")
            : Settings.Recording.OutputFolder;

        var name = SanitizeFileName("AllDevices_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        return Path.Combine(dir, name + ".mp4");
    }

    /// <summary>Starts a headless recorder in parallel with the live mirror.</summary>
    public ScrcpyRecorder StartRecording(string serial, string outputPath)
    {
        if (_recorders.TryGetValue(serial, out var existing) && existing.IsRunning)
            return existing;

        // Same options as the live mirror: the recording used to ignore the
        // user's resolution / bit rate / codec entirely and always capture at
        // device native.
        var opts = BuildOptions(serial);
        var rec = new ScrcpyRecorder(_scrcpyPath, serial, outputPath, opts);
        var throttle = new StderrThrottle();
        rec.ErrorReceived += line =>
        {
            if (throttle.ShouldLog(line))
                Log.Warning("recorder[{Serial}] stderr: {Line}", serial, line);
        };
        rec.Start();
        _recorders[serial] = rec;
        Log.Information(
            "Recording started: {Serial} -> {Path} codec={Codec} bitrate={BitRate} maxSize={MaxSize}",
            serial, outputPath, opts.VideoCodec, opts.VideoBitRate, opts.MaxSize);
        return rec;
    }

    public string? StopRecording(string serial)
    {
        if (!_recorders.Remove(serial, out var rec)) return null;
        var path = rec.OutputPath;
        rec.Dispose();
        Log.Information("Recording stopped: {Serial} -> {Path}", serial, path);
        return path;
    }

    /// <summary>
    /// Stops a recording and waits for scrcpy to write the MP4 trailer, so the
    /// file is playable by the time this returns. Used on paths that are about
    /// to take the UI away — closing a tile, closing the app — where the
    /// fire-and-forget <see cref="StopRecording"/> could lose the tail of the
    /// file. Returns the output path, or null if nothing was recording.
    /// </summary>
    public async Task<string?> StopRecordingAsync(string serial)
    {
        if (!_recorders.Remove(serial, out var rec)) return null;
        var path = rec.OutputPath;
        await rec.StopAsync();
        Log.Information("Recording stopped (awaited): {Serial} -> {Path}", serial, path);
        return path;
    }

    private static string SanitizeFileName(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = s.Select(c => invalid.Contains(c) ? '_' : c);
        return new string(chars.ToArray());
    }

    // Drops indented Java stack-frame lines and coalesces identical repeats.
    // A single failing input-injection on Android can emit ~20 stack frames per
    // touch event; without this, log files reach 10 MB per session.
    private sealed class StderrThrottle
    {
        private string? _lastLine;
        private DateTime _lastAt;

        public bool ShouldLog(string line)
        {
            if (line.Length > 0 && (line[0] == '\t' || line[0] == ' '))
                return false;

            var now = DateTime.UtcNow;
            if (line == _lastLine && (now - _lastAt) < TimeSpan.FromSeconds(2))
            {
                _lastAt = now;
                return false;
            }
            _lastLine = line;
            _lastAt = now;
            return true;
        }
    }
}