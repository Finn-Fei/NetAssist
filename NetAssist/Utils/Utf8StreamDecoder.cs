using System;
using System.Text;

namespace NetAssist.Utils;

/// <summary>
/// 有状态的 UTF-8 流式解码器。
/// TCP / 串口都是字节流，一次读取可能正好切断一个多字节字符（中文、emoji）。
/// 无状态解码会输出替换符 U+FFFD，有状态解码会把残缺字节保留到下一次输入。
/// 每个连接（或每个来源）应各自持有一个实例。
/// </summary>
public sealed class Utf8StreamDecoder
{
    private readonly object _sync = new();
    private Decoder _decoder = Encoding.UTF8.GetDecoder();

    /// <summary>
    /// 解码一段字节，返回本次能完整还原的字符。
    /// 返回空字符串表示当前字节全部是某个多字节字符的前半部分，已缓存在解码器内部。
    /// 注意：必须走 <see cref="Decoder.Convert"/>，它会真正消费字节并缓冲残缺尾部；
    /// 只用 GetCharCount 判断后提前返回会丢掉这些字节。
    /// </summary>
    public string Decode(byte[] data)
    {
        if (data == null || data.Length == 0)
        {
            return string.Empty;
        }

        lock (_sync)
        {
            // UTF-8 下一个字节最多产出 1 个 char（4 字节字符产出 2 char），长度 + 4 足够
            var charBuffer = new char[data.Length + 4];

            _decoder.Convert(
                data, 0, data.Length,
                charBuffer, 0, charBuffer.Length,
                flush: false,
                out _,
                out var charsUsed,
                out _);

            return charsUsed == 0 ? string.Empty : new string(charBuffer, 0, charsUsed);
        }
    }

    /// <summary>刷新并丢弃内部残留状态（连接重建时调用）。</summary>
    public void Reset()
    {
        lock (_sync)
        {
            _decoder = Encoding.UTF8.GetDecoder();
        }
    }
}
