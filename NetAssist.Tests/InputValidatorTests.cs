using NetAssist.Utils;
using Xunit;

namespace NetAssist.Tests;

public class InputValidatorTests
{
    [Theory]
    [InlineData("5000", 5000)]
    [InlineData(" 80 ", 80)]
    [InlineData("65535", 65535)]
    public void ParsePort_合法端口(string input, int expected)
    {
        Assert.Equal(expected, InputValidator.ParsePort(input, "端口"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("")]
    public void ParsePort_非法端口应抛异常(string input)
    {
        var ex = Assert.Throws<ArgumentException>(() => InputValidator.ParsePort(input, "本地端口"));
        Assert.Contains("本地端口", ex.Message);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("192.168.1.100")]
    public void ParseIp_合法地址(string input)
    {
        Assert.Equal(input, InputValidator.ParseIp(input, "IP").ToString());
    }

    [Theory]
    [InlineData("256.1.1.1")]
    [InlineData("abc")]
    [InlineData("")]
    public void ParseIp_非法地址应抛异常(string input)
    {
        var ex = Assert.Throws<ArgumentException>(() => InputValidator.ParseIp(input, "远程IP"));
        Assert.Contains("远程IP", ex.Message);
    }
}
