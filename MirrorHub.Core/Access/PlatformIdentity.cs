namespace MirrorHub.Core.Access;

public static class PlatformIdentity
{
    public static string Platform => OperatingSystem.IsWindows() ? "win"
        : OperatingSystem.IsMacOS() ? "mac" : OperatingSystem.IsLinux() ? "linux" : "unknown";
}
