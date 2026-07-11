using Matrishka.Core.V3;
using Xunit;

namespace Matrishka.Tests.V3;

public class TailHeaderTests
{
    [Theory]
    [InlineData(1, 256)]
    [InlineData(255, 256)]
    [InlineData(256, 256)]
    [InlineData(257, 512)]
    [InlineData(1000, 1024)]
    [InlineData(4096, 4096)]
    public void SlotsPaddedFor_rounds_up_to_power_of_two(int populated, int expected)
    {
        Assert.Equal(expected, MatrishkaFormatV3.SlotsPaddedFor(populated));
    }

    [Fact]
    public void SlotsPaddedFor_throws_above_max()
    {
        Assert.Throws<ArgumentException>(() =>
            MatrishkaFormatV3.SlotsPaddedFor(MatrishkaFormatV3.MaxSlotsPadded + 1));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(128, false)]
    [InlineData(256, true)]
    [InlineData(512, true)]
    [InlineData(1024, true)]
    [InlineData(1023, false)]
    [InlineData(16384, true)]
    [InlineData(32768, false)]   // above max
    public void IsValidSlotsPadded_matches_spec(int n, bool expected)
    {
        Assert.Equal(expected, MatrishkaFormatV3.IsValidSlotsPadded(n));
    }

    [Fact]
    public void Tail_fixed_size_is_74_bytes()
    {
        Assert.Equal(74, MatrishkaFormatV3.TailFixedSize);
    }
}
