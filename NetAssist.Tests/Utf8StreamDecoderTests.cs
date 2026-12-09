using System.Text;
using NetAssist.Utils;
using Xunit;

namespace NetAssist.Tests;

/// <summary>
/// P0 回归：TCP/串口是字节流，一次读取可能切断多字节字符。
/// 旧实现直接 Encoding.UTF8.GetString，会产生替换符 "�"（U+FFFD）。
/// </summary>
public class Utf8StreamDecoderTests
{
    private const char Replacement = '\uFFFD';

    [Fact]
    public void 汉字被切成两段时应完整还原且无替换符()
    {
        var decoder = new Utf8StreamDecoder();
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
        // 证明该场景确实会触发旧实现的缺陷，防止测试变成"永远通过"
        var bytes = Encoding.UTF8.GetBytes("中");
        var naive = Encoding.UTF8.GetString(bytes, 0, 2);

        Assert.Contains(Replacement, naive);
    }

    [Fact]
    public void 逐字节喂入多字节字符也能还原()
    {
        var decoder = new Utf8StreamDecoder();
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
        var decoder = new Utf8StreamDecoder();
        var bytes = Encoding.UTF8.GetBytes("hello 世界");
        Assert.Equal("hello 世界", decoder.Decode(bytes));
    }

    [Fact]
    public void 空输入返回空串()
    {
        var decoder = new Utf8StreamDecoder();
        Assert.Equal(string.Empty, decoder.Decode(Array.Empty<byte>()));
    }

    [Fact]
    public void Reset后不残留上一段的残缺字节()
    {
        var decoder = new Utf8StreamDecoder();
        var bytes = Encoding.UTF8.GetBytes("中");

        // 先喂入半截字符，制造残留状态
        decoder.Decode(new[] { bytes[0], bytes[1] });
        decoder.Reset();

        // 重新开始一段独立数据，不应带出上一段的残留
        Assert.Equal("A", decoder.Decode(Encoding.UTF8.GetBytes("A")));
    }

    [Fact]
    public void ASCII与多字节混合跨包()
    {
        var decoder = new Utf8StreamDecoder();
        var part1 = new byte[] { (byte)'h', (byte)'i' };
        var chinese = Encoding.UTF8.GetBytes("好");
        var part2 = new[] { chinese[0] };
        var part3 = new[] { chinese[1], chinese[2], (byte)'!' };

        var result = decoder.Decode(part1) + decoder.Decode(part2) + decoder.Decode(part3);

        Assert.Equal("hi好!", result);
    }
}
