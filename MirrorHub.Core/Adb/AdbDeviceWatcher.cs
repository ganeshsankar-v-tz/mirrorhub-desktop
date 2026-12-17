using MirrorHub.Core.Models;

namespace MirrorHub.Core.Adb;

public sealed class AdbDeviceWatcher : IAsyncDisposable
{
    private readonly AdbService _adb;
    private readonly TimeSpan _interval;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private IReadOnlyList<AndroidDevice> _last = Array.Empty<AndroidDevice>();

    public event Action<IReadOnlyList<AndroidDevice>>? DevicesChanged;

    public event Action<Exception>? PollError;

    public AdbDeviceWatcher(AdbService adb, TimeSpan? interval = null)
    {
        _adb = adb;
        _interval = interval ?? TimeSpan.FromMilliseconds(800);
    }

    public void Start()
    {
        if (_loop is not null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    /// <summary>
    /// Lists devices now instead of waiting for the next poll.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Delivers unconditionally, where the loop only delivers on a change. The
    /// poll is under a second, so a refresh is almost never about seeing
    /// something sooner — it is what someone presses when the list looks
    /// wrong, and a refresh that decides nothing changed and stays silent is
    /// indistinguishable from one that did not run.
    /// </para>
    /// <para>
    /// Restarts the adb server first. The case this is actually for is a dead
    /// or wedged server, where listing again against it would report the same
    /// nothing however many times it is asked.
    /// </para>
    /// </remarks>
    public async Task RefreshNowAsync(CancellationToken ct = default)
    {
        try { await _adb.StartServerAsync(ct); } catch (Exception ex) { PollError?.Invoke(ex); }

        var current = await _adb.ListDevicesAsync(ct);

        _last = current;
        DevicesChanged?.Invoke(current);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        try { await _adb.StartServerAsync(ct); } catch (Exception ex) { PollError?.Invoke(ex); }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var current = await _adb.ListDevicesAsync(ct);
                if (!Equal(current, _last))
                {
                    try
                    {
                        DevicesChanged?.Invoke(current);
                        _last = current; // only mark as delivered on success
                    }
                    catch (Exception ex) { PollError?.Invoke(ex); }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { PollError?.Invoke(ex); }

            try { await Task.Delay(_interval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private static bool Equal(IReadOnlyList<AndroidDevice> a, IReadOnlyList<AndroidDevice> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_loop is not null) { try { await _loop; } catch { } }
        _cts?.Dispose();
    }
}