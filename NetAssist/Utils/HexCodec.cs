using System;
using System.Text;

namespace NetAssist.Utils;

/// <summary>Hex 与字节数组之间的编解码，收发两处共用，便于单元测试。</summary>
public static class HexCodec
{
    /// <summary>把字节数组格式化为空格分隔的大写 Hex 文本。</summary>
    public static string ToDisplay(byte[] data) =>
        data.Length == 0 ? string.Empty : BitConverter.ToString(data).Replace("-", " ");

    /// <summary>按每行 <paramref name="bytesPerLine"/> 字节格式化；小于等于 0 时整个数组一行（旧行为）。</summary>
    public static string ToDisplay(byte[] data, int bytesPerLine)
    {
        if (bytesPerLine <= 0)
        {
            return ToDisplay(data);
        }

        if (data.Length == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(data.Length * 3);
        for (var i = 0; i < data.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(i % bytesPerLine == 0 ? '\n' : ' ');
            }

            sb.Append(data[i].ToString("X2"));
        }

        return sb.ToString();
    }

    /// <summary>
    /// 解析 Hex 文本。允许空格、制表、换行、'-'、':'、',' 作为分隔符。
    /// 位数不足或字符非法时返回 false，并通过 error 给出可读原因。
    /// </summary>
    public static bool TryParse(string? input, out byte[] bytes, out string error)
    {
        bytes = Array.Empty<byte>();
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Hex 内容为空";
            return false;
        }

        var cleaned = new StringBuilder(input.Length);
        foreach (var c in input)
        {
            if (c is ' ' or '\t' or '\r' or '\n' or '-' or ':' or ',')
            {
                continue;
            }

            if (!IsHexDigit(c))
            {
                error = $"包含非法字符 '{c}'，只允许 0-9 / A-F 及空格等分隔符";
                return false;
            }

            cleaned.Append(char.ToUpperInvariant(c));
        }

        if (cleaned.Length == 0)
        {
            error = "Hex 内容为空";
            return false;
        }

        if (cleaned.Length % 2 != 0)
        {
            error = $"Hex 位数必须为偶数（当前 {cleaned.Length} 位）";
            return false;
        }

        bytes = new byte[cleaned.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            var pair = cleaned.ToString(i * 2, 2);
            bytes[i] = Convert.ToByte(pair, 16);
        }

        return true;
    }

    private static bool IsHexDigit(char c) =>
        c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
}
