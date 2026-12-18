using System;
using System.Linq;

namespace NetAssist.Utils;

/// <summary>发送前可自动追加的校验类型。</summary>
public enum ChecksumKind
{
    None = 0,
    Sum8 = 1,
    Xor8 = 2,
    Crc8 = 3,
    Crc16Modbus = 4,
    Crc16Ccitt = 5
}

/// <summary>
/// 校验/CRC 纯函数，收发两侧与单元测试共用。
/// 字节序约定：CRC16-Modbus 低字节在前（RTU 惯例），CRC16-CCITT(FALSE) 高字节在前。
/// </summary>
public static class ChecksumUtils
{
    public static string DisplayName(ChecksumKind kind) => kind switch
    {
        ChecksumKind.None => "无校验",
        ChecksumKind.Sum8 => "和校验 SUM8",
        ChecksumKind.Xor8 => "异或校验 BCC",
        ChecksumKind.Crc8 => "CRC-8 (0x07)",
        ChecksumKind.Crc16Modbus => "CRC16-Modbus",
        ChecksumKind.Crc16Ccitt => "CRC16-CCITT",
        _ => kind.ToString()
    };

    public static readonly ChecksumKind[] All =
    {
        ChecksumKind.None,
        ChecksumKind.Sum8,
        ChecksumKind.Xor8,
        ChecksumKind.Crc8,
        ChecksumKind.Crc16Modbus,
        ChecksumKind.Crc16Ccitt
    };

    /// <summary>计算校验值。8 位算法放在返回值低 8 位。</summary>
    public static ushort Compute(ChecksumKind kind, byte[] data) => kind switch
    {
        ChecksumKind.Sum8 => Sum8(data),
        ChecksumKind.Xor8 => Xor8(data),
        ChecksumKind.Crc8 => Crc8(data),
        ChecksumKind.Crc16Modbus => Crc16Modbus(data),
        ChecksumKind.Crc16Ccitt => Crc16CcittFalse(data),
        _ => 0
    };

    /// <summary>返回应追加到帧尾的校验字节（已按各算法惯例排好字节序）。</summary>
    public static byte[] ComputeBytes(ChecksumKind kind, byte[] data)
    {
        switch (kind)
        {
            case ChecksumKind.None:
                return Array.Empty<byte>();
            case ChecksumKind.Crc16Modbus:
            {
                var crc = Crc16Modbus(data);
                return new[] { (byte)(crc & 0xFF), (byte)(crc >> 8) }; // 低字节在前
            }
            case ChecksumKind.Crc16Ccitt:
            {
                var crc = Crc16CcittFalse(data);
                return new[] { (byte)(crc >> 8), (byte)(crc & 0xFF) }; // 高字节在前
            }
            default:
                return new[] { (byte)(Compute(kind, data) & 0xFF) };
        }
    }

    /// <summary>返回 data + 校验字节的完整帧；<see cref="ChecksumKind.None"/> 时原样返回。</summary>
    public static byte[] Append(ChecksumKind kind, byte[] data)
    {
        var tail = ComputeBytes(kind, data);
        if (tail.Length == 0)
        {
            return data;
        }

        return data.Concat(tail).ToArray();
    }

    /// <summary>算术和取低 8 位。</summary>
    public static ushort Sum8(byte[] data)
    {
        var sum = 0;
        foreach (var b in data)
        {
            sum = (sum + b) & 0xFF;
        }

        return (ushort)sum;
    }

    /// <summary>逐字节异或（BCC/LRC 的常见简化形式）。</summary>
    public static ushort Xor8(byte[] data)
    {
        byte x = 0;
        foreach (var b in data)
        {
            x ^= b;
        }

        return x;
    }

    /// <summary>CRC-8：多项式 0x07，初值 0x00，不反射。</summary>
    public static ushort Crc8(byte[] data)
    {
        byte crc = 0x00;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
            }
        }

        return crc;
    }

    /// <summary>CRC-16/Modbus：多项式 0x8005 反射为 0xA001，初值 0xFFFF。</summary>
    public static ushort Crc16Modbus(byte[] data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
        }

        return crc;
    }

    /// <summary>CRC-16/CCITT-FALSE：多项式 0x1021，初值 0xFFFF，不反射。</summary>
    public static ushort Crc16CcittFalse(byte[] data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
        }

        return crc;
    }
}
