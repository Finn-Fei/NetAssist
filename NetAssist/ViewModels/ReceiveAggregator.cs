using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using NetAssist.Utils;

namespace NetAssist.ViewModels;

/// <summary>接收格式化选项。UI 线程更新，接收线程读取（单个 bool 读写无撕裂，无需加锁）。</summary>
public sealed class ReceiveFormatOptions
{
    public bool ShowTimestamp { get; set; }
    public bool AutoNewline { get; set; } = true;
    public bool HexDisplay { get; set; }

    /// <summary>TCP 服务端 / UDP 场景下在行首标注数据来源地址。</summary>
    public bool ShowSource { get; set; }
}

/// <summary>
/// 接收聚合器：把多来源字节流格式化为可显示文本块。
/// 职责边界：
/// - <see cref="OnDataReceived"/> 可在任意线程调用（只做格式化 + 入缓冲，不碰 UI）；
/// - UTF-8 按来源维护有状态解码器，跨 TCP 分片不乱码；
/// - 待显示缓冲有字符上限，长时间运行内存不膨胀；
/// - <see cref="Drain"/> 只在 UI 线程调用，返回已按条目上限切好的文本块。
/// </summary>
public sealed class ReceiveAggregator
{
    public const int DefaultPendingCapChars = 512_000;
    public const int DefaultMaxItemChars = 8_192;

    private readonly ReceiveFormatOptions _options;
    private readonly int _pendingCapChars;
    private readonly int _maxItemChars;

    private readonly StringBuilder _pending = new();
    private readonly object _pendingLock = new();
    private readonly ConcurrentDictionary<string, Utf8StreamDecoder> _decoders = new();
    private long _bytesReceivedRaw;

    public ReceiveAggregator(
        ReceiveFormatOptions? options = null,
        int pendingCapChars = DefaultPendingCapChars,
        int maxItemChars = DefaultMaxItemChars)
    {
        _options = options ?? new ReceiveFormatOptions();
        _pendingCapChars = pendingCapChars;
        _maxItemChars = maxItemChars;
    }

    public ReceiveFormatOptions Options => _options;

    /// <summary>累计收到的原始字节数（线程安全读）。</summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceivedRaw);

    /// <summary>尚未被显示消费的字符数（线程安全读），用于"暂停但仍在接收"的提示。</summary>
    public int PendingChars
    {
        get
        {
            lock (_pendingLock)
            {
                return _pending.Length;
            }
        }
    }

    public void OnDataReceived(byte[] data, string source)
    {
        Interlocked.Add(ref _bytesReceivedRaw, data.Length);

        var text = Format(data, source ?? string.Empty);
        if (text.Length == 0)
        {
            return;
        }

        lock (_pendingLock)
        {
            _pending.Append(text);
            if (_pending.Length > _pendingCapChars)
            {
                // 超限时丢弃最旧内容，保留最新的 pendingCapChars 个字符
                _pending.Remove(0, _pending.Length - _pendingCapChars);
            }
        }
    }

    /// <summary>把待显示内容按条目上限切片追加到 <paramref name="sink"/>。仅 UI 线程调用。</summary>
    public void Drain(List<string> sink)
    {
        string? chunk = null;
        lock (_pendingLock)
        {
            if (_pending.Length > 0)
            {
                chunk = _pending.ToString();
                _pending.Clear();
            }
        }

        if (chunk == null)
        {
            return;
        }

        if (chunk.Length <= _maxItemChars)
        {
            sink.Add(chunk);
            return;
        }

        for (var offset = 0; offset < chunk.Length; offset += _maxItemChars)
        {
            sink.Add(chunk.Substring(offset, Math.Min(_maxItemChars, chunk.Length - offset)));
        }
    }

    /// <summary>丢弃有状态解码器的残留字节。断线/重连时必须调用，否则旧字节会污染新数据。</summary>
    public void ResetDecoders() => _decoders.Clear();

    /// <summary>清空接收管线：缓冲、解码状态与累计字节数。</summary>
    public void Reset()
    {
        ResetDecoders();
        lock (_pendingLock)
        {
            _pending.Clear();
        }

        Interlocked.Exchange(ref _bytesReceivedRaw, 0);
    }

    private string Format(byte[] data, string source)
    {
        var sb = new StringBuilder(64 + data.Length * 3);

        if (_options.ShowTimestamp)
        {
            sb.Append('[').Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append("] ");
        }

        if (_options.ShowSource && !string.IsNullOrEmpty(source))
        {
            sb.Append('[').Append(source).Append("] ");
        }

        sb.Append(_options.HexDisplay ? HexCodec.ToDisplay(data) : DecodeUtf8(data, source));

        if (_options.AutoNewline)
        {
            sb.Append(Environment.NewLine);
        }

        return sb.ToString();
    }

    private string DecodeUtf8(byte[] data, string source)
    {
        var key = string.IsNullOrEmpty(source) ? "_default" : source;
        var decoder = _decoders.GetOrAdd(key, _ => new Utf8StreamDecoder());

        try
        {
            return decoder.Decode(data);
        }
        catch
        {
            _decoders.TryRemove(key, out _);
            return Encoding.UTF8.GetString(data);
        }
    }
}
