using System;
using Avalonia.Threading;

namespace NetAssist.ViewModels;

/// <summary>
/// UI 线程投递抽象。生产用 <see cref="AvaloniaUiDispatcher"/>；
/// 单元测试可注入同步实现，让 MainViewModel 在无 Avalonia 应用宿主的测试线程中运行。
/// </summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public void Post(Action action) => Dispatcher.UIThread.Post(action);
}
