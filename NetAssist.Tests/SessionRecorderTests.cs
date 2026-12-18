using System.IO;
using System.Linq;
using NetAssist.Services;
using Xunit;

namespace NetAssist.Tests;

public class SessionRecorderTests : System.IDisposable
{
    private readonly string _dir;

    public SessionRecorderTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "netassist-recorder-tests", System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [Fact]
    public void 录制文件包含RX_TX方向_HEX与文本()
    {
        using var recorder = new SessionRecorder(_dir);
        var file = recorder.Start();

        recorder.RecordSent(new byte[] { 0x41, 0x54 });
        recorder.RecordReceived(new byte[] { 0x4F, 0x4B }, "127.0.0.1:9");
        recorder.Stop();

        Assert.True(File.Exists(file));
        var content = File.ReadAllText(file);
        Assert.Contains("TX", content);
        Assert.Contains("RX", content);
        Assert.Contains("HEX=[41 54]", content);
        Assert.Contains("HEX=[4F 4B]", content);
        Assert.Contains("TEXT=AT", content);
        Assert.Contains("127.0.0.1:9", content);
    }

    [Fact]
    public void 未开始录制时写入被安全忽略()
    {
        using var recorder = new SessionRecorder(_dir);
        recorder.RecordSent(new byte[] { 0x01 }); // 不抛异常
        Assert.False(recorder.IsRecording);
    }

    [Fact]
    public void Start重复调用复用同一文件()
    {
        using var recorder = new SessionRecorder(_dir);
        var first = recorder.Start();
        var second = recorder.Start();
        Assert.Equal(first, second);
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void 换行被转义保证一条记录一行()
    {
        using var recorder = new SessionRecorder(_dir);
        var file = recorder.Start();
        recorder.RecordReceived(new byte[] { (byte)'A', (byte)'\n', (byte)'B' }, "-");
        recorder.Stop();

        var lines = File.ReadAllLines(file);
        Assert.Contains(lines, l => l.Contains("TEXT=A\\nB"));
        Assert.DoesNotContain(lines, l => l == "B");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论
        }
    }
}
