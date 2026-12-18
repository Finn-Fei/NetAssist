using NetAssist.Utils;
using Xunit;

namespace NetAssist.Tests;

public class LineEndingTests
{
    [Theory]
    [InlineData(LineEndingMode.None, new byte[0])]
    [InlineData(LineEndingMode.Lf, new byte[] { 0x0A })]
    [InlineData(LineEndingMode.Cr, new byte[] { 0x0D })]
    [InlineData(LineEndingMode.CrLf, new byte[] { 0x0D, 0x0A })]
    public void 行尾模式对应正确字节(LineEndingMode mode, byte[] expected)
    {
        Assert.Equal(expected, LineEndings.GetBytes(mode));
    }
}
