# 第三方组件与许可索引

声桥应用整体以 **GPL-3.0-only** 发布。各组件仍保留其各自许可；本文件只做索引，完整文本在 `licenses/`。

| 组件 | 来源 / 版本 | 许可 | 在声桥中的用途 | 声明位置 |
| --- | --- | --- | --- | --- |
| 声桥界面与整合代码 | 本项目 | GPL-3.0-only | WinUI 3 界面、控制器、打包、文档 | `LICENSE`、`NOTICE`、`src/` |
| WiredAudioEngine.dll（Mirract Core 音频-only 派生） | RayrenSX/iPhoneMirror，commit `641c55bc…`，v1.8.6-pre2 | GPL-3.0-only | 有线 QuickTime 采集、内建 WASAPI 输出 | `licenses/WiredCapture/`、`engine/WiredCapture/native/` |
| iPhoneMirror.UsbConfigurationSwitch.exe | RayrenSX/iPhoneMirror，commit `641c55bc…`，`src/Core/tools`（未修改） | GPL-3.0-only | 有线 QuickTime USB 配置切换 / 重新枚举 helper；必须与 WiredAudioEngine.dll 同目录 | `licenses/WiredCapture/`、`engine/WiredCapture/native/src/Core/tools/` |
| AirPlayCore.dll / airplay2dll.dll | xenos1337/AirPlayServer v1.4.0（AirPlayServerLib 及其上游） | AirPlayServer MIT；内含 PlayFair **GPL-3.0** 等 | 无线 AirPlay / RAOP 接收 | `licenses/AirPlayReceiver/`、`licenses/README.md` |
| FFmpeg runtime（avcodec-62 / avutil-60） | AirPlayServer v1.4.0 官方便携包 | LGPL-2.1-or-later（构建为 `--disable-gpl --disable-version3`） | AirPlay 音频 / 视频解码运行库 | `licenses/AirPlayReceiver/ffmpeg/` |
| libplist / mDNSResponder / SDL2 / ALAC / axTLS / curve25519 / http_parser / ed25519 | 随 AirPlayServer v1.4.0 | LGPL-2.1+ / BSD-3 / zlib / Apache-2.0 / MIT 等 | AirPlay 协议与播放 | `licenses/AirPlayReceiver/` |
| libusb 1.0.29 / libusb-win32 1.2.6.0 | libusb / libusb-win32 上游 | LGPL-2.1+（驱动辅助工具历史 GPL 部分） | 有线 USB 传输、过滤驱动安装工具 | `licenses/WiredCapture/`、`licenses/WiredDriver/` |
| Windows App SDK 2.7.2 / WinUI | Microsoft | Microsoft 软件许可与第三方声明 | WinUI 3 窗口与控件；Portable 包自带运行时 | `licenses/WindowsAppSDK/` |
| .NET 10 runtime | Microsoft | MIT 及第三方声明 | Slim 包依赖 / Portable 包自带 | `licenses/dotnet/` |
| Apple Bonjour / Apple Mobile Device Service | Apple（系统已有组件，声桥不重分发） | Apple 软件许可 | 局域网发现 / usbmux 设备枚举 | 不随包分发；安装来源为 Apple Devices / iTunes |

## 再分发前请注意

1. **PlayFair（AirPlayServerLib 内）是 GPL-3.0。** 因而包含 `AirPlayCore.dll` 的整体分发需要遵守 GPL-3.0 的源码提供要求。`licenses/AirPlayReceiver/README.md` 有上游说明与源码位置。
2. **WiredAudioEngine.dll 是 Mirract 的 GPL-3.0 派生作品。** 修改源码在 `engine/WiredCapture/native/`；本仓库即对应源码。如果只分发编译包，请附带源码或有效书面提供承诺。
3. **FFmpeg 为 LGPL 构建。** 不要移除其许可声明；如修改 FFmpeg 本身，按 LGPL 要求提供修改后的源码。
4. 驱动脚本使用 libusb-win32 1.2.6.0 负载；脚本在运行前校验 SHA-256，源归档在 `licenses/WiredCapture/source/`。
5. Windows App SDK 与 .NET 的运行库随 Portable 包重分发；请保留 `licenses/WindowsAppSDK/` 与 `licenses/dotnet/` 中的 Microsoft 声明。

上游 URL：

- Mirract / iPhoneMirror：<https://github.com/RayrenSX/iPhoneMirror>
- AirPlayServer：<https://github.com/xenos1337/AirPlayServer>
- libusb：<https://github.com/libusb/libusb>
- libusb-win32：<https://sourceforge.net/projects/libusb-win32/>

本表不是法律意见；二次分发 / 商用前请核对各上游许可原文与版本。
