using System.Text;
using NetAssist.Utils;
using Xunit;

namespace NetAssist.Tests;

/// <summary>校验算法用公认标准向量冻结正确性，防止"看起来像 CRC 其实多项式/初值错了"。</summary>
public class ChecksumUtilsTests
{
    private static readonly byte[] Ascii123456789 = Encoding.ASCII.GetBytes("123456789");

    [Fact]
    public void CRC16_Modbus_标准向量为0x4B37且低字节在前()
    {
        Assert.Equal((ushort)0x4B37, ChecksumUtils.Crc16Modbus(Ascii123456789));

        var bytes = ChecksumUtils.ComputeBytes(ChecksumKind.Crc16Modbus, Ascii123456789);
        Assert.Equal(new byte[] { 0x37, 0x4B }, bytes);
    }

    [Fact]
    public void CRC16_CcittFalse_标准向量为0x29B1且高字节在前()
    {
        Assert.Equal((ushort)0x29B1, ChecksumUtils.Crc16CcittFalse(Ascii123456789));

        var bytes = ChecksumUtils.ComputeBytes(ChecksumKind.Crc16Ccitt, Ascii123456789);
        Assert.Equal(new byte[] { 0x29, 0xB1 }, bytes);
    }

    [Fact]
    public void CRC8_标准向量为0xF4()
    {
        Assert.Equal((ushort)0xF4, ChecksumUtils.Crc8(Ascii123456789));
        Assert.Equal(new byte[] { 0xF4 }, ChecksumUtils.ComputeBytes(ChecksumKind.Crc8, Ascii123456789));
    }

    [Fact]
    public void 和校验与异或校验向量正确()
    {
        Assert.Equal((ushort)0xDD, ChecksumUtils.Sum8(Ascii123456789));
        Assert.Equal((ushort)0x31, ChecksumUtils.Xor8(Ascii123456789));
    }

    [Fact]
    public void Append_无校验时原样返回()
    {
        var data = new byte[] { 0x01, 0x02 };
        Assert.Same(data, ChecksumUtils.Append(ChecksumKind.None, data));
    }

    [Fact]
    public void Append_Modbus时在帧尾追加两个CRC字节()
    {
        var data = new byte[] { 0x01, 0x03 };
        var frame = ChecksumUtils.Append(ChecksumKind.Crc16Modbus, data);

        Assert.Equal(4, frame.Length);
        Assert.Equal(0x01, frame[0]);
        Assert.Equal(0x03, frame[1]);
        Assert.Equal(ChecksumUtils.ComputeBytes(ChecksumKind.Crc16Modbus, data), frame[2..]);
    }

    [Fact]
    public void 空数组所有校验均为确定值不抛异常()
    {
        Assert.Equal((ushort)0xFFFF, ChecksumUtils.Crc16Modbus(System.Array.Empty<byte>()));
        Assert.Equal((ushort)0xFFFF, ChecksumUtils.Crc16CcittFalse(System.Array.Empty<byte>()));
        Assert.Equal((ushort)0x00, ChecksumUtils.Crc8(System.Array.Empty<byte>()));
    }
}
