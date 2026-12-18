using System.Runtime.CompilerServices;

namespace NetAssist.Tests;

/// <summary>
/// 测试程序集模块初始化：在任何测试代码与 NetAssist 静态成员初始化之前，
/// 把应用数据目录（日志、会话录制）重定向到临时目录，避免测试污染真实
/// ~/Library/Application Support/NetAssist。
/// </summary>
internal static class TestAppDataInitializer
{
    [ModuleInitializer]
    public static void Initialize()
    {
        var dir = Path.Combine(Path.GetTempPath(), "netassist-tests-appdata");
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("NETASSIST_APPDATA", dir);
    }
}
