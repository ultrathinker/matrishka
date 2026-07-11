using System.Security.Cryptography;

namespace Matrishka.Core;

/// <summary>
/// Collision-safe filename helpers used by pack/extract: every generated path is checked against
/// the filesystem and the random token is regenerated until a free name is found.
///
/// Format conventions (v0.2):
/// <list type="bullet">
/// <item>Packed cover: <c>Encoded_{XXX}_{original-cover-name}{.ext}</c></item>
/// <item>Extracted secret: <c>recovered_{XXX}_{base-name}{.ext}</c></item>
/// </list>
/// <c>XXX</c> is three random ASCII alphanumerics ([A-Za-z0-9]) drawn from CSPRNG.
/// </summary>
public static class FileNaming
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    private const int TokenLength = 3;

    /// <summary>3 random [A-Za-z0-9] from <see cref="RandomNumberGenerator"/>.</summary>
    public static string RandomToken()
    {
        Span<char> buf = stackalloc char[TokenLength];
        for (int i = 0; i < TokenLength; i++)
            buf[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(buf);
    }

    /// <summary>Default pattern used by <see cref="UniqueEncodedPath"/> when no override is supplied.</summary>
    public const string DefaultEncodedPattern = "Encoded_{xyz}_{FileName}{ext}";

    /// <summary>Default pattern used by <see cref="UniqueRecoveredPath"/> when no override is supplied.</summary>
    public const string DefaultRecoveredPattern = "recovered_{xyz}_{FileName}{ext}";

    /// <summary>
    /// Expand <paramref name="pattern"/> into a concrete filename and return the first absolute path
    /// under <paramref name="dir"/> that doesn't already exist. The <c>{xyz}</c> merge field is
    /// regenerated up to <paramref name="maxAttempts"/> times on collision.
    /// Recognised merge fields:
    /// <list type="bullet">
    /// <item><c>{xyz}</c> — 3 random ASCII alphanumerics.</item>
    /// <item><c>{FileName}</c> — <paramref name="baseName"/> verbatim (no extension).</item>
    /// <item><c>{ext}</c> — <paramref name="ext"/> (with the dot, or empty).</item>
    /// </list>
    /// </summary>
    public static string UniquePathFromPattern(string dir, string pattern, string baseName, string ext, int maxAttempts = 64)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            throw new ArgumentException("Pattern must not be empty");

        // If the pattern doesn't use {xyz} at all, randomness can't break a collision — bail after
        // a single existence check.
        bool hasRandom = pattern.Contains("{xyz}");
        for (int i = 0; i < maxAttempts; i++)
        {
            string filled = Expand(pattern, baseName, ext, RandomToken());
            string candidate = Path.Combine(dir, filled);
            if (!File.Exists(candidate)) return candidate;
            if (!hasRandom)
                throw new IOException($"File '{candidate}' already exists and pattern has no {{xyz}} for collision recovery");
        }
        throw new IOException(
            $"Could not find a free name from pattern '{pattern}' for '{baseName}{ext}' in '{dir}' after {maxAttempts} attempts");
    }

    /// <summary>Convenience for the standard Encoded_ pattern.</summary>
    public static string UniqueEncodedPath(string dir, string baseName, string ext, int maxAttempts = 64)
        => UniquePathFromPattern(dir, DefaultEncodedPattern, baseName, ext, maxAttempts);

    /// <summary>Convenience for the standard recovered_ pattern.</summary>
    public static string UniqueRecoveredPath(string dir, string baseName, string ext, int maxAttempts = 64)
        => UniquePathFromPattern(dir, DefaultRecoveredPattern, baseName, ext, maxAttempts);

    /// <summary>Pure helper — fill the three merge fields without checking the filesystem.</summary>
    public static string Expand(string pattern, string baseName, string ext, string xyz) =>
        pattern.Replace("{xyz}", xyz)
               .Replace("{FileName}", baseName)
               .Replace("{ext}", ext);
}
