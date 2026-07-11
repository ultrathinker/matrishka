using Matrishka.Cli;
using Matrishka.Core;
using Matrishka.Core.V3;

namespace Matrishka.Commands.V3;

/// <summary>v0.3 extract: decrypt one or all secrets to disk.</summary>
public static class ExtractV3Command
{
    public static async Task<int> ExecuteAsync(
        FileInfo file,
        string outputPathOrDir,
        string? passwordCli,
        int? onlyIndex,
        bool all,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        Func<IReadOnlyList<OpenedSecretV3>, Task<int>>? indexSelector = null,
        string? recoveredPattern = null,
        Action<string>? onOutputWritten = null)
    {
        if (!file.Exists) throw new FileNotFoundException($"File not found: {file.FullName}");

        using SecureBuffer password = passwordCli is null
            ? PasswordPrompt.Read("Password: ", confirm: false)
            : new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(passwordCli));

        var opened = await OpenV3.OpenAsync(file.FullName, password, ct);
        try
        {
            IReadOnlyList<OpenedSecretV3> chosen;
            if (!opened.IsMaster)
            {
                if (onlyIndex is not null || all)
                    Console.WriteLine("Warning: --index / --all only apply when the master password is used.");
                chosen = opened.Secrets;
            }
            else if (all) chosen = opened.Secrets;
            else if (onlyIndex is int idx)
            {
                if (idx < 1 || idx > opened.Secrets.Count)
                    throw new ArgumentOutOfRangeException($"--index {idx} not in 1..{opened.Secrets.Count}");
                chosen = new[] { opened.Secrets[idx - 1] };
            }
            else
            {
                int idx2 = indexSelector is not null
                    ? await indexSelector(opened.Secrets)
                    : PromptForIndex(opened.Secrets);
                if (idx2 == SecretSelection.All) chosen = opened.Secrets;
                else if (idx2 < 0 || idx2 >= opened.Secrets.Count) return 130;
                else chosen = new[] { opened.Secrets[idx2] };
            }

            bool useAsFile = chosen.Count == 1 && !Directory.Exists(outputPathOrDir);
            string targetDir = useAsFile
                ? (Path.GetDirectoryName(outputPathOrDir) ?? ".")
                : outputPathOrDir;
            if (!string.IsNullOrEmpty(targetDir)) Directory.CreateDirectory(targetDir);

            foreach (var s in chosen)
            {
                string baseName, ext;
                if (useAsFile)
                {
                    baseName = StripRecoveredPrefix(Path.GetFileNameWithoutExtension(outputPathOrDir));
                    ext = Path.GetExtension(outputPathOrDir);
                    if (string.IsNullOrEmpty(ext)) ext = ".bin";
                }
                else
                {
                    // For master with labels (especially files-mode where label = filename),
                    // split label into basename + ext. Otherwise use slot-index fallback.
                    string label = s.Label;
                    if (!string.IsNullOrEmpty(label))
                    {
                        baseName = Path.GetFileNameWithoutExtension(label);
                        ext = Path.GetExtension(label);
                        if (string.IsNullOrEmpty(baseName)) baseName = $"secret_{s.Index + 1}";
                        if (string.IsNullOrEmpty(ext)) ext = ".bin";
                    }
                    else { baseName = $"secret_{s.Index + 1}"; ext = ".bin"; }
                }

                string outPath = FileNaming.UniquePathFromPattern(
                    targetDir, recoveredPattern ?? FileNaming.DefaultRecoveredPattern,
                    baseName, ext);

                await using var srcFs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
                    MatrishkaFormatV3.StreamChunkSize, useAsync: true);
                await using var outFs = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    MatrishkaFormatV3.StreamChunkSize, useAsync: true);
                await BodyAead.DecryptStreamAsync(srcFs, s.EncryptedRegionAbsStart, outFs,
                    s.EncKey, s.MacKey, s.Nonce, s.SecretSize, progress, ct);
                await outFs.FlushAsync(ct);
                onOutputWritten?.Invoke(outPath);
                Console.WriteLine($"✓ Extracted: {outPath} ({s.SecretSize:N0} bytes)");
            }
            return 0;
        }
        finally { foreach (var s in opened.Secrets) s.Dispose(); }
    }

    internal static int PromptForIndex(IReadOnlyList<OpenedSecretV3> secrets)
    {
        Console.WriteLine($"Found {secrets.Count} secret(s):");
        for (int i = 0; i < secrets.Count; i++)
        {
            string lbl = string.IsNullOrEmpty(secrets[i].Label) ? "(unlabeled)" : secrets[i].Label;
            Console.WriteLine($"  {i + 1}. {lbl}    ({FormatSize(secrets[i].SecretSize)})");
        }
        Console.Write("Pick a number: ");
        string? line = Console.ReadLine();
        if (!int.TryParse(line, out int idx) || idx < 1 || idx > secrets.Count)
            throw new ArgumentException("Invalid selection");
        return idx - 1;
    }

    private static string FormatSize(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{b / (double)(1L << 10):F2} KB",
        _ => $"{b} B",
    };

    private static string StripRecoveredPrefix(string baseName)
    {
        const string Prefix = "recovered_";
        if (baseName.Length >= Prefix.Length + 4
            && baseName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            && baseName[Prefix.Length + 3] == '_')
            return baseName.Substring(Prefix.Length + 4);
        return baseName;
    }
}
