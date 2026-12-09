using System;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using NetAssist.Models;

namespace NetAssist.Services;

/// <summary>
/// 串口服务。
/// 锁策略：<see cref="_sync"/> 只保护生命周期字段（打开/关闭/句柄快照），
/// <see cref="_writeLock"/> 只串行化写入。读取与写入都不再占用生命周期锁，
/// 因此 Close 不会被阻塞中的 Read/Write 拖住，Send 也不会与关闭互锁。
/// </summary>
public sealed class SerialPortService : ITransport
{
    private readonly object _sync = new();
    private readonly object _writeLock = new();

    private SerialPort? _port;
    private string _portName = string.Empty;

    public event EventHandler<ReceivedDataEventArgs>? DataReceived;
    public event EventHandler<StateChangedEventArgs>? StateChanged;
    public event EventHandler<Exception>? ErrorOccurred;

    public bool IsOpen => Volatile.Read(ref _port)?.IsOpen ?? false;

    public bool IsActive => IsOpen;

    /// <summary>ITransport：串口语义下"停止"即关闭端口。</summary>
    public void Stop() => Close();

    public static string[] GetAvailablePorts()
    {
        try
        {
            return SerialPort.GetPortNames();
        }
        catch (Exception ex)
        {
            LogService.Error("枚举串口失败", ex);
            return Array.Empty<string>();
        }
    }

    public void Open(string portName, int baudRate, Parity parity = Parity.None, int dataBits = 8, StopBits stopBits = StopBits.One)
    {
        lock (_sync)
        {
            if (_port?.IsOpen == true)
            {
                throw new InvalidOperationException("串口已打开");
            }

            var port = new SerialPort(portName, baudRate, parity, dataBits, stopBits)
            {
                ReadTimeout = 500,
                WriteTimeout = 500,
                DtrEnable = true,
                RtsEnable = true
            };

            port.DataReceived += OnDataReceived;

            try
            {
                port.Open();
            }
            catch (Exception ex)
            {
                port.DataReceived -= OnDataReceived;
                port.Dispose();
                RaiseState(ConnectionState.Error, "串口打开失败");
                throw new IOException($"打开串口 {portName} 失败：{ex.Message}", ex);
            }

            _port = port;
            _portName = portName;
        }

        RaiseState(ConnectionState.Connected, $"串口 {portName} 已打开（{baudRate}）");
    }

    /// <summary>
    /// 数据到达回调（串口内部线程）。只取句柄快照，读取本身不持锁——
    /// 避免 Read 阻塞 500ms 期间把 Close/Send 全部堵死。
    /// </summary>
    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        var port = Volatile.Read(ref _port);
        if (port == null)
        {
            return;
        }

        try
        {
            if (!port.IsOpen)
            {
                return;
            }

            var bytesToRead = port.BytesToRead;
            if (bytesToRead <= 0)
            {
                return;
            }

            var data = new byte[bytesToRead];
            var read = port.Read(data, 0, bytesToRead);
            if (read <= 0)
            {
                return;
            }

            if (read < data.Length)
            {
                Array.Resize(ref data, read);
            }

            DataReceived?.Invoke(this, new ReceivedDataEventArgs(data, _portName));
        }
        catch (Exception ex) when (ex is not ObjectDisposedException && ex is not InvalidOperationException)
        {
            ErrorOccurred?.Invoke(this, ex);
        }
        catch
        {
            // 关闭过程中串口抛出 ObjectDisposedException / InvalidOperationException 属正常收尾，不上报
        }
    }

    public async Task SendAsync(byte[] data)
    {
        var port = Volatile.Read(ref _port)
                   ?? throw new InvalidOperationException("串口未打开，无法发送数据");

        if (!port.IsOpen)
        {
            throw new InvalidOperationException("串口未打开，无法发送数据");
        }

        try
        {
            await Task.Run(() =>
            {
                lock (_writeLock)
                {
                    port.Write(data, 0, data.Length);
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException || ex is InvalidOperationException)
        {
            throw new IOException("串口已关闭，发送失败", ex);
        }
    }

    public void Close()
    {
        SerialPort? port;
        string portName;
        var wasOpen = false;

        lock (_sync)
        {
            port = _port;
            portName = _portName;
            _port = null;
            _portName = string.Empty;
        }

        if (port == null)
        {
            return;
        }

        try
        {
            wasOpen = port.IsOpen;
            port.DataReceived -= OnDataReceived;
            if (wasOpen)
            {
                port.Close();
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"关闭串口 {portName} 时出错：{ex.Message}");
        }
        finally
        {
            try { port.Dispose(); } catch { }
        }

        if (wasOpen)
        {
            RaiseState(ConnectionState.Disconnected, $"串口 {portName} 已关闭");
        }
    }

    private void RaiseState(ConnectionState state, string message) =>
        StateChanged?.Invoke(this, new StateChangedEventArgs(state, message));

    public void Dispose() => Close();
}
