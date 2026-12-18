using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetAssist.Models;
using NetAssist.Services;
using NetAssist.Utils;

namespace NetAssist.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    // ── 接收显示 ────────────────────────────────────────────────────
    // 后台线程：ReceiveAggregator 格式化 + 入缓冲；UI 线程每 60ms 取一批落入虚拟化列表。
    private const int RecvFlushIntervalMs = 60;
    private const int MaxReceiveItems = 800;
    private const int TrimBatch = 200;
    private const int MaxHistoryItems = 20;

    private readonly TcpClientService _tcpClient;
    private readonly TcpServerService _tcpServer;
    private readonly UdpService _udpService;
    private readonly SerialPortService _serialPort;
    private readonly ITransport[] _transports;

    private readonly IConfigStore _configStore;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _ui;
    private readonly Func<TimeSpan, Action, IDisposable> _flushTickerFactory;
    private readonly IDisposable? _flushTicker;
    private readonly SessionRecorder _recorder = new();

    private readonly ReceiveFormatOptions _recvOptions = new();
    private readonly ReceiveAggregator _recv;
    private readonly List<string> _drainBuffer = new();

    private readonly AutoSendScheduler _autoSend = new();
    private bool _autoSendInFlight;

    private BroadcastClientInfo? _broadcastTarget;
    private long _bytesSentRaw;
    private bool _hasTrimmed;
    private bool _initialized;
    private bool _disposed;

    // 速率采样
    private long _lastRateSampleTicks;
    private long _lastRxForRate;
    private long _lastTxForRate;
    private double _rxBpsEma;
    private double _txBpsEma;

    static MainViewModel()
    {
        // 单元测试不经过 Program.Main，这里再注册一次传统代码页提供程序，保证 GBK 可用。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    #region 可绑定属性

    [ObservableProperty]
    private int _selectedProtocolIndex;

    [ObservableProperty]
    private string _localIp = "0.0.0.0";

    [ObservableProperty]
    private string _localPort = "5000";

    [ObservableProperty]
    private string _remoteIp = "127.0.0.1";

    [ObservableProperty]
    private string _remotePort = "5000";

    [ObservableProperty]
    private string _serialPortName = string.Empty;

    [ObservableProperty]
    private int _baudRate = 9600;

    [ObservableProperty]
    private int _selectedParityIndex;

    [ObservableProperty]
    private int _selectedDataBitsIndex = 3; // DataBitOptions = {5,6,7,8}

    [ObservableProperty]
    private int _selectedStopBitsIndex;

    [ObservableProperty]
    private bool _showAllSerialPorts;

    [ObservableProperty]
    private ConnectionState _connectionState = ConnectionState.Disconnected;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = "就绪";

    [ObservableProperty]
    private string _lastError = string.Empty;

    [ObservableProperty]
    private string _sendData = string.Empty;

    [ObservableProperty]
    private long _bytesReceived;

    [ObservableProperty]
    private long _bytesSent;

    [ObservableProperty]
    private long _rxBytesPerSecond;

    [ObservableProperty]
    private long _txBytesPerSecond;

    [ObservableProperty]
    private int _connectedClientCount;

    [ObservableProperty]
    private bool _hexDisplay;

    [ObservableProperty]
    private bool _autoNewline = true;

    [ObservableProperty]
    private bool _showTimestamp;

    [ObservableProperty]
    private bool _isRecvPaused;

    [ObservableProperty]
    private DataMode _sendDataMode = DataMode.Ascii;

    [ObservableProperty]
    private int _selectedLineEndingIndex = 1; // 默认 LF

    [ObservableProperty]
    private int _selectedChecksumIndex;

    [ObservableProperty]
    private int _selectedEncodingIndex;

    [ObservableProperty]
    private bool _frameSplitEnabled;

    [ObservableProperty]
    private string _frameDelimiter = "\\n";

    [ObservableProperty]
    private bool _hexWrap16;

    [ObservableProperty]
    private bool _isRecording;

    [ObservableProperty]
    private string _recordingPath = string.Empty;

    [ObservableProperty]
    private bool _autoSendEnabled;

    [ObservableProperty]
    private int _autoSendInterval = 1000;

    [ObservableProperty]
    private ClientInfo? _selectedClient;

    [ObservableProperty]
    private string? _selectedHistoryItem;

    [ObservableProperty]
    private string _newCommandName = string.Empty;

    [ObservableProperty]
    private string _newCommandContent = string.Empty;

    [ObservableProperty]
    private PredefinedCommand? _selectedPredefinedCommand;

    #endregion

    #region 派生属性与选项集合

    public ProtocolType SelectedProtocol => (ProtocolType)SelectedProtocolIndex;

    public bool IsTcpClient => SelectedProtocol == ProtocolType.TcpClient;
    public bool IsTcpServer => SelectedProtocol == ProtocolType.TcpServer;
    public bool IsUdp => SelectedProtocol == ProtocolType.Udp;
    public bool IsSerial => SelectedProtocol == ProtocolType.Serial;

    public bool IsLocalEndpointVisible => IsTcpServer || IsUdp;
    public bool IsRemoteEndpointVisible => IsTcpClient || IsUdp;

    /// <summary>连接按钮文案：连接中必须给出明确反馈，否则用户等 5 秒会以为没点上。</summary>
    public string ConnectButtonText => IsBusy ? "连接中…" : (IsConnected ? "断开" : "连接");

    public bool HasError => !string.IsNullOrEmpty(LastError);

    /// <summary>录制按钮文案随状态切换，避免在 XAML 里写布尔转换器。</summary>
    public string RecordingButtonText => IsRecording ? "停止录制" : "开始录制";

    public bool IsAsciiSendMode
    {
        get => SendDataMode == DataMode.Ascii;
        set
        {
            if (value)
            {
                SendDataMode = DataMode.Ascii;
            }
        }
    }

    public bool IsHexSendMode
    {
        get => SendDataMode == DataMode.Hex;
        set
        {
            if (value)
            {
                SendDataMode = DataMode.Hex;
            }
        }
    }

    public IReadOnlyList<string> LineEndingOptions { get; } =
        LineEndings.All.Select(LineEndings.DisplayName).ToArray();

    public IReadOnlyList<string> ChecksumOptions { get; } =
        ChecksumUtils.All.Select(ChecksumUtils.DisplayName).ToArray();

    public IReadOnlyList<string> EncodingOptions { get; } = new[] { "UTF-8", "GBK", "ASCII" };

    public IReadOnlyList<string> ParityOptions { get; } =
        new[] { "无校验 None", "奇 Odd", "偶 Even", "Mark", "Space" };

    public int[] DataBitOptions { get; } = { 5, 6, 7, 8 };

    /// <summary>下拉顺序与实际 <see cref="System.IO.Ports.StopBits"/> 值的映射：1 / 1.5 / 2。</summary>
    public System.IO.Ports.StopBits[] StopBitValues { get; } =
    {
        System.IO.Ports.StopBits.One,
        System.IO.Ports.StopBits.OnePointFive,
        System.IO.Ports.StopBits.Two
    };

    public string[] StopBitOptions { get; } = { "1", "1.5", "2" };

    private LineEndingMode CurrentLineEnding =>
        LineEndings.All[Math.Clamp(SelectedLineEndingIndex, 0, LineEndings.All.Length - 1)];

    private ChecksumKind CurrentChecksum =>
        ChecksumUtils.All[Math.Clamp(SelectedChecksumIndex, 0, ChecksumUtils.All.Length - 1)];

    private Encoding CurrentEncoding => SelectedEncodingIndex switch
    {
        1 => Encoding.GetEncoding("GBK"),
        2 => Encoding.ASCII,
        _ => Encoding.UTF8
    };

    private System.IO.Ports.Parity CurrentParity =>
        (System.IO.Ports.Parity)Math.Clamp(SelectedParityIndex, 0, ParityOptions.Count - 1);

    private int CurrentDataBits =>
        DataBitOptions[Math.Clamp(SelectedDataBitsIndex, 0, DataBitOptions.Length - 1)];

    private System.IO.Ports.StopBits CurrentStopBits =>
        StopBitValues[Math.Clamp(SelectedStopBitsIndex, 0, StopBitValues.Length - 1)];

    #endregion

    /// <summary>接收区数据源。每条是一个已格式化的文本块，交给虚拟化列表渲染。</summary>
    public ObservableCollection<string> ReceiveLines { get; } = new();

    public ObservableCollection<ClientInfo> Clients { get; } = new();
    public ObservableCollection<string> AvailableSerialPorts { get; } = new();
    public ObservableCollection<int> BaudRates { get; } = new() { 1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200, 230400 };

    public ObservableCollection<string> ProtocolOptions { get; } = new()
    {
        "TCP 客户端",
        "TCP 服务端",
        "UDP",
        "串口"
    };

    /// <summary>发送历史（最新在前，最多 20 条）。</summary>
    public ObservableCollection<string> SendHistory { get; } = new();

    /// <summary>用户预设指令，随配置持久化。</summary>
    public ObservableCollection<PredefinedCommand> PredefinedCommands { get; } = new();

    /// <summary>
    /// 版本号取自程序集元数据（即 csproj 的 Version），不在 XAML 或代码里手写常量，
    /// 改版本只需改 csproj 一处。
    /// </summary>
    public string AppVersion { get; } = ReadAppVersion();

    private static string ReadAppVersion()
    {
        var assembly = typeof(MainViewModel).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            return $"v{informational.Split('+')[0]}";
        }

        var version = assembly.GetName().Version;
        return version is null ? "v0.0.0" : $"v{version.Major}.{version.Minor}.{version.Build}";
    }

    public MainViewModel(
        TcpClientService tcpClient,
        TcpServerService tcpServer,
        UdpService udpService,
        SerialPortService serialPort,
        IConfigStore configStore,
        IDialogService dialogs,
        IUiDispatcher? uiDispatcher = null,
        Func<TimeSpan, Action, IDisposable>? flushTickerFactory = null)
    {
        _tcpClient = tcpClient;
        _tcpServer = tcpServer;
        _udpService = udpService;
        _serialPort = serialPort;
        _transports = new ITransport[] { _tcpClient, _tcpServer, _udpService, _serialPort };

        _configStore = configStore;
        _dialogs = dialogs;
        _ui = uiDispatcher ?? new AvaloniaUiDispatcher();
        _flushTickerFactory = flushTickerFactory ?? CreateDefaultFlushTicker;

        var config = _configStore.Load();
        _recv = new ReceiveAggregator(_recvOptions, encoding: ResolveEncoding(config.EncodingName));

        SetupEventHandlers();

        _flushTicker = _flushTickerFactory(
            TimeSpan.FromMilliseconds(RecvFlushIntervalMs),
            () => OnRecvFlushTick(this, EventArgs.Empty));

        _autoSend.Tick += OnAutoSendTick;

        _lastRateSampleTicks = DateTime.UtcNow.Ticks;

        ApplyConfig(config);
        ReloadSerialPorts(silent: true);

        _initialized = true;
        LogService.Info("应用启动");
    }

    private static Encoding ResolveEncoding(string? name)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return Encoding.UTF8;
            }

            return Encoding.GetEncoding(name);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    private static IDisposable CreateDefaultFlushTicker(TimeSpan interval, Action onTick)
    {
        var timer = new DispatcherTimer { Interval = interval };
        timer.Tick += (_, _) => onTick();
        timer.Start();
        return new DispatcherTimerSubscription(timer);
    }

    private sealed class DispatcherTimerSubscription : IDisposable
    {
        private readonly DispatcherTimer _timer;

        public DispatcherTimerSubscription(DispatcherTimer timer) => _timer = timer;

        public void Dispose() => _timer.Stop();
    }

    private void SetupEventHandlers()
    {
        _tcpClient.DataReceived += OnDataReceived;
        _tcpClient.StateChanged += OnStateChanged;
        _tcpClient.ErrorOccurred += OnErrorOccurred;

        _tcpServer.DataReceived += OnDataReceived;
        _tcpServer.StateChanged += OnStateChanged;
        _tcpServer.ErrorOccurred += OnErrorOccurred;
        _tcpServer.ClientConnected += OnClientConnected;
        _tcpServer.ClientDisconnected += OnClientDisconnected;

        _udpService.DataReceived += OnDataReceived;
        _udpService.StateChanged += OnStateChanged;
        _udpService.ErrorOccurred += OnErrorOccurred;

        _serialPort.DataReceived += OnDataReceived;
        _serialPort.StateChanged += OnStateChanged;
        _serialPort.ErrorOccurred += OnErrorOccurred;
    }

    #region 连接命令

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (IsConnected)
        {
            DisconnectCore();
            return;
        }

        var protocolAtStart = SelectedProtocol;
        IsBusy = true;

        try
        {
            switch (SelectedProtocol)
            {
                case ProtocolType.TcpClient:
                {
                    var ip = (RemoteIp ?? string.Empty).Trim();
                    InputValidator.ParseIp(ip, "远程IP");
                    var port = InputValidator.ParsePort(RemotePort, "远程端口");
                    await _tcpClient.ConnectAsync(ip, port);
                    break;
                }

                case ProtocolType.TcpServer:
                {
                    var bind = InputValidator.ParseIp(LocalIp, "本地IP");
                    var port = InputValidator.ParsePort(LocalPort, "本地端口");
                    _tcpServer.Start(port, bind);
                    break;
                }

                case ProtocolType.Udp:
                {
                    var bind = InputValidator.ParseIp(LocalIp, "本地IP");
                    var port = InputValidator.ParsePort(LocalPort, "本地端口");
                    _udpService.Start(bind.ToString(), port);
                    break;
                }

                case ProtocolType.Serial:
                {
                    if (string.IsNullOrWhiteSpace(SerialPortName))
                    {
                        throw new ArgumentException("请先选择串口");
                    }

                    await _serialPort.OpenAsync(
                        SerialPortName,
                        BaudRate,
                        CurrentParity,
                        CurrentDataBits,
                        CurrentStopBits);
                    break;
                }
            }

            SaveConfig();
        }
        catch (Exception ex)
        {
            LogService.Error("连接失败", ex);

            // 连接过程中协议可能已被切换：此时错误属于旧协议，不能覆盖新协议界面的状态条
            if (SelectedProtocol == protocolAtStart)
            {
                StatusText = $"连接失败：{ex.Message}";
                LastError = $"连接失败：{ex.Message}";
                ConnectionState = ConnectionState.Error;
            }
        }
        finally
        {
            IsBusy = false;
        }

        // 连接过程中协议被切换：刚建立的连接立刻作废，避免"幽灵连接"残留
        if (SelectedProtocol != protocolAtStart)
        {
            DisconnectCore("协议已切换，原连接已断开");
        }
    }

    #endregion

    #region 发送管线

    [RelayCommand]
    private async Task SendDataAsync()
    {
        if (!IsConnected)
        {
            StatusText = "未连接，无法发送";
            return;
        }

        var raw = SendData ?? string.Empty;
        var isHexMode = SendDataMode == DataMode.Hex;

        // Hex 是精确二进制模式：行尾下拉在 UI 上同步禁用，此处再强制 None 兜底，
        // 避免默认 LF 静默给每一帧追加 0x0A 污染协议。需要 CRLF 时直接写进 Hex 内容。
        var lineEnding = isHexMode ? LineEndingMode.None : CurrentLineEnding;

        byte[] body;
        if (isHexMode)
        {
            if (!HexCodec.TryParse(raw, out body, out var error))
            {
                StatusText = $"发送失败：{error}";
                LogService.Warn($"Hex 解析失败：{error}");
                return;
            }
        }
        else
        {
            body = CurrentEncoding.GetBytes(raw);
        }

        // 文本模式允许"空正文 + 非空行尾"（例如只发一个 CRLF 心跳）；两者都空才拦截。
        // Hex 模式行尾恒为 None，空正文直接拦截。
        if (body.Length == 0 && lineEnding == LineEndingMode.None)
        {
            StatusText = "发送内容为空";
            return;
        }

        // 组帧顺序：正文 → 校验（只覆盖正文）→ 行尾（仅文本模式）
        var frame = ChecksumUtils.Append(CurrentChecksum, body);
        var endingBytes = LineEndings.GetBytes(lineEnding);
        if (endingBytes.Length > 0)
        {
            frame = frame.Concat(endingBytes).ToArray();
        }

        try
        {
            await SendFrameViaCurrentTransportAsync(frame);

            Interlocked.Add(ref _bytesSentRaw, frame.Length);
            BytesSent = Interlocked.Read(ref _bytesSentRaw);

            PushHistory(raw);

            if (_recorder.IsRecording)
            {
                _recorder.RecordSent(frame);
            }

            StatusText = $"已发送 {frame.Length} 字节";
        }
        catch (Exception ex)
        {
            StatusText = $"发送失败：{ex.Message}";
            LogService.Error("发送失败", ex);
        }
    }

    private async Task SendFrameViaCurrentTransportAsync(byte[] data)
    {
        switch (SelectedProtocol)
        {
            case ProtocolType.TcpClient:
                await _tcpClient.SendAsync(data);
                break;

            case ProtocolType.TcpServer:
                if (SelectedClient == null || SelectedClient.Id == BroadcastClientInfo.BroadcastId)
                {
                    var count = await _tcpServer.BroadcastAsync(data);
                    if (count == 0)
                    {
                        throw new InvalidOperationException("当前没有已连接的客户端");
                    }
                }
                else
                {
                    var delivered = await _tcpServer.SendToClientAsync(SelectedClient.Id, data);
                    if (!delivered)
                    {
                        throw new InvalidOperationException("目标客户端已断开");
                    }
                }

                break;

            case ProtocolType.Udp:
                _udpService.SetRemote(RemoteIp, InputValidator.ParsePort(RemotePort, "远程端口"));
                await _udpService.SendAsync(data);
                break;

            case ProtocolType.Serial:
                await _serialPort.SendAsync(data);
                break;
        }
    }

    private void PushHistory(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        SendHistory.Remove(raw);
        SendHistory.Insert(0, raw);
        while (SendHistory.Count > MaxHistoryItems)
        {
            SendHistory.RemoveAt(SendHistory.Count - 1);
        }

        SaveConfig();
    }

    [RelayCommand]
    private void ClearSendData() => SendData = string.Empty;

    [RelayCommand]
    private void AddPredefinedCommand()
    {
        var content = NewCommandContent ?? string.Empty;
        if (string.IsNullOrWhiteSpace(content))
        {
            StatusText = "预设指令内容不能为空";
            return;
        }

        var name = (NewCommandName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            var oneLine = content.Replace('\r', ' ').Replace('\n', ' ').Trim();
            name = oneLine.Length <= 12 ? oneLine : oneLine[..12] + "…";
        }

        PredefinedCommands.Add(new PredefinedCommand { Name = name, Content = content });
        NewCommandName = string.Empty;
        NewCommandContent = string.Empty;
        SaveConfig();
        StatusText = "已添加预设指令";
    }

    [RelayCommand]
    private void DeletePredefinedCommand(PredefinedCommand? command)
    {
        if (command != null && PredefinedCommands.Remove(command))
        {
            SaveConfig();
        }
    }

    [RelayCommand]
    private async Task SendPredefinedCommandAsync(PredefinedCommand? command)
    {
        if (command == null)
        {
            return;
        }

        SendData = command.Content;
        await SendDataAsync();
    }

    [RelayCommand]
    private void ToggleRecording()
    {
        if (_recorder.IsRecording)
        {
            _recorder.Stop();
            IsRecording = false;
            RecordingPath = string.Empty;
            StatusText = "会话录制已停止";
            return;
        }

        RecordingPath = _recorder.Start();
        IsRecording = true;
        StatusText = $"正在录制：{RecordingPath}";
        LogService.Info($"会话录制开始：{RecordingPath}");
    }

    partial void OnIsRecordingChanged(bool value) =>
        OnPropertyChanged(nameof(RecordingButtonText));

    #endregion

    #region 接收/保存/串口刷新命令

    [RelayCommand]
    private void ClearRecvData()
    {
        _recv.Reset();
        ReceiveLines.Clear();
        _hasTrimmed = false;
        BytesReceived = 0;
        _lastRxForRate = 0;
        _rxBpsEma = 0;
        RxBytesPerSecond = 0;
        StatusText = "接收区已清空";
    }

    [RelayCommand]
    private void ClearError() => LastError = string.Empty;

    /// <summary>
    /// 供全局异常防线调用的公开入口：App.UnhandledException 会把 UI 线程异常转发到这里，
    /// 让用户在界面上即时看到，而不是只看日志。
    /// </summary>
    public void ShowError(string message)
    {
        _ui.Post(() =>
        {
            LastError = message;
            LogService.Warn($"界面显示错误：{message}");
        });
    }

    [RelayCommand]
    private async Task SaveRecvToFileAsync()
    {
        try
        {
            // 已落入列表的条目 + 尚未被 60ms 定时器 drain 的待显示内容，暂停状态下也能完整导出
            var content = string.Join(string.Empty, ReceiveLines);
            var pending = _recv.SnapshotPending();
            if (pending.Length > 0)
            {
                content += pending;
            }

            if (_hasTrimmed)
            {
                content = $"# 注意：接收区仅保留最近 {MaxReceiveItems} 条记录，更早内容已被自动丢弃。{Environment.NewLine}{content}";
            }

            var saved = await _dialogs.SaveTextFileAsync(
                $"netassist-{DateTime.Now:yyyyMMdd-HHmmss}.log",
                content);

            if (!string.IsNullOrEmpty(saved))
            {
                StatusText = $"已保存：{saved}";
            }
        }
        catch (Exception ex)
        {
            StatusText = $"保存失败：{ex.Message}";
            LogService.Error("保存接收数据失败", ex);
        }
    }

    [RelayCommand]
    private void RefreshSerialPorts() => ReloadSerialPorts(silent: false);

    private void ReloadSerialPorts(bool silent)
    {
        var current = SerialPortName;
        var preferred = SerialPortCatalog.Preferred(
            SerialPortService.GetAvailablePorts(),
            ShowAllSerialPorts);

        AvailableSerialPorts.Clear();
        foreach (var port in preferred)
        {
            AvailableSerialPorts.Add(port);
        }

        if (!string.IsNullOrEmpty(current) && AvailableSerialPorts.Contains(current))
        {
            SerialPortName = current;
        }
        else if (AvailableSerialPorts.Count > 0 && string.IsNullOrEmpty(SerialPortName))
        {
            SerialPortName = AvailableSerialPorts[0];
        }

        if (!silent)
        {
            StatusText = AvailableSerialPorts.Count == 0
                ? "未发现串口设备"
                : $"发现 {AvailableSerialPorts.Count} 个串口（已按推荐顺序排列）";
        }
    }

    #endregion

    #region 接收管线

    /// <summary>后台线程：录制原始字节 + 格式化入聚合器，不触碰任何 UI 状态。</summary>
    private void OnDataReceived(object? sender, ReceivedDataEventArgs e)
    {
        if (_recorder.IsRecording)
        {
            _recorder.RecordReceived(e.Data, e.Source, EncodingOptions[SelectedEncodingIndex]);
        }

        _recv.OnDataReceived(e.Data, e.Source);
    }

    private void OnRecvFlushTick(object? sender, EventArgs e)
    {
        var rx = _recv.BytesReceived;
        if (rx != BytesReceived)
        {
            BytesReceived = rx;
        }

        var tx = Interlocked.Read(ref _bytesSentRaw);
        if (tx != BytesSent)
        {
            BytesSent = tx;
        }

        UpdateRates(rx, tx);

        if (IsRecvPaused)
        {
            // 暂停只冻结显示，数据继续缓存，恢复后一次性补上，不会丢
            var pending = _recv.PendingChars;
            if (pending > 0)
            {
                StatusText = $"显示已暂停，数据仍在接收（已缓存 {pending / 1024.0:0.#} K 字符）";
            }

            return;
        }

        _drainBuffer.Clear();
        _recv.Drain(_drainBuffer);
        foreach (var item in _drainBuffer)
        {
            AppendReceiveItem(item);
        }
    }

    private void UpdateRates(long rx, long tx)
    {
        var nowTicks = DateTime.UtcNow.Ticks;
        var elapsed = (nowTicks - _lastRateSampleTicks) / (double)TimeSpan.TicksPerSecond;
        if (elapsed < 0.05)
        {
            return;
        }

        var rxInstant = (rx - _lastRxForRate) / elapsed;
        var txInstant = (tx - _lastTxForRate) / elapsed;
        if (rxInstant < 0) rxInstant = 0;
        if (txInstant < 0) txInstant = 0;

        // 指数平滑，避免 60ms 采样下数字剧烈跳动
        _rxBpsEma = _rxBpsEma <= 0 ? rxInstant : (_rxBpsEma * 0.6) + (rxInstant * 0.4);
        _txBpsEma = _txBpsEma <= 0 ? txInstant : (_txBpsEma * 0.6) + (txInstant * 0.4);

        RxBytesPerSecond = (long)_rxBpsEma;
        TxBytesPerSecond = (long)_txBpsEma;

        _lastRxForRate = rx;
        _lastTxForRate = tx;
        _lastRateSampleTicks = nowTicks;
    }

    private void AppendReceiveItem(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        ReceiveLines.Add(text);

        if (ReceiveLines.Count > MaxReceiveItems)
        {
            var lowWater = MaxReceiveItems - TrimBatch;
            var toRemove = ReceiveLines.Count - lowWater;

            // 避免 200 次 RemoveAt(0)（每次 O(n) 搬移 + CollectionChanged 抖动 UI）
            // 改为：一次性保留后半段 → Clear → 回灌。Avalonia 会合并后续 Add 的刷新，
            // 因此总复杂度从 O(n²) 降为 O(n) 且 UI 只刷一次。
            var remaining = new List<string>(ReceiveLines.Count - toRemove);
            for (var i = toRemove; i < ReceiveLines.Count; i++)
            {
                remaining.Add(ReceiveLines[i]);
            }
            ReceiveLines.Clear();
            foreach (var item in remaining)
            {
                ReceiveLines.Add(item);
            }

            _hasTrimmed = true;
        }
    }

    #endregion

    #region 状态与客户端回调

    private void OnStateChanged(object? sender, StateChangedEventArgs e)
    {
        // 新会话或断开时必须丢弃旧的解码器状态，否则残留字节会污染新数据
        if (e.State is ConnectionState.Connecting or ConnectionState.Disconnected)
        {
            _recv.ResetDecoders();
        }

        _ui.Post(() =>
        {
            ConnectionState = e.State;
            StatusText = e.Message;
            IsConnected = e.State is ConnectionState.Connected or ConnectionState.Listening;

            if (e.State is ConnectionState.Connected or ConnectionState.Listening)
            {
                LastError = string.Empty;
            }

            if (!IsConnected && AutoSendEnabled)
            {
                AutoSendEnabled = false;
            }

            LogService.Info($"[状态] {e.State} - {e.Message}");
        });
    }

    private void OnErrorOccurred(object? sender, Exception ex)
    {
        LogService.Error("服务异常", ex);

        _ui.Post(() =>
        {
            StatusText = $"错误：{ex.Message}";
            LastError = $"错误：{ex.Message}";
        });
    }

    private void OnClientConnected(object? sender, ClientInfo client)
    {
        _ui.Post(() =>
        {
            Clients.Add(client);
            ConnectedClientCount = CountRealClients();

            // 默认保持"广播"，让用户能主动选择"发给谁"而不是被动选中第一个
            SelectedClient ??= _broadcastTarget;

            StatusText = $"客户端 {client.RemoteEndPoint} 已接入";
        });
    }

    private void OnClientDisconnected(object? sender, string clientId)
    {
        _ui.Post(() =>
        {
            var client = Clients.FirstOrDefault(c => c.Id == clientId);
            if (client == null)
            {
                return;
            }

            // 必须在 Remove 之前记录选中归属：Avalonia 的 TwoWay SelectedItem 绑定会在
            // 集合移除当前项时同步把 SelectedClient 回写为 null，导致 Remove 之后再
            // ReferenceEquals 永远为 false、广播回退丢失（进而 null 被当作广播误发全员）。
            var wasSelected = ReferenceEquals(SelectedClient, client);

            Clients.Remove(client);
            ConnectedClientCount = CountRealClients();

            if (wasSelected)
            {
                SelectedClient = _broadcastTarget;
            }

            StatusText = $"客户端 {client.RemoteEndPoint} 已断开";
        });
    }

    private int CountRealClients() => Clients.Count(c => c.Id != BroadcastClientInfo.BroadcastId);

    #endregion

    #region 属性联动

    partial void OnSelectedProtocolIndexChanged(int value)
    {
        _recvOptions.ShowSource = value is (int)ProtocolType.TcpServer or (int)ProtocolType.Udp;

        OnPropertyChanged(nameof(SelectedProtocol));
        OnPropertyChanged(nameof(IsTcpClient));
        OnPropertyChanged(nameof(IsTcpServer));
        OnPropertyChanged(nameof(IsUdp));
        OnPropertyChanged(nameof(IsSerial));
        OnPropertyChanged(nameof(IsLocalEndpointVisible));
        OnPropertyChanged(nameof(IsRemoteEndpointVisible));

        // 初始化装载配置期间不触发断开；运行期切换协议一律先释放旧连接
        if (!_initialized)
        {
            return;
        }

        DisconnectCore("协议已切换，原连接已断开");
    }

    partial void OnIsConnectedChanged(bool value) => OnPropertyChanged(nameof(ConnectButtonText));

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(ConnectButtonText));

    partial void OnLastErrorChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnSendDataModeChanged(DataMode value)
    {
        OnPropertyChanged(nameof(IsAsciiSendMode));
        OnPropertyChanged(nameof(IsHexSendMode));
    }

    partial void OnIsRecvPausedChanged(bool value)
    {
        // 暂停/恢复只影响显示；这里给出明确提示，避免用户误以为停止接收
        StatusText = value ? "显示已暂停，数据仍在接收（恢复后会补全）" : "显示已恢复";
    }

    partial void OnHexDisplayChanged(bool value) => _recvOptions.HexDisplay = value;

    partial void OnShowTimestampChanged(bool value) => _recvOptions.ShowTimestamp = value;

    partial void OnAutoNewlineChanged(bool value) => _recvOptions.AutoNewline = value;

    partial void OnFrameSplitEnabledChanged(bool value) => SyncReceiveFramingOptions();

    partial void OnFrameDelimiterChanged(string value) => SyncReceiveFramingOptions();

    partial void OnHexWrap16Changed(bool value) =>
        _recvOptions.HexBytesPerLine = value ? 16 : 0;

    partial void OnSelectedEncodingIndexChanged(int value)
    {
        // 切换解码编码后，旧编码残留在解码器中的字节已无意义，整体清空各来源状态
        _recv?.ChangeEncoding(CurrentEncoding);
    }

    partial void OnShowAllSerialPortsChanged(bool value)
    {
        if (_initialized)
        {
            ReloadSerialPorts(silent: true);
        }
    }

    partial void OnSelectedHistoryItemChanged(string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            SendData = value;
            SelectedHistoryItem = null;
        }
    }

    partial void OnAutoSendEnabledChanged(bool value)
    {
        if (value)
        {
            StartAutoSend();
        }
        else
        {
            _autoSend.Stop();
            LogService.Info("自动发送关闭");
        }
    }

    partial void OnAutoSendIntervalChanged(int value)
    {
        if (AutoSendEnabled)
        {
            StartAutoSend();
        }
    }

    private void SyncReceiveFramingOptions()
    {
        _recvOptions.FrameDelimiter = FrameSplitEnabled ? (FrameDelimiter ?? string.Empty) : string.Empty;
    }

    private void StartAutoSend()
    {
        // 不改写 StatusText，避免覆盖"远端已断开"这类更重要的状态
        _autoSend.Start(AutoSendInterval);
        LogService.Info($"自动发送开启，间隔 {_autoSend.IntervalMs} ms");
    }

    private async void OnAutoSendTick(object? sender, EventArgs e)
    {
        // DispatcherTimer 在 UI 线程上排队，发送慢时前一个 await 没返回后一个 Tick 可能触发；
        // 用 in-flight 标志做去重，避免并发发送压垮 Transport 层
        if (!IsConnected || _autoSendInFlight)
        {
            return;
        }

        _autoSendInFlight = true;
        try
        {
            await SendDataAsync();
        }
        catch (Exception ex)
        {
            LogService.Error("自动发送异常", ex);
        }
        finally
        {
            _autoSendInFlight = false;
        }
    }

    #endregion

    #region 连接生命周期与配置

    private void DisconnectCore(string status = "已断开")
    {
        foreach (var transport in _transports)
        {
            try
            {
                transport.Stop();
            }
            catch (Exception ex)
            {
                LogService.Error("断开连接时出错", ex);
            }
        }

        _recv.ResetDecoders();

        Clients.Clear();
        if (_broadcastTarget != null)
        {
            Clients.Add(_broadcastTarget);
        }

        SelectedClient = _broadcastTarget;
        ConnectedClientCount = 0;
        IsConnected = false;
        ConnectionState = ConnectionState.Disconnected;
        StatusText = status;
        SaveConfig();
    }

    private void ApplyConfig(AppConfig config)
    {
        SelectedProtocolIndex = Math.Clamp(config.ProtocolIndex, 0, ProtocolOptions.Count - 1);
        LocalIp = config.LocalIp;
        LocalPort = config.LocalPort.ToString();
        RemoteIp = config.RemoteIp;
        RemotePort = config.RemotePort.ToString();
        SerialPortName = config.SerialPortName;
        BaudRate = config.BaudRate;

        SelectedParityIndex = Math.Clamp(config.Parity, 0, ParityOptions.Count - 1);
        var dataBitsIndex = Array.IndexOf(DataBitOptions, config.DataBits);
        SelectedDataBitsIndex = dataBitsIndex >= 0 ? dataBitsIndex : 3;
        var stopIndex = Array.IndexOf(StopBitValues, (System.IO.Ports.StopBits)config.StopBits);
        SelectedStopBitsIndex = stopIndex >= 0 ? stopIndex : 0;
        ShowAllSerialPorts = config.ShowAllSerialPorts;

        HexDisplay = config.HexDisplay;
        AutoNewline = config.AutoNewline;
        ShowTimestamp = config.ShowTimestamp;
        SendDataMode = config.SendDataMode == (int)DataMode.Hex ? DataMode.Hex : DataMode.Ascii;
        AutoSendInterval = config.AutoSendInterval > 0 ? config.AutoSendInterval : 1000;

        // v0（v1.3.1 及更早）只有 bool AppendNewlineOnSend：true 迁移为 LF，false 迁移为无行尾
        var lineEndingValue = config.ConfigVersion < 1
            ? (config.AppendNewlineOnSend ? (int)LineEndingMode.Lf : (int)LineEndingMode.None)
            : config.LineEnding;
        var lineEndingIndex = Array.IndexOf(LineEndings.All, (LineEndingMode)lineEndingValue);
        SelectedLineEndingIndex = lineEndingIndex >= 0 ? lineEndingIndex : 1;

        var checksumIndex = Array.IndexOf(ChecksumUtils.All, (ChecksumKind)config.ChecksumKind);
        SelectedChecksumIndex = checksumIndex >= 0 ? checksumIndex : 0;

        var encodingIndex = FindEncodingIndex(config.EncodingName);
        SelectedEncodingIndex = encodingIndex;

        FrameSplitEnabled = config.FrameSplitEnabled;
        FrameDelimiter = string.IsNullOrEmpty(config.FrameDelimiter) ? "\\n" : config.FrameDelimiter;
        HexWrap16 = config.HexWrap16;

        SendHistory.Clear();
        foreach (var item in config.SendHistory.Take(MaxHistoryItems))
        {
            SendHistory.Add(item);
        }

        PredefinedCommands.Clear();
        foreach (var command in config.PredefinedCommands)
        {
            PredefinedCommands.Add(command);
        }

        // 客户端下拉框里始终保留"广播"这一项
        _broadcastTarget = new BroadcastClientInfo();
        Clients.Add(_broadcastTarget);
        SelectedClient = _broadcastTarget;

        // 不依赖属性变更回调（值与默认相同时回调不触发），统一显式同步一次
        SyncReceiveOptionsFromCurrentState();
    }

    private int FindEncodingIndex(string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            for (var i = 0; i < EncodingOptions.Count; i++)
            {
                if (string.Equals(EncodingOptions[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return 0;
    }

    private void SyncReceiveOptionsFromCurrentState()
    {
        _recvOptions.HexDisplay = HexDisplay;
        _recvOptions.ShowTimestamp = ShowTimestamp;
        _recvOptions.AutoNewline = AutoNewline;
        _recvOptions.HexBytesPerLine = HexWrap16 ? 16 : 0;
        SyncReceiveFramingOptions();
    }

    private AppConfig BuildConfig() => new()
    {
        ConfigVersion = 1,
        ProtocolIndex = SelectedProtocolIndex,
        LocalIp = LocalIp,
        LocalPort = int.TryParse(LocalPort, out var localPort) ? localPort : 5000,
        RemoteIp = RemoteIp,
        RemotePort = int.TryParse(RemotePort, out var remotePort) ? remotePort : 5000,
        SerialPortName = SerialPortName,
        BaudRate = BaudRate,
        Parity = SelectedParityIndex,
        DataBits = CurrentDataBits,
        StopBits = (int)CurrentStopBits,
        HexDisplay = HexDisplay,
        AutoNewline = AutoNewline,
        ShowTimestamp = ShowTimestamp,
        SendDataMode = (int)SendDataMode,
        AutoSendInterval = AutoSendInterval,
        LineEnding = (int)CurrentLineEnding,
        AppendNewlineOnSend = CurrentLineEnding != LineEndingMode.None,
        ChecksumKind = (int)CurrentChecksum,
        EncodingName = EncodingOptions[SelectedEncodingIndex],
        FrameSplitEnabled = FrameSplitEnabled,
        FrameDelimiter = FrameDelimiter,
        HexWrap16 = HexWrap16,
        ShowAllSerialPorts = ShowAllSerialPorts,
        SendHistory = SendHistory.ToList(),
        PredefinedCommands = PredefinedCommands.ToList()
    };

    private void SaveConfig() => _configStore.Save(BuildConfig());

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _autoSend.Tick -= OnAutoSendTick;
        _autoSend.Dispose();

        _flushTicker?.Dispose();

        _recorder.Dispose();

        // 在 Dispose Transport 之前先退订所有事件：Transport.Dispose 内部的
        // Stop/Disconnect 可能引发最后一次 StateChanged/DataReceived/ErrorOccurred，
        // 如果 ViewModel 还挂着订阅就会收到已 Dispose 状态的回调
        _tcpClient.DataReceived -= OnDataReceived;
        _tcpClient.StateChanged -= OnStateChanged;
        _tcpClient.ErrorOccurred -= OnErrorOccurred;

        _tcpServer.DataReceived -= OnDataReceived;
        _tcpServer.StateChanged -= OnStateChanged;
        _tcpServer.ErrorOccurred -= OnErrorOccurred;
        _tcpServer.ClientConnected -= OnClientConnected;
        _tcpServer.ClientDisconnected -= OnClientDisconnected;

        _udpService.DataReceived -= OnDataReceived;
        _udpService.StateChanged -= OnStateChanged;
        _udpService.ErrorOccurred -= OnErrorOccurred;

        _serialPort.DataReceived -= OnDataReceived;
        _serialPort.StateChanged -= OnStateChanged;
        _serialPort.ErrorOccurred -= OnErrorOccurred;

        SaveConfig();

        _tcpClient.Dispose();
        _tcpServer.Dispose();
        _udpService.Dispose();
        _serialPort.Dispose();

        LogService.Info("应用退出");
    }

    #endregion
}
