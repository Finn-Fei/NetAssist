# NetAssist - 网口通讯助手

[![.NET CI](https://github.com/Finn-Fei/NetAssist/actions/workflows/ci.yml/badge.svg)](https://github.com/Finn-Fei/NetAssist/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8-512bd4)](https://dotnet.microsoft.com/)
[![Avalonia](https://img.shields.io/badge/Avalonia-11-5a00ff)](https://avaloniaui.net/)
[![Tests](https://img.shields.io/badge/tests-97%20passing-brightgreen)](#)

适用于 macOS 的网络 / 串口调试工具，基于 C# + Avalonia UI 开发，交互形态对标 Windows 上常用的 NetAssist。

> **NetAssist for macOS** — A lightweight TCP/UDP/Serial debugging tool. Self-contained .NET 8 binary, zero runtime dependency. Designed for field engineers and developers who need a reliable, no-nonsense network diagnostic utility on macOS.
>
> ✅ TCP client & server · ✅ UDP unicast & broadcast · ✅ Serial port · ✅ Hex & ASCII · ✅ 行尾/校验和/GBK · ✅ 分帧/录制/预设指令 · ✅ Auto-send · ✅ 97 unit + integration tests

## 快速上手

```bash
# 方式一：下载 DMG（推荐）
# 前往 GitHub Releases 下载最新版本的 NetAssist-<version>-arm64.dmg

# 方式二：从源码构建
git clone https://github.com/Finn-Fei/NetAssist.git && cd NetAssist/NetAssist
dotnet build NetAssist.csproj -c Release
dotnet run --project NetAssist.csproj
```

## 功能特性

### 网络通讯
- **TCP 客户端**：连接远程 TCP 服务器，收发数据；默认开启 TCP KeepAlive，写操作带 5 秒超时与串行写门，慢连接不会卡死发送
- **TCP 服务端**：监听端口，多客户端管理，可按客户端发送或广播；广播并行投递、单个慢/失败客户端不阻塞其他人；每个会话独立写门 + 超时
- **UDP**：指定本地绑定地址，支持单播与广播，接收区显示数据来源地址

### 串口通讯
- 自动枚举串口设备，支持手动刷新；自动隐藏与 cu.* 配对的 tty.* 节点，USB 转串口（CH340/CP210x/FTDI 等）优先排序，也可勾选显示全部节点
- 可配置波特率（1200 ~ 230400）、数据位（5/6/7/8）、校验（None/Odd/Even/Mark/Space）、停止位（1/1.5/2）
- 打开操作带 3 秒超时：macOS 上 tty.* 等待载波导致 open 挂起时给出明确提示，建议改用 cu.* 节点；迟到打开的句柄会被立即释放

### 数据处理
- 发送 / 接收均支持 ASCII 与 Hex 两种模式
- **行尾四选一**：无 / LF / CR / CRLF，仅作用于文本（ASCII）模式；Hex 是精确字节模式，选择任何行尾都不会被追加（需要 CRLF 时直接写进 Hex 内容），行尾下拉在 Hex 模式下同步禁用；文本模式允许"空正文 + 行尾"发送纯心跳帧
- **校验和自动追加**：Sum8、Xor8、CRC-8、CRC-16/MODBUS（低字节在前）、CRC-16/CCITT-FALSE（高字节在前），校验只覆盖正文
- **编码切换**：UTF-8 / GBK / ASCII，同时作用于文本发送编码与接收解码；代码页提供程序在启动时注册
- **接收分帧**：可按字面分隔符（支持 `\r` `\n` `\t` 转义）把连续流拆成独立帧，跨包残余自动拼接
- **Hex 16 字节换行**：Hex 显示时按固定宽度折行，便于对照协议表
- Hex 输入严格校验，非法字符与奇数位会给出具体原因而不是静默失败
- 接收区支持 Hex 显示、时间戳、自动换行、来源标记、暂停显示、保存到文件（导出包含尚未 flush 的接收缓存、分帧器中尚未遇到分隔符的半帧以及裁剪提示，保存后提示完整路径）
- 接收区为虚拟化列表 + 增量追加，自动跟随最新数据；用户上滚查看历史时不抢夺视图，滚回底部自动恢复跟随
- 暂停显示期间数据仍在后台接收并缓存（上限 51.2 万字符），恢复显示后完整补齐，不丢数据
- 有状态流式解码：多字节字符（含 GBK）跨 TCP 分片时不会出现乱码（`�`）
- 接收缓冲区有容量上限并自动按行裁剪，长时间运行不会内存膨胀
- 自动发送（间隔可热更新、in-flight 防重入）、收发字节总数与实时速率（指数平滑）统计
- **发送历史**：自动保留最近 20 条，下拉选择即可回填，随配置持久化
- **预设指令**：可命名保存常用指令（如 AT 命令），一键发送或删除，随配置持久化
- **会话录制**：一键开始/停止，收发原始字节（HEX）与转义文本逐行写入 `~/Library/Application Support/NetAssist/sessions/session-yyyyMMdd-HHmmss-fff.log`（文件名带毫秒，同秒多次录制不覆盖）

### 工程能力
- 配置持久化：`~/Library/Application Support/NetAssist/config.json`（带版本号，旧版 `AppendNewlineOnSend` 自动迁移为行尾选项）
- 文件日志：`~/Library/Application Support/NetAssist/logs/app-yyyyMMdd.log`；启动时按保留期（默认 14 天）与总容量（默认 50 MB）自动清理
- 连接状态机显式化（Disconnected / Connecting / Connected / Listening / Error），状态灯按状态着色
- CI 工作流位于仓库根 `.github/workflows/ci.yml`（GitHub 只识别根目录位置）

## 技术栈

- Avalonia UI 11.1 + CommunityToolkit.Mvvm 8.2（MVVM）
- .NET 8（自包含发布，产物无需安装运行时）
- System.Net.Sockets、System.IO.Ports

> 说明：目标框架为 net8.0。若本机无 .NET 8 SDK，可用官方脚本安装到用户目录：
> `curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0 --install-dir "$HOME/.dotnet"`，
> `build/package.sh` 与 `build/ci.sh` 会自动优先使用 `$HOME/.dotnet/dotnet`。

## 项目结构

```
网口通讯助手软件/                # git 仓库根（GitHub 上为 NetAssist）
├── .github/workflows/ci.yml   # GitHub Actions 编译 + 测试
├── NetAssist/                 # 主项目
│   ├── Models/                # 数据模型与事件参数（AppConfig、PredefinedCommand、ClientInfo…）
│   ├── ViewModels/            # MainViewModel（交互编排）、ReceiveAggregator（接收管线）
│   │                          # AutoSendScheduler、IUiDispatcher（UI 线程抽象）
│   ├── Views/                 # MainWindow（界面 + 虚拟化接收列表的跟随滚动）
│   ├── Services/              # TcpClient/TcpServer/Udp/SerialPort 服务、SessionRecorder
│   │                          # JsonConfigStore、StorageDialogService、LogService、AppPaths
│   ├── Utils/                 # HexCodec、InputValidator、LineEndingMode、ChecksumUtils
│   │                          # StreamDecoder、FrameSplitter、SerialPortCatalog、TcpKeepAlive
│   ├── Converters/            # StateToBrushConverter（状态灯颜色）
│   ├── Assets/                # 应用图标（窗口图标）
│   └── build/                 # Info.plist、AppIcon.icns、package.sh（打包）、ci.sh（本地 CI）
└── NetAssist.Tests/           # 单元测试与网络/ViewModel 集成回归测试（xunit，97 个用例）
```

## 架构说明

- **依赖注入（组合根）**：所有服务在 `App.OnFrameworkInitializationCompleted` 统一装配后注入 `MainViewModel` 构造函数；XAML 不再直接 `new` ViewModel，方便替换实现与编写测试。
- **传输层抽象**：四种协议均实现 `ITransport`（事件、默认目标发送、停止语义），ViewModel 的断开与状态处理不再依赖具体实现。
- **可测性**：接收管线（`ReceiveAggregator`）、自动发送调度（`AutoSendScheduler`）、行尾/校验/分帧/串口筛选/录制等纯逻辑均独立成类并配单元测试；ViewModel 通过 `IUiDispatcher` 与可注入的 flush ticker 去掉 Avalonia 依赖，集成测试用同步调度器 + 手动 tick 驱动真实 loopback TCP；串口读写与生命周期锁分离，`Close` 不再被阻塞中的 `Read` 拖住。
- **会话化生命周期**：TCP 客户端使用"代次"判定旧会话过期；TCP 服务端的 accept 循环同样带 epoch 代次，快速 Stop→Start 时旧循环收尾不会覆盖新一代监听状态；服务端 / UDP 的 `CancellationTokenSource` 在停止时取消并释放，避免泄漏与串扰。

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

脚本会依次完成：发布 osx-arm64 自包含产物 → 组装 `.app`（Info.plist 版本从 csproj 注入）→ 校验原生库齐全 → 归一权限并 Ad-hoc 签名 → 打包 DMG（写入卷宗图标）→ 校验镜像完整性。
产物为 `build/NetAssist-1.4.1-arm64.dmg`（版本号随 csproj 的 `<Version>` 自动命名）。

> 版本号单一来源：只改 `NetAssist.csproj` 的 `<Version>`，打包脚本、Info.plist、界面显示三处自动同步。

本地 CI（与 GitHub Actions 等价）：

```bash
./build/ci.sh   # 编译（告警即错误）+ 全部单元测试
```

## 更新记录

### 1.4.1（图标与 macOS 打包修订，2026-12-19）
- **图标适配**：应用图标按 macOS 连续曲率 824 图标网格（画布 1024、图形区 824×824、边距 100、角半径 185）重新烘焙，修复旧图标 alpha 轮廓不符合系统网格、在 macOS 27.3 上被系统自动垫一层浅灰托盘并缩小的问题；窗口图标 `icon-1024.png` 同步更新，Dock/启动台/Finder 均为满幅原生圆角图标
- **DMG 图标**：安装包新增随包分发的卷宗图标 `.VolumeIcon.icns`（挂载后卷宗根显示品牌图标并置 Finder 自定义位）；`package.sh` 改为先制作 UDRW 可写镜像、挂载写入图标后再转换为 UDZO 压缩镜像，并额外为本机 DMG 文件设置 Finder 图标（该文件级图标存于本机扩展属性，不随下载分发）
- **图标工程化**：`build/make_icon.py` 重写为一键可复现管线——Pillow 抠图/居中/缩放，Swift 调用 AppKit `NSBezierPath` 生成与系统一致的连续曲率遮罩，iconutil 合成 iconset 与 icns；小尺寸 alpha 改用面积采样（BOX），消除 LANCZOS 振铃导致的深色杂边
- 安装说明：若启动台仍显示旧占位，是此前 `/Applications` 中 1.0.0 旧版的图标缓存残留；用本版替换后注销重登或等待图标服务刷新即可

### 1.4.0（功能增强 + 工程加固，2026-12-18）
- **发送能力**：新增行尾四选一（无/LF/CR/CRLF，仅作用于文本模式；Hex 为精确字节模式，UI 下拉禁用且管线强制不追加，需要 CRLF 直接写入 Hex 内容；文本模式支持空正文纯心跳帧）；新增 Sum8/Xor8/CRC-8/CRC-16-MODBUS/CRC-16-CCITT 校验和自动追加（标准向量测试覆盖字节序）；新增 UTF-8/GBK/ASCII 编码切换并同时作用于发送与接收
- **接收能力**：新增可配置分隔符的流式分帧（跨包残余拼接、64K 兜底）；Hex 显示支持每 16 字节折行；接收解码重构为通用 `StreamDecoder`（`Decoder.Convert` 有状态解码，GBK 跨片不花屏）
- **效率工具**：新增发送历史（最近 20 条、持久化、下拉回填）、预设指令（命名增删、一键发送、持久化）、会话录制（TX/RX 的 HEX + 转义文本落盘）、收发实时速率（指数平滑）
- **串口增强**：可配置数据位/校验/停止位；`SerialPortCatalog` 自动隐藏配对 tty.* 节点、USB 串口优先排序、可显示全部；`OpenAsync` 3 秒超时，规避 macOS tty.* 等待 DCD 挂起，迟到句柄自动释放
- **网络加固**：TCP 客户端/服务端接入 KeepAlive；每个会话独立写门 + 5 秒写超时；服务端广播改为 `Task.WhenAll` 并行且单客户端失败隔离；修复快速 Stop→Start 时旧 accept 循环 finally 覆盖新一代监听状态的代次竞态（epoch）
- **可维护性**：CI workflow 归位仓库根 `.github/workflows/`（原 `NetAssist/.github/` 不被 GitHub 识别，已用 GitHub API 实证）；`MainViewModel` 注入 `IUiDispatcher` 与可注入 flush ticker，新增 11 个 ViewModel 集成测试（真实 loopback TCP：非法 Hex 不发送、Hex 选 CRLF 也不追加字节、ASCII+CRLF 组包、空正文心跳、协议切换断开、客户端断开回退广播（含模拟 Avalonia 选中项同步回写）、配置往返、历史上限、录制挂钩、分帧跨包、半帧导出）；测试总数 97/97 通过，Release `-warnaserror` 0 警告
- **体验/运维**：保存接收数据返回完整路径且导出合并尚未 flush 的缓存；日志启动清理（14 天 + 50 MB 总量兜底）；配置升级 v1 并自动迁移旧 `AppendNewlineOnSend`；静默已稳定的滚动诊断日志
- **独立代码审查后修复（2 项严重 + 4 项加固，严重项均经变异测试验证）**：① 修复 Hex 模式被默认 LF 静默追加 `0x0A`（行尾仅文本模式生效，UI 禁用 + 管线强制 None 双保险）；② 修复指定客户端断开后广播目标丢失——Avalonia TwoWay `SelectedItem` 绑定在 `Clients.Remove` 时同步把选中项回写为 null，导致 Remove 之后的引用比较恒假、无法回退广播，null 选中态还会被当作广播而可能误发全员；改为 Remove 前捕获 `wasSelected`，并新增模拟绑定回写 null 的回归用例（还原缺陷代码后该用例如期失败）。其余：TCP 服务端 accept 异常退出时关闭并清空残留会话，消除幽灵连接；单播/广播写失败或写超时的客户端立即从会话表剔除并通知 UI；保存导出补入分帧器中尚未遇到分隔符的半帧；录制文件名加毫秒段避免同秒覆盖；测试数据经 `NETASSIST_APPDATA` 环境变量 + `[ModuleInitializer]` 重定向到临时目录，测试不再读写真实 `~/Library/Application Support/NetAssist`
- 清理：删除仓库根目录过期的 `NetAssist.app` 旧构建产物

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
1. 协议选择「串口」，选择串口与波特率（可点「刷新」重新枚举；默认只显示推荐节点，勾选「显示全部节点」可查看 tty.* 与蓝牙串口）
2. 按需设置数据位 / 校验 / 停止位
3. 点击「连接」打开串口；若提示打开超时，请改用同名 cu.* 节点

### 高级发送
- 行尾、校验、编码在发送区同一行选择；组帧顺序为「正文 → 校验 → 行尾」
- 常用指令可在发送区下方「预设指令」中命名保存；「历史」下拉可回填最近发送内容
- 接收区分帧、Hex 折行、编码、录制开关位于接收区工具栏第二行

## 已知限制

- 产物为 Ad-hoc 签名，未经 Apple 公证：首次打开需在「系统设置 → 隐私与安全性」中允许，或执行 `xattr -dr com.apple.quarantine /Applications/NetAssist.app`
- 目前只发布 macOS arm64 产物（Windows / Linux 需自行编译或另行打包）
- UI 尚未引入自动化界面测试；界面行为依赖 97 个单元/集成测试 + 手动冒烟覆盖

## 许可证

MIT License
