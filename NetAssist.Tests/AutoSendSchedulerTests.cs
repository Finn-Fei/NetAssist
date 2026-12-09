using System;
using System.Collections.Generic;
using NetAssist.ViewModels;

namespace NetAssist.Tests;

/// <summary>自动发送调度器：验证启停、间隔钳制与"重启动只保留一个定时器"。</summary>
public class AutoSendSchedulerTests
{
    private sealed class FakeTicker : IDisposable
    {
        public Action? OnTick { get; init; }
        public bool Disposed { get; private set; }
        public TimeSpan Interval { get; init; }

        public void Fire()
        {
            // Stop 后定时器不再触发（与 DispatcherTimer.Stop 的真实语义一致）
            if (!Disposed)
            {
                OnTick?.Invoke();
            }
        }

        public void Dispose() => Disposed = true;
    }

    private static (AutoSendScheduler scheduler, List<FakeTicker> tickers) Create()
    {
        var tickers = new List<FakeTicker>();
        var scheduler = new AutoSendScheduler((interval, onTick) =>
        {
            var ticker = new FakeTicker { Interval = interval, OnTick = onTick };
            tickers.Add(ticker);
            return ticker;
        });
        return (scheduler, tickers);
    }

    [Fact]
    public void Tick仅在运行期间向上转发()
    {
        var (scheduler, tickers) = Create();
        var count = 0;
        scheduler.Tick += (_, _) => count++;

        scheduler.Start(100);
        tickers[0].Fire();
        Assert.Equal(1, count);

        scheduler.Stop();
        scheduler.Start(100);
        tickers[1].Fire();
        Assert.Equal(2, count);
    }

    [Fact]
    public void 停止后旧定时器被释放且不再转发()
    {
        var (scheduler, tickers) = Create();
        var count = 0;
        scheduler.Tick += (_, _) => count++;

        scheduler.Start(100);
        scheduler.Stop();

        Assert.True(tickers[0].Disposed);
        Assert.False(scheduler.IsRunning);
        tickers[0].Fire();
        Assert.Equal(0, count);
    }

    [Fact]
    public void 间隔越界会被钳制()
    {
        var (scheduler, _) = Create();

        scheduler.Start(1);
        Assert.Equal(AutoSendScheduler.MinIntervalMs, scheduler.IntervalMs);

        scheduler.Start(10_000_000);
        Assert.Equal(AutoSendScheduler.MaxIntervalMs, scheduler.IntervalMs);
    }

    [Fact]
    public void 热更新重启后只保留最新定时器()
    {
        var (scheduler, tickers) = Create();

        scheduler.Start(100);
        scheduler.Start(200);

        Assert.Equal(2, tickers.Count);
        Assert.True(tickers[0].Disposed);
        Assert.False(tickers[1].Disposed);
        Assert.Equal(TimeSpan.FromMilliseconds(200), tickers[1].Interval);
    }
}
