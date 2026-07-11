namespace Matrishka.Core.Containers;

/// <summary>
/// Lookup table for all supported cover-container strategies. Detects format by sniffing the
/// first bytes of the cover (file extension is informational only).
/// </summary>
public static class ContainerRegistry
{
    /// <summary>All registered strategies, in sniffing priority order.</summary>
    public static IReadOnlyList<IContainerStrategy> All { get; } =
    [
        new Mp4ContainerStrategy(),
        new MkvContainerStrategy(),
        new AviContainerStrategy(),
    ];

    /// <summary>
    /// Detects the cover format from the first 16 bytes of <paramref name="file"/>. Throws
    /// <see cref="InvalidDataException"/> if no strategy recognises the cover.
    /// </summary>
    public static IContainerStrategy DetectFromFile(FileInfo file)
    {
        ArgumentNullException.ThrowIfNull(file);
        Span<byte> head = stackalloc byte[16];
        using (var fs = file.OpenRead())
        {
            int read = 0;
            while (read < head.Length)
            {
                int n = fs.Read(head[read..]);
                if (n <= 0) break;
                read += n;
            }
            head = head[..read];
        }
        return Detect(head)
            ?? throw new InvalidDataException(
                $"Cover format not recognised. Supported: {string.Join(", ", All.Select(s => s.Name))}");
    }

    /// <summary>
    /// Detects the cover format from the first 16 bytes (or fewer). Returns null if no match.
    /// </summary>
    public static IContainerStrategy? Detect(ReadOnlySpan<byte> firstBytes)
    {
        foreach (var s in All)
        {
            if (s.MatchesFirstBytes(firstBytes)) return s;
        }
        return null;
    }
}
