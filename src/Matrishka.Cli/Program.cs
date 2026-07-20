using System.CommandLine;
using Matrishka.Cli;
using Matrishka.Commands.V3;
using Matrishka.Core;
using Matrishka.Core.V3;
using Matrishka.Logging;

namespace Matrishka;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        MatrishkaLog.Initialize(AppSettings.Load());
        try { return await CliRunner.RunAsync(args); }
        finally { MatrishkaLog.Shutdown(); }
    }
}

/// <summary>Publicly-callable CLI entry point — used by the GUI shell to delegate CLI invocations.</summary>
public static class CliRunner
{
    public static async Task<int> RunAsync(string[] args)
    {
        var passwordOpt = new Option<string?>("--password", ["-p"]) { Description = "Password (prompted if not provided)" };
        var outputOpt   = new Option<FileInfo?>("--output", ["-o"]) { Description = "Output file path" };
        var playerOpt   = new Option<string>("--player") { Description = "Path to the player executable", DefaultValueFactory = _ => "mpv" };

        var root = new RootCommand("matrishka — hide files inside videos (v0.3)")
        {
            BuildPackCommand(outputOpt),
            BuildExtractCommand(passwordOpt),
            BuildRecoverCoverCommand(),
            BuildInfoCommand(passwordOpt),
            BuildPlayCommand(passwordOpt, playerOpt),
            BuildAddCommand(),
            BuildForgetCommand(),
            BuildRepackCommand(),
            BuildScanCommand(passwordOpt),
        };
        return await root.Parse(args).InvokeAsync();
    }

    private static Command BuildPackCommand(Option<FileInfo?> outputOpt)
    {
        var coverArg     = new Argument<FileInfo>("cover")            { Description = "Cover video (MP4/MOV/MKV/WEBM/AVI)" };
        var secretsOpt   = new Option<string[]>("--secret")           { Description = "Secret file (repeatable)" };
        var passwordsOpt = new Option<string[]>("--password", ["-p"]) { Description = "Per-secret password" };
        var labelsOpt    = new Option<string[]>("--label")            { Description = "Per-secret label" };
        var masterOpt    = new Option<string?>("--master")            { Description = "Optional master password" };
        var kdfOpt       = new Option<string>("--kdf-strength")       { Description = "fast | normal | paranoid", DefaultValueFactory = _ => "normal" };

        var cmd = new Command("pack", "Hide one or more secrets inside a cover video");
        cmd.Arguments.Add(coverArg);
        cmd.Options.Add(outputOpt); cmd.Options.Add(secretsOpt);
        cmd.Options.Add(passwordsOpt); cmd.Options.Add(labelsOpt);
        cmd.Options.Add(masterOpt); cmd.Options.Add(kdfOpt);

        cmd.SetAction(async (parse, ct) =>
        {
            try
            {
                string[] secs = parse.GetValue(secretsOpt) ?? Array.Empty<string>();
                string[] pws  = parse.GetValue(passwordsOpt) ?? Array.Empty<string>();
                string[] lbls = parse.GetValue(labelsOpt) ?? Array.Empty<string>();
                if (secs.Length == 0) throw new ArgumentException("At least one --secret is required");
                if (pws.Length != secs.Length) throw new ArgumentException(
                    $"--password count ({pws.Length}) must match --secret count ({secs.Length})");
                if (lbls.Length > 0 && lbls.Length != secs.Length)
                    throw new ArgumentException("--label count must match --secret count");

                string kdfName = parse.GetValue(kdfOpt) ?? "normal";
                if (!KdfParams.TryParseStrength(kdfName, out var kdf))
                    throw new ArgumentException($"--kdf-strength must be fast|normal|paranoid, got '{kdfName}'");

                var specs = new List<SecretSpec>(secs.Length);
                for (int i = 0; i < secs.Length; i++)
                {
                    string label = i < lbls.Length ? lbls[i] : "";
                    specs.Add(new SecretSpec(
                        new FileInfo(secs[i]),
                        PasswordToSecureBuffer(pws[i]),
                        label));
                }
                using SecureBuffer? master = parse.GetValue(masterOpt) is string m
                    ? PasswordToSecureBuffer(m)
                    : null;

                try
                {
                    return await PackV3Command.ExecuteAsync(
                        parse.GetValue(coverArg)!, specs, master,
                        parse.GetValue(outputOpt), kdf, progress: null, ct);
                }
                finally { foreach (var s in specs) s.Dispose(); }
            }
            catch (Exception ex) { return Fail(ex); }
        });
        return cmd;
    }

