using NLog;
using NLog.Config;
using NLog.Targets;

namespace Matrishka.Logging;

/// <summary>
/// Single entry-point for application logging. Call <see cref="Initialize"/> exactly once at
/// startup; afterwards use the static <see cref="Logger"/> from anywhere in the app.
/// When logging is disabled (default), all log calls are no-ops.
/// </summary>
public static class MatrishkaLog
{
    /// <summary>NLog logger used throughout the codebase. Always non-null after <see cref="Initialize"/>.</summary>
    public static Logger Logger { get; private set; } = NLog.LogManager.GetLogger("matrishka");

    /// <summary>Path to the log file written this session, or null if logging is disabled.</summary>
    public static string? CurrentLogFilePath { get; private set; }

    /// <summary>True if logging was enabled at startup.</summary>
    public static bool IsEnabled { get; private set; }

    /// <summary>
    /// Configure NLog based on user settings. Safe to call from both GUI startup and CLI entry.
    /// If logging is enabled: file target written to {logDir}/matrishka-{yyyyMMdd-HHmmss}-{pid}.log
    /// and a console target. If disabled: no targets — all log calls are silent no-ops.
    /// </summary>
    public static void Initialize(AppSettings settings)
    {
        IsEnabled = settings.LoggingEnabled;
        var config = new LoggingConfiguration();

        if (!settings.LoggingEnabled)
        {
            NLog.LogManager.Configuration = config;
            CurrentLogFilePath = null;
            return;
        }

        string logDir = settings.LogDirectory ?? DefaultLogDir();
        try { Directory.CreateDirectory(logDir); }
        catch { /* fall back to no-op logging if dir creation fails */ NLog.LogManager.Configuration = config; return; }

        string fileName = $"matrishka-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log";
        string filePath = Path.Combine(logDir, fileName);

        var fileTarget = new FileTarget("file")
        {
            FileName = filePath,
            Layout = "${longdate} [${level:uppercase=true}] ${logger:shortName=true}: ${message} ${exception:format=ToString,Data:maxInnerExceptionLevel=3}",
            KeepFileOpen = true,
            AutoFlush = true,
            Encoding = System.Text.Encoding.UTF8,
        };

        var consoleTarget = new ConsoleTarget("console")
        {
            Layout = "${time} [${level}] ${message}",
        };

        config.AddTarget(fileTarget);
        config.AddTarget(consoleTarget);
        config.AddRuleForAllLevels(fileTarget);
        config.AddRule(NLog.LogLevel.Info, NLog.LogLevel.Fatal, consoleTarget);

        NLog.LogManager.Configuration = config;
        CurrentLogFilePath = filePath;

        Logger.Info("=== Matrishka log started ===");
        Logger.Info("Process: pid={Pid}, exe={Exe}", Environment.ProcessId, Environment.ProcessPath);
        Logger.Info("OS: {Os}, .NET: {Net}", Environment.OSVersion, Environment.Version);
    }

    /// <summary>
    /// Default location for log files: next to the running executable.
    /// On single-file publish, <c>Environment.ProcessPath</c> points at the real exe location
    /// (not the bundle extraction folder, which is what <c>AppContext.BaseDirectory</c> returns).
    /// </summary>
    public static string DefaultLogDir()
    {
        string? exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
        {
            string? dir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrEmpty(dir)) return dir;
        }
        return Directory.GetCurrentDirectory();
    }

    /// <summary>Flush any buffered log entries (call before process exit).</summary>
    public static void Shutdown()
    {
        try
        {
            Logger.Info("=== Matrishka log finished ===");
            NLog.LogManager.Flush();
            NLog.LogManager.Shutdown();
        }
        catch { /* shutdown errors are not actionable */ }
    }
}
