namespace MirrorHub.Core.Configuration;

/// <summary>
/// Abstraction for platform-specific state directory resolution (roaming vs local,
/// dev vs prod, adhering to OS conventions).
/// </summary>
public interface IPlatformPaths
{
    string GetRoamingStateDir(string folderName);
    string GetLocalStateDir(string folderName);
}
