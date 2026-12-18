using System.Linq;
using NetAssist.Utils;
using Xunit;

namespace NetAssist.Tests;

public class SerialPortCatalogTests
{
    [Fact]
    public void 默认隐藏与cu成对的tty节点()
    {
        var names = new[]
        {
            "/dev/tty.Bluetooth-Incoming-Port",
            "/dev/cu.Bluetooth-Incoming-Port",
            "/dev/tty.usbserial-AB01",
            "/dev/cu.usbserial-AB01"
        };

        var result = SerialPortCatalog.Preferred(names, showAll: false);

        Assert.DoesNotContain("/dev/tty.Bluetooth-Incoming-Port", result);
        Assert.DoesNotContain("/dev/tty.usbserial-AB01", result);
        Assert.Contains("/dev/cu.Bluetooth-Incoming-Port", result);
        Assert.Contains("/dev/cu.usbserial-AB01", result);
    }

    [Fact]
    public void USB转串口关键词端口排在最前()
    {
        var names = new[] { "/dev/cu.Bluetooth-Incoming-Port", "/dev/cu.usbserial-1410", "/dev/cu.Powerbeats" };

        var result = SerialPortCatalog.Preferred(names, showAll: false);

        Assert.Equal("/dev/cu.usbserial-1410", result[0]);
    }

    [Fact]
    public void showAll为true时保留全部节点()
    {
        var names = new[] { "cu.a", "tty.a", "COM3" };

        var result = SerialPortCatalog.Preferred(names, showAll: true);

        Assert.Equal(3, result.Count);
        Assert.Contains("tty.a", result);
    }

    [Fact]
    public void Windows的COM口不受tty_cu配对逻辑影响()
    {
        var names = new[] { "COM3", "COM10", "COM1" };

        var result = SerialPortCatalog.Preferred(names, showAll: false);

        Assert.Equal(3, result.Count);
        // 无 USB 关键词命中时按序号字符串排序：COM1 < COM10 < COM3
        Assert.Equal(new[] { "COM1", "COM10", "COM3" }, result);
    }
}
