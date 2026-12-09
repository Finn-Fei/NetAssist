using System;

namespace NetAssist.Models;

public class ClientInfo
{
    public string Id { get; set; } = string.Empty;
    public string RemoteEndPoint { get; set; } = string.Empty;
    public bool IsConnected { get; set; }
    public DateTime ConnectedTime { get; set; } = DateTime.Now;
    public long BytesReceived { get; set; }
    public long BytesSent { get; set; }

    public string DisplayName => $"{RemoteEndPoint} ({ConnectedTime:HH:mm:ss})";

    public override string ToString() => DisplayName;
}

/// <summary>
/// 客户端列表中的"广播"选项。放进同一个下拉框，让用户能在"指定客户端"与
/// "全部客户端"之间显式切换，而不是靠"不选"这种隐式状态。
/// </summary>
public sealed class BroadcastClientInfo : ClientInfo
{
    public const string BroadcastId = "__broadcast__";

    public BroadcastClientInfo()
    {
        Id = BroadcastId;
        RemoteEndPoint = "全部客户端（广播）";
        IsConnected = true;
    }

    public override string ToString() => RemoteEndPoint;
}