    private static Command BuildExtractCommand(Option<string?> passwordOpt)
    {
        var inputArg = new Argument<FileInfo>("file")    { Description = "Matrishka container" };
        var outArg   = new Argument<string>("output")    { Description = "Output file (single) or directory (master --all)" };
        var indexOpt = new Option<int?>("--index")       { Description = "Master mode: extract Nth secret (1-based)" };
        var allOpt   = new Option<bool>("--all")         { Description = "Master mode: extract all into output directory" };

        var cmd = new Command("extract", "Extract one or all secrets to disk");
        cmd.Arguments.Add(inputArg); cmd.Arguments.Add(outArg);
        cmd.Options.Add(passwordOpt); cmd.Options.Add(indexOpt); cmd.Options.Add(allOpt);

        cmd.SetAction(async (parse, ct) =>
        {
            try
            {
                return await ExtractV3Command.ExecuteAsync(
                    parse.GetValue(inputArg)!, parse.GetValue(outArg)!,
                    parse.GetValue(passwordOpt), parse.GetValue(indexOpt), parse.GetValue(allOpt),
                    progress: null, ct);
            }
            catch (Exception ex) { return Fail(ex); }
        });
        return cmd;
    }

    private static Command BuildRecoverCoverCommand()
    {
        var inputArg = new Argument<FileInfo>("file")   { Description = "Matrishka container" };
        var outArg   = new Argument<string?>("output")  { Description = "Output file or directory (default: alongside source)", Arity = ArgumentArity.ZeroOrOne };
        var cmd = new Command("recover-cover", "Recreate the original cover video (no password required)");
        cmd.Arguments.Add(inputArg); cmd.Arguments.Add(outArg);
        cmd.SetAction(async (parse, ct) =>
        {
            try { return await RecoverCoverCommand.ExecuteAsync(parse.GetValue(inputArg)!, parse.GetValue(outArg), progress: null, ct); }
            catch (Exception ex) { return Fail(ex); }
        });
        return cmd;
    }

    private static Command BuildInfoCommand(Option<string?> passwordOpt)
    {
        var inputArg = new Argument<FileInfo>("file") { Description = "Matrishka file to inspect" };
        var cmd = new Command("info", "Show file info (with master password — list secrets)");
        cmd.Arguments.Add(inputArg); cmd.Options.Add(passwordOpt);
        cmd.SetAction(async (parse, ct) =>
        {
            try { return await InfoV3Command.ExecuteAsync(parse.GetValue(inputArg)!, parse.GetValue(passwordOpt), ct); }
            catch (Exception ex) { return Fail(ex); }
        });
        return cmd;
    }

    private static Command BuildPlayCommand(Option<string?> passwordOpt, Option<string> playerOpt)
    {
        var inputArg = new Argument<FileInfo>("file") { Description = "Matrishka container" };
        var indexOpt = new Option<int?>("--index")    { Description = "Master mode: play Nth secret (1-based)" };
        var cmd = new Command("play", "Decrypt + stream to a local player");
        cmd.Arguments.Add(inputArg); cmd.Options.Add(passwordOpt); cmd.Options.Add(playerOpt); cmd.Options.Add(indexOpt);
        cmd.SetAction(async (parse, ct) =>
        {
            try
            {
                return await PlayV3Command.ExecuteAsync(
                    parse.GetValue(inputArg)!, parse.GetValue(passwordOpt),
                    parse.GetValue(indexOpt), parse.GetValue(playerOpt)!, ct);
            }
            catch (Exception ex) { return Fail(ex); }
        });
        return cmd;
    }

