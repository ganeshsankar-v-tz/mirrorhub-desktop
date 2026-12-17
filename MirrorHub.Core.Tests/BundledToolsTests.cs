using MirrorHub.Core.Configuration;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Locating the bundled adb and scrcpy-server. Runs on all three OSes, which
/// is the point — the naming and the search order differ per platform and the
/// Windows-only assumptions are exactly what this suite exists to catch.
/// </summary>
public class BundledToolsTests : IDisposable
{
    private readonly string _root;

    public BundledToolsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "mirrorhub-tools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Touch(params string[] segments)
    {
        var path = Path.Combine(new[] { _root }.Concat(segments).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "stub");
        return path;
    }

    [Fact]
    public void AdbIsNamedForThePlatform()
    {
        if (OperatingSystem.IsWindows())
            Assert.Equal("adb.exe", BundledTools.AdbFileName);
        else
            Assert.Equal("adb", BundledTools.AdbFileName);
    }

    [Fact]
    public void TheRuntimeIdentifierNamesThisPlatform()
    {
        var rid = BundledTools.RuntimeIdentifier;

        if (OperatingSystem.IsWindows())  Assert.StartsWith("win-", rid);
        else if (OperatingSystem.IsMacOS()) Assert.StartsWith("osx-", rid);
        else if (OperatingSystem.IsLinux()) Assert.StartsWith("linux-", rid);

        Assert.DoesNotContain(" ", rid);
    }

    [Fact]
    public void TheFlatLayoutTheWindowsBuildAlreadyUsesStillResolves()
    {
        // The shipping layout is Resources/scrcpy/adb.exe with no RID folder.
        // Introducing per-RID folders must not break it.
        var expected = Touch(BundledTools.AdbFileName);

        Assert.Equal(expected, BundledTools.FindBundled(BundledTools.AdbFileName, _root));
    }

    [Fact]
    public void APerRidFolderWinsOverTheFlatOne()
    {
        Touch(BundledTools.AdbFileName);
        var ridCopy = Touch(BundledTools.RuntimeIdentifier, BundledTools.AdbFileName);

        Assert.Equal(ridCopy, BundledTools.FindBundled(BundledTools.AdbFileName, _root));
    }

    [Fact]
    public void NothingBundledMeansNoPath()
    {
        Assert.Null(BundledTools.FindBundled(BundledTools.AdbFileName, _root));
        Assert.Null(BundledTools.ResolveServerPath(_root));
    }

    [Fact]
    public void AMissingAdbFallsBackToTheBareNameSoThePathIsSearched()
    {
        // Normal on Linux, where adb comes from the distribution package rather
        // than from our bundle.
        Assert.Equal(BundledTools.AdbFileName, BundledTools.ResolveAdbPath(_root));
    }

    [Fact]
    public void TheServerJarIsPlatformIndependent()
    {
        var expected = Touch(BundledTools.ServerFileName);

        Assert.Equal(expected, BundledTools.ResolveServerPath(_root));
        // Same file on every host — it is a JAR, and it ships without the
        // extension, which is why the deployer renames it on push.
        Assert.Equal("scrcpy-server", BundledTools.ServerFileName);
    }

    [Fact]
    public void ResolvingAdbRestoresItsExecutableBit()
    {
        var adb = Touch(BundledTools.AdbFileName);

        if (!OperatingSystem.IsWindows())
        {
            // A binary extracted from a zip on Unix arrives non-executable, and
            // the resulting failure reads like a missing file rather than a
            // permissions problem.
            File.SetUnixFileMode(adb, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var resolved = BundledTools.ResolveAdbPath(_root);
        Assert.Equal(adb, resolved);

        if (!OperatingSystem.IsWindows())
            Assert.True((File.GetUnixFileMode(resolved) & UnixFileMode.UserExecute) != 0);
    }

    [Fact]
    public void MakingAMissingFileExecutableIsQuiet()
    {
        // Called on paths that may not exist; a read-only install directory is
        // also a legitimate deployment. Neither should throw.
        BundledTools.EnsureExecutable(Path.Combine(_root, "not-here"));
    }
}
