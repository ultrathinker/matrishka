using Matrishka.Core;
using Matrishka.Core.V3;
using Matrishka.Logging;

namespace Matrishka.Commands.V3;

/// <summary>
/// Reconstructs the original cover bytes from a matrishka. No password needed (the cover is
/// plaintext — it has to play in any media player). MKV/AVI: byte-identical. MP4: may differ
/// in ~8 bytes if the original had a size=0 last top-level box (we rewrote it to explicit size
/// at pack time); the recovered MP4 still plays identically.
/// </summary>
public static class RecoverCoverCommand
{
    public static async Task<int> ExecuteAsync(
        FileInfo input,
        string? outputPathOrDir,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        string? recoveredPattern = null,
        Action<string>? onOutputWritten = null)
    {
        if (!input.Exists) throw new FileNotFoundException($"File not found: {input.FullName}");

        var tail = TailHeader.Read(input.FullName);
        if (tail.CoverSize <= 0) throw new InvalidDataException("cover_size is zero or corrupt");
        if (tail.CoverSize > input.Length) throw new InvalidDataException("cover_size larger than file");

        string outPath;
        if (string.IsNullOrEmpty(outputPathOrDir) || Directory.Exists(outputPathOrDir))
        {
            string dir = string.IsNullOrEmpty(outputPathOrDir)
                ? (input.DirectoryName ?? ".")
                : outputPathOrDir;
            string baseName = StripEncodedPrefix(Path.GetFileNameWithoutExtension(input.Name)) + "_cover";
            outPath = FileNaming.UniquePathFromPattern(
                dir, recoveredPattern ?? FileNaming.DefaultRecoveredPattern,
                baseName, input.Extension);
        }
        else
        {
            outPath = outputPathOrDir;
            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }

        MatrishkaLog.Logger.Info("RecoverCover v3: in={In}, out={Out}, coverSize={CS}", input.FullName, outPath, tail.CoverSize);
        await CopyPrefixAsync(input.FullName, outPath, tail.CoverSize, progress, ct);
        onOutputWritten?.Invoke(outPath);
        Console.WriteLine($"✓ Recovered cover: {outPath} ({tail.CoverSize:N0} bytes)");
        return 0;
    }

    private static async Task CopyPrefixAsync(string srcPath, string dstPath, long bytes,
        IProgress<double>? progress, CancellationToken ct)
    {
        const int BufSize = 1 << 20;
        await using var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read, BufSize, useAsync: true);
        await using var dst = new FileStream(dstPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufSize, useAsync: true);
        byte[] buf = new byte[BufSize];
        long copied = 0;
        while (copied < bytes)
        {
            int want = (int)Math.Min(BufSize, bytes - copied);
            int read = await src.ReadAsync(buf.AsMemory(0, want), ct);
            if (read == 0) throw new EndOfStreamException();
            await dst.WriteAsync(buf.AsMemory(0, read), ct);
            copied += read;
            progress?.Report((double)copied / bytes);
        }
        await dst.FlushAsync(ct);
    }

    private static string StripEncodedPrefix(string baseName)
    {
        const string Prefix = "Encoded_";
        if (baseName.Length >= Prefix.Length + 4
            && baseName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            && baseName[Prefix.Length + 3] == '_')
            return baseName.Substring(Prefix.Length + 4);
        return baseName;
    }
}
