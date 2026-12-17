# 声桥 · PhoneAudioBridge

**把 iPhone 的声音，轻巧地接到 Windows 电脑上。**

声桥是一个只做一件事的 WinUI 3 桌面工具：有线时通过数据线走 QuickTime 音频通道，无线时充当 AirPlay 接收器。它不直播、不录屏、不推流，也不在系统里创建常驻服务或虚拟声卡。

![声桥 · 有线连接](docs/screenshots/wired.png)

| 无线 AirPlay（接收器运行中） | 设置与组件状态 |
| --- | --- |
| ![无线 AirPlay](docs/screenshots/wireless.png) | ![设置](docs/screenshots/settings.png) |

## 下载

- **GitHub Releases（V1.0）**：<https://github.com/watyfges/PhoneAudioBridge/releases/tag/v1.0>
- **源码仓库**：<https://github.com/watyfges/PhoneAudioBridge>
- 推荐下载 `PhoneAudioBridge-1.0.0-Slim.zip`（需要本机已有 .NET 10 + Windows App Runtime 2.7）；要拷到别的电脑请用 `PhoneAudioBridge-1.0.0-Portable.zip`（自带运行时）。
- 发行说明与 SHA-256：[docs/releases/v1.0.md](docs/releases/v1.0.md)

## 目录

