using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using NetAssist.Models;
using NetAssist.Services;
using Xunit;

namespace NetAssist.Tests;

/// <summary>
/// 阶段三补充用例：服务层生命周期契约（会话化 CTS 重启、UDP 默认远端、
/// 串口未打开时的显性报错、ITransport.IsActive 语义）。
/// </summary>
public class TransportServiceTests
{
    private static int GetFreeTcpPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint!).Port;
        probe.Stop();
        return port;
    }

    private static int GetFreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    [Fact]
    public void 服务端停止后可在同一实例上重新启动()
    {
        var port = GetFreeTcpPort();
        using var server = new TcpServerService();

        server.Start(port, IPAddress.Loopback);
        Assert.True(server.IsListening);

        server.Stop();
        Assert.False(server.IsListening);

        // 会话化 CTS 清理的关键验证：同实例再次启动不能抛"已在监听中"或崩溃
        server.Start(port, IPAddress.Loopback);
        Assert.True(server.IsListening);
        Assert.True(server.IsActive);

        server.Stop();
    }

    [Fact]
    public async Task UDP发送后对端可收到且业务不串()
    {
        var serverPort = GetFreeUdpPort();
        var peerPort = GetFreeUdpPort();

        using var service = new UdpService();
        var received = new TaskCompletionSource<ReceivedDataEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.DataReceived += (_, e) => received.TrySetResult(e);

        service.Start("127.0.0.1", serverPort);
        Assert.True(service.IsActive);

        // 裸 UdpClient 作为对端向服务发包
        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, peerPort));
        var payload = new byte[] { 0x09, 0x08 };
        await peer.SendAsync(payload, payload.Length, new IPEndPoint(IPAddress.Loopback, serverPort));

        var args = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(payload, args.Data);
        Assert.False(string.IsNullOrWhiteSpace(args.Source));

        peer.Close();
        service.Stop();
    }

    [Fact]
    public async Task UDP未设置远端时发送应抛出可读异常()
    {
        var port = GetFreeUdpPort();
        using var service = new UdpService();
        service.Start("127.0.0.1", port);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.SendAsync(new byte[] { 0x01 }));

        Assert.Contains("远程", ex.Message);
        service.Stop();
    }

    [Fact]
    public async Task 串口未打开时发送应抛出可读异常()
    {
        using var serial = new SerialPortService();

        Assert.False(serial.IsOpen);
        Assert.False(serial.IsActive);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => serial.SendAsync(new byte[] { 0x01 }));
        Assert.Contains("未打开", ex.Message);
    }

    [Fact]
    public void TCP客户端断开后IsActive应为false()
    {
        using var client = new TcpClientService();
        Assert.False(client.IsActive);

        // Disconnect 在未连接态也应安全（幂等）
        client.Disconnect();
        Assert.False(client.IsActive);
        Assert.False(client.IsConnected);
    }
}
