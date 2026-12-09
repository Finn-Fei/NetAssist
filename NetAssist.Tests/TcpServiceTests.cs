using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using NetAssist.Models;
using NetAssist.Services;
using Xunit;

namespace NetAssist.Tests;

/// <summary>
/// 关键回归测试：覆盖 "TCP 服务端 Start 不再阻塞界面"、"发送必须显性报错"、
/// "接收数据带来源标识" 这三个曾经的致命缺陷。
/// </summary>
public class TcpServiceTests
{
    private static int GetFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public void 服务端Start应立即返回且可随时停止()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();

        var sw = Stopwatch.StartNew();
        server.Start(port, IPAddress.Loopback);
        sw.Stop();

        Assert.True(server.IsListening);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Start 耗时 {sw.ElapsedMilliseconds} ms，疑似阻塞");

        server.Stop();
        Assert.False(server.IsListening);
    }

    [Fact]
    public void 端口被占用时应抛出可读异常()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;

        try
        {
            using var server = new TcpServerService();
            Assert.Throws<IOException>(() => server.Start(port, IPAddress.Loopback));
        }
        finally
        {
            probe.Stop();
        }
    }

    [Fact]
    public async Task 客户端发送应到达服务端并带来源地址()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        var received = new TaskCompletionSource<ReceivedDataEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.DataReceived += (_, e) => received.TrySetResult(e);
        server.Start(port, IPAddress.Loopback);

        using var client = new TcpClientService();
        await client.ConnectAsync("127.0.0.1", port, 3000);
        Assert.True(client.IsConnected);

        await client.SendAsync(new byte[] { 0x01, 0x02, 0x03 });

        var args = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, args.Data);
        Assert.False(string.IsNullOrWhiteSpace(args.Source));

        client.Disconnect();
        server.Stop();
    }

    [Fact]
    public async Task 未连接时发送应抛出异常而不是静默失败()
    {
        using var client = new TcpClientService();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.SendAsync(new byte[] { 0x01 }));
    }

    [Fact]
    public async Task 连接被拒绝时应抛出异常()
    {
        var port = GetFreePort();
        using var client = new TcpClientService();
        await Assert.ThrowsAsync<IOException>(() => client.ConnectAsync("127.0.0.1", port, 2000));
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task 服务端无客户端时广播应返回零()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        server.Start(port, IPAddress.Loopback);

        var delivered = await server.BroadcastAsync(new byte[] { 0x01 });
        Assert.Equal(0, delivered);

        server.Stop();
    }

    /// <summary>
    /// P1 回归：重连时旧读取循环的收尾逻辑不得把新连接误报为断开。
    /// 旧实现用单个 _isConnected 字段跨会话共享，必现该缺陷。
    /// </summary>
    [Fact]
    public async Task 断开后立即重连_旧会话不得把新连接标记为断开()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        server.Start(port, IPAddress.Loopback);

        using var client = new TcpClientService();

        await client.ConnectAsync("127.0.0.1", port, 3000);
        Assert.True(client.IsConnected);

        // 立刻重连：旧会话应该静默退出，不能影响新连接
        await client.ConnectAsync("127.0.0.1", port, 3000);
        Assert.True(client.IsConnected);

        // 给旧循环的 finally 充分时间执行
        await Task.Delay(400);

        Assert.True(client.IsConnected, "重连后连接状态被旧会话误改为断开");

        client.Disconnect();
        server.Stop();
    }

    /// <summary>P1 回归：连接期间被 Disconnect 取代，本次连接应抛取消异常而不是静默成功。</summary>
    [Fact]
    public async Task 断开应立即生效且不再接受发送()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        server.Start(port, IPAddress.Loopback);

        using var client = new TcpClientService();
        await client.ConnectAsync("127.0.0.1", port, 3000);
        Assert.True(client.IsConnected);

        client.Disconnect();
        Assert.False(client.IsConnected);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.SendAsync(new byte[] { 0x01 }));

        server.Stop();
    }

    /// <summary>
    /// P0-S1 回归：ConnectAsync 在 lock 释放后、写 _isConnected=true 之前
    /// 如果 Disconnect 插入，旧实现会出现 "Disconnected 后又发 Connected"
    /// 的幽灵状态。修复后：_isConnected 写入纳入同一把锁，Disconnect 也持锁。
    /// 最终状态序列必须稳定，最后不得幽灵 Connected。
    /// </summary>
    [Fact]
    public async Task 连接中调Disconnect_最终状态不得幽灵Connected()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        server.Start(port, IPAddress.Loopback);

        using var client = new TcpClientService();
        var states = new List<ConnectionState>();
        client.StateChanged += (_, e) => states.Add(e.State);

        // 让 ConnectAsync 先起步，再在竞争窗口里插入 Disconnect
        var connectTask = client.ConnectAsync("127.0.0.1", port, 3000);
        await Task.Delay(15);
        client.Disconnect();

        try { await connectTask; } catch (OperationCanceledException) { } // 预期
        await Task.Delay(300); // 让所有 finally 跑完

        // 序列里不得出现 "Disconnected → Connected" 的幽灵顺序
        // （Connected 不得出现在 Disconnected 之后）
        var lastDisconnectedIdx = states.LastIndexOf(ConnectionState.Disconnected);
        var connectedAfterLastDisconnected = states.Skip(lastDisconnectedIdx + 1)
            .Any(s => s == ConnectionState.Connected);
        Assert.False(connectedAfterLastDisconnected,
            $"状态序列存在幽灵 Connected：[{string.Join(", ", states)}]");

        server.Stop();
    }

    // ── P0-S2 / S3 异常收口测试 ──────────────────────────────────

    /// <summary>
    /// 反射拿私有字段的小工具。单元测试环境下需要临时破坏内部资源来触发
    /// "接收循环/监听循环意外退出"路径，验证 finally 里的状态收口逻辑。
    /// </summary>
    private static T? GetField<T>(object target, string fieldName) where T : class
    {
        var field = target.GetType().GetField(fieldName,
            BindingFlags.Instance | BindingFlags.NonPublic);
        return field?.GetValue(target) as T;
    }

    /// <summary>
    /// P0-S2 回归：UDP 底层 Socket 被强制关闭（如进程被系统回收、异常崩溃），
    /// 旧实现只 ErrorOccurred，不改 IsRunning、不发 StateChanged；修复后 finally 收口。
    /// </summary>
    [Fact]
    public async Task UdpService接收循环异常后应收口状态()
    {
        using var udp = new UdpService();
        var states = new List<ConnectionState>();
        udp.StateChanged += (_, e) => states.Add(e.State);

        udp.Start("127.0.0.1", 50001 + Guid.NewGuid().GetHashCode() % 1000);
        Assert.True(udp.IsRunning);
        Assert.Contains(ConnectionState.Connected, states);

        // 反射破坏内部 Socket → ReceiveAsync 抛异常 → finally 收口
        var client = GetField<UdpClient>(udp, "_udpClient");
        Assert.NotNull(client);
        client!.Close(); // 只关 Socket，不通过 Stop

        await Task.Delay(200); // 等 ReceiveLoopAsync finally 跑

        Assert.False(udp.IsRunning, "IsRunning 未被异常退出 finally 收口");
        Assert.True(states.Contains(ConnectionState.Error),
            $"状态里应出现 Error，实际序列：[{string.Join(", ", states)}]");
    }

    /// <summary>
    /// P0-S3 回归：TcpListener 被强制 Stop（端口被抢占或崩溃），
    /// 旧实现 AcceptLoopAsync break 后只 _isListening=false 不发 StateChanged；修复后 finally 收口。
    /// </summary>
    [Fact]
    public async Task TcpServerAccept循环异常后应收口状态()
    {
        var port = GetFreePort();
        using var server = new TcpServerService();
        var states = new List<ConnectionState>();
        server.StateChanged += (_, e) => states.Add(e.State);

        server.Start(port, IPAddress.Loopback);
        Assert.True(server.IsListening);
        Assert.Contains(ConnectionState.Listening, states);

        // 反射破坏 TcpListener → AcceptTcpClientAsync 抛异常 → finally 收口
        var listener = GetField<TcpListener>(server, "_listener");
        Assert.NotNull(listener);
        listener!.Stop(); // 只 Stop Listener，不通过 Stop()

        await Task.Delay(200); // 等 AcceptLoopAsync finally 跑

        Assert.False(server.IsListening, "IsListening 未被异常退出 finally 收口");
        Assert.True(states.Contains(ConnectionState.Error),
            $"状态里应出现 Error，实际序列：[{string.Join(", ", states)}]");
    }
}
