namespace NetAssist.Models;

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Listening,
    Error
}

public enum ProtocolType
{
    TcpClient = 0,
    TcpServer = 1,
    Udp = 2,
    Serial = 3
}

public enum DataMode
{
    Ascii,
    Hex
}
