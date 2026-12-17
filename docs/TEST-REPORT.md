# 声桥 1.0.0 · 验证记录

验证日期：2026-12-17（Asia/Shanghai）

## 结论速览

声桥已完成 WinUI 3 应用、有线 QuickTime 音频与无线 AirPlay 接收的整合，并做了真实 iPhone 的有线调试。**有线模式已在真机上实际出声**；无线 AirPlay 仍只做了引擎/广播/启停验证，没有真机 AirPlay 会话。

| 范围 | 结果 |
| --- | --- |
| WinUI 3 构建、Slim / Portable 发布、启动 | 通过；最终修复版 Slim 已实际启动并操作（Portable 同配置构建，未单独启动） |
| 有线真机：USB / libusb0 / QuickTime / WASAPI 出声 | **通过**（iPhone 18,3 / iOS 27.3，重启 iPhone 后成功，audio_packets 0→8000+） |
| 有线：驱动安装 / 绑定 | 真机安装成功；`UpperFilters=libusb0`，服务运行 |
| 有线：驱动“恢复原生”脚本 | UI 入口和确认框已验证；**未实际执行卸载**（不破坏当前可用环境） |
| 有线：后端选择 / helper / 界面状态误报 | 已定位并修复（见下） |
| AirPlay 引擎启停、隐藏画面、端口、mDNS | 通过（引擎冒烟 + 声桥发布版实测启停/端口/mDNS） |
| 真机 AirPlay 音频 / 镜像 | **未验证**（没有做真机 AirPlay 会话） |
| Windows 10、防火墙首次放行、UAC 批准后 Bonjour 启动 | **未验证** |

## 环境

- Windows 11 26300 x64，16 逻辑 CPU，交互桌面 175% DPI。
- 构建：.NET SDK 10.0.405；Microsoft.WindowsAppSDK.WinUI 2.7.2 + Runtime 2.7.2 组件包；Windows SDK BuildTools 10.0.26100.4654；目标 `net10.0-windows10.0.19041.0`。
- 真机：iPhone 18,3，iOS 27.3，USB 连接；Apple Mobile Device Service 运行；libusb-win32 运行库 1.4.0.0 + `libusb0` 服务；Apple USB 父设备 `UpperFilters=libusb0`、`LowerFilters=AppleLowerFilter`。
- 系统另装有 Red Hat UsbDk 1.0.22（其它软件带来，`UsbDk` 服务运行中）；这正是第一轮 -2101 的诱因。
- Apple Bonjour 服务当前运行（调试期间由用户启动）。

## 最终构建与发布

| 产物 | 文件数 | 解压大小 | ZIP | 启动 |
| --- | ---: | ---: | ---: | --- |
| `PhoneAudioBridge-1.0.0-Slim` | 107 | 约 49 MB | 约 17 MB | PASS（实际启动/操作） |
| `PhoneAudioBridge-1.0.0-Portable` | 524 | 约 182 MB | 约 73 MB | 未单独启动（同代码/同配置；上一轮同配置构建已通过启动校验） |

> 精确文件大小与 SHA-256 以最终 `dist\*.zip.sha256` 和 `build.ps1` 输出为准。发布包包含 `WiredAudioEngine.dll`、`libusb-1.0.dll` 和 **`iPhoneMirror.UsbConfigurationSwitch.exe`**（三者必须同目录）；缺少 helper 会导致 -2102。

## 有线真机调试记录

实际链路：iPhone → Apple USB 父设备 → libusb0 上过滤驱动 → QuickTime 配置切换 helper → `configuration=5`、interface 2 → QuickTime 握手 → 48 kHz PCM → 引擎内 WASAPI 默认输出。视频包只计数，不解析、不排队、不解码、不渲染。

### 复现过的 4 个问题与修复

1. **误选 UsbDk，-2101 `Apple USB device not found by serial or physical port`**
   - 系统装有其它软件带来的 UsbDk。上游在不安全过滤栈顺序里把 UsbDk 排在 libusb0 前；UsbDk 只看到普通配置的 Apple 父设备（`quicktime_descriptor=false`），赢下预检后在配置切换时失败，且没有 worker 级跨后端重试。
   - 修复：libusb0 过滤栈下后端顺序改为 `libusb1 → libusb0 → usbdk`；非 libusb0 后端在普通 Apple 配置下被拒绝预检；只有实际安装了 UsbDk 才尝试。
   - 验证：日志出现 `order=libusb1,libusb0,usbdk`，libusb1 target_not_found 后直接选 libusb0，无 usbdk attempt。

2. **缺少 `iPhoneMirror.UsbConfigurationSwitch.exe`，-2102 `USB configuration helper is missing`**
   - 音频-only 精简构建只编了 DLL，漏了上游用于 QuickTime 配置切换/重新枚举的 helper。
   - 修复：按上游 recipe 构建 helper 并随包提供；`runtime/manifest.json` 现在列出 3 个文件。
   - 验证：`usb_configuration_helper operation=activate exit_code=0`，`libusb0_quicktime_open claim=success configuration_initialized=true configuration=5 interface=2 exact_serial=true`。

