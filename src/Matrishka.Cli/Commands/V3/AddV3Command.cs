using Matrishka.Cli;
using Matrishka.Core;
using Matrishka.Core.V3;

namespace Matrishka.Commands.V3;

/// <summary>v0.3 add: appends one secret. Implemented as a full repack under the hood — no
/// in-place mutation. Master + every individual password the user wants to preserve must be
/// supplied (master alone is not enough — repack needs to re-derive each secret's slot key).</summary>
public static class AddV3Command
{
    public static async Task<int> ExecuteAsync(
        FileInfo file,
        FileInfo secret,
        IReadOnlyList<string> openPasswords,
        string secretPassword,
        string label,
        KdfParams kdf,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (!file.Exists) throw new FileNotFoundException($"File not found: {file.FullName}");
        if (!secret.Exists) throw new FileNotFoundException($"Secret not found: {secret.FullName}");

        // Write to a temp file then atomically replace
        string tmpOut = file.FullName + ".add.tmp";
        if (File.Exists(tmpOut)) File.Delete(tmpOut);

        var newSecrets = new List<(string, string, string)> { (secret.FullName, secretPassword, label) };
        int exit = await RepackV3Command.ExecuteAsync(
            file, new FileInfo(tmpOut),
            openPasswords, newSecrets,
            newMaster: null,    // keep existing master if any (Repack reads master from openPasswords)
            kdf, excludeSlots: null, progress, ct);
        if (exit != 0)
        {
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
            return exit;
        }

        ReadOnlyMarker.Unmark(file.FullName);
        File.Move(tmpOut, file.FullName, overwrite: true);
        ReadOnlyMarker.Mark(file.FullName);
        Console.WriteLine($"✓ Added secret to {file.FullName}");
        return 0;
    }
}
