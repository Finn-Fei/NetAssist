using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using NetAssist.Models;
using NetAssist.Services;
using NetAssist.ViewModels;

namespace NetAssist.Tests;

/// <summary>
/// MainViewModel 集成测试：用同步 UI 调度器 + 手动 flush 定时器去掉 Avalonia 依赖，
/// 网络部分走真实 loopback TCP，验证发送组帧、协议切换、客户端回退、配置往返、
/// 历史上限与录制挂钩等跨层行为。
/// </summary>
public sealed class MainViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly JsonConfigStore _store;
    private readonly SyncUiDispatcher _ui = new();
    private readonly ManualTicker _ticker = new();

    public MainViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "netassist-vmtests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _store = new JsonConfigStore(Path.Combine(_tempDir, "config.json"));
    }

    private MainViewModel CreateVm(IDialogService? dialogs = null) =>
        new(
            new TcpClientService(),
            new TcpServerService(),
            new UdpService(),
            new SerialPortService(),
            _store,
            dialogs ?? new NullDialogService(),
            _ui,
            (_, callback) =>
            {
                _ticker.Callback = callback;
                return _ticker;
            });

    private static int GetFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            await Task.Delay(25);
        }

        Assert.True(condition(), "等待条件在超时前未满足");
    }

    [Fact]
    public async Task 非法Hex不发送且提示失败()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        var got = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.DataReceived += (_, e) => got.TrySetResult(e.Data);
        server.Start(port, IPAddress.Loopback);

        using var vm = CreateVm();
        vm.RemoteIp = "127.0.0.1";
        vm.RemotePort = port.ToString();
        await vm.ConnectCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);

        vm.SendDataMode = DataMode.Hex;
        vm.SendData = "ZZ";
        await vm.SendDataCommand.ExecuteAsync(null);

        // 给接收回调一个窗口证明"没有发送"；用 WhenAny 而非固定 Sleep 做负断言
        await Task.WhenAny(got.Task, Task.Delay(500));
        Assert.False(got.Task.IsCompleted, "非法 Hex 不应产生任何网络发送");
        Assert.Contains("失败", vm.StatusText);
    }

    [Fact]
    public async Task Hex模式即使选了CRLF也不追加行尾()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        var got = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.DataReceived += (_, e) => got.TrySetResult(e.Data);
        server.Start(port, IPAddress.Loopback);

        using var vm = CreateVm();
        vm.RemoteIp = "127.0.0.1";
        vm.RemotePort = port.ToString();
        await vm.ConnectCommand.ExecuteAsync(null);

        vm.SendDataMode = DataMode.Hex;
        vm.SelectedChecksumIndex = 0;
        vm.SelectedLineEndingIndex = 3; // 故意选 CRLF：Hex 精确字节模式必须忽略
        vm.SendData = "01 02";
        await vm.SendDataCommand.ExecuteAsync(null);

        var data = await got.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new byte[] { 0x01, 0x02 }, data);
    }

    [Fact]
    public async Task Ascii加CRLF组包字节正确()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        var got = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.DataReceived += (_, e) => got.TrySetResult(e.Data);
        server.Start(port, IPAddress.Loopback);

        using var vm = CreateVm();
        vm.RemoteIp = "127.0.0.1";
        vm.RemotePort = port.ToString();
        await vm.ConnectCommand.ExecuteAsync(null);

        vm.SendDataMode = DataMode.Ascii;
        vm.SelectedChecksumIndex = 0; // 无校验
        vm.SelectedLineEndingIndex = 3; // LineEndings.All: None, LF, CR, CRLF
        vm.SendData = "AT";
        await vm.SendDataCommand.ExecuteAsync(null);

        var data = await got.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new byte[] { 0x41, 0x54, 0x0D, 0x0A }, data);
    }

    [Fact]
    public async Task 空正文配CRLF允许发送心跳帧()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        var got = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.DataReceived += (_, e) => got.TrySetResult(e.Data);
        server.Start(port, IPAddress.Loopback);

        using var vm = CreateVm();
        vm.RemoteIp = "127.0.0.1";
        vm.RemotePort = port.ToString();
        await vm.ConnectCommand.ExecuteAsync(null);

        vm.SendDataMode = DataMode.Ascii;
        vm.SelectedLineEndingIndex = 3;
        vm.SendData = string.Empty;
        await vm.SendDataCommand.ExecuteAsync(null);

        var data = await got.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new byte[] { 0x0D, 0x0A }, data);
    }

    [Fact]
    public async Task 运行期切换协议会停止旧连接()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        server.Start(port, IPAddress.Loopback);

        using var vm = CreateVm();
        vm.RemoteIp = "127.0.0.1";
        vm.RemotePort = port.ToString();
        await vm.ConnectCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);

        vm.SelectedProtocolIndex = 1; // 切到 TCP 服务端，OnChanged 应断开旧 TCP 客户端

        Assert.False(vm.IsConnected);
        Assert.Equal(ConnectionState.Disconnected, vm.ConnectionState);
    }

    [Fact]
    public async Task 指定客户端断开后选中项回退广播()
    {
        var port = GetFreePort();
        using var vm = CreateVm();
        vm.LocalIp = "127.0.0.1";
        vm.LocalPort = port.ToString();
        vm.SelectedProtocolIndex = 1; // TCP 服务端
        await vm.ConnectCommand.ExecuteAsync(null);
        Assert.True(vm.IsConnected);

        using var raw = new TcpClient();
        await raw.ConnectAsync(IPAddress.Loopback, port);

        await WaitUntil(() => vm.Clients.Count == 2);
        var real = vm.Clients.First(c => c.Id != BroadcastClientInfo.BroadcastId);
        vm.SelectedClient = real;

        // 模拟 Avalonia TwoWay SelectedItem 绑定的真实行为：当选中项被移出集合时，
        // 绑定系统会在同一个 CollectionChanged 处理过程中把 SelectedClient 回写为 null。
        // 没有这层模拟时，同步调度器下的测试会"假绿"（真实 UI 曾因此丢失广播回退）。
        vm.Clients.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Remove &&
                e.OldItems is { Count: > 0 } &&
                ReferenceEquals(e.OldItems[0], vm.SelectedClient))
            {
                vm.SelectedClient = null;
            }
        };

        raw.Close();

        await WaitUntil(() => vm.Clients.Count == 1);
        Assert.NotNull(vm.SelectedClient);
        Assert.Equal(BroadcastClientInfo.BroadcastId, vm.SelectedClient!.Id);
    }

    [Fact]
    public void 配置保存与重新加载往返一致()
    {
        using (var vm = CreateVm())
        {
            vm.SelectedProtocolIndex = 2; // UDP
            vm.LocalPort = "51234";
            vm.RemoteIp = "192.168.1.10";
            vm.RemotePort = "9999";
            vm.BaudRate = 115200;
            vm.SelectedParityIndex = 2; // Even
            vm.SelectedDataBitsIndex = 3; // 8
            vm.SelectedStopBitsIndex = 1; // 1.5
            vm.SelectedLineEndingIndex = 3; // CRLF
            vm.SelectedChecksumIndex = 4; // CRC16-Modbus
            vm.SelectedEncodingIndex = 1; // GBK
            vm.FrameSplitEnabled = true;
            vm.FrameDelimiter = "\\r\\n";
            vm.HexWrap16 = true;
            vm.ShowAllSerialPorts = true;

            vm.NewCommandName = "温度查询";
            vm.NewCommandContent = "TEMP?";
            vm.AddPredefinedCommandCommand.Execute(null);

            var push = typeof(MainViewModel).GetMethod("PushHistory", BindingFlags.Instance | BindingFlags.NonPublic)!;
            push.Invoke(vm, new object[] { "AT+VERSION?" });

            vm.Dispose();
        }

        var config = _store.Load();
        Assert.Equal(1, config.ConfigVersion);
        Assert.Equal(2, config.ProtocolIndex);
        Assert.Equal(51234, config.LocalPort);
        Assert.Equal("192.168.1.10", config.RemoteIp);
        Assert.Equal(9999, config.RemotePort);
        Assert.Equal(115200, config.BaudRate);
        Assert.Equal(2, config.Parity);
        Assert.Equal(8, config.DataBits);
        Assert.Equal(3, config.StopBits); // OnePointFive
        Assert.Equal(3, config.LineEnding);
        Assert.Equal(4, config.ChecksumKind);
        Assert.Equal("GBK", config.EncodingName);
        Assert.True(config.FrameSplitEnabled);
        Assert.Equal("\\r\\n", config.FrameDelimiter);
        Assert.True(config.HexWrap16);
        Assert.True(config.ShowAllSerialPorts);
        Assert.Contains("AT+VERSION?", config.SendHistory);
        Assert.Single(config.PredefinedCommands);
        Assert.Equal("温度查询", config.PredefinedCommands[0].Name);

        using var vm2 = CreateVm();
        Assert.Equal(2, vm2.SelectedProtocolIndex);
        Assert.Equal("51234", vm2.LocalPort);
        Assert.Equal("192.168.1.10", vm2.RemoteIp);
        Assert.Equal("9999", vm2.RemotePort);
        Assert.Equal(115200, vm2.BaudRate);
        Assert.Equal(2, vm2.SelectedParityIndex);
        Assert.Equal(3, vm2.SelectedDataBitsIndex);
        Assert.Equal(1, vm2.SelectedStopBitsIndex);
        Assert.Equal(3, vm2.SelectedLineEndingIndex);
        Assert.Equal(4, vm2.SelectedChecksumIndex);
        Assert.Equal(1, vm2.SelectedEncodingIndex);
        Assert.True(vm2.FrameSplitEnabled);
        Assert.Equal("\\r\\n", vm2.FrameDelimiter);
        Assert.True(vm2.HexWrap16);
        Assert.True(vm2.ShowAllSerialPorts);
        Assert.Contains("AT+VERSION?", vm2.SendHistory);
        Assert.Single(vm2.PredefinedCommands);
    }

    [Fact]
    public void 发送历史上限20条且最新在前()
    {
        using var vm = CreateVm();
        var push = typeof(MainViewModel).GetMethod("PushHistory", BindingFlags.Instance | BindingFlags.NonPublic)!;

        for (var i = 0; i < 25; i++)
        {
            push.Invoke(vm, new object[] { "h" + i });
        }

        Assert.Equal(20, vm.SendHistory.Count);
        Assert.Equal("h24", vm.SendHistory[0]);
        Assert.Equal("h5", vm.SendHistory[19]);
    }

    [Fact]
    public async Task 录制文件同时记录TX与RX()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        var got = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.DataReceived += (_, e) =>
        {
            got.TrySetResult(e.Data);
            _ = server.BroadcastAsync(e.Data); // 回显，让客户端产生 RX
        };
        server.Start(port, IPAddress.Loopback);

        using var vm = CreateVm();
        vm.RemoteIp = "127.0.0.1";
        vm.RemotePort = port.ToString();
        await vm.ConnectCommand.ExecuteAsync(null);

        vm.ToggleRecordingCommand.Execute(null);
        var recordingPath = vm.RecordingPath;

        // try 必须包住全部断言：任一步失败也要停止录制释放 Writer 并删除文件，避免泄漏
        try
        {
            Assert.True(vm.IsRecording);
            Assert.False(string.IsNullOrWhiteSpace(recordingPath));

            vm.SendDataMode = DataMode.Ascii;
            vm.SelectedLineEndingIndex = 0;
            vm.SendData = "PING";
            await vm.SendDataCommand.ExecuteAsync(null);

            await got.Task.WaitAsync(TimeSpan.FromSeconds(3));

            var content = string.Empty;
            for (var i = 0; i < 60; i++)
            {
                if (File.Exists(recordingPath))
                {
                    content = await File.ReadAllTextAsync(recordingPath);
                }

                if (content.Contains("TX", StringComparison.Ordinal) &&
                    content.Contains("RX", StringComparison.Ordinal))
                {
                    break;
                }

                await Task.Delay(50);
            }

            Assert.Contains("TX", content, StringComparison.Ordinal);
            Assert.Contains("RX", content, StringComparison.Ordinal);
        }
        finally
        {
            if (vm.IsRecording)
            {
                vm.ToggleRecordingCommand.Execute(null);
            }

            if (!string.IsNullOrEmpty(recordingPath) && File.Exists(recordingPath))
            {
                File.Delete(recordingPath);
            }
        }
    }

    [Fact]
    public async Task 分帧开启时未完成帧缓存且跨包拼成完整帧()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        server.Start(port, IPAddress.Loopback);

        using var vm = CreateVm();
        vm.RemoteIp = "127.0.0.1";
        vm.RemotePort = port.ToString();
        vm.FrameSplitEnabled = true;
        vm.FrameDelimiter = "\n";
        await vm.ConnectCommand.ExecuteAsync(null);

        await WaitUntil(() => server.ClientCount == 1);

        // 第一包只有正文没有分隔符：帧停留在分帧器残余中，接收区不应出现条目
        await server.BroadcastAsync(Encoding.UTF8.GetBytes("abc"));
        await WaitUntil(() =>
        {
            _ticker.Tick();
            return vm.BytesReceived == 3;
        });
        Assert.Empty(vm.ReceiveLines);

        // 第二包补上分隔符：跨包拼成 "abc"，flush 后进入接收区
        await server.BroadcastAsync(Encoding.UTF8.GetBytes("\n"));
        await WaitUntil(() =>
        {
            _ticker.Tick();
            return vm.BytesReceived == 4;
        });

        Assert.Contains(vm.ReceiveLines, line => line.StartsWith("abc", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 保存导出包含分帧器中尚未遇到分隔符的半帧()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        server.Start(port, IPAddress.Loopback);

        var dialogs = new CapturingDialogService();
        using var vm = CreateVm(dialogs);
        vm.RemoteIp = "127.0.0.1";
        vm.RemotePort = port.ToString();
        vm.FrameSplitEnabled = true;
        vm.FrameDelimiter = "\n";
        await vm.ConnectCommand.ExecuteAsync(null);

        await WaitUntil(() => server.ClientCount == 1);

        // 只发半帧：接收列表为空，但保存导出必须能从分帧器残余中取回这 7 个字节
        await server.BroadcastAsync(Encoding.UTF8.GetBytes("partial"));
        await WaitUntil(() =>
        {
            _ticker.Tick();
            return vm.BytesReceived == 7;
        });
        Assert.Empty(vm.ReceiveLines);

        await vm.SaveRecvToFileCommand.ExecuteAsync(null);

        Assert.NotNull(dialogs.Content);
        Assert.Contains("partial", dialogs.Content, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }
        catch
        {
            // 临时目录清理失败不影响测试结论
        }
    }

    private sealed class SyncUiDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    private sealed class ManualTicker : IDisposable
    {
        public Action? Callback { get; set; }

        public void Tick() => Callback?.Invoke();

        public void Dispose()
        {
        }
    }

    private sealed class NullDialogService : IDialogService
    {
        public Task<string?> SaveTextFileAsync(string suggestedFileName, string content) =>
            Task.FromResult<string?>(null);
    }

    private sealed class CapturingDialogService : IDialogService
    {
        public string? Content { get; private set; }

        public Task<string?> SaveTextFileAsync(string suggestedFileName, string content)
        {
            Content = content;
            return Task.FromResult<string?>("/tmp/netassist-captured.log");
        }
    }
}
