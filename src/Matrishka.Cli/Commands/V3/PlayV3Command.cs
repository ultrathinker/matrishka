using Matrishka.Cli;
using Matrishka.Core;
using Matrishka.Core.V3;
using Matrishka.Logging;
using Matrishka.Player;

namespace Matrishka.Commands.V3;

public static class PlayV3Command
{
    private static readonly TimeSpan MaxPlaybackTime = TimeSpan.FromHours(24);

    public static async Task<int> ExecuteAsync(
        FileInfo file,
        string? passwordCli,
        int? onlyIndex,
        string playerPath,
        CancellationToken ct = default,
        Func<IReadOnlyList<OpenedSecretV3>, Task<int>>? indexSelector = null)
    {
        if (!file.Exists) throw new FileNotFoundException($"File not found: {file.FullName}");

        using SecureBuffer password = passwordCli is null
            ? PasswordPrompt.Read("Password: ", confirm: false)
            : new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(passwordCli));

        var opened = await OpenV3.OpenAsync(file.FullName, password, ct);

        OpenedSecretV3 chosen;
        if (!opened.IsMaster) chosen = opened.Secrets[0];
        else if (onlyIndex is int idx)
        {
            if (idx < 1 || idx > opened.Secrets.Count)
                throw new ArgumentOutOfRangeException($"--index {idx} not in 1..{opened.Secrets.Count}");
            chosen = opened.Secrets[idx - 1];
        }
        else
        {
            int pick = indexSelector is not null
                ? await indexSelector(opened.Secrets)
                : ExtractV3Command.PromptForIndex(opened.Secrets);
            if (pick < 0 || pick >= opened.Secrets.Count)
            {
                foreach (var s in opened.Secrets) s.Dispose();
                return 130;
            }
            chosen = opened.Secrets[pick];
        }

        foreach (var s in opened.Secrets) if (!ReferenceEquals(s, chosen)) s.Dispose();

        try
        {
            var server = new LoopbackStreamServer(
                file.FullName, chosen.EncryptedRegionAbsStart, chosen.SecretSize,
                chosen.EncKey, chosen.MacKey, chosen.Nonce);

            using var serverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            await server.StartAsync(serverCts.Token);
            Console.WriteLine($"Streaming on {server.Url}");
            Console.WriteLine($"Launching player: {playerPath}");

            using var launched = MpvLauncher.Launch(playerPath, server.Url, server.Token);
            using var timeoutCts = new CancellationTokenSource(MaxPlaybackTime);
            using var combined = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

            try { await launched.Process.WaitForExitAsync(combined.Token); }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
            {
                Console.Error.WriteLine($"Playback exceeded {MaxPlaybackTime.TotalHours:F0}h, killing player.");
                try { launched.Process.Kill(entireProcessTree: true); } catch { }
                serverCts.Cancel(); await server.DisposeAsync(); return 124;
            }
            catch (OperationCanceledException)
            {
                try { launched.Process.Kill(entireProcessTree: true); } catch { }
                serverCts.Cancel(); await server.DisposeAsync(); throw;
            }

            int exitCode = launched.Process.ExitCode;
            var lifetime = launched.Process.ExitTime - launched.Process.StartTime;
            MatrishkaLog.Logger.Info("Player exited with code {Exit} after {Sec:F1}s, {N} stdout line(s)",
                exitCode, lifetime.TotalSeconds, launched.StdoutLines);

            // Heuristic: clean exit + <3 s lifetime + no stdout almost always means the launcher
            // was a single-instance shim (mpvnet.com / mpvnet.exe forwarding to an already-running
            // instance and exiting itself). User perceives this as "I clicked Play and the window
            // flashed for a moment". Warn loudly so they know to disable mpvnet single-instance.
            if (exitCode == 0 && lifetime.TotalSeconds < 3 && launched.StdoutLines == 0)
                MatrishkaLog.Logger.Warn(
                    "Player exited cleanly with no output in {Sec:F1}s — looks like a single-instance forward. " +
                    "We pass --single-instance=no and --process-instance=multi on the command line; if you still " +
                    "see this, check your mpvnet.conf for conflicting options or try mpv (vanilla) instead of mpvnet.",
                    lifetime.TotalSeconds);

            serverCts.Cancel(); await server.DisposeAsync();
            return exitCode;
        }
        finally { chosen.Dispose(); }
    }
}
