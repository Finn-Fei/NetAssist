# NetAssist - 网口通讯助手

[![.NET CI](https://github.com/Finn-Fei/NetAssist/actions/workflows/ci.yml/badge.svg)](https://github.com/Finn-Fei/NetAssist/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8-512bd4)](https://dotnet.microsoft.com/)
[![Avalonia](https://img.shields.io/badge/Avalonia-11-5a00ff)](https://avaloniaui.net/)
[![Tests](https://img.shields.io/badge/tests-58%20passing-brightgreen)](#)

适用于 macOS 的网络 / 串口调试工具，基于 C# + Avalonia UI 开发，交互形态对标 Windows 上常用的 NetAssist。

> **NetAssist for macOS** — A lightweight TCP/UDP/Serial debugging tool. Self-contained .NET 8 binary, zero runtime dependency. Designed for field engineers and developers who need a reliable, no-nonsense network diagnostic utility on macOS.
>
> ✅ TCP client & server · ✅ UDP unicast & broadcast · ✅ Serial port · ✅ Hex & ASCII · ✅ Time-stamped receive log · ✅ Auto-send · ✅ 58 unit + integration tests

## 快速上手

```bash
# 方式一：下载 DMG（推荐）
# 前往 GitHub Releases 下载最新 NetAssist-1.3.1-arm64.dmg

# 方式二：从源码构建
git clone https://github.com/Finn-Fei/NetAssist.git && cd NetAssist
dotnet build NetAssist.csproj -c Release
dotnet run --project NetAssist.csproj
```

## 功能特性

### 网络通讯
- **TCP 客户端**：连接远程 TCP 服务器，收发数据
- **TCP 服务端**：监听端口，多客户端管理，可按客户端发送或广播
- **UDP**：指定本地绑定地址，支持单播与广播，接收区显示数据来源地址

### 串口通讯
- 自动枚举串口设备，支持手动刷新
- 可配置波特率（1200 ~ 230400）

### 数据处理
- 发送 / 接收均支持 ASCII 与 Hex 两种模式
- Hex 输入严格校验，非法字符与奇数位会给出具体原因而不是静默失败
- 接收区支持 Hex 显示、时间戳、自动换行、来源标记、暂停显示、保存到文件
- 接收区改为虚拟化列表 + 增量追加，自动跟随最新数据；用户上滚查看历史时不抢夺视图，滚回底部自动恢复跟随
- 暂停显示期间数据仍在后台接收并缓存（上限 51.2 万字符），恢复显示后完整补齐，不丢数据
- UTF-8 有状态解码：多字节字符跨 TCP 分片时不会出现乱码（`�`）
- 接收缓冲区有容量上限并自动按行裁剪，长时间运行不会内存膨胀
- 自动发送（间隔可热更新）、收发字节统计

### 工程能力
- 配置持久化：`~/Library/Application Support/NetAssist/config.json`
- 文件日志：`~/Library/Application Support/NetAssist/logs/app-yyyyMMdd.log`
- 连接状态机显式化（Disconnected / Connecting / Connected / Listening / Error），状态灯按状态着色

## 技术栈

- Avalonia UI 11.1 + CommunityToolkit.Mvvm 8.2（MVVM）
- .NET 8（自包含发布，产物无需安装运行时）
- System.Net.Sockets、System.IO.Ports

> 说明：目标框架为 net8.0。若本机无 .NET 8 SDK，可用官方脚本安装到用户目录：
> `curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0 --install-dir "$HOME/.dotnet"`，
> `build/package.sh` 与 `build/ci.sh` 会自动优先使用 `$HOME/.dotnet/dotnet`。

## 项目结构

```
NetAssist/
├── Models/          # 数据模型与事件参数（ServiceEvents、AppConfig、ClientInfo、ConnectionState）
├── ViewModels/      # MainViewModel（交互编排）
│                    # ReceiveAggregator（接收格式化/有状态解码/缓冲）
│                    # AutoSendScheduler（自动发送启停与间隔热更新）
├── Views/           # MainWindow（界面 + 虚拟化接收列表的跟随滚动）
├── Services/        # ITransport / ITcpServerTransport（传输层统一契约）
│                    # TcpClientService / TcpServerService / UdpService / SerialPortService
│                    # IConfigStore / JsonConfigStore（配置持久化）
│                    # IDialogService / StorageDialogService（文件保存对话框）
│                    # ConfigService（已移除，并入 JsonConfigStore）、LogService、AppPaths
├── Utils/           # HexCodec（Hex 编解码）、InputValidator（IP/端口校验）
│                    # Utf8StreamDecoder（跨包有状态 UTF-8 解码）
├── Converters/      # StateToBrushConverter（状态灯颜色）
├── Assets/          # 应用图标（窗口图标）
├── build/           # Info.plist、AppIcon.icns、package.sh（打包）、ci.sh（本地 CI）
├── .github/         # workflows/ci.yml（GitHub Actions 编译+测试+打包）
└── NetAssist.Tests/ # 单元测试与网络集成回归测试（xunit，58 个用例）
```

## 架构说明

- **依赖注入（组合根）**：所有服务在 `App.OnFrameworkInitializationCompleted` 统一装配后注入 `MainViewModel` 构造函数；XAML 不再直接 `new` ViewModel，方便替换实现与编写测试。
- **传输层抽象**：四种协议均实现 `ITransport`（事件、默认目标发送、停止语义），ViewModel 的断开与状态处理不再依赖具体实现。
- **可测性**：接收管线（`ReceiveAggregator`）与自动发送调度（`AutoSendScheduler`）已从 ViewModel 拆出，均有独立单元测试；串口读写与生命周期锁分离，`Close` 不再被阻塞中的 `Read` 拖住。
- **会话化生命周期**：TCP 客户端使用"代次"判定旧会话过期；服务端 / UDP 的 `CancellationTokenSource` 在停止时取消并释放，避免泄漏与串扰。

## 构建与运行

```bash
# 编译
dotnet build NetAssist.csproj -c Release

# 运行
dotnet run --project NetAssist.csproj

# 运行测试（含 TCP 服务端启停、端口占用、来源标记等回归用例）
dotnet test NetAssist.Tests/NetAssist.Tests.csproj
```

## 打包 macOS 安装包

```bash
./build/package.sh
```

脚本会依次完成：发布 osx-arm64 自包含产物 → 组装 `.app`（Info.plist 版本从 csproj 注入）→ 校验原生库齐全 → 归一权限并 Ad-hoc 签名 → 打包 DMG → 校验镜像完整性。
产物为 `build/NetAssist-1.3.1-arm64.dmg`。

> 版本号单一来源：只改 `NetAssist.csproj` 的 `<Version>`，打包脚本、Info.plist、界面显示三处自动同步。

本地 CI（与 GitHub Actions 等价）：

```bash
./build/ci.sh   # 编译（告警即错误）+ 全部单元测试
```

## 更新记录

### 1.3.1（稳定性补丁）
- P0-S1：TcpClientService 的 `_isConnected` 置位与代次复核纳入同一 `lock(_sync)`；Disconnect 持同一锁；ReceiveLoop 的代次判断 + finally 保证；`_remoteDescription` 作为参数快照传入回调，避免 Dispose 后跨线程访问
- P0-S2：UdpService.ReceiveLoop 加 finally，用 `ct.IsCancellationRequested` 区分"用户 Stop（Cancel CTS → userCancel=true）"与"异常退出（ObjectDisposedException 但 CTS 未 Cancel → 收口 IsRunning/_cts/_udpClient 并发 StateChanged(Error)）"
- P0-S3：TcpServerService.AcceptLoop 同 S2 收口逻辑，异常退出清 `_listener/_cts/_isListening` 并发 StateChanged(Error)
- P1-G2：OnAutoSendTick 加 `_autoSendInFlight` 标志防重入
- P1-G4：接收区裁剪从 200 次 `RemoveAt(0)` 改为 `Clear + 批量 Add`，O(n²) → O(n)
- P1-G5：配置写改为临时文件 + `File.Move(overwrite:true)` 原子替换，避免中途崩溃留下空/半写文件
- P1-G6：UIThread.UnhandledException 转发到 ViewModel.ShowError，错误条可见而非静默崩溃
- P2-G11：Dispose 补全 14 个 Transport 事件退订，先退订再 Dispose Transport（Transport.Dispose 内部 Stop 会触发最后一次事件，若 ViewModel 仍挂着订阅会收到已 Dispose 状态的回调）
- P2-G13：新增 `AppendNewlineOnSend` 持久化字段（默认 true）
- 新增 3 个 P0 回归用例：`连接中调Disconnect_最终状态不得幽灵Connected`、`UdpService接收循环异常后应收口状态`、`TcpServerAccept循环异常后应收口状态`；测试总数 58/58 全通过

### 1.3.0（工程化）
- 运行时从 .NET 7（已停止支持）升级到 **.NET 8** 自包含发布，摆脱旧运行时的安全与兼容风险
- 新增 CI：`build/ci.sh`（本地一键编译+测试，告警即错误）与 `.github/workflows/ci.yml`（GitHub Actions 编译+测试+打包产物）
- 版本号单一来源：csproj `<Version>` 为唯一出处，打包脚本与 Info.plist 自动同步
- 打包链路修复：.NET 8 产物个别托管 dll 带可执行位会被 codesign 误判为代码对象，签名前统一归一权限；签名收敛为单次 `--deep` 并加入根因注释
- 补充 5 个服务层用例（UDP 收发、服务端重启、串口/客户端契约），测试总数 55

### 1.2.0（架构收口）
- 抽 `ITransport` / `ITcpServerTransport` 统一四种协议的契约，断开与状态处理不再按协议重复分支
- ViewModel 改为构造函数注入（组合根在 `App` 中装配），移除 XAML 内直接 `new MainViewModel`
- 接收管线抽为 `ReceiveAggregator`、自动发送抽为 `AutoSendScheduler`，均为独立可测类（新增 12 个用例）
- 配置持久化改为 `IConfigStore` / `JsonConfigStore`；文件保存对话框抽为 `IDialogService`，ViewModel 不再依赖 Avalonia 平台 API
- 串口读/写与生命周期锁分离：`Close` 不再被阻塞中的 `Read` 拖住
- TCP 服务端 / UDP 的会话 `CancellationTokenSource` 停止时取消并释放，消除泄漏
- 行为保持与 1.1.1 一致，全部回归用例通过（50/50）

### 1.1.1（稳定性修复）
- 接收显示链路重构：不再每 60ms 全量重设文本，改为后台格式化 → UI 线程分批切片 → 虚拟化列表追加，大量数据下不再卡顿
- 暂停显示不再丢数据（后台继续接收与缓存，恢复后完整补齐）
- 修复多字节 UTF-8 字符跨 TCP 分片时的乱码
- 修复"断开后立即重连"的会话竞态：旧会话不再把新连接标记为断开，断开后立即停止接收发送
- 连接过程中界面有明确反馈（按钮显示「连接中…」、重复点击被忽略）
- TCP 服务端广播改为显式「全部客户端（广播）」选项，不再依赖"不选=广播"的隐式行为
- 状态栏不再被自动发送开关覆盖
- 全局异常兜底：UI 线程 / 后台任务 / AppDomain 未处理异常均写入日志，不再静默崩溃

## 使用说明

### TCP 客户端
1. 协议选择「TCP 客户端」，填写远程 IP / 端口
2. 点击「连接」，状态灯变绿即连接成功
3. 发送区输入内容（Hex 模式支持 `01 02 AA` 这类写法），点击「发送」

### TCP 服务端
1. 协议选择「TCP 服务端」，填写本地监听地址与端口
2. 点击「连接」开始监听；**再次点击「断开」可随时停止监听**
3. 客户端列表中选择目标客户端，不选则广播给全部客户端

### UDP
1. 协议选择「UDP」，填写本地 IP / 端口与远程 IP / 端口
2. 点击「连接」启动；接收区会标注每个报文的来源地址

### 串口
1. 协议选择「串口」，选择串口与波特率（可点「刷新」重新枚举）
2. 点击「连接」打开串口

## 已知限制

- 产物为 Ad-hoc 签名，未经 Apple 公证：首次打开需在「系统设置 → 隐私与安全性」中允许，或执行 `xattr -dr com.apple.quarantine /Applications/NetAssist.app`
- 未实现发送历史、多组指令、CRC 校验、GBK 编码切换
- 未实现跨平台（返回 Windows 需另行打包）

## 许可证

MIT License