3. **iPhone 锁屏时握手无响应，-116 / 长时间无 PING**
   - QuickTime 端点打开成功，但手机没有发 PING/数据；`usb_reads` 空读、写超时 -116。重启 iPhone 后同一套代码成功进入 `Streaming`。
   - 处理：错误文案与页面提示明确要求“解锁亮屏 → 重新插拔 → 重启 iPhone（重启后重新确认信任）”；不把锁屏误报成驱动问题。
   - 真机成功证据：13:02:24 启动，13:02:26 helper activate，随后 `audio_packets` 持续增长；13:04:52 时 `video_frames=8655, audio_packets=6770`，13:05:20 `qt_audio_sample packet=8075`；界面“正在聆听 iPhone”，用户确认电脑扬声器实际出声。摘录见 `docs/evidence/wired-real-device-success.txt`。

4. **聆听中错误显示“需要安装驱动” + 主卡片高度跳动**
   - 旧驱动状态逻辑在 QuickTime 配置已激活时再次调用 libusb0 探测；此时设备故意不在普通 Apple 配置，探测返回 false，UI 一边显示“正在聆听”一边显示安装提示。自动刷新/设置页“重新检测”可能在配置切换期间触发同一问题。
   - 修复：聆听或切换期间不调用 USB 配置探测，只信注册表绑定状态；聆听时强制隐藏安装提示；只有“未安装”才显示安装按钮。
   - 卡片布局：播放条改为常驻（未聆听时置灰），`HeroDescription` 单行截断，错误 InfoBar 移出主卡片；连接/未连接时卡片高度一致，不再在开始/停止时跳动。
   - 另修复：自动刷新在配置切换期间遇到 -10 时不再更新驱动状态、不再造成误报。

### 驱动“恢复原生”入口

- 设置页在驱动已绑定时显示 **恢复原生** 按钮；点击后弹出确认框，再以 UAC 提权运行随包 `driver\Uninstall-WiredAudioFilter.ps1`。
- 脚本只移除 Apple USB 父设备上的 libusb0 过滤绑定，不删除系统共享的 libusb0 运行库/服务；完成后需重新插拔 iPhone；在重装驱动之前有线模式不可用。正在聆听时按钮自动禁用。
- 为避免破坏当前真机可用状态，本次只验证了入口可见、确认框和脚本预检，**没有实际执行卸载**。

## 界面验证

- 三个页面（有线连接 / 无线 AirPlay / 设置）、Mica、自绘标题栏、高 DPI 均在 2150×1460 和用户缩放后的 2371×1393 窗口上实测；截图见 `docs/screenshots/`。
- 有线页新增常驻播放条（未聆听置灰）、错误/提示区移到卡片外、“卡在启动或没有声音”提示卡；连接与未连接时 hero 卡片高度一致。
- 设置页驱动状态在真机路径上显示“已安装”，并提供“恢复原生”入口；聆听时该入口禁用。
- 修复了一个最终测试期间出现的误报：由于测试启动时 iPhone 锁屏，USB 重新枚举与驱动探测竞争，旧版本曾把“正在聆听”和“需要安装驱动”同时显示；新版本已禁止聆听中重探测并隐藏安装提示。
- AirPlay 名称限制仍有效：原生核心拒绝中文；默认 `PhoneAudio Bridge`，应用层同步校验。

## AirPlay 验证

- 引擎来源 xenos1337/AirPlayServer v1.4.0；运行库 6 个 DLL（5,047,296 B，上游 SHA-256 校验通过）。
- 冒烟 47/47：隐藏宿主、Start→Running、TCP 5001/7001、真实多播 mDNS、重命名、音量/静音、Stop 关闭端口、二次启停；`--visible-host` 36/36 证明画面子窗口保持隐藏。
- 声桥发布版：UIA 打开接收器后 5001/7001 由声桥进程持有，mDNS 广播 `Phone Audio Bridge`；关闭后端口释放。测试使用了临时用户态 mDNS（不随包，已清理）和真实 Bonjour 运行态；未做真机 AirPlay 会话。
- 资源（引擎空闲，隐藏 renderer）：WS 约 91 MB、private 约 55 MB、CPU 约 0.5% 单核；声桥空闲 WS 约 206 MB，AirPlay 广播/录音期间约 246 MB（包含 WinUI/.NET）。
- 未验证：真机 AirPlay 音频/镜像出声、元数据/封面、断线重连、防火墙实际放行。

## 未完成 / 后续建议

1. 用 iPhone 实测 AirPlay 屏幕镜像和音乐输出（目前没有真机会话）。
2. 在真实交互桌面实际执行一次“恢复原生”，确认卸载后的 USB 配置和重新安装流程。
3. Windows 10 / ARM64 / 防火墙首次放行未验证。
4. QuickTime 方案对锁屏敏感，重启 iPhone 是已知恢复手段；若未来 iOS 更新再次改变握手，优先查 PING/pairing。

## 复现与证据

```powershell
.\build.ps1 -Mode Both -DotnetPath <dotnet.exe>
.\engine\WiredCapture\smoke\run-smoke.ps1
.\engine\AirPlayReceiver\smoke\run-smoke.ps1
```

- `docs/evidence/wired-real-device-success.txt`：真机成功日志摘录（后端、helper、音频包增长）。
- `docs/evidence/wired-handshake-error.png`：锁屏握手超时时的界面提示。
- `engine/WiredCapture/smoke/evidence.txt` 与 `evidence-backend-fix.txt`：C# harness、backend 选择、helper、live probe、合成 PCM。
- `engine/AirPlayReceiver/smoke/evidence*.txt`：47/47 等 AirPlay 证据。
- 完整真机日志仅用于本次开发机调试，未随发行包保留；`docs/evidence/` 提供摘录与错误截图。
