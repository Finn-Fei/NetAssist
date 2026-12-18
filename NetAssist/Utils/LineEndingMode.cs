using System;

namespace NetAssist.Utils;

/// <summary>发送时追加的行尾类型。取代旧的 bool AppendNewlineOnSend（旧值 true 迁移为 LF）。</summary>
public enum LineEndingMode
{
    None = 0,
    Lf = 1,
    Cr = 2,
    CrLf = 3
}

public static class LineEndings
{
    public static byte[] GetBytes(LineEndingMode mode) => mode switch
    {
        LineEndingMode.Lf => new byte[] { 0x0A },
        LineEndingMode.Cr => new byte[] { 0x0D },
        LineEndingMode.CrLf => new byte[] { 0x0D, 0x0A },
        _ => Array.Empty<byte>()
    };

    public static string DisplayName(LineEndingMode mode) => mode switch
    {
        LineEndingMode.None => "无行尾",
        LineEndingMode.Lf => "LF (\\n)",
        LineEndingMode.Cr => "CR (\\r)",
        LineEndingMode.CrLf => "CRLF (\\r\\n)",
        _ => mode.ToString()
    };

    /// <summary>UI 下拉顺序。</summary>
    public static readonly LineEndingMode[] All =
    {
        LineEndingMode.None, LineEndingMode.Lf, LineEndingMode.Cr, LineEndingMode.CrLf
    };
}
