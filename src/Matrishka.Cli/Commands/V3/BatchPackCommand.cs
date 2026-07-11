using Matrishka.Core;
using Matrishka.Core.V3;
using Matrishka.Logging;

namespace Matrishka.Commands.V3;

public readonly record struct BatchAssignment(FileInfo Cover, IReadOnlyList<int> SecretIndices, string OutputPath);

/// <summary>
/// Multi-cover batch pack. Each of the first <c>min(N,M)-1</c> covers gets one secret in input
/// order; the LAST used cover sweeps every remaining secret. Excess covers are skipped.
/// </summary>
public static class BatchPackCommand
{
    public static List<BatchAssignment> Plan(
        IReadOnlyList<FileInfo> covers,
        int secretCount,
        DirectoryInfo outputDir,
        string? encodedPattern = null)
    {
        encodedPattern ??= FileNaming.DefaultEncodedPattern;
        if (covers.Count == 0) throw new ArgumentException("At least one cover is required");
        if (secretCount <= 0) throw new ArgumentException("At least one secret is required");

        int n = covers.Count, m = secretCount;
        int used = Math.Min(n, m);
        var result = new List<BatchAssignment>(used);
        for (int i = 0; i < used; i++)
        {
            var cover = covers[i];
            List<int> secrets;
            if (i < used - 1) secrets = new List<int> { i };
            else { secrets = new List<int>(m - i); for (int j = i; j < m; j++) secrets.Add(j); }
            string outputPath = FileNaming.UniquePathFromPattern(
                outputDir.FullName, encodedPattern,
                Path.GetFileNameWithoutExtension(cover.Name), cover.Extension);
            result.Add(new BatchAssignment(cover, secrets, outputPath));
        }
        return result;
    }

    public static async Task<int> ExecuteAsync(
        IReadOnlyList<FileInfo> covers,
        IReadOnlyList<SecretSpec> secrets,
        SecureBuffer? master,
        DirectoryInfo outputDir,
        KdfParams kdf,
        IProgress<double>? progress = null,
        CancellationToken ct = default,
        string? encodedPattern = null,
        Action<string>? onOutputWritten = null)
    {
        MatrishkaLog.Logger.Info("BatchPack v3: covers={N}, secrets={M}", covers.Count, secrets.Count);
        if (!outputDir.Exists) outputDir.Create();

        var plan = Plan(covers, secrets.Count, outputDir, encodedPattern);
        Console.WriteLine($"Batch plan: {plan.Count} output file(s).");
        for (int i = 0; i < plan.Count; i++)
            Console.WriteLine($"  [{i + 1}] {Path.GetFileName(plan[i].Cover.FullName)}  ← {plan[i].SecretIndices.Count} secret(s)");
        if (covers.Count > secrets.Count)
            Console.WriteLine($"  (note: {covers.Count - secrets.Count} cover(s) unused)");

        int outIdx = 0;
        foreach (var a in plan)
        {
            outIdx++;
            Console.WriteLine();
            Console.WriteLine($"--- [{outIdx}/{plan.Count}] {Path.GetFileName(a.Cover.FullName)} ---");

            var specsForThis = new List<SecretSpec>(a.SecretIndices.Count);
            foreach (int si in a.SecretIndices) specsForThis.Add(secrets[si]);

            int outIdxLocal = outIdx, totalOut = plan.Count;
            var perOutProgress = progress is null ? null : new Progress<double>(v =>
                progress.Report(((outIdxLocal - 1) + v) / totalOut));

            int exit = await PackV3Command.ExecuteAsync(
                a.Cover, specsForThis, master, new FileInfo(a.OutputPath), kdf, perOutProgress, ct,
                onOutputWritten: onOutputWritten);
            if (exit != 0) return exit;
        }

        Console.WriteLine();
        Console.WriteLine($"✓ Batch complete: {plan.Count} packed file(s) under {outputDir.FullName}");
        return 0;
    }
}
