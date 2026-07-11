using Matrishka.Core;

namespace Matrishka.Core.V3;

/// <summary>
/// One secret to be packed. <see cref="Attrs"/> are written into the TOC entry as TLV records;
/// they appear ONLY when a master password is set (no-master files have a random TOC region).
/// </summary>
public sealed class SecretSpec : IDisposable
{
    public FileInfo File { get; }
    public SecureBuffer Password { get; }
    public IReadOnlyList<TocAttr> Attrs { get; }

    public SecretSpec(FileInfo file, SecureBuffer password, IEnumerable<TocAttr>? attrs = null)
    {
        File = file; Password = password;
        Attrs = attrs?.ToList() ?? new List<TocAttr>();
    }

    /// <summary>Convenience: spec with just a Label TLV.</summary>
    public SecretSpec(FileInfo file, SecureBuffer password, string label)
        : this(file, password, label is null ? null : new[] { TocAttr.Label(label) }) { }

    public void Dispose() => Password.Dispose();
}