    private static Command BuildAddCommand()
    {
        var inputArg = new Argument<FileInfo>("file") { Description = "Existing matrishka container" };
        var secretOpt = new Option<FileInfo>("--secret") { Description = "New secret file", Required = true };
        var openPwOpt = new Option<string[]>("--open-password", ["--op"]) { Description = "Each existing individual password (repeatable)" };
        var newPwOpt  = new Option<string>("--new-password")   { Description = "Password for the new secret", Required = true };
        var labelOpt  = new Option<string>("--label")          { Description = "Label for the new secret", DefaultValueFactory = _ => "" };
        var kdfOpt    = new Option<string>("--kdf-strength")   { Description = "fast | normal | paranoid", DefaultValueFactory = _ => "normal" };

        var cmd = new Command("add", "Add a secret to an existing matrishka (full repack under the hood)");
        cmd.Arguments.Add(inputArg);
        cmd.Options.Add(secretOpt); cmd.Options.Add(openPwOpt); cmd.Options.Add(newPwOpt);
        cmd.Options.Add(labelOpt); cmd.Options.Add(kdfOpt);

        cmd.SetAction(async (parse, ct) =>
        {
            try
            {
                string kdfName = parse.GetValue(kdfOpt) ?? "normal";
                if (!KdfParams.TryParseStrength(kdfName, out var kdf))
                    throw new ArgumentException($"--kdf-strength must be fast|normal|paranoid");
                return await AddV3Command.ExecuteAsync(
                    parse.GetValue(inputArg)!, parse.GetValue(secretOpt)!,
                    parse.GetValue(openPwOpt) ?? Array.Empty<string>(),
                    parse.GetValue(newPwOpt)!, parse.GetValue(labelOpt) ?? "", kdf, progress: null, ct);
            }
            catch (Exception ex) { return Fail(ex); }
        });
        return cmd;
    }

    private static Command BuildForgetCommand()
    {
        var inputArg = new Argument<FileInfo>("file") { Description = "Matrishka container" };
        var forgetPwOpt = new Option<string>("--forget-password") { Description = "Password of the secret to remove", Required = true };
        var keepPwOpt   = new Option<string[]>("--keep-password", ["--kp"]) { Description = "Each password of a secret to keep" };
        var kdfOpt      = new Option<string>("--kdf-strength") { Description = "fast | normal | paranoid", DefaultValueFactory = _ => "normal" };

        var cmd = new Command("forget", "Remove one secret (full repack — no tombstones, no holes)");
        cmd.Arguments.Add(inputArg);
        cmd.Options.Add(forgetPwOpt); cmd.Options.Add(keepPwOpt); cmd.Options.Add(kdfOpt);

        cmd.SetAction(async (parse, ct) =>
        {
            try
            {
                string kdfName = parse.GetValue(kdfOpt) ?? "normal";
                if (!KdfParams.TryParseStrength(kdfName, out var kdf))
                    throw new ArgumentException($"--kdf-strength must be fast|normal|paranoid");
                return await ForgetV3Command.ExecuteAsync(
                    parse.GetValue(inputArg)!, parse.GetValue(forgetPwOpt)!,
                    parse.GetValue(keepPwOpt) ?? Array.Empty<string>(), kdf, progress: null, ct);
            }
            catch (Exception ex) { return Fail(ex); }
        });
        return cmd;
    }

