using System;

namespace NetAssist.Models;

/// <summary>连接状态变更事件参数，用于替代"解析中文文案"的脆弱做法。</summary>
public sealed class StateChangedEventArgs : EventArgs
{
    public StateChangedEventArgs(ConnectionState state, string message)
    {
        State = state;
        Message = message;
    }

    public ConnectionState State { get; }
    public string Message { get; }
}

/// <summary>接收到的数据，带来源标识（TCP 客户端为远端地址，服务端为客户端地址，UDP 为对端地址，串口为端口名）。</summary>
public sealed class ReceivedDataEventArgs : EventArgs
{
    public ReceivedDataEventArgs(byte[] data, string source)
    {
        Data = data;
        Source = source;
    }

    public byte[] Data { get; }
    public string Source { get; }
}
