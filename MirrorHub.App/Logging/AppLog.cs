using System.IO;
using MirrorHub.Core.Configuration;
using Serilog;
using Serilog.Events;

namespace MirrorHub.App.Logging;

/// <summary>
/// Central Serilog bootstrap. One rolling file per day at
/// <c>%LOCALAPPDATA%\MirrorHubDesktop\logs</c>, retaining the last seven days.
/// Also writes a compat plain-text <c>crash.log</c> at the top level so anyone
/// with the old path still finds it.
/// </summary>
public static class AppLog
{
    public static string LogDir { get; } =
        Path.Combine(AppEnvironment.LocalStateDir, "logs");

    public static string CompatCrashLogPath { get; } =
        Path.Combine(AppEnvironment.LocalStateDir, "crash.log");

    public static string CurrentFilePath { get; private set; } = "";

    public static void Configure()
    {
        Directory.CreateDirectory(LogDir);
        CurrentFilePath = Path.Combine(LogDir, "mirrorhub-.log");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.WithProperty("app", "MirrorHub")
            .WriteTo.File(
                path: CurrentFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate:
                    "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] " +
                    "{Message:lj} {Properties:j}{NewLine}{Exception}",
                shared: true)
            .CreateLogger();
        Log.Information("MirrorHub Desktop {Version} starting", App.CurrentVersion);

    }

    /// <summary>Convenience: keep the old top-level crash.log usable.</summary>
    public static void WriteCrashLine(string source, Exception? ex)
    {
        try
        {
            File.AppendAllText(CompatCrashLogPath,
                $"[{DateTime.Now:o}] [{source}] {ex}\n\n");
        }
        catch { /* logging must never throw */ }
    }

    public static void Shutdown() => Log.CloseAndFlush();
}