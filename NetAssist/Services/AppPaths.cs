using System;
using System.IO;

namespace NetAssist.Services;

/// <summary>应用数据目录（macOS 约定路径）。</summary>
public static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library", "Application Support", "NetAssist");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    public static string ConfigFile => Path.Combine(DataDirectory, "config.json");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}
