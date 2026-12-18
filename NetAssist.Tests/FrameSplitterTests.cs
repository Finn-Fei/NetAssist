using System.Linq;
using NetAssist.Utils;
using Xunit;

namespace NetAssist.Tests;

public class FrameSplitterTests
{
    [Fact]
    public void 空分隔符不分帧_整段返回()
    {
        var splitter = new FrameSplitter("");
        Assert.False(splitter.Enabled);
        Assert.Equal(new[] { "abc" }, splitter.Push("abc").ToArray());
    }

    [Fact]
    public void 按LF切出多帧且分隔符被移除()
    {
        var splitter = new FrameSplitter("\\n");
        var frames = splitter.Push("a\nb\nc").ToArray();
        Assert.Equal(new[] { "a", "b" }, frames);
    }

    [Fact]
    public void 分隔符跨数据包时残余保留到下一次()
    {
        var splitter = new FrameSplitter("\\r\\n");

        // CRLF 被拆成 "\r" 与 "\n" 两次输入：第一次不产帧
        Assert.Empty(splitter.Push("abc\r").ToArray());

        // 第二次到达 "\ndef"：完整帧 abc 输出，def 成为新残余
        var frames = splitter.Push("\ndef").ToArray();
        Assert.Equal(new[] { "abc" }, frames);

        // 残余一直保留到下一个 CRLF，期间追加的字节属于同一帧
        Assert.Empty(splitter.Push("-tail").ToArray());
        var last = splitter.Push("\r\n").ToArray();
        Assert.Equal(new[] { "def-tail" }, last);
    }

    [Fact]
    public void 连续分隔符产生空帧()
    {
        var splitter = new FrameSplitter("\\n");
        var frames = splitter.Push("a\n\nb").ToArray();
        Assert.Equal(new[] { "a", "" }, frames);
    }

    [Fact]
    public void Unescape还原常见转义()
    {
        Assert.Equal("\r\n", FrameSplitter.Unescape("\\r\\n"));
        Assert.Equal("\t", FrameSplitter.Unescape("\\t"));
        Assert.Equal("plain", FrameSplitter.Unescape("plain"));
    }

    [Fact]
    public void Reset丢弃残余()
    {
        var splitter = new FrameSplitter("\\n");
        splitter.Push("partial");
        splitter.Reset();
        Assert.Equal(new[] { "new" }, splitter.Push("new\n").ToArray());
    }
}
