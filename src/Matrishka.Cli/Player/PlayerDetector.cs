using System.Diagnostics;

namespace Matrishka.Player;

/// <summary>
/// Probes the host system for installed media-player executables.
/// We support binaries that share mpv's CLI surface: stock <c>mpv</c> and the Windows-only
/// <c>mpvnet</c> (mpv.net — a .NET GUI wrapper around the same mpv core; supports the same
/// <c>--http-header-fields</c> and <c>--include</c> flags).
/// </summary>
public static class PlayerDetector
{
    /// <summary>Executable names tried in order — first match wins.</summary>
    private static IEnumerable<string> CandidateNames
    {
        get
        {
            yield return "mpv";
            if (OperatingSystem.IsWindows())
            {
                yield return "mpvnet"; // mpv.net (Windows GUI wrapper)
            }
        }
    }

    /// <summary>
    /// Returns the absolute path to an mpv-compatible binary, or null if none of the known
    /// candidates are in PATH. Uses <c>where</c> on Windows and <c>which</c> on Unix.
    /// </summary>
    public static string? FindMpvPath()
    {
        foreach (var name in CandidateNames)
        {
            var path = LocateExecutable(name);
            if (path is not null) return path;
        }
        return null;
    }

    /// <summary>True if the given executable file name is a known mpv-compatible player.</summary>
    public static bool IsKnownCompatible(string filePathOrName)
    {
        var stem = Path.GetFileNameWithoutExtension(filePathOrName).ToLowerInvariant();
        return stem is "mpv" or "mpvnet";
    }

    /// <summary>
    /// Human-readable install instructions per OS — shown in the GUI when no player is found.
    /// </summary>
    public static string MissingMpvHint =>
        OperatingSystem.IsWindows()
            ? "mpv not found. Install via: winget install mpv  (or: choco install mpv, or download mpv.net from https://github.com/mpvnet-player/mpv.net/releases)"
            : OperatingSystem.IsMacOS()
                ? "mpv not found. Install via: brew install mpv"
                : "mpv not found. Install via: sudo apt install mpv  (Debian/Ubuntu)  /  sudo dnf install mpv  (Fedora)";

    private static string? LocateExecutable(string name)
    {
        string locator = OperatingSystem.IsWindows() ? "where" : "which";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = locator,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(name);

            using var p = Process.Start(psi);
            if (p is null) return null;

            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(2000) || p.ExitCode != 0) return null;

            // `where` may return multiple paths (e.g. `mpvnet.com` AND `mpvnet.exe`). Prefer the
            // GUI `.exe` over the console `.com` shim — the latter forwards to a single-instance
            // mpv.net and then immediately exits, which kills our loopback before playback starts.
            var paths = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (paths.Length == 0) return null;

            string preferred = paths.FirstOrDefault(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                ?? paths[0];
            return preferred;
        }
        catch
        {
            return null;
        }
    }
}
