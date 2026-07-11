using Matrishka.Core.Containers;

namespace Matrishka.Core.V3;

/// <summary>One openable secret returned by <see cref="OpenV3"/>. Common output of both master
/// and individual-password paths.</summary>
public sealed class OpenedSecretV3 : IDisposable
{
    public int Index { get; }
    public int SlotIndex { get; }
    public IReadOnlyList<TocAttr> Attrs { get; }
    public long EncryptedRegionAbsStart { get; }
    public long EncryptedRegionLength { get; }
    public long SecretSize { get; }
    public byte[] EncKey { get; }
    public byte[] MacKey { get; }
    public byte[] Nonce { get; }

    /// <summary>UTF-8 Label attribute or "".</summary>
    public string Label
    {
        get
        {
            foreach (var a in Attrs)
                if (a.Type == TocAttrType.Label) return System.Text.Encoding.UTF8.GetString(a.Payload);
            return "";
        }
    }

    public OpenedSecretV3(int index, int slotIndex, IReadOnlyList<TocAttr> attrs,
                          long encStart, long encLength, long secretSize,
                          byte[] encKey, byte[] macKey, byte[] nonce)
    {
        Index = index; SlotIndex = slotIndex; Attrs = attrs;
        EncryptedRegionAbsStart = encStart; EncryptedRegionLength = encLength;
        SecretSize = secretSize;
        EncKey = encKey; MacKey = macKey; Nonce = nonce;
    }

    public void Dispose()
    {
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(EncKey);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(MacKey);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(Nonce);
    }
}

public sealed class OpenResultV3
{
    public bool IsMaster { get; }
    public IReadOnlyList<OpenedSecretV3> Secrets { get; }
    public IContainerStrategy Strategy { get; }
    public long CoverSize { get; }
    public long FileSize { get; }
    public int SlotsPadded { get; }

    public OpenResultV3(bool isMaster, IReadOnlyList<OpenedSecretV3> secrets,
                        IContainerStrategy strategy, long coverSize, long fileSize, int slotsPadded)
    {
        IsMaster = isMaster; Secrets = secrets; Strategy = strategy;
        CoverSize = coverSize; FileSize = fileSize; SlotsPadded = slotsPadded;
    }
}

/// <summary>Sentinel index values returned by GUI/CLI secret pickers.</summary>
public static class SecretSelection
{
    public const int Cancelled = -1;
    public const int All       = -2;
}
