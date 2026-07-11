using System.Buffers.Binary;
using System.Text;
using Matrishka.Core.Containers;

namespace Matrishka.Tests;

public class ContainerStrategyTests : IDisposable
{
    private readonly string _tmpDir;

    public ContainerStrategyTests()
    {
        _tmpDir = Path.Combine(Path.GetTempPath(), "matrishka-container-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tmpDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmpDir, recursive: true); } catch { }
    }

    private FileInfo WriteFile(string name, byte[] bytes)
    {
        string path = Path.Combine(_tmpDir, name);
        File.WriteAllBytes(path, bytes);
        return new FileInfo(path);
    }

    [Fact]
    public void Mp4Strategy_DetectsByFtypBoxAtOffset4()
    {
        byte[] bytes = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0, 4), 16);
        Encoding.ASCII.GetBytes("ftyp").CopyTo(bytes, 4);
        Encoding.ASCII.GetBytes("isom").CopyTo(bytes, 8);

        var s = new Mp4ContainerStrategy();
        Assert.True(s.MatchesFirstBytes(bytes));
        Assert.Equal(16, s.WrapperHeaderSize);
        Assert.Contains(".mp4", s.Extensions);
        Assert.Contains(".mov", s.Extensions);
        Assert.Contains(".m4v", s.Extensions);
        Assert.Contains(".3gp", s.Extensions);
        Assert.Contains(".3g2", s.Extensions);
    }

    [Fact]
    public void MkvStrategy_DetectsEbmlMagic()
    {
        byte[] bytes = [0x1A, 0x45, 0xDF, 0xA3, 0x00, 0x00, 0x00, 0x00];
        var s = new MkvContainerStrategy();
        Assert.True(s.MatchesFirstBytes(bytes));
        Assert.Equal(9, s.WrapperHeaderSize);   // EBML Void header (ID + 8-byte VINT length)
        Assert.Contains(".mkv", s.Extensions);
        Assert.Contains(".webm", s.Extensions);
    }

    [Fact]
    public void MkvStrategy_RejectsNonEbml()
    {
        byte[] bytes = [0xFF, 0xFF, 0xFF, 0xFF];
        var s = new MkvContainerStrategy();
        Assert.False(s.MatchesFirstBytes(bytes));
    }

    [Fact]
    public void AviStrategy_DetectsRiffAviHeader()
    {
        byte[] bytes = new byte[12];
        "RIFF"u8.CopyTo(bytes.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), 100);
        "AVI "u8.CopyTo(bytes.AsSpan(8, 4));

        var s = new AviContainerStrategy();
        Assert.True(s.MatchesFirstBytes(bytes));
        Assert.Equal(8, s.WrapperHeaderSize);   // 'JUNK' + uint32 LE size
    }

    [Fact]
    public void AviStrategy_RejectsRiffWithoutAviType()
    {
        byte[] bytes = new byte[12];
        "RIFF"u8.CopyTo(bytes.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), 100);
        "WAVE"u8.CopyTo(bytes.AsSpan(8, 4));

        var s = new AviContainerStrategy();
        Assert.False(s.MatchesFirstBytes(bytes));
    }

    [Fact]
    public void Registry_DetectsAllThreeFormatsFromFile()
    {
        var mp4 = WriteFile("test.mp4", BuildMp4Header());
        var mkv = WriteFile("test.mkv", [0x1A, 0x45, 0xDF, 0xA3, .. new byte[100]]);
        var avi = WriteFile("test.avi", BuildAviHeader());

        Assert.Equal("MP4", ContainerRegistry.DetectFromFile(mp4).Name);
        Assert.Equal("MKV", ContainerRegistry.DetectFromFile(mkv).Name);
        Assert.Equal("AVI", ContainerRegistry.DetectFromFile(avi).Name);
    }

    [Fact]
    public void Registry_ThrowsOnUnknownFormat()
    {
        var unknown = WriteFile("test.bin", [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07]);
        Assert.Throws<InvalidDataException>(() => ContainerRegistry.DetectFromFile(unknown));
    }

    private static byte[] BuildMp4Header()
    {
        byte[] bytes = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0, 4), 16);
        "ftyp"u8.CopyTo(bytes.AsSpan(4, 4));
        "isom"u8.CopyTo(bytes.AsSpan(8, 4));
        return bytes;
    }

    private static byte[] BuildAviHeader()
    {
        byte[] bytes = new byte[12];
        "RIFF"u8.CopyTo(bytes.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), 100);
        "AVI "u8.CopyTo(bytes.AsSpan(8, 4));
        return bytes;
    }
}
