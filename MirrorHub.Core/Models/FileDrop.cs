namespace MirrorHub.Core.Models;

/// <summary>What dropping files on a device tile should do.</summary>
public enum DropAction
{
    /// <summary>Nothing droppable, or file drops are disabled.</summary>
    None,

    /// <summary>Install an APK with <c>adb install -r</c>.</summary>
    Install,

    /// <summary>Copy a file to the device's Downloads folder.</summary>
    Push,
}

/// <summary>
/// Decides what a dropped payload means.
/// </summary>
/// <remarks>
/// Shared by both shells because it is a security decision as much as a
/// convenience one, and because the rules are not obvious enough to re-derive:
/// an <c>.apk</c> anywhere in the payload wins, directories are refused rather
/// than half-supported, and both outcomes hang off the same permission flag.
/// That last one matters — allowing a push while blocking an install would let
/// the same APK reach the device by a slightly longer route.
/// </remarks>
public static class FileDrop
{
    /// <summary>
    /// Classifies dropped paths.
    /// </summary>
    /// <param name="installAllowed">
    /// <c>RemoteFlags.ApkInstallEnabled</c>. Gates both outcomes, not just
    /// installs.
    /// </param>
    /// <param name="fileExists">
    /// Injectable for tests; defaults to <see cref="File.Exists"/>. Used to
    /// keep directories out of the push path, which would need a recursive
    /// copy that is not offered.
    /// </param>
    public static DropAction Classify(
        IReadOnlyList<string>? paths,
        bool installAllowed,
        out string path,
        Func<string, bool>? fileExists = null)
    {
        path = string.Empty;

        if (!installAllowed || paths is null || paths.Count == 0) return DropAction.None;

        var exists = fileExists ?? File.Exists;

        // An .apk anywhere in the payload wins: dropping a build output
        // folder's worth of files almost always means "install the apk".
        foreach (var candidate in paths)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;

            if (string.Equals(Path.GetExtension(candidate), ".apk", StringComparison.OrdinalIgnoreCase))
            {
                path = candidate;
                return DropAction.Install;
            }
        }

        foreach (var candidate in paths)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;

            // Directories would need a recursive push; refused rather than
            // half-working.
            if (exists(candidate))
            {
                path = candidate;
                return DropAction.Push;
            }
        }

        return DropAction.None;
    }
}
