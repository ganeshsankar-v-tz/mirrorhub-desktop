using System.Globalization;

namespace MirrorHub.Streaming.Server;

/// <summary>One adb forward this machine opened, and who opened it.</summary>
public readonly record struct ForwardEntry(int Pid, string Serial, string Local)
{
    public string ToLine() => string.Join('\t', Pid.ToString(CultureInfo.InvariantCulture), Serial, Local);

    public static bool TryParse(string? line, out ForwardEntry entry)
    {
        entry = default;
        if (string.IsNullOrWhiteSpace(line)) return false;

        var parts = line.Split('\t');
        if (parts.Length != 3) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)) return false;
        if (parts[1].Length == 0 || parts[2].Length == 0) return false;

        entry = new ForwardEntry(pid, parts[1], parts[2]);
        return true;
    }
}

/// <summary>
/// Remembers which adb forwards belong to us, so the ones a crash left behind
/// can be cleaned up next launch.
/// </summary>
/// <remarks>
/// <para>
/// A session removes its own forward when it stops, but nothing runs when the
/// process is killed — Task Manager, a crash, a modal dialog blocking the
/// close and the user giving up. What is left behind is not harmless: the
/// forward holds a local port, and the scrcpy server on the other end keeps
/// running with <c>stay_awake</c> set, which visibly drains the phone.
/// </para>
/// <para>
/// Cleaning up by pattern is not safe — a <c>localabstract:scrcpy_*</c>
/// forward is indistinguishable from one belonging to a running scrcpy or
/// QtScrcpy, and removing theirs would break a session we know nothing about.
/// So each forward is recorded against the process id that opened it, and only
/// entries whose process is gone are swept.
/// </para>
/// </remarks>
public sealed class ForwardRegistry
{
    private readonly string _path;
    private readonly int _pid;
    private readonly object _lock = new();

    public ForwardRegistry(string statePath, int? pid = null)
    {
        _path = statePath;
        _pid = pid ?? Environment.ProcessId;
    }

    public void Record(string serial, string local)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.AppendAllLines(_path, new[] { new ForwardEntry(_pid, serial, local).ToLine() });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public void Forget(string serial, string local)
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path)) return;

                var keep = File.ReadAllLines(_path)
                    .Where(line => !(ForwardEntry.TryParse(line, out var e)
                                  && e.Pid == _pid
                                  && e.Serial == serial
                                  && e.Local == local))
                    .ToArray();

                File.WriteAllLines(_path, keep);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>All recorded entries, malformed lines skipped.</summary>
    public IReadOnlyList<ForwardEntry> Entries()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path)) return Array.Empty<ForwardEntry>();

                return File.ReadAllLines(_path)
                    .Select(line => ForwardEntry.TryParse(line, out var e) ? e : (ForwardEntry?)null)
                    .Where(e => e.HasValue)
                    .Select(e => e!.Value)
                    .ToList();
            }
            catch (IOException) { return Array.Empty<ForwardEntry>(); }
            catch (UnauthorizedAccessException) { return Array.Empty<ForwardEntry>(); }
        }
    }

    /// <summary>
    /// Entries whose owning process is no longer running, and which are
    /// therefore ours to clean up.
    /// </summary>
    /// <param name="isProcessAlive">
    /// Injectable so the decision can be tested without spawning processes.
    /// </param>
    public IReadOnlyList<ForwardEntry> StaleEntries(Func<int, bool>? isProcessAlive = null)
    {
        var alive = isProcessAlive ?? IsProcessAlive;

        // Our own entries are never stale, even though our pid is alive — the
        // check is the same either way, but saying so makes the intent clear.
        return Entries().Where(e => e.Pid != _pid && !alive(e.Pid)).ToList();
    }

    /// <summary>Drops the given entries from the record.</summary>
    public void Remove(IEnumerable<ForwardEntry> entries)
    {
        var gone = entries.ToHashSet();
        if (gone.Count == 0) return;

        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path)) return;

                var keep = File.ReadAllLines(_path)
                    .Where(line => !(ForwardEntry.TryParse(line, out var e) && gone.Contains(e)))
                    .ToArray();

                File.WriteAllLines(_path, keep);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            // No such process.
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch
        {
            // Anything else — a permissions problem reading another user's
            // process — is treated as alive, because removing a forward that
            // is still in use is worse than leaving a dead one behind.
            return true;
        }
    }
}
