using System;
using System.Collections.Generic;

namespace NetAssist.Utils;

/// <summary>
/// 有状态文本分帧器：按分隔符（如 \n、\r\n）把跨数据包到达的文本流切成完整帧。
/// 分隔符可能被 TCP 分片拆到两次接收中，因此内部保留少量残余字符串。
/// 每个来源各自持有一个实例。
/// </summary>
public sealed class FrameSplitter
{
    /// <summary>残余上限：对端长期不发分隔符时避免内存无限增长，超限直接吐出为一帧。</summary>
    public const int MaxCarryChars = 65_536;

    private readonly string _delimiter;
    private string _carry = string.Empty;

    public FrameSplitter(string? delimiter)
    {
        _delimiter = Unescape(delimiter ?? string.Empty);
    }

    /// <summary>空分隔符表示不分帧，调用方应直接走整块输出。</summary>
    public bool Enabled => _delimiter.Length > 0;

    /// <summary>把 UI 输入的字面转义（\r、\n、\t）还原为真实字符。</summary>
    public static string Unescape(string input) =>
        input.Replace("\\r", "\r").Replace("\\n", "\n").Replace("\\t", "\t");

    /// <summary>喂入一段已解码文本，返回本次形成的 0..n 个完整帧（不含分隔符）。</summary>
    public IEnumerable<string> Push(string text)
    {
        if (!Enabled)
        {
            if (text.Length > 0)
            {
                yield return text;
            }

            yield break;
        }

        var whole = _carry + text;
        var frames = new List<string>();

        int index;
        while ((index = whole.IndexOf(_delimiter, StringComparison.Ordinal)) >= 0)
        {
            frames.Add(whole.Substring(0, index));
            whole = whole.Substring(index + _delimiter.Length);
        }

        if (whole.Length > MaxCarryChars)
        {
            frames.Add(whole);
            whole = string.Empty;
        }

        _carry = whole;

        foreach (var frame in frames)
        {
            yield return frame;
        }
    }

    /// <summary>只读查看尚未遇到分隔符的残余文本（用于"保存"导出未完成帧），不清空状态。</summary>
    public string PeekCarry() => _carry;

    public void Reset() => _carry = string.Empty;
}
