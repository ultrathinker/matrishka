namespace Matrishka.Core;

/// <summary>
/// A top-level ISO BMFF (MP4) box descriptor.
/// </summary>
/// <param name="Offset">Byte offset of the box header within the file.</param>
/// <param name="Size">Total size of the box (header + body), resolved if originally <c>size=0</c>.</param>
/// <param name="Type">Four-character box type (e.g. <c>ftyp</c>, <c>moov</c>, <c>mdat</c>, <c>free</c>).</param>
/// <param name="ExtendedSize">True if the box uses the 64-bit extended-size encoding (size32==1).</param>
/// <param name="SizeWasZero">True if the on-disk size field was 0 (extends-to-EOF marker).</param>
public readonly record struct Mp4Box(
    long Offset,
    ulong Size,
    string Type,
    bool ExtendedSize,
    bool SizeWasZero);
