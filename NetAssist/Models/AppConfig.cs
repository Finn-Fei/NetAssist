using System.Collections.Generic;

namespace NetAssist.Models;

/// <summary>持久化配置（保存于 ~/Library/Application Support/NetAssist/config.json）。</summary>
public class AppConfig
{
    /// <summary>配置结构版本。0 = v1.3.1 及更早（无此字段），1 = v1.4.0 起（行尾/校验/编码/分帧等）。</summary>
    public int ConfigVersion { get; set; } = 1;

    public int ProtocolIndex { get; set; }

    public string LocalIp { get; set; } = "0.0.0.0";
    public int LocalPort { get; set; } = 5000;

    public string RemoteIp { get; set; } = "127.0.0.1";
    public int RemotePort { get; set; } = 5000;

    public string SerialPortName { get; set; } = string.Empty;
    public int BaudRate { get; set; } = 9600;

    // 串口帧格式：值与 System.IO.Ports 枚举 int 对应（Parity: None=0/Odd=1/Even=2/Mark=3/Space=4；
    // StopBits: One=1/Two=2/OnePointFive=3）
    public int Parity { get; set; }
    public int DataBits { get; set; } = 8;
    public int StopBits { get; set; } = 1;

    public bool HexDisplay { get; set; }
    public bool AutoNewline { get; set; } = true;
    public bool ShowTimestamp { get; set; }
    public int SendDataMode { get; set; }

    public int AutoSendInterval { get; set; } = 1000;

    /// <summary>行尾模式，对应 <see cref="NetAssist.Utils.LineEndingMode"/>：0 无 / 1 LF / 2 CR / 3 CRLF。</summary>
    public int LineEnding { get; set; } = 1;

    /// <summary>v1.3.1 旧字段，仅用于 ConfigVersion=0 时一次性迁移到 <see cref="LineEnding"/>。</summary>
    public bool AppendNewlineOnSend { get; set; } = true;

    /// <summary>发送校验，对应 <see cref="NetAssist.Utils.ChecksumKind"/>。</summary>
    public int ChecksumKind { get; set; }

    /// <summary>文本编解码名称：UTF-8 / GBK / ASCII。</summary>
    public string EncodingName { get; set; } = "UTF-8";

    /// <summary>接收区是否按分隔符切帧显示。</summary>
    public bool FrameSplitEnabled { get; set; }

    /// <summary>分帧分隔符的字面输入（支持 \r、\n、\t 转义）。</summary>
    public string FrameDelimiter { get; set; } = "\\n";

    /// <summary>Hex 显示是否按每行 16 字节换行。</summary>
    public bool HexWrap16 { get; set; }

    /// <summary>串口列表是否显示全部节点（含 tty/蓝牙等噪音）。</summary>
    public bool ShowAllSerialPorts { get; set; }

    /// <summary>发送历史（最新在前，最多保留 20 条）。</summary>
    public List<string> SendHistory { get; set; } = new();

    /// <summary>用户预设的常用指令。</summary>
    public List<PredefinedCommand> PredefinedCommands { get; set; } = new();

    /// <summary>日志保留天数，启动时清理更早的按天日志。</summary>
    public int LogRetentionDays { get; set; } = 14;
}
