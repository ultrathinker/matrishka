using System.Diagnostics;
using System.Runtime.InteropServices;
using Matrishka.Logging;

namespace Matrishka.Player;

/// <summary>
/// A running player together with any temporary state (e.g., an mpv include-config file)
/// that should be cleaned up when the player exits.
/// </summary>
public sealed class LaunchedPlayer : IDisposable
{
    /// <summary>The launched player process.</summary>
    public Process Process { get; }

    /// <summary>Number of stdout lines received from the player so far (for diagnostics).</summary>
    public int StdoutLines => _stdoutLines;
    private int _stdoutLines;
    internal void IncrementStdoutLines() => System.Threading.Interlocked.Increment(ref _stdoutLines);

    private readonly string? _tmpConfigPath;
    private bool _disposed;

    internal LaunchedPlayer(Process process, string? tmpConfigPath)
    {
        Process = process;
        _tmpConfigPath = tmpConfigPath;
    }

    /// <summary>Disposes the underlying process and deletes the temp config file (if any).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Process.Dispose(); } catch { }
        if (_tmpConfigPath is not null)
        {
            try { if (File.Exists(_tmpConfigPath)) File.Delete(_tmpConfigPath); } catch { }
        }
    }
}

/// <summary>
/// Launches an external media player. The Bearer token is written to a temporary mpv config
/// file with restrictive permissions and passed via <c>--include</c>, so it never appears on
/// the command line (and therefore not in Task Manager / <c>ps</c> / <c>wmic process</c>).
/// </summary>
public static class MpvLauncher
{
    /// <summary>
    /// Starts the player. Returns a <see cref="LaunchedPlayer"/> that owns both the process
    /// and the temp config file; dispose it to clean up.
    /// </summary>
    public static LaunchedPlayer Launch(string playerPath, string url, string token)
    {
        string confPath = WriteIncludeConfig(token);

        bool captureOutput = MatrishkaLog.IsEnabled;
        var psi = new ProcessStartInfo
        {
            FileName = playerPath,
            UseShellExecute = false,
            // CreateNoWindow=true stops Windows from popping a console window when the player
            // is a console-subsystem binary (the mpvnet.com launcher stub is the worst offender:
            // it flashes a black console for a second before the real mpv window appears).
            // mpv-the-GUI windows are unaffected — they get created by mpv itself.
            CreateNoWindow = true,
            RedirectStandardOutput = captureOutput,
            RedirectStandardError = captureOutput,
        };
        // Belt-and-suspenders against mpv.net single-instance forwarding: settings in our
        // --include config can lose the race against the user's main mpvnet.conf which
        // may have single-instance=yes. Command-line flags take precedence over both
        // configs. None of these flags expose the Bearer token, so it's safe.
        psi.ArgumentList.Add("--single-instance=no");
        psi.ArgumentList.Add("--process-instance=multi");
        psi.ArgumentList.Add($"--include={confPath}");
        psi.ArgumentList.Add(url);

        try
        {
            MatrishkaLog.Logger.Info("Launching player: {Player} (config: {Conf})", playerPath, confPath);
            var p = Process.Start(psi)
                ?? throw new InvalidOperationException("Process.Start returned null");

            var launched = new LaunchedPlayer(p, confPath);

            if (captureOutput)
            {
                p.OutputDataReceived += (_, e) => { if (e.Data is not null) { launched.IncrementStdoutLines(); MatrishkaLog.Logger.Info("[mpv stdout] {Line}", e.Data); } };
                p.ErrorDataReceived  += (_, e) => { if (e.Data is not null) MatrishkaLog.Logger.Warn("[mpv stderr] {Line}", e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
            }

            MatrishkaLog.Logger.Info("Player started: pid={Pid}, exe={Exe}", p.Id, playerPath);
            return launched;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 2)
        {
            MatrishkaLog.Logger.Error(ex, "Player executable not found: {Player}", playerPath);
            try { File.Delete(confPath); } catch { }
            throw new FileNotFoundException(
                $"Player not found in PATH: '{playerPath}'. " +
                (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                    ? "Install via: choco install mpv  (or download from https://mpv.io)"
                    : "Install via: sudo apt install mpv  (or: brew install mpv)"));
        }
        catch (Exception ex)
        {
            MatrishkaLog.Logger.Error(ex, "Failed to launch player {Player}", playerPath);
            try { File.Delete(confPath); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Writes an mpv config file containing the Authorization header and playback options.
    /// The file is created with user-only read/write permissions on Unix; on Windows it
    /// inherits the user's temp-folder ACLs (already private to the user).
    /// </summary>
    private static string WriteIncludeConfig(string token)
    {
        string path = Path.Combine(Path.GetTempPath(), $"matrishka-{Guid.NewGuid():N}.conf");
        // single-instance=no / process-instance=multi disable the "send URL to existing instance
        // and exit" behaviour that mpv.net's launcher does by default — if it kicked in our
        // loopback server would tear down before mpv even started reading bytes, and the user
        // would see the player flash and disappear (then a re-launch usually succeeds).
        string body =
            $"http-header-fields=Authorization: Bearer {token}\n" +
            "no-resume-playback\n" +
            "idle=no\n" +
            "force-window=yes\n" +
            "single-instance=no\n" +
            "process-instance=multi\n";

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            // Create with 0600 atomically — no window between create and chmod.
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var fs = new FileStream(path, options))
        using (var writer = new StreamWriter(fs))
        {
            writer.Write(body);
        }

        return path;
    }

}