    private static Command BuildRepackCommand()
    {
        var inputArg = new Argument<FileInfo>("file") { Description = "Source matrishka" };
        var outArg = new Argument<FileInfo>("output") { Description = "Destination — fresh repacked file" };
        var passOpt = new Option<string[]>("--password", ["-p"]) { Description = "Each password to unlock a secret" };
        var addSecretOpt = new Option<string[]>("--add-secret") { Description = "New secret file (repeatable)" };
        var addPassOpt = new Option<string[]>("--add-password") { Description = "Per-new-secret password" };
        var addLabelOpt = new Option<string[]>("--add-label") { Description = "Per-new-secret label" };
        var masterOpt = new Option<string?>("--master") { Description = "Set / change master password on the new file" };
        var kdfOpt = new Option<string>("--kdf-strength") { Description = "fast | normal | paranoid", DefaultValueFactory = _ => "normal" };

        var cmd = new Command("repack", "Fully rebuild a matrishka (change master, clean dead entries, add many)");
        cmd.Arguments.Add(inputArg); cmd.Arguments.Add(outArg);
        cmd.Options.Add(passOpt); cmd.Options.Add(addSecretOpt); cmd.Options.Add(addPassOpt);
        cmd.Options.Add(addLabelOpt); cmd.Options.Add(masterOpt); cmd.Options.Add(kdfOpt);

        cmd.SetAction(async (parse, ct) =>
        {
            try
            {
                string[] openPws = parse.GetValue(passOpt) ?? Array.Empty<string>();
                string[] addSec = parse.GetValue(addSecretOpt) ?? Array.Empty<string>();
                string[] addPw = parse.GetValue(addPassOpt) ?? Array.Empty<string>();
                string[] addLbl = parse.GetValue(addLabelOpt) ?? Array.Empty<string>();
                if (addSec.Length != addPw.Length) throw new ArgumentException("--add-secret and --add-password counts must match");
                if (addLbl.Length > 0 && addLbl.Length != addSec.Length) throw new ArgumentException("--add-label count must match --add-secret");

                var newSecrets = new List<(string, string, string)>();
                for (int i = 0; i < addSec.Length; i++)
                    newSecrets.Add((addSec[i], addPw[i], i < addLbl.Length ? addLbl[i] : ""));

                string kdfName = parse.GetValue(kdfOpt) ?? "normal";
                if (!KdfParams.TryParseStrength(kdfName, out var kdf))
                    throw new ArgumentException("--kdf-strength must be fast|normal|paranoid");

                return await RepackV3Command.ExecuteAsync(
                    parse.GetValue(inputArg)!, parse.GetValue(outArg)!,
                    openPws, newSecrets, parse.GetValue(masterOpt), kdf, progress: null, ct: ct);
            }
            catch (Exception ex) { return Fail(ex); }
        });
        return cmd;
    }

    private static Command BuildScanCommand(Option<string?> passwordOpt)
    {
        var folderArg = new Argument<DirectoryInfo>("folder") { Description = "Folder to walk recursively" };
        var cmd = new Command("scan", "Find matrishka files in a folder by trying a password against each video");
        cmd.Arguments.Add(folderArg); cmd.Options.Add(passwordOpt);
        cmd.SetAction(async (parse, ct) =>
        {
            try { return await ScanV3Command.ExecuteAsync(parse.GetValue(folderArg)!, parse.GetValue(passwordOpt), null, ct); }
            catch (Exception ex) { return Fail(ex); }
        });
        return cmd;
    }

    private static int Fail(Exception ex)
    {
        MatrishkaLog.Logger.Error(ex, "CLI command failed: {Message}", ex.Message);
        Console.Error.WriteLine($"Error: {ex.Message}");
        return 1;
    }

    /// <summary>
    /// Copies a CLI-supplied password string into a self-zeroing <see cref="SecureBuffer"/> via
    /// <see cref="SecureBuffer.FromCharArray"/>, which wipes both the temporary UTF-8 byte array
    /// and the working <c>char[]</c>. The source <see cref="string"/> itself is immutable and
    /// still pinned by the GC until collection — this only clears the transient plaintext copies
    /// we created on the way to the <see cref="SecureBuffer"/>.
    /// </summary>
    private static SecureBuffer PasswordToSecureBuffer(string password)
    {
        char[] chars = password.ToCharArray();
        try { return SecureBuffer.FromCharArray(chars); }
        finally { Array.Clear(chars, 0, chars.Length); }
    }
}
