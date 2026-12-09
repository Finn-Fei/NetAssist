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

    private readonly TcpClientService _tcpClient;
    private readonly TcpServerService _tcpServer;
    private readonly UdpService _udpService;
    private readonly SerialPortService _serialPort;
    private readonly ITransport[] _transports;

    private readonly IConfigStore _configStore;
    private readonly IDialogService _dialogs;

    private readonly ReceiveFormatOptions _recvOptions = new();
    private readonly ReceiveAggregator _recv;
    private readonly List<string> _drainBuffer = new();
    private readonly DispatcherTimer _recvFlushTimer;

    private readonly AutoSendScheduler _autoSend = new();
    private bool _autoSendInFlight;

    private BroadcastClientInfo? _broadcastTarget;
    private long _bytesSentRaw;
    private bool _hasTrimmed;
    private bool _initialized;
    private bool _disposed;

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
    private bool _appendNewlineOnSend;

    [ObservableProperty]
    private bool _autoSendEnabled;

    [ObservableProperty]
    private int _autoSendInterval = 1000;

    [ObservableProperty]
    private ClientInfo? _selectedClient;

    #endregion

    #region 派生属性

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
        IDialogService dialogs)
    {
        _tcpClient = tcpClient;
        _tcpServer = tcpServer;
        _udpService = udpService;
        _serialPort = serialPort;
        _transports = new ITransport[] { _tcpClient, _tcpServer, _udpService, _serialPort };

        _configStore = configStore;
        _dialogs = dialogs;

        _recv = new ReceiveAggregator(_recvOptions);

        SetupEventHandlers();

        _recvFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RecvFlushIntervalMs) };
        _recvFlushTimer.Tick += OnRecvFlushTick;
        _recvFlushTimer.Start();

        _autoSend.Tick += OnAutoSendTick;

        ApplyConfig(_configStore.Load());
        ReloadSerialPorts(silent: true);

        _initialized = true;
        LogService.Info("应用启动");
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

    #region 命令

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

                    _serialPort.Open(SerialPortName, BaudRate);
                    break;
                }
            }

            SaveConfig();
        }
        catch (Exception ex)
        {
            StatusText = $"连接失败：{ex.Message}";
            LastError = $"连接失败：{ex.Message}";
            ConnectionState = ConnectionState.Error;
            LogService.Error("连接失败", ex);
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

    [RelayCommand]
    private async Task SendDataAsync()
    {
        if (!IsConnected)
        {
            StatusText = "未连接，无法发送";
            return;
        }

        var payload = SendData;
        if (string.IsNullOrEmpty(payload))
        {
            StatusText = "发送内容为空";
            return;
        }

        byte[] data;
        if (SendDataMode == DataMode.Hex)
        {
            if (!HexCodec.TryParse(payload, out data, out var error))
            {
                StatusText = $"发送失败：{error}";
                LogService.Warn($"Hex 解析失败：{error}");
                return;
            }
        }
        else
        {
            data = Encoding.UTF8.GetBytes(payload);
            if (AppendNewlineOnSend)
            {
                data = data.Append((byte)'\n').ToArray();
            }
        }

        try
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
                            StatusText = "发送失败：当前没有已连接的客户端";
                            return;
                        }
                    }
                    else
                    {
                        var delivered = await _tcpServer.SendToClientAsync(SelectedClient.Id, data);
                        if (!delivered)
                        {
                            StatusText = "发送失败：目标客户端已断开";
                            return;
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

            Interlocked.Add(ref _bytesSentRaw, data.Length);
            BytesSent = Interlocked.Read(ref _bytesSentRaw);
            StatusText = $"已发送 {data.Length} 字节";
        }
        catch (Exception ex)
        {
            StatusText = $"发送失败：{ex.Message}";
            LogService.Error("发送失败", ex);
        }
    }

    [RelayCommand]
    private void ClearSendData() => SendData = string.Empty;

    [RelayCommand]
    private void ClearRecvData()
    {
        _recv.Reset();
        ReceiveLines.Clear();
        _hasTrimmed = false;
        BytesReceived = 0;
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
        Dispatcher.UIThread.Post(() =>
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
            var content = string.Join(string.Empty, ReceiveLines);
            if (_hasTrimmed)
            {
                content = $"# 注意：接收区仅保留最近 {MaxReceiveItems} 条记录，更早内容已被自动丢弃。{Environment.NewLine}{content}";
            }

            var saved = await _dialogs.SaveTextFileAsync(
                $"netassist-{DateTime.Now:yyyyMMdd-HHmmss}.log",
                content);

            if (saved != null)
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
        AvailableSerialPorts.Clear();
        foreach (var port in SerialPortService.GetAvailablePorts())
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
            StatusText = AvailableSerialPorts.Count == 0 ? "未发现串口设备" : $"发现 {AvailableSerialPorts.Count} 个串口";
        }
    }

    #endregion

    #region 接收管线

    /// <summary>后台线程：只统计字节、格式化并入缓冲，不触碰任何 UI 状态。</summary>
    private void OnDataReceived(object? sender, ReceivedDataEventArgs e)
    {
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

        Dispatcher.UIThread.Post(() =>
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

        Dispatcher.UIThread.Post(() =>
        {
            StatusText = $"错误：{ex.Message}";
            LastError = $"错误：{ex.Message}";
        });
    }

    private void OnClientConnected(object? sender, ClientInfo client)
    {
        Dispatcher.UIThread.Post(() =>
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
        Dispatcher.UIThread.Post(() =>
        {
            var client = Clients.FirstOrDefault(c => c.Id == clientId);
            if (client == null)
            {
                return;
            }

            Clients.Remove(client);
            ConnectedClientCount = CountRealClients();

            if (ReferenceEquals(SelectedClient, client))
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
        HexDisplay = config.HexDisplay;
        AutoNewline = config.AutoNewline;
        ShowTimestamp = config.ShowTimestamp;
        SendDataMode = config.SendDataMode == (int)DataMode.Hex ? DataMode.Hex : DataMode.Ascii;
        AutoSendInterval = config.AutoSendInterval > 0 ? config.AutoSendInterval : 1000;
        AppendNewlineOnSend = config.AppendNewlineOnSend;

        // 客户端下拉框里始终保留"广播"这一项
        _broadcastTarget = new BroadcastClientInfo();
        Clients.Add(_broadcastTarget);
        SelectedClient = _broadcastTarget;
    }

    private AppConfig BuildConfig() => new()
    {
        ProtocolIndex = SelectedProtocolIndex,
        LocalIp = LocalIp,
        LocalPort = int.TryParse(LocalPort, out var localPort) ? localPort : 5000,
        RemoteIp = RemoteIp,
        RemotePort = int.TryParse(RemotePort, out var remotePort) ? remotePort : 5000,
        SerialPortName = SerialPortName,
        BaudRate = BaudRate,
        HexDisplay = HexDisplay,
        AutoNewline = AutoNewline,
        ShowTimestamp = ShowTimestamp,
        SendDataMode = (int)SendDataMode,
        AutoSendInterval = AutoSendInterval,
        AppendNewlineOnSend = AppendNewlineOnSend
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

        _recvFlushTimer.Stop();
        _recvFlushTimer.Tick -= OnRecvFlushTick;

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
