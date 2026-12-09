using System;
using Avalonia.Threading;

namespace NetAssist.ViewModels;

/// <summary>
/// 自动发送调度器：把"间隔钳制 / 启停 / 间隔热更新"从 ViewModel 中拆出。
/// 定时器通过工厂注入，单元测试可注入假定时器，不依赖 Avalonia Dispatcher。
/// </summary>
public sealed class AutoSendScheduler : IDisposable
{
    public const int MinIntervalMs = 10;
    public const int MaxIntervalMs = 600_000;

    private readonly Func<TimeSpan, Action, IDisposable> _createTicker;
    private IDisposable? _ticker;

    public AutoSendScheduler(Func<TimeSpan, Action, IDisposable>? createTicker = null)
        => _createTicker = createTicker ?? DispatcherTicker.Create;

    public event EventHandler? Tick;

    public bool IsRunning => _ticker != null;

    public int IntervalMs { get; private set; } = 1000;

    /// <summary>启动或重启。间隔越界会被钳制到 [10ms, 600s]。</summary>
    public void Start(int intervalMs)
    {
        IntervalMs = Math.Clamp(intervalMs, MinIntervalMs, MaxIntervalMs);
        Stop();
        _ticker = _createTicker(TimeSpan.FromMilliseconds(IntervalMs), OnTick);
    }

    public void Stop()
    {
        _ticker?.Dispose();
        _ticker = null;
    }

    public void Dispose() => Stop();

    private void OnTick() => Tick?.Invoke(this, EventArgs.Empty);

    /// <summary>默认定时器：Avalonia DispatcherTimer（必须在 UI 线程创建）。</summary>
    private static class DispatcherTicker
    {
        public static IDisposable Create(TimeSpan interval, Action onTick)
        {
            var timer = new DispatcherTimer { Interval = interval };
            timer.Tick += (_, _) => onTick();
            timer.Start();
            return new Subscription(timer);
        }

        private sealed class Subscription : IDisposable
        {
            private readonly DispatcherTimer _timer;

            public Subscription(DispatcherTimer timer) => _timer = timer;

            public void Dispose() => _timer.Stop();
        }
    }
}
