using System.Net;
using System.Net.Sockets;
using NetAssist.Utils;
using Xunit;

namespace NetAssist.Tests;

public class TcpKeepAliveTests
{
    [Fact]
    public void Enable后套接字KeepAlive选项为开启()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, port);

            TcpKeepAlive.Enable(client.Client);

            var raw = client.Client.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive);
            Assert.NotNull(raw);
            Assert.NotEqual(0, System.Convert.ToInt32(raw));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Null套接字安全返回不抛异常()
    {
        TcpKeepAlive.Enable(null);
    }
}
