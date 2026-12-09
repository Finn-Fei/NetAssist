using System;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetAssist.Services;
using NetAssist.ViewModels;

namespace NetAssist.Views;

public partial class MainWindow : Window
{
    /// <summary>距底部多少像素内视为"在跟随最新数据"。</summary>
    private const double FollowThreshold = 32;

    private ListBox? _receiveList;
    private ScrollViewer? _receiveScroll;
    private MainViewModel? _attachedVm;

    /// <summary>
    /// 是否跟随尾部。不能用"当前位置离底部多远"来推断：内容一旦超过视口且首帧没滚成功，
    /// 该判据会永远为假，界面就卡在顶部再也下不来。改为显式状态，由滚动事件维护。
    /// </summary>
    private bool _followTail = true;

    /// <summary>本批次是否已排入滚动任务，避免批量 drain 时堆积成百上千个待执行 Action。</summary>
    private bool _scrollScheduled;

    /// <summary>本批次已做的二次校正次数（虚拟化 Extent 需渲染后才校正，最多补 3 次）。</summary>
    private int _scrollRetries;

    /// <summary>剩余诊断日志条数（仅用于首次验证自动滚底链路，稳定后可置 0）。</summary>
    private int _scrollDiagnosticsLeft = 5;

    public MainWindow()
    {
        InitializeComponent();

        _receiveList = this.FindControl<ListBox>("ReceiveList");
        if (_receiveList != null)
        {
            _receiveList.Loaded += OnReceiveListLoaded;
        }

        Attach(DataContext as MainViewModel);
        DataContextChanged += (_, _) => Attach(DataContext as MainViewModel);

        LogService.Info($"[UI] 接收列表绑定：list={(_receiveList != null)}, vm={(_attachedVm != null)}");
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnReceiveListLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_receiveScroll != null)
        {
            return;
        }

        _receiveScroll = _receiveList?.FindDescendantOfType<ScrollViewer>();
        if (_receiveScroll != null)
        {
            _receiveScroll.ScrollChanged += OnScrollChanged;
            LogService.Info($"[UI] 已找到接收区 ScrollViewer，extent={_receiveScroll.Extent.Height:0}, viewport={_receiveScroll.Viewport.Height:0}");
        }
        else
        {
            LogService.Warn("[UI] 未找到接收区 ScrollViewer，自动滚动将退化为 ScrollIntoView");
        }
    }

    /// <summary>
    /// 只有"纵向偏移真的变了"才算用户滚动，并据此更新是否跟随。
    /// 不能用 Extent 变化来推断：新数据到达时 Extent 必然增长而 Offset 仍为 0，
    /// 若把它当成用户上滚，跟随状态会在第一帧就被永久关掉（表现为永远停在顶部）。
    /// </summary>
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.OffsetDelta.Y) < 0.01)
        {
            return;
        }

        _followTail = IsNearBottom();
    }

    private void Attach(MainViewModel? vm)
    {
        if (ReferenceEquals(_attachedVm, vm))
        {
            return;
        }

        if (_attachedVm != null)
        {
            _attachedVm.ReceiveLines.CollectionChanged -= OnReceiveLinesChanged;
        }

        _attachedVm = vm;

        if (_attachedVm != null)
        {
            _attachedVm.ReceiveLines.CollectionChanged += OnReceiveLinesChanged;
        }
    }

    private void OnReceiveLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_attachedVm == null || _receiveList == null)
        {
            return;
        }

        // 暂停显示时不抢滚动位置：用户可能正在往回翻
        if (_attachedVm.IsRecvPaused)
        {
            return;
        }

        // 用户主动上滚查看历史时不再强行拽回
        if (!_followTail && _receiveScroll != null)
        {
            return;
        }

        _scrollRetries = 0;
        ScheduleScrollToLast();
    }

    private void ScheduleScrollToLast()
    {
        if (_scrollScheduled)
        {
            return;
        }

        _scrollScheduled = true;

        // 集合适变更这一刻布局还没跑完，此时读 Extent 是旧值、设 Offset 会被钳制。
        // Loaded 优先级在布局之后执行，能拿到本批次新增项测量后的尺寸。
        Dispatcher.UIThread.Post(
            () =>
            {
                _scrollScheduled = false;
                ScrollToLast();
            },
            DispatcherPriority.Loaded);
    }

    private void ScrollToLast()
    {
        var vm = _attachedVm;
        if (vm == null || vm.IsRecvPaused || !_followTail)
        {
            return;
        }

        var count = vm.ReceiveLines.Count;
        if (count == 0)
        {
            return;
        }

        _receiveScroll ??= _receiveList?.FindDescendantOfType<ScrollViewer>();
        if (_receiveScroll == null)
        {
            // 兜底：拿不到内部 ScrollViewer 时退回列表自带接口
            _receiveList?.ScrollIntoView(count - 1);
            return;
        }

        var extent = _receiveScroll.Extent.Height;
        var viewport = _receiveScroll.Viewport.Height;
        var target = Math.Max(0, extent - viewport);

        if (_scrollDiagnosticsLeft > 0)
        {
            _scrollDiagnosticsLeft--;
            LogService.Info($"[UI] 滚动 items={count} before={_receiveScroll.Offset.Y:0} viewport={viewport:0} extent={extent:0} target={target:0}");
        }

        // 直接设置偏移最可靠：ListBox.ScrollIntoView 在虚拟化面板上不保证生效。
        _receiveScroll.Offset = new Vector(_receiveScroll.Offset.X, target);

        var atBottom = _receiveScroll.Offset.Y + _receiveScroll.Viewport.Height
                       >= _receiveScroll.Extent.Height - 1;

        if (!atBottom && _scrollRetries < 3)
        {
            // 虚拟化面板的 Extent 是"已实现项 + 外推"的估算值，渲染后才校正。
            // ApplicationIdle 在所有渲染之后执行，此时 Extent 已是真实值，可再次对齐。
            _scrollRetries++;
            Dispatcher.UIThread.Post(ScrollToLast, DispatcherPriority.ApplicationIdle);
        }
    }

    private bool IsNearBottom()
    {
        if (_receiveScroll == null)
        {
            return true;
        }

        return _receiveScroll.Offset.Y + _receiveScroll.Viewport.Height
               >= _receiveScroll.Extent.Height - FollowThreshold;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_receiveList != null)
        {
            _receiveList.Loaded -= OnReceiveListLoaded;
        }

        if (_receiveScroll != null)
        {
            _receiveScroll.ScrollChanged -= OnScrollChanged;
        }

        Attach(null);

        if (DataContext is MainViewModel viewModel)
        {
            viewModel.Dispose();
        }

        base.OnClosing(e);
    }
}
