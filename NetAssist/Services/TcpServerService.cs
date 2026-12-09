using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NetAssist.Models;

namespace NetAssist.Services;

/// <summary>
/// TCP 服务端。Start 为同步非阻塞调用（启动后立即返回），Stop 可随时停止，
/// 修复原先 "Accept 循环永不返回导致界面按钮锁死" 的问题。
/// </summary>
public sealed class TcpServerService : ITcpServerTransport
{
    private sealed class ClientSession
    {
        public TcpClient Client { get; init; } = null!;
        public string EndPoint { get; init; } = string.Empty;
    }

    private readonly ConcurrentDictionary<string, ClientSession> _clients = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private volatile bool _isListening;

    public event EventHandler<ReceivedDataEventArgs>? DataReceived;
    public event EventHandler<StateChangedEventArgs>? StateChanged;
    public event EventHandler<ClientInfo>? ClientConnected;
    public event EventHandler<string>? ClientDisconnected;
    public event EventHandler<Exception>? ErrorOccurred;

    public bool IsListening => _isListening;
    public int ClientCount => _clients.Count;

    public bool IsActive => _isListening;

    /// <summary>ITransport：服务端默认目标即"全部客户端"，等价于广播。</summary>
    public Task SendAsync(byte[] data) => BroadcastAsync(data);

    /// <summary>开始监听。端口被占用等情况会抛出异常，由调用方提示用户。</summary>
    public void Start(int port, IPAddress? bindAddress = null)
    {
        if (_isListening)
        {
            throw new InvalidOperationException("服务端已在监听中");
        }

        var address = bindAddress ?? IPAddress.Any;
        var listener = new TcpListener(address, port);

        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            try { listener.Stop(); } catch { }
            RaiseState(ConnectionState.Error, "监听失败");
            throw new IOException($"监听 {address}:{port} 失败：{ex.SocketErrorCode}（端口可能已被占用）", ex);
        }

        var cts = new CancellationTokenSource();
        _listener = listener;
        _cts = cts;
        _isListening = true;

        RaiseState(ConnectionState.Listening, $"正在监听 {address}:{port}");
        _ = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        bool userStop = false;
        string? errorMsg = null;

        try
        {
            while (!ct.IsCancellationRequested && _isListening)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    userStop = true;
                    break;
                }
                catch (ObjectDisposedException)
                {
                    // 可能是用户 Stop() 路径先 Cancel CTS 再 Stop Listener
                    // （此时两个事件同时发生），也可能是 Listener 被外部关闭
                    // （此时 CTS 没被 Cancel）。用 ct.IsCancellationRequested 区分。
                    if (ct.IsCancellationRequested) { userStop = true; break; }
                    errorMsg = "TcpListener 已被关闭";
                    break;
                }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested && _isListening)
                    {
                        ErrorOccurred?.Invoke(this, ex);
                    }
                    errorMsg = ex.Message;
                    break;
                }

                if (!_isListening)
                {
                    try { client.Close(); } catch { }
                    break;
                }

                var clientId = Guid.NewGuid().ToString("N")[..8];
                var endPoint = client.Client.RemoteEndPoint?.ToString() ?? "Unknown";
                client.NoDelay = true;
                _clients[clientId] = new ClientSession { Client = client, EndPoint = endPoint };

                ClientConnected?.Invoke(this, new ClientInfo
                {
                    Id = clientId,
                    RemoteEndPoint = endPoint,
                    IsConnected = true,
                    ConnectedTime = DateTime.Now
                });

                _ = Task.Run(() => HandleClientAsync(clientId, client, endPoint, ct));
            }
        }
        finally
        {
            // Stop() 用户主动停止路径：_isListening 已在外层置 false，
            // 且 Stop() 自己发 Disconnected 状态；这里只做幂等收尾。
            // 异常/意外退出路径：统一标志位、清理会话字段、通知上层。
            _isListening = false;
            if (!userStop)
            {
                _cts = null;
                try { listener.Stop(); } catch { }
                _listener = null;
                RaiseState(ConnectionState.Error, errorMsg ?? "Accept 监听循环意外退出");
            }
        }
    }

    private async Task HandleClientAsync(string clientId, TcpClient client, string endPoint, CancellationToken ct)
    {
        var buffer = new byte[8192];

        try
        {
            var stream = client.GetStream();
            while (!ct.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                var data = new byte[read];
                Buffer.BlockCopy(buffer, 0, data, 0, read);
                DataReceived?.Invoke(this, new ReceivedDataEventArgs(data, endPoint));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                ErrorOccurred?.Invoke(this, ex);
            }
        }
        finally
        {
            _clients.TryRemove(clientId, out _);
            try { client.Close(); } catch { }
            ClientDisconnected?.Invoke(this, clientId);
        }
    }

    /// <summary>发送给指定客户端。返回 false 表示该客户端已不存在。</summary>
    public async Task<bool> SendToClientAsync(string clientId, byte[] data)
    {
        if (!_clients.TryGetValue(clientId, out var session))
        {
            return false;
        }

        try
        {
            await session.Client.GetStream().WriteAsync(data, 0, data.Length).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, ex);
            return false;
        }
    }

    /// <summary>广播给所有已连接客户端，返回成功投递的客户端数量。</summary>
    public async Task<int> BroadcastAsync(byte[] data)
    {
        var delivered = 0;
        foreach (var kv in _clients)
        {
            try
            {
                await kv.Value.Client.GetStream().WriteAsync(data, 0, data.Length).ConfigureAwait(false);
                delivered++;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, ex);
            }
        }

        return delivered;
    }

    public void Stop()
    {
        var wasListening = _isListening;
        _isListening = false;

        // 会话化 CTS：先取消（触发所有阻塞读取退出）再释放，避免旧会话的 CTS 泄漏
        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { cts?.Dispose(); } catch { }

        try { _listener?.Stop(); } catch { }
        _listener = null;

        foreach (var kv in _clients)
        {
            try { kv.Value.Client.Close(); } catch { }
        }
        _clients.Clear();

        if (wasListening)
        {
            RaiseState(ConnectionState.Disconnected, "已停止监听");
        }
    }

    private void RaiseState(ConnectionState state, string message) =>
        StateChanged?.Invoke(this, new StateChangedEventArgs(state, message));

    public void Dispose() => Stop();
}
