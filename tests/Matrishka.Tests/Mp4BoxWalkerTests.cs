using System.Buffers.Binary;
using System.Text;
using Matrishka.Core;

namespace Matrishka.Tests;

public class Mp4BoxWalkerTests
{
    private static byte[] BuildBox(string type, byte[] body)
    {
        byte[] box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)box.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    private static byte[] BuildBoxSizeZero(string type, byte[] body)
    {
        byte[] box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), 0u);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    private static byte[] BuildExtendedBox(string type, byte[] body)
    {
        byte[] box = new byte[16 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), 1u);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        BinaryPrimitives.WriteUInt64BigEndian(box.AsSpan(8, 8), (ulong)box.Length);
        body.CopyTo(box, 16);
        return box;
    }

    [Fact]
    public void Walk_SimpleMp4_ReturnsAllTopLevelBoxes()
    {
        byte[] ftyp = BuildBox("ftyp", new byte[] { 1, 2, 3, 4 });
        byte[] moov = BuildBox("moov", new byte[] { 5, 6, 7, 8, 9, 10 });
        byte[] mdat = BuildBox("mdat", new byte[100]);

        var ms = new MemoryStream();
        ms.Write(ftyp); ms.Write(moov); ms.Write(mdat);
        ms.Position = 0;

        var boxes = Mp4BoxWalker.Walk(ms, ms.Length).ToList();
        Assert.Equal(3, boxes.Count);
        Assert.Equal("ftyp", boxes[0].Type);
        Assert.Equal("moov", boxes[1].Type);
        Assert.Equal("mdat", boxes[2].Type);
        Assert.Equal((ulong)ftyp.Length, boxes[0].Size);
        Assert.Equal((ulong)moov.Length, boxes[1].Size);
        Assert.Equal((ulong)mdat.Length, boxes[2].Size);
    }

    [Fact]
    public void Walk_ExtendedSizeBox_ReadsUInt64()
    {
        byte[] ftyp = BuildBox("ftyp", new byte[] { 1, 2, 3, 4 });
        byte[] mdat = BuildExtendedBox("mdat", new byte[1000]);

        var ms = new MemoryStream();
        ms.Write(ftyp); ms.Write(mdat);
        ms.Position = 0;

        var boxes = Mp4BoxWalker.Walk(ms, ms.Length).ToList();
        Assert.Equal(2, boxes.Count);
        Assert.True(boxes[1].ExtendedSize);
        Assert.Equal((ulong)mdat.Length, boxes[1].Size);
    }

    [Fact]
    public void Walk_SizeZeroLastBox_TreatsAsExtendsToEof()
    {
        byte[] ftyp = BuildBox("ftyp", new byte[] { 1, 2, 3, 4 });
        byte[] mdat = BuildBoxSizeZero("mdat", new byte[500]);

        var ms = new MemoryStream();
        ms.Write(ftyp); ms.Write(mdat);
        ms.Position = 0;

        var boxes = Mp4BoxWalker.Walk(ms, ms.Length).ToList();
        Assert.Equal(2, boxes.Count);
        Assert.True(boxes[1].SizeWasZero);
        Assert.Equal((ulong)mdat.Length, boxes[1].Size);
    }

    [Fact]
    public void FixUpZeroSizedLastBox_RewritesSize()
    {
        byte[] ftyp = BuildBox("ftyp", new byte[] { 1, 2, 3, 4 });
        byte[] mdat = BuildBoxSizeZero("mdat", new byte[500]);

        var ms = new MemoryStream();
        ms.Write(ftyp); ms.Write(mdat);
        ms.Position = 0;

        var last = Mp4BoxWalker.FindLastTopLevelBox(ms, ms.Length);
        Mp4BoxWalker.FixUpZeroSizedLastBox(ms, last);

        ms.Position = last.Offset;
        Span<byte> sizeBytes = stackalloc byte[4];
        ms.ReadExactly(sizeBytes);
        uint actualSize = BinaryPrimitives.ReadUInt32BigEndian(sizeBytes);
        Assert.Equal((uint)mdat.Length, actualSize);

        ms.Position = 0;
        var rewalked = Mp4BoxWalker.Walk(ms, ms.Length).ToList();
        Assert.False(rewalked[^1].SizeWasZero);
    }

    [Fact]
    public void Walk_MultipleMdat_HandlesFmp4Layout()
    {
        byte[] ftyp = BuildBox("ftyp", new byte[8]);
        byte[] moov = BuildBox("moov", new byte[16]);
        byte[] moof1 = BuildBox("moof", new byte[40]);
        byte[] mdat1 = BuildBox("mdat", new byte[200]);
        byte[] moof2 = BuildBox("moof", new byte[40]);
        byte[] mdat2 = BuildBox("mdat", new byte[300]);

        var ms = new MemoryStream();
        ms.Write(ftyp); ms.Write(moov); ms.Write(moof1); ms.Write(mdat1); ms.Write(moof2); ms.Write(mdat2);
        ms.Position = 0;

        var boxes = Mp4BoxWalker.Walk(ms, ms.Length).ToList();
        Assert.Equal(6, boxes.Count);
        Assert.Equal("mdat", boxes[^1].Type);
    }

    [Fact]
    public void Walk_ThrowsOnSumMismatch()
    {
        byte[] ftyp = BuildBox("ftyp", new byte[4]);
        var ms = new MemoryStream();
        ms.Write(ftyp);
        ms.Write(new byte[5]);
        ms.Position = 0;

        Assert.Throws<InvalidDataException>(() => Mp4BoxWalker.Walk(ms, ms.Length).ToList());
    }
}
