using MirrorHub.Core.Models;
using Xunit;

namespace MirrorHub.Core.Tests;

/// <summary>
/// Classifying a drag payload onto a device tile.
/// </summary>
public class FileDropTests
{
    private static readonly Func<string, bool> Everything = _ => true;
    private static readonly Func<string, bool> Nothing = _ => false;

    [Fact]
    public void AnApkIsAnInstall()
    {
        var action = FileDrop.Classify(new[] { @"C:\build\app.apk" }, true, out var path, Everything);

        Assert.Equal(DropAction.Install, action);
        Assert.Equal(@"C:\build\app.apk", path);
    }

    [Fact]
    public void AnApkAnywhereInThePayloadWins()
    {
        // Dropping a build output folder's worth of files almost always means
        // "install the apk", whatever order the file manager hands them over in.
        var action = FileDrop.Classify(
            new[] { @"C:\build\readme.txt", @"C:\build\mapping.txt", @"C:\build\app.apk" },
            true, out var path, Everything);

        Assert.Equal(DropAction.Install, action);
        Assert.EndsWith("app.apk", path);
    }

    [Fact]
    public void TheExtensionIsMatchedCaseInsensitively()
    {
        Assert.Equal(DropAction.Install,
            FileDrop.Classify(new[] { @"C:\x\App.APK" }, true, out _, Everything));
    }

    [Fact]
    public void AnyOtherFileIsAPush()
    {
        var action = FileDrop.Classify(new[] { @"C:\x\notes.pdf" }, true, out var path, Everything);

        Assert.Equal(DropAction.Push, action);
        Assert.Equal(@"C:\x\notes.pdf", path);
    }

    [Fact]
    public void ADirectoryIsRefusedRatherThanHalfPushed()
    {
        // A recursive copy is not offered, so a folder is not a payload.
        Assert.Equal(DropAction.None,
            FileDrop.Classify(new[] { @"C:\x\some-folder" }, true, out _, Nothing));
    }

    [Fact]
    public void DisabledFileDropsPreventPushesToo()
    {
        // The rule that makes this a security control and not a convenience:
        // allowing a push while blocking an install would let the same APK
        // reach the device by a slightly longer route.
        Assert.Equal(DropAction.None,
            FileDrop.Classify(new[] { @"C:\x\app.apk" }, installAllowed: false, out _, Everything));

        Assert.Equal(DropAction.None,
            FileDrop.Classify(new[] { @"C:\x\notes.pdf" }, installAllowed: false, out _, Everything));
    }

    [Fact]
    public void NothingDroppableIsNoAction()
    {
        Assert.Equal(DropAction.None, FileDrop.Classify(null, true, out _, Everything));
        Assert.Equal(DropAction.None, FileDrop.Classify(Array.Empty<string>(), true, out _, Everything));
    }

    [Fact]
    public void BlankEntriesAreSkippedRatherThanChosen()
    {
        // Some file managers hand over empty strings alongside real paths.
        var action = FileDrop.Classify(
            new[] { "", "   ", @"C:\x\app.apk" }, true, out var path, Everything);

        Assert.Equal(DropAction.Install, action);
        Assert.EndsWith("app.apk", path);
    }

    [Fact]
    public void ThePathIsEmptyWhenNothingIsChosen()
    {
        FileDrop.Classify(new[] { @"C:\x\folder" }, true, out var path, Nothing);

        Assert.Equal(string.Empty, path);
    }

    [Fact]
    public void RealFilesAreDetectedWithoutInjection()
    {
        // The default path uses File.Exists; make sure the wiring is right.
        var temp = Path.Combine(Path.GetTempPath(), "mirrorhub-drop-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(temp, "x");

        try
        {
            Assert.Equal(DropAction.Push, FileDrop.Classify(new[] { temp }, true, out var path));
            Assert.Equal(temp, path);

            Assert.Equal(DropAction.None,
                FileDrop.Classify(new[] { Path.GetTempPath() }, true, out _));
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
