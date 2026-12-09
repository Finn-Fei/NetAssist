using NetAssist.Utils;
using Xunit;

namespace NetAssist.Tests;

public class HexCodecTests
{
    [Fact]
    public void TryParse_空格分隔合法()
    {
        Assert.True(HexCodec.TryParse("01 02 AA", out var bytes, out _));
        Assert.Equal(new byte[] { 0x01, 0x02, 0xAA }, bytes);
    }

    [Fact]
    public void TryParse_支持连续写法与多种分隔符()
    {
        Assert.True(HexCodec.TryParse("01:02,0a-0B", out var bytes, out _));
        Assert.Equal(new byte[] { 0x01, 0x02, 0x0A, 0x0B }, bytes);
    }

    [Fact]
    public void TryParse_位数为奇数应失败并给出原因()
    {
        Assert.False(HexCodec.TryParse("0A1", out _, out var error));
        Assert.Contains("偶数", error);
    }

    [Fact]
    public void TryParse_含非法字符应失败()
    {
        Assert.False(HexCodec.TryParse("01 0G", out _, out var error));
        Assert.Contains("非法字符", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void TryParse_空输入应失败(string? input)
    {
        Assert.False(HexCodec.TryParse(input, out _, out var error));
        Assert.Contains("为空", error);
    }

    [Fact]
    public void ToDisplay_应输出空格分隔大写Hex()
    {
        Assert.Equal("01 02 AA", HexCodec.ToDisplay(new byte[] { 0x01, 0x02, 0xAA }));
        Assert.Equal(string.Empty, HexCodec.ToDisplay(Array.Empty<byte>()));
    }

    [Fact]
    public void 编解码往返一致()
    {
        var original = new byte[] { 0x00, 0x7F, 0x80, 0xFF };
        var text = HexCodec.ToDisplay(original);
        Assert.True(HexCodec.TryParse(text, out var parsed, out _));
        Assert.Equal(original, parsed);
    }
}
