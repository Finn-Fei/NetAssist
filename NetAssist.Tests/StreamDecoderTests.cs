using System;
using System.Text;
using NetAssist.Utils;
using Xunit;

namespace NetAssist.Tests;

/// <summary>
/// 字节流解码器回归：TCP/串口是字节流，一次读取可能切断多字节字符。
/// 旧实现直接 Encoding.UTF8.GetString 会产生替换符 U+FFFD；现在 UTF-8/GBK 共用同一有状态解码器。
/// </summary>
public class StreamDecoderTests
{
    private const char Replacement = '\uFFFD';

    [Fact]
    public void 汉字被切成两段时应完整还原且无替换符()
    {
        var decoder = new StreamDecoder();
        var bytes = Encoding.UTF8.GetBytes("中");   // 3 字节
        Assert.Equal(3, bytes.Length);

        var first = decoder.Decode(new[] { bytes[0], bytes[1] });  // 只有前 2 字节
        var second = decoder.Decode(new[] { bytes[2] });           // 剩下 1 字节

        Assert.Equal(string.Empty, first);
        Assert.Equal("中", second);
        Assert.DoesNotContain(Replacement, first + second);
    }

    [Fact]
    public void 对照组_无状态解码在同样切分下会产生替换符()
    {
        var bytes = Encoding.UTF8.GetBytes("中");
        var naive = Encoding.UTF8.GetString(bytes, 0, 2);

        Assert.Contains(Replacement, naive);
    }

    [Fact]
    public void 逐字节喂入多字节字符也能还原()
    {
        var decoder = new StreamDecoder();
        var bytes = Encoding.UTF8.GetBytes("测试A");

        var sb = new StringBuilder();
        foreach (var b in bytes)
        {
            sb.Append(decoder.Decode(new[] { b }));
        }

        Assert.Equal("测试A", sb.ToString());
        Assert.DoesNotContain(Replacement, sb.ToString());
    }

    [Fact]
    public void 完整包直接解码()
    {
        var decoder = new StreamDecoder();
        var bytes = Encoding.UTF8.GetBytes("hello 世界");
        Assert.Equal("hello 世界", decoder.Decode(bytes));
    }

    [Fact]
    public void 空输入返回空串()
    {
        var decoder = new StreamDecoder();
        Assert.Equal(string.Empty, decoder.Decode(Array.Empty<byte>()));
    }

    [Fact]
    public void Reset后不残留上一段的残缺字节()
    {
        var decoder = new StreamDecoder();
        var bytes = Encoding.UTF8.GetBytes("中");

        decoder.Decode(new[] { bytes[0], bytes[1] });
        decoder.Reset();

        Assert.Equal("A", decoder.Decode(Encoding.UTF8.GetBytes("A")));
    }

    [Fact]
    public void ASCII与多字节混合跨包()
    {
        var decoder = new StreamDecoder();
        var part1 = new byte[] { (byte)'h', (byte)'i' };
        var chinese = Encoding.UTF8.GetBytes("好");
        var part2 = new[] { chinese[0] };
        var part3 = new[] { chinese[1], chinese[2], (byte)'!' };

        var result = decoder.Decode(part1) + decoder.Decode(part2) + decoder.Decode(part3);

        Assert.Equal("hi好!", result);
    }

    [Fact]
    public void GBK双字节字符跨分片也能完整还原()
    {
        // 注册代码页提供程序后才能在非 Windows 上使用 GBK(936)
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding("GBK");
        var decoder = new StreamDecoder(gbk);

        var bytes = gbk.GetBytes("中文");
        Assert.Equal(4, bytes.Length); // 每个汉字 GBK 双字节

        var first = decoder.Decode(new[] { bytes[0] });
        var second = decoder.Decode(new[] { bytes[1], bytes[2] });
        var third = decoder.Decode(new[] { bytes[3] });

        Assert.Equal(string.Empty, first);
        Assert.Equal("中", second);
        Assert.Equal("文", third);
    }
}