- [下载](#下载)
- [为什么是声桥](#为什么是声桥)
- [功能](#功能)
- [系统要求](#系统要求)
- [快速开始](#快速开始)
- [绿色便携与系统改动](#绿色便携与系统改动)
- [AirPlay 名称的限制](#airplay-名称的限制)
- [常见问题](#常见问题)
- [从源码构建](#从源码构建)
- [目录结构](#目录结构)
- [验证范围与未验证项](#验证范围与未验证项)
- [开源与许可](#开源与许可)

## 为什么是声桥

常见做法是常驻一个直播 / 投屏客户端，顺带把手机声音放出来。为了“只听声音”而长期运行一套推流、画面合成、互动和虚拟摄像头却并不划算。

声桥把范围收窄到音频，并直接复用两个已经成熟的开源引擎，**不重写 QuickTime、RAOP 或 AirPlay 协议**：

| 部分 | 复用项目 | 声桥做的整合 |
| --- | --- | --- |
| 有线音频 | [Mirract / iPhoneMirror](https://github.com/RayrenSX/iPhoneMirror) 的 QuickTime USB 采集核心（GPL-3.0-only） | 音频-only 分支：**不创建视频解码器、不启动解码线程、不解析/渲染画面**；保留协议所需的视频包计数，让 iPhone 持续送音频；原生 WASAPI 输出到默认设备 |
| 无线音频 | [AirPlayServer](https://github.com/xenos1337/AirPlayServer) v1.4.0 的 `AirPlayCore.dll` / `airplay2dll.dll` | 无边框隐藏宿主窗口 + C# 生命周期封装；隐藏画面，只输出声音；接收器名称、音量、静音、设备与曲目状态接入界面 |
| 界面 | WinUI 3 / Windows App SDK 2.7.2，.NET 10 | 三页界面、自绘标题栏、Mica、设备/驱动检测、状态与错误提示、便携设置存储 |

这样做的收益是：本机不需要 Qt、WPF、Java、GStreamer、FFmpeg 命令行或 Node；有线运行库只有 2 个 DLL + 1 个 USB 配置切换 helper（约 2.0 MB），无线运行库只有 6 个 DLL（约 4.9 MB）。

## 功能

- **有线连接（QuickTime over USB）**
  - 自动发现经 Apple Mobile Device Service（usbmux）连接的 iPhone / iPad。
  - 只采集系统音频，播放到 Windows 当前默认输出设备。
  - 自动检测设备、USB 过滤驱动状态；首次安装驱动有一键入口（UAC）。
  - 音量、静音、聆听计时；插拔自动刷新；启动超时与错误分类提示。
  - 卡在“正在启动”或没有声音时，提示按“解锁亮屏 → 重新插拔 → 重启 iPhone”处理；重启 iPhone 是目前最有效的恢复方式（真机实测）。
  - 设置页提供“恢复原生”入口：一键移除 libusb0 过滤绑定，让 iPhone 回到 Apple 原生 USB 驱动。
  - 连接与未连接时主卡片高度一致（播放条常驻，未连接时置灰），不会在开始聆听时跳动。
- **无线连接（AirPlay）**
  - 接收器名称、开关、音量、静音；关闭接收器即释放 TCP 5001 / 7001 端口并撤销 mDNS 广播。
  - 等待连接 / 正在广播 / 已连接状态，曲目信息（发送方提供时）。
  - 屏幕镜像与 AirPlay 音频（音乐 / 播客等）共用同一个接收器；画面不显示。
- **体验**
  - 小巧的 WinUI 3 界面，跟随 Windows 深浅色与 Mica；高 DPI 自适应。
  - 单实例；再次启动会唤起已有窗口。
  - 音量、静音、接收器名称、窗口设置保存在程序目录的 `data\settings.json`。
  - 无遥测、无联网更新、无云端上传。

## 系统要求

- **Windows 11 x64**（Windows 10 19041+ 未实机验证，可能可用；不支持 ARM64 / x86）。
- **发行包二选一**
  - **Slim（解压约 49 MB，ZIP 约 17 MB）**：需要电脑已安装 .NET 10 Desktop Runtime 与 Windows App Runtime 2.7 x64。
  - **Portable（解压约 182 MB，ZIP 约 73 MB）**：自带 .NET 10 与 Windows App SDK 运行时，解压即用（无需安装运行时）。
- **有线模式**
  - 一根支持数据传输的 Lightning / USB-C 数据线。
  - 已安装 Apple Mobile Device Service（Apple Devices 或 iTunes 自带）并正在运行。
  - 首次使用，需要为当前 iPhone 安装一次 **libusb0 过滤驱动**（随包提供，管理员权限；只此一次，不改 Apple 父驱动，不用 Zadig）。见[快速开始](#快速开始)。
- **无线模式**
  - 电脑已安装 Apple Bonjour for Windows（Apple Devices / iTunes 通常已带）。声桥不会安装 Bonjour；若服务处于停止状态，开启接收器时会请求一次管理员许可来启动已有的 `Bonjour Service`。
  - iPhone 与电脑在**同一个可互通的局域网**；首次启动接收器时如 Windows 防火墙询问，请允许“专用网络”。需要放行入站 **TCP 5001 与 7001**（不是 5000 / 7000）。

## 快速开始

### 有线连接

1. 双击 `PhoneAudioBridge.exe`，停留在“有线连接”页。
2. 用数据线连接 iPhone，**解锁屏幕**，在“要信任此电脑吗？”提示中轻点“信任”，必要时输入锁屏密码。
3. 如列表中出现 iPhone，而界面提示“需要安装 USB 驱动”：
   - 点击 **安装驱动**；在 UAC 提示中选“是”。
   - 随包安装脚本会校验 libusb0 文件哈希，把 libusb0 作为上过滤驱动绑定到当前 Apple USB 父设备；按 PowerShell 窗口的提示完成，再关闭窗口。
   - **重新插拔数据线**，回到声桥点“刷新”或稍等几秒。
4. 在“连接的 iPhone”里选中设备，点击 **开始聆听**。电脑默认扬声器会开始播放手机的系统声音。
5. “停止聆听”会结束 QuickTime 会话并恢复 Apple USB 配置。退出声桥时也会自动停止。

> 首次进入 QuickTime 模式时 iPhone 的 USB 接口会短暂切换；如果 iPhone 上出现提示或电脑短暂重新枚举设备，属于正常现象。
>
> **卡在“正在启动…”或没有声音？** 先解锁 iPhone 并保持屏幕常亮 → 重新插拔数据线 → 重启 iPhone（重启后若出现“信任”提示，请重新确认）。QuickTime 握手对锁屏和手机状态很敏感，这是当前有线方案最不稳定的一步；实测重启 iPhone 后即可恢复。

### 无线连接

1. 打开“无线 AirPlay”页，开启 **AirPlay 接收器**；接收器名称默认是 `PhoneAudio Bridge`。
2. 若 Apple Bonjour 已安装但服务未运行，Windows 会弹出一次“用户账户控制”，请选“是”让声桥启动它。启动后接收器开始广播（TCP 5001 / 7001）。
3. 在 iPhone 上：
   - 打开 **控制中心 → 屏幕镜像**，选择 **PhoneAudio Bridge**（这会把手机系统声音一起送到电脑；画面不显示）；或
   - 在音乐 / 播客等支持 AirPlay 输出的 App 中，把音频输出目标选为 **PhoneAudio Bridge**。
4. 在声桥上调节音量和静音；声音从 Windows 默认输出设备播放。
5. 关闭接收器开关会立即停止接收并关闭相关端口。

> 无线模式有约 1–2 秒缓冲延迟，适合听歌、听视频声音；不适合节奏游戏或需要音画严格同步的实时监听。部分带 DRM 的内容可能限制 AirPlay 音频路由。

## 绿色便携与系统改动

声桥刻意避免“住进系统”：

- **不安装 MSIX、不注册开机启动、不创建计划任务、不创建后台服务、不安装虚拟声卡**。
- 主程序以 `asInvoker` 运行；只有两种操作会请求管理员权限，且均由界面上的明确按钮触发：
  1. 首次为 iPhone 绑定 libusb0 过滤驱动（随包脚本，UAC）；
  2. 启动 Windows 中已安装但停止的 Apple Bonjour 服务（UAC，通过 `--ensure-bonjour` 临时提权助手完成；主界面不提权）。
- 设置和本地诊断日志保存在程序目录的 `data\` 下；程序搬走或删除 `data\` 即清空个人数据。有线日志在下次启动时如超过 1 MB 会自动重来。
- 安装 libusb0 驱动后，如想恢复 iPhone 的原生 USB 驱动：在 **设置 → USB 过滤驱动** 点 **恢复原生**，按 UAC 提示执行随包卸载脚本，然后重新插拔 iPhone。它只移除 Apple USB 父设备上的 libusb0 过滤绑定，不会删除系统中其他程序共用的 libusb0 运行库；也可以手动以管理员身份运行 `driver\Uninstall-WiredAudioFilter.ps1`。具体见 [有线引擎集成说明](engine/WiredCapture/INTEGRATION.md)。
- 声桥不会卸载或改动 Apple 的 Bonjour 服务、Apple Mobile Device Service 或系统默认音频设备。若声桥启动了 Bonjour，该服务会按 Windows 原有启动类型继续存在。
- `docs\`、`engine\` 与 `licenses\` 里的内容不参与运行，可以单独保留作源码/许可资料。

## AirPlay 名称的限制

AirPlayCore 的原生名称校验**明确拒绝汉字 / 中文码点**（见其 `IsChineseCodePoint`）；如果传入中文，底层会静默改成默认的 `AirPlay Receiver`。声桥因此：

- 默认名称是 **PhoneAudio Bridge**，可以在停止接收器后修改；
- 名称最长 24 个字符且不超过 50 个 UTF-8 字节，不支持中文，只建议使用英文字母、数字、空格和常见标点；
- 在输入框下方实时校验并提示；应用层与原生校验一致，不会再静默回退。

## 常见问题

**有线：一直显示“等待 iPhone 连接”**

- 确认数据线支持传输（不是纯充电线），换一个 USB 接口或线材。
- 解锁手机并在弹窗中点“信任”；看“设置 → 组件状态”里 Apple Mobile Device Service 是否运行。
- 无手机的电脑不能安装过滤驱动；先连接手机，再点“安装驱动”。安装或换线后请重新插拔。
- 仍失败时查看 `data\logs\wired.log` 和设置页的“重新检测”。

**有线：开始聆听失败 / 很快断开**

- 确保 iPhone 已解锁、屏幕亮起；锁屏时 QuickTime 通常无法开始。
- **卡在“正在启动…”或没有声音时：先解锁亮屏，再重新插拔数据线；仍不行就重启 iPhone。** 重启后若出现“信任”提示请重新确认。这是当前方案最有效的恢复手段（真机实测）。
- 确认“设置 → 组件状态”里 USB 过滤驱动为“已安装”且当前设备已绑定。
- 换用不同 USB 接口或数据线；避免经过无外接电源的 Hub。
- 查看“连接帮助”中的说明与 `data\logs\error.log`。

**有线：已连接，界面却提示“需要安装驱动”？**

- 这通常只会在 USB 正在切换/重新枚举时短暂出现，或在旧版本中于聆听中误报。当前版本在聆听或切换期间不会重新探测 USB 配置，也不会在聆听时显示安装提示；如果仍看到，先点“刷新”或到设置页点“重新检测”。
- 驱动已经“已安装”时不要重复安装。若确实需要恢复原生驱动，使用设置页的“恢复原生”按钮。

**如何把 iPhone 恢复到原来的 Apple USB 驱动？**

- 打开声桥 **设置 → USB 过滤驱动**，点击 **恢复原生**，确认后按 UAC 提示执行卸载脚本。完成后重新插拔 iPhone。
- 这会移除 Apple USB 父设备上的 libusb0 过滤绑定；不会删除系统里其他程序共用的 libusb0 运行库。恢复后、在重新安装驱动之前，有线聆听不可用。确认卸载时不能正在聆听（按钮会自动禁用）。
- 也可以手动以管理员身份运行 `driver\Uninstall-WiredAudioFilter.ps1`。

**无线：iPhone 的 AirPlay / 屏幕镜像列表里找不到电脑**

- 两者必须处于同一局域网，且路由器没有启用“AP 隔离”。
- 看“设置 → 组件状态”：Apple Bonjour 必须为“运行中”；若不是，点“启动”并允许 UAC。
- Windows 防火墙允许 `PhoneAudioBridge.exe` 在专用网络入站，至少放行 TCP 5001 和 7001；mDNS 的 UDP 5353 由 Bonjour 的 `mDNSResponder.exe` 处理。
- 关闭其他 AirPlay 接收软件（如 抖音直播伴侣、AirPlayServer、Shairport 等），避免 5001 / 7001 端口占用。
- 若刚刚修改过接收器名称，请关闭再开启接收器，让广播刷新。

**无线：能连上但没有声音**

- 在声桥里取消静音、调高音量；检查 Windows 默认输出设备。
- 用音乐 / 播客 App 的 AirPlay 输出试试；某些 App 的 DRM 内容不允许 AirPlay 音频路由，此时可改用屏幕镜像。
- 屏幕镜像时声音与画面一起发送；画面不会显示，这是刻意设计。

**无线：提示另一个程序占用端口**

- 声桥使用 TCP **5001、7001**；关闭其他接收器后重试。此类错误会在几秒内显示在无线页和状态胶囊中。

**声桥可以卸载吗？**

- 这是绿色便携程序：退出后删除整个程序文件夹即可（`data\` 随文件夹一起删除）。
- 若安装过 libusb0 过滤驱动，可在“设置 → USB 过滤驱动”点“恢复原生”，或按上文运行 `Uninstall-WiredAudioFilter.ps1` 移除绑定。Bonjour 是电脑原本已安装的系统组件，声桥不负责卸载。

## 从源码构建

### 环境

- Windows 11 x64；
- .NET 10 SDK；
- 网络可访问 NuGet（首次还原 Microsoft.WindowsAppSDK 2.7.2 与 BuildTools 10.0.26100.4654）。

本机验证使用 .NET SDK 10.0.405、Windows 11 26300、Windows App SDK 2.7.2（组件引用 `WinUI` + `Runtime`）。不需要 Visual Studio IDE、Node.js 或本机 Windows SDK 10.0.22000 之外的额外安装。

### 构建发行包

```powershell
cd D:\coding\iPhoneAudio\new
.\build.ps1 -Mode Both
```

可选参数：

```powershell
.\build.ps1 -Mode Slim       # 只构建约 49 MB 的框架依赖包
.\build.ps1 -Mode Portable   # 只构建自带运行时的便携包
.\build.ps1 -DotnetPath 'C:\path\to\dotnet.exe'
```

脚本执行 Release 构建并发布到 `dist\PhoneAudioBridge-1.0.0-Slim` 与 `dist\PhoneAudioBridge-1.0.0-Portable`，复制 README、使用说明、许可文件，生成 ZIP 与 `.sha256`，并验证发布目录包含 `PhoneAudioBridge.pri` 和 `*.xbf`。

### 手工命令

```powershell
$dotnet = 'C:\path\to\dotnet.exe'
& $dotnet publish .\src\PhoneAudioBridge\PhoneAudioBridge.csproj `
  -p:PublishProfile=Slim -p:Platform=x64 -o .\dist\PhoneAudioBridge-1.0.0-Slim
& $dotnet publish .\src\PhoneAudioBridge\PhoneAudioBridge.csproj `
  -p:PublishProfile=Portable -p:Platform=x64 -o .\dist\PhoneAudioBridge-1.0.0-Portable
```

> **不要省略发布修正目标。** 未打包的 WinUI 应用在 `dotnet publish` 时默认不会带上 `PhoneAudioBridge.pri` 和编译后的 `*.xbf`，发布版会在 `Microsoft.UI.Xaml.dll` 中直接崩溃。项目里的 `IncludeWinUIAppResourcesInPublish` 目标已经补上；`build.ps1` 也会校验它们存在。

## 目录结构

```text
new/
├─ src/PhoneAudioBridge/            正式 WinUI 3 应用
│  ├─ App.xaml(.cs)                 应用、单实例、UAC --ensure-bonjour 助手
│  ├─ MainWindow.xaml(.cs)          自绘标题栏、Mica、导航
│  ├─ Pages/                        WiredPage / WirelessPage / SettingsPage
│  ├─ Controls/                     StatusPill、Equalizer（音频活跃时才动画）
│  ├─ Services/                     AppController、BonjourService、设置、驱动检测
│  ├─ Engines/                      AirPlay 隐藏宿主窗口
│  ├─ Models/                       UI 状态与设置模型
│  ├─ Properties/PublishProfiles/   Slim / Portable 发布配置
│  └─ Assets/                       图标（含生成脚本 tools/Generate-PhoneAudioIcon.py）
├─ engine/
│  ├─ AirPlayReceiver/              AirPlay 接入封装、运行库、冒烟测试与证据、许可
│  └─ WiredCapture/                 音频-only 原生核心、源码、运行库、驱动脚本、证据、许可
├─ licenses/                        聚合的开源许可与第三方声明
├─ docs/                            测试报告、截图
├─ dist/                            构建出的发行包（ZIP / 文件夹）
├─ build.ps1                        一键构建与发布
├─ 使用说明.md                      给最终用户的精简说明（设置页会打开它）
├─ LICENSE / NOTICE                  GPL-3.0-only 与版权声明
└─ THIRD_PARTY_NOTICES.md           第三方组件与许可索引
```

开发机上的 `v1.0.0/` 是用户原有的 QuickTime 参考发行包，本项目没有修改它，也未纳入版本库；旧上级目录中的文件未读取、未修改。

## 验证范围与未验证项

完整记录见 [docs/TEST-REPORT.md](docs/TEST-REPORT.md)。摘要：

- **已真机验证（有线）**：iPhone 18,3 / iOS 27.3，经 USB 与 libusb0 过滤驱动连接；修复后端选择与 helper 后，重启 iPhone 成功进入聆听。日志显示 `audio_packets` 从 0 持续增长到 8000+，`video_frames` 仅计数不解码；界面显示“正在聆听 iPhone”，用户确认电脑出声。证据见 [docs/evidence/wired-real-device-success.txt](docs/evidence/wired-real-device-success.txt)。
- **已验证（无真机部分）**：WinUI 3 Slim 发布版可启动（Portable 同配置构建，上一轮同配置构建已通过启动校验）；三页界面、Mica、高 DPI、单实例；AirPlay 接收器启停与端口释放；真实多播 mDNS 广播（名称修正为 `PhoneAudio Bridge`）；AirPlay 隐藏画面；驱动安装脚本的哈希校验 / 预检；AirPlay 47 项冒烟、有线 18 项无设备测试与合成 PCM→WASAPI 冒烟。
- **调试期间发现并修复**：① UsbDk 被误选导致 -2101；② 漏打 `iPhoneMirror.UsbConfigurationSwitch.exe` 导致 -2102；③ 聆听中重探测驱动导致“正在聆听却提示安装驱动”；④ 连接/未连接时主卡片高度跳动。另外 QuickTime 握手对锁屏/手机状态敏感，重启 iPhone 后才恢复，这是已知不稳定点。
- **仍未验证**：真机 AirPlay 音频/镜像会话；驱动“恢复原生”脚本的实际执行（为不破坏当前真机可用状态，仅验证入口可见、确认框与脚本预检）；Windows 10；防火墙首次放行；真实 Bonjour 服务在 UAC 批准后的自动启动（本机 Bonjour 现在已是运行状态）。
- 开发环境是 Windows 11 26300 x64、175% DPI。

**建议首次使用前**：先在设备管理器中确认 Apple Mobile Device Service 正常，再用一台 iPhone 按“快速开始”逐步验证。详细排错与原始证据都在 `engine/*/smoke/` 与 `docs/TEST-REPORT.md`。

## 开源与许可

声桥应用及整合代码以 **GPL-3.0-only** 发布（因为整体链接了 GPL-3.0 的 WiredAudioEngine 与 AirPlayCore 中的 PlayFair 组件）。主要第三方：

- **Mirract / iPhoneMirror**（有线核心派生）：GPL-3.0-only，修改源码与差异见 `engine/WiredCapture/native/`、`audio-only.patch`；`licenses/WiredCapture/` 含完整许可与源码可得性说明。
- **AirPlayServer v1.4.0**：MIT；其随附 FFmpeg（LGPL-2.1+）、libplist（LGPL-2.1+）、SDL2（zlib）、ALAC（Apache-2.0）、mDNSResponder/axTLS/curve25519（BSD-3）、http_parser（MIT）、ed25519（zlib）及 **PlayFair（GPL-3.0）** 的声明见 `licenses/AirPlayReceiver/`。**PlayFair 的 GPL 义务也适用于再分发。**
- **libusb / libusb-win32**：LGPL-2.1+ / LGPL-3.0（驱动辅助工具历史 GPL 部分），源码归档在 `licenses/WiredCapture/source/`；驱动负载哈希与来源见 `engine/WiredCapture/driver`。
- **Windows App SDK 2.7.2 / .NET 10**：Microsoft 许可与第三方声明见 `licenses/WindowsAppSDK/`、`licenses/dotnet/`。
- **Apple Bonjour**：系统既有组件，不随声桥分发；安装来源为 Apple Devices / iTunes。

完整索引与再分发注意事项见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)、[NOTICE](NOTICE) 和 `licenses/README.md`。**如果你要二次分发或商用，请先阅读 PlayFair 与 GPL 条款，并保留本仓库源码或书面源码提供承诺。**
