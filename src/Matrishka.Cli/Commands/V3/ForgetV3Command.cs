using Matrishka.Cli;
using Matrishka.Core;
using Matrishka.Core.V3;

namespace Matrishka.Commands.V3;

/// <summary>v0.3 forget: removes one secret via full repack — no tombstones, no holes. The
/// caller must supply enough passwords to open every secret they want to keep; the secret
/// matched by <paramref name="forgetPassword"/> is excluded from the repack.</summary>
public static class ForgetV3Command
{
    public static async Task<int> ExecuteAsync(
        FileInfo file,
        string forgetPassword,
        IReadOnlyList<string> keepPasswords,
        KdfParams kdf,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (!file.Exists) throw new FileNotFoundException($"File not found: {file.FullName}");

        // Resolve which slot to forget by opening with forgetPassword.
        using var pw = new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(forgetPassword));
        var opened = await OpenV3.OpenAsync(file.FullName, pw, ct);
        var exclude = new List<int>();
        if (opened.IsMaster)
        {
            // Master can't be used to forget a SPECIFIC secret without an extra hint — bail.
            foreach (var s in opened.Secrets) s.Dispose();
            throw new InvalidOperationException(
                "Forget needs the individual password of the secret to remove, not the master. " +
                "Use repack with --exclude-slot if you need master-driven removal.");
        }
        foreach (var s in opened.Secrets) { exclude.Add(s.SlotIndex); s.Dispose(); }

        string tmpOut = file.FullName + ".forget.tmp";
        if (File.Exists(tmpOut)) File.Delete(tmpOut);

        int exit = await RepackV3Command.ExecuteAsync(
            file, new FileInfo(tmpOut),
            keepPasswords, Array.Empty<(string, string, string)>(),
            newMaster: null, kdf, excludeSlots: exclude, progress, ct);
        if (exit != 0)
        {
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
            return exit;
        }

        ReadOnlyMarker.Unmark(file.FullName);
        File.Move(tmpOut, file.FullName, overwrite: true);
        ReadOnlyMarker.Mark(file.FullName);
        Console.WriteLine($"✓ Forgot secret (slot {string.Join(",", exclude)}) — repacked.");
        return 0;
    }
}
