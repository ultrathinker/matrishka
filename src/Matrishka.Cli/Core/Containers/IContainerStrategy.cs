namespace Matrishka.Core.Containers;

/// <summary>
/// Pluggable per-format support for "containers we can hide data inside".
/// Implementations validate the cover, apply any in-place fix-up after copy,
/// and emit a format-specific wrapper before the encrypted payload.
/// </summary>
public interface IContainerStrategy
{
    /// <summary>Human-readable name (e.g. "MP4", "MKV", "AVI").</summary>
    string Name { get; }

    /// <summary>Extensions this strategy claims (lower-case, with dot).</summary>
    IReadOnlyList<string> Extensions { get; }

    /// <summary>
    /// Bytes the strategy writes between the cover and the encrypted payload (e.g. an MP4
    /// <c>free</c> box header). May be 0 for strategies that simply append.
    /// </summary>
    int WrapperHeaderSize { get; }

    /// <summary>
    /// Quick content-sniffing check from the first ~16 bytes of the cover.
    /// </summary>
    bool MatchesFirstBytes(ReadOnlySpan<byte> firstBytes);

    /// <summary>
    /// Validates that <paramref name="coverFs"/> is a well-formed container. Returns the cover
    /// size (almost always <c>coverFs.Length</c>). Throws <see cref="InvalidDataException"/> on
    /// validation failure.
    /// </summary>
    long ValidateCover(FileStream coverFs);

    /// <summary>
    /// Applies any in-place fix-up to the cover bytes already copied into <paramref name="outFs"/>
    /// (e.g. rewriting an MP4 <c>size=0</c> last-box header to an explicit size). No-op for many strategies.
    /// </summary>
    void ApplyFixUp(FileStream outFs, long coverSize);

    /// <summary>
    /// Writes the wrapper header (<see cref="WrapperHeaderSize"/> bytes) that precedes the
    /// encrypted payload. <paramref name="hiddenContentSize"/> is the byte count of payload + footer
    /// that follows.
    /// </summary>
    void WriteWrapperHeader(Stream outFs, long hiddenContentSize);

    /// <summary>
    /// Cheap structural check — returns true if the file might plausibly contain a matrishka
    /// payload. Used by <c>scan</c> to avoid the ~1 s Argon2id derivation on obviously non-matching
    /// files. False positives are fine (extra KDF), false negatives miss real matrishkas — so when
    /// in doubt, return true.
    /// </summary>
    bool CouldBeMatrishka(FileStream stream, long fileSize);
}
