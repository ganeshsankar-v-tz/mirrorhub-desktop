namespace MirrorHub.Core.Configuration;

public static class AppEnvironment
{
    public static string LocalStateDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MirrorHubDesktop");
    public static string RoamingStateDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MirrorHubDesktop");
}
