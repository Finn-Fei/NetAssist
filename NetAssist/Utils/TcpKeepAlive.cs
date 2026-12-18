using System.Net.Sockets;

namespace NetAssist.Utils;

/// <summary>
/// 为 TCP socket 开启 KeepAlive 并调优探测参数，让断电/拔线/Wi-Fi 漫游造成的
/// 半开连接在约 1 分钟内被接收循环感知（而不是依赖操作系统默认的 2 小时）。
/// 平台不支持某个细粒度选项时静默回退到系统默认，不影响正常连接。
/// </summary>
public static class TcpKeepAlive
{
    public static void Enable(Socket? socket, int idleSeconds = 30, int intervalSeconds = 10, int retryCount = 3)
    {
        if (socket is null)
        {
            return;
        }

        TrySet(socket, SocketOptionLevel.Socket, SocketOptionName.KeepAlive, 1);
        TrySet(socket, SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, idleSeconds);
        TrySet(socket, SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, intervalSeconds);
        TrySet(socket, SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, retryCount);
    }

    private static void TrySet(Socket socket, SocketOptionLevel level, SocketOptionName name, int value)
    {
        try
        {
            socket.SetSocketOption(level, name, value);
        }
        catch (SocketException)
        {
            // 该平台/协议栈不支持此选项：保持已设置的部分即可。
        }
        catch (System.PlatformNotSupportedException)
        {
        }
    }
}
