using System;
using System.IO;
using System.Text;

namespace NetAssist.Services;

/// <summary>轻量文件日志：写 ~/Library/Application Support/NetAssist/logs/app-yyyyMMdd.log。</summary>
public static class LogService
{
    private static readonly object Sync = new();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const long MaxFileBytes = 5 * 1024 * 1024;

    public static bool Enabled { get; set; } = true;

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warn(string message) => Write("WARN", message, null);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        if (!Enabled)
        {
            return;
        }

        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        if (ex != null)
        {
            line += $" | {ex.GetType().Name}: {ex.Message}";
        }

        lock (Sync)
        {
            try
            {
                AppPaths.EnsureCreated();
                var file = Path.Combine(AppPaths.LogDirectory, $"app-{DateTime.Now:yyyyMMdd}.log");
                if (File.Exists(file) && new FileInfo(file).Length > MaxFileBytes)
                {
                    // 简单滚动：超过 5MB 后重建当天文件
                    File.Move(file, file + ".1", true);
                }

                File.AppendAllText(file, line + Environment.NewLine, Utf8NoBom);
            }
            catch
            {
                // 日志失败不得影响业务
            }
        }
    }
}
