using System;
using System.IO;

namespace NetAssist.Services;

/// <summary>应用数据目录（macOS 约定路径）。</summary>
public static class AppPaths
{
    /// <summary>
    /// 数据根目录。生产环境固定为 ~/Library/Application Support/NetAssist；
    /// 设置 NETASSIST_APPDATA 环境变量可整体重定向（供单元测试隔离，避免污染真实目录）。
    /// 每次读取都重新解析，保证测试 ModuleInitializer 在任何静态初始化前设置变量即可生效。
    /// </summary>
    public static string DataDirectory
    {
        get
        {
            var overrideDir = Environment.GetEnvironmentVariable("NETASSIST_APPDATA");
            return !string.IsNullOrWhiteSpace(overrideDir)
                ? overrideDir
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "NetAssist");
        }
    }

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    public static string ConfigFile => Path.Combine(DataDirectory, "config.json");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}
