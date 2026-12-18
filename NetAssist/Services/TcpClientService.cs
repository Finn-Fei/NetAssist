using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NetAssist.Models;
using NetAssist.Utils;

namespace NetAssist.Services;

/// <summary>
/// TCP 客户端。每次连接分配一个"代次"，读取循环只上报属于自己代次的状态，
/// 避免旧连接的收尾逻辑把新连接误报为断开。
/// </summary>
public sealed class TcpClientService : ITransport
{
    private readonly object _sync = new();

    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _cts;
    private string _remoteDescription = string.Empty;
    private volatile bool _isConnected;

    /// <summary>串行化发送：自动发送与手动发送可能并发，避免同一 stream 上帧交错。</summary>
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>会话代次。Connect / Disconnect 都会自增，用于判定"我是否已被取代"。</summary>
    private int _generation;

    public event EventHandler<ReceivedDataEventArgs>? DataReceived;
    public event EventHandler<StateChangedEventArgs>? StateChanged;
    public event EventHandler<Exception>? ErrorOccurred;

    public bool IsConnected => _isConnected;

    public bool IsActive => _isConnected;

    /// <summary>ITransport：TCP 客户端语义下"停止"即断开连接。</summary>
    public void Stop() => Disconnect();

    /// <summary>建立连接。成功返回后 IsConnected 为 true；失败抛出异常由调用方提示。</summary>
    public async Task ConnectAsync(string ip, int port, int timeoutMs = 5000)
    {
        // 先自增代次再关闭旧连接：旧读取循环由此判定自己已过期，不会误报断开
        var generation = Interlocked.Increment(ref _generation);

        CloseCurrent();
        RaiseState(ConnectionState.Connecting, $"正在连接 {ip}:{port} ...");

        var client = new TcpClient { NoDelay = true };

        try
        {
            using var timeoutCts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(ip, port, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            client.Dispose();
            RaiseStateIfCurrent(generation, ConnectionState.Error, "连接失败");
            throw new TimeoutException($"连接 {ip}:{port} 超时（{timeoutMs} ms）");
        }
        catch (Exception ex)
        {
            client.Dispose();
            RaiseStateIfCurrent(generation, ConnectionState.Error, "连接失败");
            throw new IOException($"连接 {ip}:{port} 失败：{ex.Message}", ex);
        }

        // 连接已建立：开启 KeepAlive，设备断电/拔线/Wi-Fi 漫游造成的半开连接约 1 分钟内可被接收循环发现
        TcpKeepAlive.Enable(client.Client);

        NetworkStream stream;
        try
        {
            stream = client.GetStream();
        }
        catch (Exception ex)
        {
            client.Dispose();
            RaiseStateIfCurrent(generation, ConnectionState.Error, "连接失败");
            throw new IOException($"获取数据流失败：{ex.Message}", ex);
        }

        // 连接期间用户可能已点断开或切换了协议，此时本次连接必须作废
        if (generation != Volatile.Read(ref _generation))
        {
            try { stream.Dispose(); } catch { }
            try { client.Dispose(); } catch { }
            throw new OperationCanceledException("连接已被取消");
        }

        var cts = new CancellationTokenSource();
        lock (_sync)
        {
            _client = client;
            _stream = stream;
            _cts = cts;
            _remoteDescription = $"{ip}:{port}";
            // 同一锁内复核代次 + 置位 _isConnected，避免 Disconnect 在锁释放后、置位前插入：
            // 之前竞态路径会导致"Disconnected 后又发 Connected"的幽灵状态
            if (generation != Volatile.Read(ref _generation))
            {
                _client = null; _stream = null; _cts = null;
                try { stream.Dispose(); } catch { }
                try { client.Dispose(); } catch { }
                try { cts.Dispose(); } catch { }
                throw new OperationCanceledException("连接已被取消");
            }
            _isConnected = true;
        }

        RaiseState(ConnectionState.Connected, $"已连接 {ip}:{port}");
        _ = Task.Run(() => ReceiveLoopAsync(stream, cts, generation, _remoteDescription));
    }

    private async Task ReceiveLoopAsync(NetworkStream stream, CancellationTokenSource cts, int generation, string remoteDescription)
    {
        var buffer = new byte[8192];
        var reason = "远端已关闭连接";

        try
        {
            while (!cts.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                var data = new byte[read];
                Buffer.BlockCopy(buffer, 0, data, 0, read);
                // 使用调用方传入的快照（ConnectAsync 里的 ip:port 局部变量），
                // 不再读可变字段，避免快速重连时旧循环把数据标成新连接来源
                DataReceived?.Invoke(this, new ReceivedDataEventArgs(data, remoteDescription));
            }
        }
        catch (OperationCanceledException)
        {
            reason = "本地已断开";
        }
        catch (ObjectDisposedException)
        {
            reason = "本地已断开";
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, ex);
            reason = $"接收异常：{ex.Message}";
        }
        finally
        {
            // CTS 由读取循环负责释放，保证与读取彻底结束后才回收
            try { cts.Dispose(); } catch { }

            // 只有"当前代次"的循环才允许上报断开，避免旧连接误伤新连接
            if (generation == Volatile.Read(ref _generation))
            {
                _isConnected = false;
                RaiseState(ConnectionState.Disconnected, reason);
            }
        }
    }

    public async Task SendAsync(byte[] data)
    {
        NetworkStream? stream;
        lock (_sync)
        {
            stream = _stream;
        }

        if (stream == null || !_isConnected)
        {
            throw new InvalidOperationException("尚未连接，无法发送数据");
        }

        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 单次写 5s 超时：对端接收窗口为 0（僵死）时不让发送路径无限挂起
            using var writeCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await stream.WriteAsync(data.AsMemory(), writeCts.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public void Disconnect()
    {
        // 自增代次：让正在进行的连接与读取循环失效
        Interlocked.Increment(ref _generation);

        bool wasConnected;
        lock (_sync)
        {
            wasConnected = _isConnected;
            _isConnected = false;
        }
        // CloseCurrent 内部持同一锁清字段，无冲突
        CloseCurrent();

        // RaiseState 在锁外，避免死锁：StateChanged 里可能有人再调 Service
        if (wasConnected)
        {
            RaiseState(ConnectionState.Disconnected, "已断开");
        }
    }

    private void CloseCurrent()
    {
        TcpClient? client;
        NetworkStream? stream;
        CancellationTokenSource? cts;

        lock (_sync)
        {
            client = _client;
            stream = _stream;
            cts = _cts;
            _client = null;
            _stream = null;
            _cts = null;
        }

        // 这里只取消，不释放：释放交给读取循环的 finally，避免与 ReadAsync 竞态
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }

        try { stream?.Dispose(); } catch { }
        try { client?.Dispose(); } catch { }
    }

    private void RaiseStateIfCurrent(int generation, ConnectionState state, string message)
    {
        if (generation == Volatile.Read(ref _generation))
        {
            RaiseState(state, message);
        }
    }

    private void RaiseState(ConnectionState state, string message) =>
        StateChanged?.Invoke(this, new StateChangedEventArgs(state, message));

    public void Dispose()
    {
        Interlocked.Increment(ref _generation);
        _isConnected = false;
        CloseCurrent();
    }
}
