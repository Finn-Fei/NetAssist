using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NetAssist.Models;
using NetAssist.Utils;

namespace NetAssist.Services;

/// <summary>
/// TCP 服务端。Start 为同步非阻塞调用（启动后立即返回），Stop 可随时停止，
/// 修复原先 "Accept 循环永不返回导致界面按钮锁死" 的问题。
/// </summary>
public sealed class TcpServerService : ITcpServerTransport
{
    private sealed class ClientSession
    {
        private readonly SemaphoreSlim _writeGate = new(1, 1);

        public TcpClient Client { get; init; } = null!;
        public string EndPoint { get; init; } = string.Empty;

        /// <summary>串行化写并加 5 秒超时，避免慢客户端阻塞广播。</summary>
        public async Task SendAsync(byte[] data)
        {
            await _writeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Client.GetStream().WriteAsync(data, cts.Token).ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }
        }
    }

    private readonly ConcurrentDictionary<string, ClientSession> _clients = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private volatile bool _isListening;

    /// <summary>监听代次：每次 Start/Stop 自增，旧 Accept 循环收尾时不得覆盖新一代状态。</summary>
    private int _epoch;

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
        var epoch = Interlocked.Increment(ref _epoch);
        _listener = listener;
        _cts = cts;
        _isListening = true;

        RaiseState(ConnectionState.Listening, $"正在监听 {address}:{port}");
        _ = Task.Run(() => AcceptLoopAsync(listener, cts, epoch));
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationTokenSource cts, int epoch)
    {
        var ct = cts.Token;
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
                TcpKeepAlive.Enable(client.Client);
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
            // 快速 Stop→Start 时，旧循环的 finally 可能晚于新一代 Start 执行。
            // 代次已过期就完全不碰共享状态（_isListening/_listener/_cts 归新一代或 Stop 管理），
            // 否则会出现"重启成功后 IsActive 又被旧循环写成 false"的竞态。
            if (epoch == Volatile.Read(ref _epoch))
            {
                // Stop() 用户主动停止路径：_isListening 已在外层置 false，
                // 且 Stop() 自己完成 CTS/Listener/会话清理并发送 Disconnected；这里不重复收尾。
                // 异常/意外退出路径：accept 循环已死，但已接入客户端的读循环仍存活，
                // 必须主动取消并关闭全部会话，否则会留下可继续收数据/可被广播的"幽灵会话"。
                _isListening = false;
                if (!userStop)
                {
                    try { cts.Cancel(); } catch (ObjectDisposedException) { }
                    CloseAndClearClients();
                    _cts = null;
                    try { listener.Stop(); } catch { }
                    _listener = null;
                    RaiseState(ConnectionState.Error, errorMsg ?? "Accept 监听循环意外退出");
                }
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
            await session.SendAsync(data).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, ex);
            RemoveDeadClient(clientId, session);
            return false;
        }
    }

    /// <summary>并行广播给所有已连接客户端，单个慢/失败客户端不阻塞其他人；返回成功投递数。</summary>
    public async Task<int> BroadcastAsync(byte[] data)
    {
        var sessions = _clients.ToArray();
        var results = await Task.WhenAll(sessions.Select(async kv =>
        {
            try
            {
                await kv.Value.SendAsync(data).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(this, ex);
                RemoveDeadClient(kv.Key, kv.Value);
                return false;
            }
        })).ConfigureAwait(false);

        return results.Count(ok => ok);
    }

    /// <summary>写失败/超时通常意味着连接已死：从会话表剔除、关闭句柄并通知 UI 移除。幂等。</summary>
    private void RemoveDeadClient(string clientId, ClientSession session)
    {
        if (_clients.TryRemove(clientId, out _))
        {
            try { session.Client.Close(); } catch { }
            ClientDisconnected?.Invoke(this, clientId);
        }
    }

    private void CloseAndClearClients()
    {
        foreach (var kv in _clients)
        {
            try { kv.Value.Client.Close(); } catch { }
        }

        _clients.Clear();
    }

    public void Stop()
    {
        var wasListening = _isListening;
        _isListening = false;

        // 让正在退出的旧 Accept 循环识别自己已被取代，其 finally 不再回写状态
        Interlocked.Increment(ref _epoch);

        // 会话化 CTS：先取消（触发所有阻塞读取退出）再释放，避免旧会话的 CTS 泄漏
        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { cts?.Dispose(); } catch { }

        try { _listener?.Stop(); } catch { }
        _listener = null;

        CloseAndClearClients();

        if (wasListening)
        {
            RaiseState(ConnectionState.Disconnected, "已停止监听");
        }
    }

    private void RaiseState(ConnectionState state, string message) =>
        StateChanged?.Invoke(this, new StateChangedEventArgs(state, message));

    public void Dispose() => Stop();
}
