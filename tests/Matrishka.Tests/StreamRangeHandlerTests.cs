using Matrishka.Player;

namespace Matrishka.Tests;

public class StreamRangeHandlerTests
{
    [Fact]
    public void TryParseRange_NullOrEmpty_ReturnsNull()
    {
        Assert.Null(StreamRangeHandler.TryParseRange(null, 1000));
        Assert.Null(StreamRangeHandler.TryParseRange("", 1000));
    }

    [Fact]
    public void TryParseRange_OpenEnd_ReadsToEnd()
    {
        var r = StreamRangeHandler.TryParseRange("bytes=100-", 1000);
        Assert.NotNull(r);
        Assert.Equal(100, r!.Value.Start);
        Assert.Equal(900, r.Value.Length);
    }

    [Fact]
    public void TryParseRange_Bounded_ReturnsExactRange()
    {
        var r = StreamRangeHandler.TryParseRange("bytes=100-199", 1000);
        Assert.NotNull(r);
        Assert.Equal(100, r!.Value.Start);
        Assert.Equal(100, r.Value.Length);
    }

    [Fact]
    public void TryParseRange_Suffix_ReturnsLastNBytes()
    {
        var r = StreamRangeHandler.TryParseRange("bytes=-50", 1000);
        Assert.NotNull(r);
        Assert.Equal(950, r!.Value.Start);
        Assert.Equal(50, r.Value.Length);
    }

    [Fact]
    public void TryParseRange_MultiRange_ReturnsSentinel()
    {
        var r = StreamRangeHandler.TryParseRange("bytes=0-100,200-300", 1000);
        Assert.NotNull(r);
        Assert.True(r!.Value.Start < 0);
    }

    [Fact]
    public void TryParseRange_StartBeyondLength_ReturnsNull()
    {
        Assert.Null(StreamRangeHandler.TryParseRange("bytes=2000-", 1000));
    }

    [Fact]
    public void TryParseRange_EndBeyondLength_ClampsToLastByte()
    {
        var r = StreamRangeHandler.TryParseRange("bytes=900-9999", 1000);
        Assert.NotNull(r);
        Assert.Equal(900, r!.Value.Start);
        Assert.Equal(100, r.Value.Length);
    }
}
