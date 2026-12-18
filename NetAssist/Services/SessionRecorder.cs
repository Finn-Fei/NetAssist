using System;
using System.IO;
using System.Text;
using NetAssist.Utils;

namespace NetAssist.Services;

/// <summary>
/// 会话录制：把 RX/TX 原始字节持续追加到带时间戳的文本日志，
/// 用于长会话取证（接收区的 800 条裁剪与"保存当前视图"都不能替代完整留痕）。
/// 写入线程安全；一条记录占一行，HEX 与转义后的文本同时保留。
/// </summary>
public sealed class SessionRecorder : IDisposable
{
    private readonly object _gate = new();
    private readonly string _directory;
    private StreamWriter? _writer;

    public SessionRecorder(string? directory = null)
    {
        _directory = directory ?? Path.Combine(AppPaths.DataDirectory, "sessions");
    }

    public bool IsRecording { get; private set; }

    public string? CurrentFile { get; private set; }

    /// <summary>开始录制，返回录制文件完整路径。重复调用时复用当前文件。</summary>
    public string Start()
    {
        lock (_gate)
        {
            if (IsRecording && _writer != null)
            {
                return CurrentFile!;
            }

            Directory.CreateDirectory(_directory);
            // 带毫秒：同一秒内停止后立即重新开始录制也不会因同名 + append:false 覆盖上一段
            var file = Path.Combine(_directory, $"session-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
            _writer = new StreamWriter(file, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
            CurrentFile = file;
            IsRecording = true;
            _writer.WriteLine($"# NetAssist 会话录制开始 {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
            return file;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!IsRecording)
            {
                return;
            }

            try
            {
                _writer?.WriteLine($"# 会话录制结束 {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
                _writer?.Dispose();
            }
            finally
            {
                _writer = null;
                IsRecording = false;
            }
        }
    }

    public void RecordReceived(byte[] data, string source, string? encodingName = null) =>
        WriteRecord("RX", string.IsNullOrEmpty(source) ? "-" : source, data, encodingName);

    public void RecordSent(byte[] data) =>
        WriteRecord("TX", "-", data, null);

    private void WriteRecord(string direction, string source, byte[] data, string? encodingName)
    {
        lock (_gate)
        {
            if (_writer is null || !IsRecording)
            {
                return;
            }

            var hex = HexCodec.ToDisplay(data);
            var text = Escape(TryDecode(data, encodingName));
            var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
            _writer.WriteLine($"{timestamp} {direction} {source} HEX=[{hex}] TEXT={text}");
        }
    }

    private static string TryDecode(byte[] data, string? encodingName)
    {
        try
        {
            var encoding = string.IsNullOrWhiteSpace(encodingName)
                ? Encoding.UTF8
                : Encoding.GetEncoding(encodingName);
            return encoding.GetString(data);
        }
        catch
        {
            return Encoding.UTF8.GetString(data);
        }
    }

    /// <summary>把换行/反斜杠转义为字面量，保证一条录制记录严格占一行。</summary>
    private static string Escape(string text) =>
        text.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n");

    public void Dispose() => Stop();
}
