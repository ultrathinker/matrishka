using Matrishka.Core.V3;
using Xunit;

namespace Matrishka.Tests.V3;

/// <summary>Direct unit tests of <see cref="OpenV3.ValidateMasterEntries"/> with crafted hostile
/// inputs. Doesn't go through PackV3 — these cases can only be produced by a hostile pack or
/// a corrupted TOC, neither of which can happen during a normal round-trip.</summary>
public class BoundsValidationTests
{
    private const long BodyMax = 10_000;     // arbitrary, large enough to host the test entries

    private static TailHeader MakeTail(long tocOffset, int tocSize) => new(
        slotArea: new byte[MatrishkaFormatV3.MinSlotsPadded * MatrishkaFormatV3.SlotSize],
        globalSalt: new byte[16],
        tailMac: new byte[32],
        tocOffset: tocOffset, tocSize: tocSize,
        slotsPadded: MatrishkaFormatV3.MinSlotsPadded,
        flags: MatrishkaFormatV3.FlagHasMasterToc,
        coverSize: 1000,
        kdf: KdfParams.Fast);

    private static TocEntry E(int slotIdx, long offset, long length) =>
        new((byte)slotIdx, new byte[32], offset, length, null);

    [Fact]
    public void Accepts_non_overlapping_entries_before_toc()
    {
        var tail = MakeTail(tocOffset: 5_000, tocSize: 200);
        var entries = new[] { E(0, 0, 1_000), E(1, 1_000, 2_000), E(2, 3_500, 500) };
        // Should not throw.
        OpenV3.ValidateMasterEntries(entries, tail, BodyMax);
    }

    [Fact]
    public void Rejects_negative_offset()
    {
        var tail = MakeTail(5_000, 200);
        var entries = new[] { E(0, -1, 100) };
        Assert.Throws<InvalidDataException>(() => OpenV3.ValidateMasterEntries(entries, tail, BodyMax));
    }

    [Fact]
    public void Rejects_zero_length()
    {
        var tail = MakeTail(5_000, 200);
        var entries = new[] { E(0, 100, 0) };
        Assert.Throws<InvalidDataException>(() => OpenV3.ValidateMasterEntries(entries, tail, BodyMax));
    }

    [Fact]
    public void Rejects_entry_extending_past_body_max()
    {
        var tail = MakeTail(5_000, 200);
        var entries = new[] { E(0, 9_000, 2_000) };   // ends at 11_000 > BodyMax
        Assert.Throws<InvalidDataException>(() => OpenV3.ValidateMasterEntries(entries, tail, BodyMax));
    }

    [Fact]
    public void Rejects_entry_overlapping_toc_region()
    {
        var tail = MakeTail(tocOffset: 5_000, tocSize: 500);
        var entries = new[] { E(0, 4_900, 200) };   // ends at 5_100 — overlaps TOC at 5_000..5_500
        Assert.Throws<InvalidDataException>(() => OpenV3.ValidateMasterEntries(entries, tail, BodyMax));
    }

    [Fact]
    public void Rejects_entry_starting_inside_toc_region()
    {
        var tail = MakeTail(tocOffset: 5_000, tocSize: 500);
        var entries = new[] { E(0, 5_100, 100) };
        Assert.Throws<InvalidDataException>(() => OpenV3.ValidateMasterEntries(entries, tail, BodyMax));
    }

    [Fact]
    public void Rejects_two_entries_with_overlapping_body_regions()
    {
        var tail = MakeTail(5_000, 200);
        var entries = new[] { E(0, 0, 1_500), E(1, 1_000, 500) };   // [0,1500) overlaps [1000,1500)
        Assert.Throws<InvalidDataException>(() => OpenV3.ValidateMasterEntries(entries, tail, BodyMax));
    }

    [Fact]
    public void Rejects_two_entries_with_overlapping_ranges_in_reverse_order()
    {
        var tail = MakeTail(5_000, 200);
        // Even if entries are passed out of offset-order, validation sorts and detects overlap.
        var entries = new[] { E(0, 1_000, 500), E(1, 0, 1_500) };
        Assert.Throws<InvalidDataException>(() => OpenV3.ValidateMasterEntries(entries, tail, BodyMax));
    }

    [Fact]
    public void Empty_entry_list_is_accepted()
    {
        var tail = MakeTail(5_000, 200);
        OpenV3.ValidateMasterEntries(Array.Empty<TocEntry>(), tail, BodyMax);
    }
}
