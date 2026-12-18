using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using NetAssist.Utils;

namespace NetAssist.ViewModels;

/// <summary>接收格式化选项。UI 线程更新，接收线程读取（单个字段读写无撕裂，复杂选项切换时由 VM 重置解码状态）。</summary>
public sealed class ReceiveFormatOptions
{
    public bool ShowTimestamp { get; set; }
    public bool AutoNewline { get; set; } = true;
    public bool HexDisplay { get; set; }

    /// <summary>TCP 服务端 / UDP 场景下在行首标注数据来源地址。</summary>
    public bool ShowSource { get; set; }

    /// <summary>文本分帧分隔符的字面输入（支持 \r、\n、\t 转义）；空字符串表示不分帧。</summary>
    public string FrameDelimiter { get; set; } = string.Empty;

    /// <summary>Hex 显示时每行的字节数；0 表示每个数据包一行（旧行为），常用 16。</summary>
    public int HexBytesPerLine { get; set; }
}

/// <summary>
/// 接收聚合器：把多来源字节流格式化为可显示文本块。
/// 职责边界：
/// - <see cref="OnDataReceived"/> 可在任意线程调用（只做格式化 + 入缓冲，不碰 UI）；
/// - 按来源维护有状态解码器（UTF-8/GBK）与分帧器，跨 TCP 分片不乱码、不拆帧；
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
    private readonly ConcurrentDictionary<string, SourceState> _sources = new();
    private Encoding _encoding;
    private long _bytesReceivedRaw;

    public ReceiveAggregator(
        ReceiveFormatOptions? options = null,
        int pendingCapChars = DefaultPendingCapChars,
        int maxItemChars = DefaultMaxItemChars,
        Encoding? encoding = null)
    {
        _options = options ?? new ReceiveFormatOptions();
        _pendingCapChars = pendingCapChars;
        _maxItemChars = maxItemChars;
        _encoding = encoding ?? Encoding.UTF8;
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

    /// <summary>切换文本解码编码（如 UTF-8 → GBK），同时清空各来源的残留解码/分帧状态。</summary>
    public void ChangeEncoding(Encoding encoding)
    {
        _encoding = encoding ?? Encoding.UTF8;
        _sources.Clear();
    }

    public void OnDataReceived(byte[] data, string source)
    {
        Interlocked.Add(ref _bytesReceivedRaw, data.Length);

        var blocks = FormatBlocks(data, source ?? string.Empty);
        if (blocks.Count == 0)
        {
            return;
        }

        lock (_pendingLock)
        {
            foreach (var block in blocks)
            {
                _pending.Append(block);
            }

            if (_pending.Length > _pendingCapChars)
            {
                // 超限时丢弃最旧内容，保留最新的 pendingCapChars 个字符
                _pending.Remove(0, _pending.Length - _pendingCapChars);
            }
        }
    }

    /// <summary>
    /// 不清空任何状态地预览待导出内容：已格式化但尚未 flush 的缓冲，
    /// 加上各来源分帧器中"尚未遇到分隔符的半帧"残余（这部分从未进入显示缓冲，
    /// 不补会让按分隔符分帧的会话在保存时丢失最后一段未完成数据）。
    /// </summary>
    public string SnapshotPending()
    {
        lock (_pendingLock)
        {
            var sb = new StringBuilder(_pending.ToString());
            foreach (var state in _sources.Values)
            {
                var carry = state.Splitter.PeekCarry();
                if (carry.Length > 0)
                {
                    sb.Append(carry);
                }
            }

            return sb.ToString();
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

    /// <summary>丢弃有状态解码器/分帧器的残留状态。断线/重连或显示选项切换时调用。</summary>
    public void ResetDecoders() => _sources.Clear();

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

    private List<string> FormatBlocks(byte[] data, string source)
    {
        var prefix = BuildPrefix(source);
        var blocks = new List<string>();

        if (_options.HexDisplay)
        {
            var body = HexCodec.ToDisplay(data, _options.HexBytesPerLine);
            var block = prefix + body + (_options.AutoNewline ? Environment.NewLine : string.Empty);
            if (block.Length > 0)
            {
                blocks.Add(block);
            }

            return blocks;
        }

        var state = GetSourceState(source);
        var text = state.Decoder.Decode(data);

        foreach (var frame in state.Splitter.Push(text))
        {
            var block = prefix + frame + (_options.AutoNewline ? Environment.NewLine : string.Empty);
            if (block.Length > 0)
            {
                blocks.Add(block);
            }
        }

        // 不分帧且本次解码为空（如多字节字符的前半段）时，保持旧行为：
        // 开启自动换行时输出一个仅含前缀/换行的块；前缀也为空则不产生条目。
        if (blocks.Count == 0 && !state.Splitter.Enabled && text.Length == 0)
        {
            var block = prefix + (_options.AutoNewline ? Environment.NewLine : string.Empty);
            if (block.Length > 0)
            {
                blocks.Add(block);
            }
        }

        return blocks;
    }

    private string BuildPrefix(string source)
    {
        var hasTimestamp = _options.ShowTimestamp;
        var hasSource = _options.ShowSource && !string.IsNullOrEmpty(source);
        if (!hasTimestamp && !hasSource)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        if (hasTimestamp)
        {
            sb.Append('[').Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append("] ");
        }

        if (hasSource)
        {
            sb.Append('[').Append(source).Append("] ");
        }

        return sb.ToString();
    }

    private SourceState GetSourceState(string source)
    {
        var key = string.IsNullOrEmpty(source) ? "_default" : source;
        var delimiter = _options.FrameDelimiter ?? string.Empty;

        // 分隔符发生变化时重建该来源的分帧状态（残余的未完成文本随旧状态丢弃，属于用户主动切换的预期行为）
        return _sources.AddOrUpdate(
            key,
            _ => new SourceState(_encoding, delimiter),
            (_, existing) => existing.Delimiter == delimiter
                ? existing
                : new SourceState(_encoding, delimiter));
    }

    private sealed class SourceState
    {
        public StreamDecoder Decoder { get; }
        public FrameSplitter Splitter { get; }
        public string Delimiter { get; }

        public SourceState(Encoding encoding, string delimiter)
        {
            Delimiter = delimiter;
            Decoder = new StreamDecoder(encoding);
            Splitter = new FrameSplitter(delimiter);
        }
    }
}
