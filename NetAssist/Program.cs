using System;
using System.Threading.Tasks;
using Avalonia;
using NetAssist.Services;

namespace NetAssist;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // 防线一：进程级未处理异常（包括非 UI 线程）
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogService.Error("AppDomain 未处理异常", e.ExceptionObject as Exception);

        // 防线二：被丢弃的 Task 异常，避免静默消失
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogService.Error("未观察的任务异常", e.Exception);
            e.SetObserved();
        };

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
