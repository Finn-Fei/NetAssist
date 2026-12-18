using System;
using System.IO;
using System.Linq;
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

    /// <summary>
    /// 启动时清理日志：删除超过 <paramref name="retentionDays"/> 天的 app-*.log*，
    /// 再按总容量 <paramref name="maxTotalBytes"/> 从最旧文件开始淘汰（当天文件保留）。
    /// </summary>
    public static void Cleanup(int retentionDays = 14, long? maxTotalBytes = null)
    {
        lock (Sync)
        {
            try
            {
                AppPaths.EnsureCreated();
                var dir = AppPaths.LogDirectory;
                if (!Directory.Exists(dir))
                {
                    return;
                }

                var capacity = maxTotalBytes ?? 50L * 1024 * 1024;
                var cutoff = DateTime.Now.AddDays(-Math.Max(1, retentionDays));
                var todayPrefix = $"app-{DateTime.Now:yyyyMMdd}";

                foreach (var file in Directory.GetFiles(dir, "app-*.log*"))
                {
                    try
                    {
                        if (File.GetLastWriteTime(file) < cutoff)
                        {
                            File.Delete(file);
                        }
                    }
                    catch { /* 单个文件清理失败不影响其余 */ }
                }

                var ordered = Directory.GetFiles(dir, "app-*.log*")
                    .Select(p => new FileInfo(p))
                    .OrderBy(f => f.LastWriteTime)
                    .ToList();
                var total = ordered.Sum(f => f.Length);

                foreach (var file in ordered)
                {
                    if (total <= capacity)
                    {
                        break;
                    }

                    if (file.Name.StartsWith(todayPrefix, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    total -= file.Length;
                    try { file.Delete(); } catch { }
                }
            }
            catch
            {
                // 清理失败不得影响启动
            }
        }
    }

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
