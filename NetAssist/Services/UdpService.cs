using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NetAssist.Models;
using NetAssist.Utils;

namespace NetAssist.Services;

/// <summary>UDP：支持指定本地绑定地址、上报数据来源地址、发送失败显性抛出。</summary>
public sealed class UdpService : ITransport
{
    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private volatile bool _isRunning;
    private IPEndPoint? _remote;

    public event EventHandler<ReceivedDataEventArgs>? DataReceived;
    public event EventHandler<StateChangedEventArgs>? StateChanged;
    public event EventHandler<Exception>? ErrorOccurred;

    public bool IsRunning => _isRunning;

    public bool IsActive => _isRunning;

    /// <summary>ITransport：记录"默认发送目标"，SendAsync(byte[]) 使用它。</summary>
    public void SetRemote(string remoteIp, int remotePort)
        => _remote = new IPEndPoint(InputValidator.ParseIp(remoteIp, "远程IP"), remotePort);

    public Task SendAsync(byte[] data)
    {
        var remote = _remote
                     ?? throw new InvalidOperationException("尚未设置远程地址，无法发送数据");
        return SendAsync(data, remote.Address.ToString(), remote.Port);
    }

    public void Start(string localIp, int localPort, bool enableBroadcast = true)
    {
        if (_isRunning)
        {
            throw new InvalidOperationException("UDP 已在运行中");
        }

        var address = InputValidator.ParseIp(localIp, "本地IP");
        var client = new UdpClient(new IPEndPoint(address, localPort));
        client.EnableBroadcast = enableBroadcast;

        _udpClient = client;
        var cts = new CancellationTokenSource();
        _cts = cts;
        _isRunning = true;

        RaiseState(ConnectionState.Connected, $"UDP 已启动 {address}:{localPort}");
        _ = Task.Run(() => ReceiveLoopAsync(client, cts.Token));
    }

    private async Task ReceiveLoopAsync(UdpClient client, CancellationToken ct)
    {
        bool userCancel = false;
        string? errorMsg = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                if (result.Buffer.Length > 0)
                {
                    DataReceived?.Invoke(this, new ReceivedDataEventArgs(result.Buffer, result.RemoteEndPoint.ToString()));
                }
            }
        }
        catch (OperationCanceledException) { userCancel = true; }
        catch (ObjectDisposedException ex)
        {
            // 用户 Stop() 路径先 Cancel CTS，再 Dispose UdpClient。
            // 反射/异常关闭只关 Socket，CTS 没被 Cancel → 属于异常退出。
            if (ct.IsCancellationRequested) userCancel = true;
            else { ErrorOccurred?.Invoke(this, ex); errorMsg = "UdpClient 已被关闭"; }
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, ex);
            errorMsg = ex.Message;
        }
        finally
        {
            // 用户 Stop() 已自己发 Disconnected 状态，这里只收字段；
            // 异常/意外断连路径：统一标志位、清理资源、通知上层
            if (!userCancel)
            {
                _isRunning = false;
                _cts = null;
                _udpClient = null;
                RaiseState(ConnectionState.Error, errorMsg ?? "UDP 接收循环意外退出");
            }
        }
    }

    public async Task SendAsync(byte[] data, string remoteIp, int remotePort)
    {
        var client = _udpClient;
        if (client == null || !_isRunning)
        {
            throw new InvalidOperationException("UDP 尚未启动，无法发送数据");
        }

        var endPoint = new IPEndPoint(InputValidator.ParseIp(remoteIp, "远程IP"), remotePort);
        await client.SendAsync(data, data.Length, endPoint).ConfigureAwait(false);
    }

    public async Task SendBroadcastAsync(byte[] data, int remotePort)
    {
        var client = _udpClient;
        if (client == null || !_isRunning)
        {
            throw new InvalidOperationException("UDP 尚未启动，无法发送数据");
        }

        var endPoint = new IPEndPoint(IPAddress.Broadcast, remotePort);
        await client.SendAsync(data, data.Length, endPoint).ConfigureAwait(false);
    }

    public void Stop()
    {
        var wasRunning = _isRunning;
        _isRunning = false;

        // 会话化 CTS：先取消再释放，旧接收循环随之结束
        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { cts?.Dispose(); } catch { }

        try { _udpClient?.Dispose(); } catch { }
        _udpClient = null;

        if (wasRunning)
        {
            RaiseState(ConnectionState.Disconnected, "UDP 已停止");
        }
    }

    private void RaiseState(ConnectionState state, string message) =>
        StateChanged?.Invoke(this, new StateChangedEventArgs(state, message));

    public void Dispose() => Stop();
}
