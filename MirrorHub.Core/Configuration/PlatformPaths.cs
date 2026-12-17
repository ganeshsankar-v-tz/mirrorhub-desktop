namespace MirrorHub.Core.Configuration;

public static class PlatformPaths
{
    private static readonly Lazy<IPlatformPaths> _default = new(CreateDefault, isThreadSafe: true);
    private static IPlatformPaths? _custom;

    public static IPlatformPaths Current
    {
        get => _custom ?? _default.Value;
        set => _custom = value;
    }

    public static IPlatformPaths CreateDefault()
    {
        if (OperatingSystem.IsWindows()) return new WindowsPlatformPaths();
        if (OperatingSystem.IsMacOS())   return new MacPlatformPaths();
        if (OperatingSystem.IsLinux())   return new LinuxPlatformPaths();
        return new WindowsPlatformPaths();
    }
}

public sealed class WindowsPlatformPaths : IPlatformPaths
{
    public string GetRoamingStateDir(string folderName)
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), folderName);

    public string GetLocalStateDir(string folderName)
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folderName);
}

public sealed class MacPlatformPaths : IPlatformPaths
{
    private readonly Func<string> _homeResolver;

    public MacPlatformPaths(Func<string>? homeResolver = null)
    {
        _homeResolver = homeResolver ?? GetDefaultHome;
    }

    private static string GetDefaultHome()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile)) return userProfile;
        return Environment.GetEnvironmentVariable("HOME") ?? "";
    }

    public string GetRoamingStateDir(string folderName)
        => Path.Combine(_homeResolver(), "Library", "Application Support", folderName);

    public string GetLocalStateDir(string folderName)
        => Path.Combine(_homeResolver(), "Library", "Application Support", folderName);
}

public sealed class LinuxPlatformPaths : IPlatformPaths
{
    private readonly Func<string, string?> _envResolver;
    private readonly Func<string> _homeResolver;

    public LinuxPlatformPaths(Func<string, string?>? envResolver = null, Func<string>? homeResolver = null)
    {
        _envResolver = envResolver ?? (k => Environment.GetEnvironmentVariable(k));
        _homeResolver = homeResolver ?? GetDefaultHome;
    }

    private static string GetDefaultHome()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile)) return userProfile;
        return Environment.GetEnvironmentVariable("HOME") ?? "";
    }

    public string GetRoamingStateDir(string folderName)
    {
        var xdgConfig = _envResolver("XDG_CONFIG_HOME");
        var baseDir = !string.IsNullOrWhiteSpace(xdgConfig)
            ? xdgConfig
            : Path.Combine(_homeResolver(), ".config");
        return Path.Combine(baseDir, folderName);
    }

    public string GetLocalStateDir(string folderName)
    {
        var xdgData = _envResolver("XDG_DATA_HOME");
        var baseDir = !string.IsNullOrWhiteSpace(xdgData)
            ? xdgData
            : Path.Combine(_homeResolver(), ".local", "share");
        return Path.Combine(baseDir, folderName);
    }
}
