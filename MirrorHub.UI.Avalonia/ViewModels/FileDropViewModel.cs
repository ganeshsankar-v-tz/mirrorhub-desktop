using MirrorHub.Core.Access;
using MirrorHub.Core.Adb;
using MirrorHub.Core.Models;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// Installs an APK, or copies a file, onto the devices a drop landed on.
/// </summary>
/// <remarks>
/// The classification is <see cref="FileDrop"/>'s; this carries it out and
/// reports what happened. A refusal is always explained — a drop that produces
/// no message at all reads as a bug, especially once arbitrary files are
/// otherwise accepted.
/// </remarks>
public sealed class FileDropHandler
{
    private readonly AdbService _adb;

    public FileDropHandler(AdbService adb) => _adb = adb;

    /// <summary>The outcome of a drop, as a sentence for the status strip.</summary>
    public readonly record struct DropResult(bool Accepted, string Message);


    /// <summary>
    /// Classifies a payload without acting on it, for drag-over feedback.
    /// </summary>
    public static DropAction Classify(IReadOnlyList<string>? paths, out string path)
        => FileDrop.Classify(paths, true, out path);

    /// <summary>
    /// Sends the dropped payload to every given device.
    /// </summary>
    /// <remarks>
    /// Sequential rather than parallel: adb serialises installs anyway, and a
    /// failure part-way through should leave a readable trail rather than six
    /// interleaved ones.
    /// </remarks>
    public async Task<DropResult> HandleAsync(
        IReadOnlyList<string>? paths,
        IReadOnlyList<(string Serial, string Title)> devices,
        Action<string>? progress = null,
        CancellationToken ct = default)
    {

        var action = FileDrop.Classify(paths, true, out var file);

        if (action == DropAction.None)
        {
            // Almost always a folder: the classifier only accepts files.
            return new DropResult(false, "Folders can't be sent to a device — drop individual files.");
        }

        if (devices.Count == 0)
            return new DropResult(false, "Start at least one mirror before dropping a file.");

        var name = Path.GetFileName(file);
        var installing = action == DropAction.Install;
        var failures = new List<string>();

        foreach (var (serial, title) in devices)
        {
            ct.ThrowIfCancellationRequested();

            progress?.Invoke(installing
                ? $"Installing {name} on {title}…"
                : $"Copying {name} to {title}…");

            try
            {
                var (ok, output) = installing
                    ? await _adb.InstallApkAsync(serial, file, ct: ct)
                    : await _adb.PushFileAsync(serial, file, ct: ct);

                if (!ok) failures.Add($"{title}: {Summarise(output)}");
            }
            catch (Exception ex)
            {
                failures.Add($"{title}: {ex.Message}");
            }
        }

        var verb = installing ? "Installed" : "Copied";

        // Per device, not a count. "3 succeeded, 1 failed" says something went
        // wrong but not which phone to go and look at.
        return failures.Count == 0
            ? new DropResult(true, $"{verb} {name} on {StatusLabels.Devices(devices.Count)}.")
            : new DropResult(false, $"{name} failed on {string.Join("; ", failures)}");
    }

    /// <summary>
    /// adb's failure output is several lines of which one carries the reason.
    /// </summary>
    private static string Summarise(string output)
    {
        var line = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => l.Contains("fail", StringComparison.OrdinalIgnoreCase));

        return string.IsNullOrWhiteSpace(line)
            ? output.Split('\n').LastOrDefault()?.Trim() ?? "failed"
            : line;
    }
}
