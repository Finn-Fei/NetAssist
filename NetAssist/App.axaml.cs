using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using NetAssist.Services;
using NetAssist.ViewModels;
using NetAssist.Views;

namespace NetAssist;

public partial class App : Application
{
    public override void Initialize()
    {
        // 防线三：UI 线程未处理异常。记日志后标记已处理并通知 ViewModel 显示错误条，
        // 避免调试工具被偶发异常直接打断，也避免异常被完全吞掉无反馈
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            LogService.Error("UI 线程未处理异常", e.Exception);
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                && desktop.MainWindow?.DataContext is MainViewModel vm)
            {
                vm.ShowError($"界面异常：{e.Exception.Message}");
            }
            e.Handled = true;
        };

        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 启动时按配置保留策略清理过期/超量日志（失败不影响启动）
            var startupConfig = new JsonConfigStore().Load();
            LogService.Cleanup(startupConfig.LogRetentionDays);

            // 组合根：所有依赖在此装配，ViewModel 不再自己 new 服务，也不再依赖具体实现之外的任何东西
            var viewModel = new MainViewModel(
                new TcpClientService(),
                new TcpServerService(),
                new UdpService(),
                new SerialPortService(),
                new JsonConfigStore(),
                new StorageDialogService());

            desktop.MainWindow = new MainWindow { DataContext = viewModel };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
