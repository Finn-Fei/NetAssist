namespace NetAssist.Models;

/// <summary>持久化配置（保存于 ~/Library/Application Support/NetAssist/config.json）。</summary>
public class AppConfig
{
    public int ProtocolIndex { get; set; }

    public string LocalIp { get; set; } = "0.0.0.0";
    public int LocalPort { get; set; } = 5000;

    public string RemoteIp { get; set; } = "127.0.0.1";
    public int RemotePort { get; set; } = 5000;

    public string SerialPortName { get; set; } = string.Empty;
    public int BaudRate { get; set; } = 9600;

    public bool HexDisplay { get; set; }
    public bool AutoNewline { get; set; } = true;
    public bool ShowTimestamp { get; set; }
    public int SendDataMode { get; set; }

    public int AutoSendInterval { get; set; } = 1000;
    public bool AppendNewlineOnSend { get; set; } = true;
}
