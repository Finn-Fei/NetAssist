using System;
using System.Threading.Tasks;
using NetAssist.Models;

namespace NetAssist.Services;

/// <summary>
/// 传输层统一契约：四种协议（TCP 客户端 / TCP 服务端 / UDP / 串口）共享的事件、
/// 默认目标发送与停止语义。ViewModel 通过它消除"按协议重复分支"的代码。
/// </summary>
public interface ITransport : IDisposable
{
    /// <summary>当前是否处于活动会话（已连接 / 监听中 / 运行中 / 串口已打开）。</summary>
    bool IsActive { get; }

    event EventHandler<ReceivedDataEventArgs>? DataReceived;
    event EventHandler<StateChangedEventArgs>? StateChanged;
    event EventHandler<Exception>? ErrorOccurred;

    /// <summary>
    /// 发送到"默认目标"：TCP 客户端 → 服务器；TCP 服务端 → 广播全部客户端；
    /// UDP → 最近一次 SetRemote 指定的对端；串口 → 端口。
    /// </summary>
    Task SendAsync(byte[] data);

    /// <summary>停止当前会话。不释放对象本身，同一实例可再次启动。</summary>
    void Stop();
}

/// <summary>TCP 服务端额外提供"按客户端发送"与"广播并统计投递数"的能力。</summary>
public interface ITcpServerTransport : ITransport
{
    Task<bool> SendToClientAsync(string clientId, byte[] data);

    /// <summary>广播给所有客户端，返回成功投递数量。</summary>
    Task<int> BroadcastAsync(byte[] data);
}
