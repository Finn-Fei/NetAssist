using System;
using System.Text;

namespace NetAssist.Utils;

/// <summary>
/// 有状态的流式解码器（UTF-8 / GBK 等多字节编码通用）。
/// TCP / 串口都是字节流，一次读取可能正好切断一个多字节字符；
/// 无状态解码会输出替换符 U+FFFD，有状态解码会把残缺字节保留到下一次输入。
/// 每个来源应各自持有一个实例。
/// </summary>
public sealed class StreamDecoder
{
    private readonly object _sync = new();
    private readonly Encoding _encoding;
    private Decoder _decoder;

    public StreamDecoder(Encoding? encoding = null)
    {
        _encoding = encoding ?? Encoding.UTF8;
        _decoder = _encoding.GetDecoder();
    }

    /// <summary>
    /// 解码一段字节，返回本次能完整还原的字符。
    /// 必须走 <see cref="Decoder.Convert"/>：它会真正消费字节并缓冲残缺尾部。
    /// </summary>
    public string Decode(byte[] data)
    {
        if (data == null || data.Length == 0)
        {
            return string.Empty;
        }

        lock (_sync)
        {
            var charBuffer = new char[_encoding.GetMaxCharCount(data.Length)];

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
            _decoder = _encoding.GetDecoder();
        }
    }
}
