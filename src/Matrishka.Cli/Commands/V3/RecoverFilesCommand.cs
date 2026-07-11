using Matrishka.Core;
using Matrishka.Core.V3;
using Matrishka.Logging;

namespace Matrishka.Commands.V3;

/// <summary>Files-mode recovery: open with master, write every embedded file with its original
/// name (from the Label TLV attribute) into <paramref name="outputDir"/>.</summary>
public static class RecoverFilesCommand
{
    public static async Task<int> ExecuteAsync(
        FileInfo input,
        string masterPassword,
        DirectoryInfo outputDir,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        string? recoveredPattern = null,
        Action<string>? onOutputWritten = null)
    {
        if (!input.Exists) throw new FileNotFoundException($"File not found: {input.FullName}");
        if (!outputDir.Exists) outputDir.Create();

        using var master = new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(masterPassword));
        var opened = await OpenV3.OpenAsync(input.FullName, master, ct);
        try
        {
            if (!opened.IsMaster)
                throw new InvalidDataException(
                    "This file has no master password (or the password is wrong). Files-mode recovery needs a master.");

            int total = opened.Secrets.Count;
            for (int i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                var s = opened.Secrets[i];

                string label = string.IsNullOrEmpty(s.Label) ? $"file_{s.Index + 1}" : s.Label;
                string baseName = Path.GetFileNameWithoutExtension(label);
                string ext = Path.GetExtension(label);
                if (string.IsNullOrEmpty(baseName)) baseName = $"file_{s.Index + 1}";

                string outPath = FileNaming.UniquePathFromPattern(
                    outputDir.FullName,
                    recoveredPattern ?? FileNaming.DefaultRecoveredPattern,
                    baseName, ext);

                int idxLocal = i;
                var perFileProgress = progress is null ? null : new Progress<double>(v =>
                    progress.Report((idxLocal + v) / total));

                await using (var src = new FileStream(input.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
                    MatrishkaFormatV3.StreamChunkSize, useAsync: true))
                await using (var dst = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    MatrishkaFormatV3.StreamChunkSize, useAsync: true))
                {
                    await BodyAead.DecryptStreamAsync(src, s.EncryptedRegionAbsStart, dst,
                        s.EncKey, s.MacKey, s.Nonce, s.SecretSize, perFileProgress, ct);
                    await dst.FlushAsync(ct);
                }

                onOutputWritten?.Invoke(outPath);
                Console.WriteLine($"✓ Recovered: {outPath} ({s.SecretSize:N0} bytes)");
            }
            MatrishkaLog.Logger.Info("RecoverFiles v3 complete: {N} file(s) → {Dir}", total, outputDir.FullName);
            return 0;
        }
        finally { foreach (var s in opened.Secrets) s.Dispose(); }
    }
}
