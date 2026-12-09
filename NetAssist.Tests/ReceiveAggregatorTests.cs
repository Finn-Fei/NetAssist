using System.Collections.Generic;
using System.Text;
using NetAssist.ViewModels;

namespace NetAssist.Tests;

/// <summary>
/// 接收聚合器回归：这些场景此前全部藏在 MainViewModel 的私有方法里，
/// 无法直接测试（跨包解码、缓冲上限、切片、来源标注）。
/// </summary>
public class ReceiveAggregatorTests
{
    private static List<string> DrainAll(ReceiveAggregator aggregator)
    {
        var sink = new List<string>();
        aggregator.Drain(sink);
        return sink;
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void 多字节字符逐字节送达仍能正确解码()
    {
        var options = new ReceiveFormatOptions { AutoNewline = false };
        var aggregator = new ReceiveAggregator(options);

        var raw = Utf8("你好");
        var output = new StringBuilder();

        // 逐字节喂入：每个 "好" 的 3 个字节都被拆成 3 次独立的 OnDataReceived
        foreach (var b in raw)
        {
            aggregator.OnDataReceived(new[] { b }, "src");
            foreach (var item in DrainAll(aggregator))
            {
                output.Append(item);
            }
        }

        Assert.Equal("你好", output.ToString());
        Assert.Equal(raw.Length, aggregator.BytesReceived);
    }

    [Fact]
    public void 缓冲超上限时丢弃最旧内容保留最新()
    {
        var options = new ReceiveFormatOptions { AutoNewline = false };
        var aggregator = new ReceiveAggregator(options, pendingCapChars: 10);

        aggregator.OnDataReceived(Utf8("0123456789ABCDEF"), string.Empty);

        var items = DrainAll(aggregator);
        Assert.Equal("6789ABCDEF", string.Concat(items));
    }

    [Fact]
    public void 超长内容按条目上限切片且顺序不变()
    {
        var options = new ReceiveFormatOptions { AutoNewline = false };
        var aggregator = new ReceiveAggregator(options, maxItemChars: 4);

        aggregator.OnDataReceived(Utf8("abcdefghij"), string.Empty);

        var items = DrainAll(aggregator);
        Assert.Equal(3, items.Count);
        Assert.Equal("abcd", items[0]);
        Assert.Equal("efgh", items[1]);
        Assert.Equal("ij", items[2]);
    }

    [Fact]
    public void 服务端场景应在行首标注来源()
    {
        var options = new ReceiveFormatOptions { AutoNewline = false, ShowSource = true };
        var aggregator = new ReceiveAggregator(options);

        aggregator.OnDataReceived(Utf8("ping"), "192.168.1.9:5678");

        var items = DrainAll(aggregator);
        Assert.Single(items);
        Assert.Equal("[192.168.1.9:5678] ping", items[0]);
    }

    [Fact]
    public void Hex显示模式输出空格分隔大写十六进制()
    {
        var options = new ReceiveFormatOptions { AutoNewline = false, HexDisplay = true };
        var aggregator = new ReceiveAggregator(options);

        aggregator.OnDataReceived(new byte[] { 0x01, 0x02, 0xAB }, string.Empty);

        var items = DrainAll(aggregator);
        Assert.Equal("01 02 AB", items[0]);
    }

    [Fact]
    public void 时间戳开启时以时间前缀开始()
    {
        var options = new ReceiveFormatOptions { AutoNewline = false, ShowTimestamp = true };
        var aggregator = new ReceiveAggregator(options);

        aggregator.OnDataReceived(Utf8("x"), string.Empty);

        var item = DrainAll(aggregator)[0];
        Assert.Matches(@"^\[\d{2}:\d{2}:\d{2}\.\d{3}\] ", item);
        Assert.EndsWith("x", item);
    }

    [Fact]
    public void Reset清空缓冲与累计字节数()
    {
        var aggregator = new ReceiveAggregator(new ReceiveFormatOptions { AutoNewline = false });
        aggregator.OnDataReceived(Utf8("abc"), string.Empty);
        Assert.Equal(3, aggregator.BytesReceived);

        aggregator.Reset();

        Assert.Equal(0, aggregator.BytesReceived);
        Assert.Equal(0, aggregator.PendingChars);
        Assert.Empty(DrainAll(aggregator));
    }

    [Fact]
    public void Drain后缓冲为空再Drain返回空集合()
    {
        var aggregator = new ReceiveAggregator(new ReceiveFormatOptions { AutoNewline = false });
        aggregator.OnDataReceived(Utf8("abc"), string.Empty);

        Assert.Single(DrainAll(aggregator));
        Assert.Empty(DrainAll(aggregator));
    }
}
