using MirrorHub.Core.Configuration;
using Xunit;

namespace MirrorHub.Core.Tests;

public class PlatformPathsTests
{
    [Fact]
    public void WindowsPlatformPathsResolvesStandardAppData()
    {
        var paths = new WindowsPlatformPaths();
        var roaming = paths.GetRoamingStateDir("MirrorHub");
        var local = paths.GetLocalStateDir("MirrorHub");

        Assert.Contains("MirrorHub", roaming);
        Assert.Contains("MirrorHub", local);
    }

    [Fact]
    public void MacPlatformPathsUsesLibraryApplicationSupport()
    {
        var paths = new MacPlatformPaths(homeResolver: () => "/Users/developer");

        var roaming = paths.GetRoamingStateDir("MirrorHub");
        var local = paths.GetLocalStateDir("MirrorHub");

        Assert.Equal(Path.Combine("/Users/developer", "Library", "Application Support", "MirrorHub"), roaming);
        Assert.Equal(Path.Combine("/Users/developer", "Library", "Application Support", "MirrorHub"), local);
    }

    [Fact]
    public void LinuxPlatformPathsRespectsXdgVariables()
    {
        var paths = new LinuxPlatformPaths(
            envResolver: key => key switch
            {
                "XDG_CONFIG_HOME" => "/custom/config",
                "XDG_DATA_HOME" => "/custom/data",
                _ => null
            },
            homeResolver: () => "/home/developer");

        var roaming = paths.GetRoamingStateDir("MirrorHub");
        var local = paths.GetLocalStateDir("MirrorHub");

        Assert.Equal(Path.Combine("/custom/config", "MirrorHub"), roaming);
        Assert.Equal(Path.Combine("/custom/data", "MirrorHub"), local);
    }

    [Fact]
    public void LinuxPlatformPathsFallsBackToDotConfigAndDotLocal()
    {
        var paths = new LinuxPlatformPaths(
            envResolver: _ => null,
            homeResolver: () => "/home/developer");

        var roaming = paths.GetRoamingStateDir("MirrorHub");
        var local = paths.GetLocalStateDir("MirrorHub");

        Assert.Equal(Path.Combine("/home/developer", ".config", "MirrorHub"), roaming);
        Assert.Equal(Path.Combine("/home/developer", ".local", "share", "MirrorHub"), local);
    }
}
