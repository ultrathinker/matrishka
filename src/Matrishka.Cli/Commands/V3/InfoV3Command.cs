using Matrishka.Cli;
using Matrishka.Core;
using Matrishka.Core.Containers;
using Matrishka.Core.V3;

namespace Matrishka.Commands.V3;

public static class InfoV3Command
{
    public static async Task<int> ExecuteAsync(FileInfo file, string? passwordCli, CancellationToken ct = default)
    {
        if (!file.Exists) throw new FileNotFoundException($"File not found: {file.FullName}");

        var tail = TailHeader.Read(file.FullName);
        long fileSize = new FileInfo(file.FullName).Length;
        var strategy = ContainerRegistry.DetectFromFile(file);

        Console.WriteLine($"File:           {file.FullName}");
        Console.WriteLine($"File size:      {fileSize:N0} B");
        Console.WriteLine($"Container:      {strategy.Name}");
        Console.WriteLine($"Cover size:     {tail.CoverSize:N0} B");
        Console.WriteLine($"Format ver:     v0.3");
        Console.WriteLine($"KDF:            Argon2id (t={tail.Kdf.IterationsT}, m={1 << tail.Kdf.MemoryLog2MB} MB, p={tail.Kdf.Parallelism})");
        Console.WriteLine($"slots_padded:   {tail.SlotsPadded} (constant-time scan size)");
        Console.WriteLine($"Has master TOC: {tail.HasMasterToc}");
        Console.WriteLine($"TOC region:     offset={tail.TocOffset:N0} B, size={tail.TocSize:N0} B");
        Console.WriteLine($"Tail size:      {tail.TailSizeOnDisk:N0} B  ({MatrishkaFormatV3.TailFixedSize} fixed + {tail.SlotsPadded} × 108 slots)");

        if (passwordCli is null)
        {
            Console.WriteLine();
            Console.WriteLine("(no password — secret count / contents cannot be determined without one)");
            return 0;
        }

        using var password = new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(passwordCli));
        try
        {
            var opened = await OpenV3.OpenAsync(file.FullName, password, ct);
            try
            {
                if (opened.IsMaster)
                {
                    Console.WriteLine();
                    Console.WriteLine($"Master password ✓ — {opened.Secrets.Count} secret(s):");
                    for (int i = 0; i < opened.Secrets.Count; i++)
                    {
                        var s = opened.Secrets[i];
                        string lbl = string.IsNullOrEmpty(s.Label) ? "(unlabeled)" : s.Label;
                        Console.WriteLine($"  {i + 1}. slot={s.SlotIndex,4}  size={s.SecretSize,12:N0} B  label=\"{lbl}\"");
                    }
                }
                else
                {
                    var s = opened.Secrets[0];
                    Console.WriteLine();
                    Console.WriteLine($"Individual password ✓ — slot={s.SlotIndex}, size={s.SecretSize:N0} B");
                }
                return 0;
            }
            finally { foreach (var s in opened.Secrets) s.Dispose(); }
        }
        catch (TailTamperedException ex) { Console.WriteLine(); Console.WriteLine($"⚠ {ex.Message}"); return 2; }
        catch (InvalidDataException ex) { Console.WriteLine(); Console.WriteLine($"❌ {ex.Message}"); return 1; }
    }
}
