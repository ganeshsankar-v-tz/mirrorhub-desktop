using System.Runtime.InteropServices;

namespace MirrorHub.Core.Configuration;

/// <summary>
/// Finds the bundled <c>adb</c> and <c>scrcpy-server</c>.
/// </summary>
/// <remarks>
/// Three things make this more than a <c>Path.Combine</c>:
/// the executable is <c>adb.exe</c> on Windows and <c>adb</c> everywhere else;
/// we ship per-RID folders once there is more than one platform, but the
/// existing Windows layout is flat and must keep working; and a bundled binary
/// extracted from a zip on Unix arrives without its executable bit, so it has
/// to be restored before the first launch or the process fails to start with a
/// permission error that reads like a missing file.
/// </remarks>
public static class BundledTools
{
    /// <summary>Folder holding the bundled binaries, next to the app.</summary>
    public static string ResourceRoot { get; } =
        Path.Combine(AppContext.BaseDirectory, "Resources", "scrcpy");

    public static string AdbFileName => OperatingSystem.IsWindows() ? "adb.exe" : "adb";

    /// <summary>
    /// The scrcpy server JAR, which ships without a <c>.jar</c> extension.
    /// Platform-independent — the same file runs on every host.
    /// </summary>
    public const string ServerFileName = "scrcpy-server";

    /// <summary>
    /// Runtime identifier folder we prefer, e.g. <c>osx-arm64</c>. Publishing
    /// per-RID assets means several adb builds can coexist in one tree.
    /// </summary>
    public static string RuntimeIdentifier
    {
        get
        {
            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "arm64",
                Architecture.X64   => "x64",
                Architecture.X86   => "x86",
                _                  => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            };

            if (OperatingSystem.IsWindows()) return $"win-{arch}";
            if (OperatingSystem.IsMacOS())   return $"osx-{arch}";
            if (OperatingSystem.IsLinux())   return $"linux-{arch}";

            return $"unknown-{arch}";
        }
    }

    /// <summary>
    /// Candidate locations for <paramref name="fileName"/>, most specific
    /// first: the per-RID folder, then the flat folder the Windows build
    /// already uses.
    /// </summary>
    public static IEnumerable<string> CandidatePaths(string fileName, string? root = null)
    {
        var baseDir = root ?? ResourceRoot;

        yield return Path.Combine(baseDir, RuntimeIdentifier, fileName);
        yield return Path.Combine(baseDir, fileName);
    }

    /// <summary>
    /// First candidate that exists, or null. Does not fall back to PATH —
    /// callers decide whether a system adb is acceptable, because mixing a
    /// system adb with a bundled one restarts the adb server and drops every
    /// existing connection.
    /// </summary>
    public static string? FindBundled(string fileName, string? root = null)
        => CandidatePaths(fileName, root).FirstOrDefault(File.Exists);

    /// <summary>
    /// Locates adb, preferring the bundled copy and falling back to the name
    /// alone so the OS resolves it from PATH — which is the normal arrangement
    /// on Linux, where adb comes from the distribution's android-tools package.
    /// </summary>
    public static string ResolveAdbPath(string? root = null)
    {
        var bundled = FindBundled(AdbFileName, root);
        if (bundled is null) return AdbFileName;

        EnsureExecutable(bundled);
        return bundled;
    }

    /// <summary>Locates the scrcpy server JAR, or null if it was not bundled.</summary>
    public static string? ResolveServerPath(string? root = null)
        => FindBundled(ServerFileName, root);

    /// <summary>
    /// Restores the owner-execute bit on Unix. No-op on Windows, and quiet on
    /// failure: a read-only install directory is a legitimate deployment, and
    /// the file may already be executable.
    /// </summary>
    public static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        if (!File.Exists(path)) return;

        try
        {
            var mode = File.GetUnixFileMode(path);
            const UnixFileMode executable =
                UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

            if ((mode & UnixFileMode.UserExecute) != 0) return;

            File.SetUnixFileMode(path, mode | executable);
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
        catch (PlatformNotSupportedException) { }
    }
}
