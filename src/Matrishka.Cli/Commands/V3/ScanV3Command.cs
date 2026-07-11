using Matrishka.Cli;
using Matrishka.Core;
using Matrishka.Core.V3;
using Matrishka.Logging;

namespace Matrishka.Commands.V3;

public sealed class ScanV3Progress
{
    public int Processed { get; set; }
    public int Total { get; set; }
    public int FoundCount { get; set; }
    public string? JustFoundPath { get; set; }
    public bool JustFoundMaster { get; set; }
    public int JustFoundSecretCount { get; set; }
}

/// <summary>
/// v0.3 scan: walk a folder, try the supplied password against every video file. There is NO
/// "quick scan" mode in v0.3 — by design, the format has no magic byte or fast-fail signature,
/// so every candidate file pays the full ~1 s Argon2id cost. This is the deniability tradeoff.
/// </summary>
public static class ScanV3Command
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".m4v", ".3gp", ".3g2", ".mkv", ".webm", ".avi",
    };

    public static async Task<int> ExecuteAsync(
        DirectoryInfo folder,
        string? passwordCli,
        IProgress<ScanV3Progress>? progress = null,
        CancellationToken ct = default)
    {
        if (!folder.Exists) throw new DirectoryNotFoundException($"Folder not found: {folder.FullName}");

        using SecureBuffer password = passwordCli is not null
            ? new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(passwordCli))
            : PasswordPrompt.Read("Password (to test against each file): ", confirm: false);

        var allFiles = folder.EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => VideoExtensions.Contains(f.Extension))
            .ToList();

        Console.WriteLine($"Scanning {allFiles.Count} video file(s) under {folder.FullName} ...");

        var status = new ScanV3Progress { Total = allFiles.Count };
        var hits = new List<string>();

        foreach (var f in allFiles)
        {
            ct.ThrowIfCancellationRequested();
            status.Processed++;
            status.JustFoundPath = null;

            try
            {
                var opened = await OpenV3.OpenAsync(f.FullName, password, ct);
                hits.Add(f.FullName);
                status.FoundCount++;
                status.JustFoundPath = f.FullName;
                status.JustFoundMaster = opened.IsMaster;
                status.JustFoundSecretCount = opened.Secrets.Count;
                Console.WriteLine($"  ✓ {f.FullName}    " +
                    (opened.IsMaster ? $"[master ✓ — {opened.Secrets.Count} secret(s)]" : "[individual ✓]"));
                foreach (var s in opened.Secrets) s.Dispose();
            }
            catch (InvalidDataException) { /* silent — not a matrishka or wrong password */ }
            catch (Exception ex) { MatrishkaLog.Logger.Warn(ex, "ScanV3: error on {File}", f.FullName); }

            progress?.Report(status);
        }

        Console.WriteLine();
        Console.WriteLine($"Done. Tried {status.Processed}, matched {hits.Count}.");
        return 0;
    }
}
