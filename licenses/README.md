# 许可见解与索引

本目录汇总声桥发行包中第三方组件的许可与声明。声桥本身以 **GPL-3.0-only** 发布；见仓库根目录 `LICENSE`、`NOTICE` 与 `THIRD_PARTY_NOTICES.md`。

| 子目录 | 内容 |
| --- | --- |
| `AirPlayReceiver/` | AirPlayServer v1.4.0（MIT）、其内嵌 PlayFair（GPL-3.0）、FFmpeg（LGPL-2.1+）、libplist、SDL2、ALAC、mDNSResponder、axTLS、curve25519、http_parser、ed25519 等；含来源与再分发说明 |
| `WiredCapture/` | Mirract / iPhoneMirror 的 GPL-3.0 许可、libusb（LGPL-2.1+）、libusb-win32、源码可得性说明、libusb / libusb-win32 源码归档 |
| `WiredDriver/` | libusb-win32 1.2.6.0 安装工具负载的 GPL/LGPL 声明 |
| `WindowsAppSDK/` | Microsoft Windows App SDK 2.7.2 / WinUI 的许可与第三方声明（Portable 包重分发运行库时必需） |
| `dotnet/` | Microsoft .NET 10 runtime 的许可与第三方声明（Portable 包重分发运行时） |

## 重要再分发提醒

- **PlayFair 是 GPL-3.0**；包含 AirPlayCore 的整体分发必须遵守 GPL-3.0，并提供对应源码或有效书面提供承诺。上游源码与说明见 `licenses/AirPlayReceiver/README.md` 以及 AirPlayServer 仓库。
- **WiredAudioEngine 是 Mirract 的 GPL-3.0 派生作品**；修改后的对应源码在 `engine/WiredCapture/native/`，本仓库就是源码提供。如果只分发 `dist\` 的二进制 ZIP，你需要同时提供该源码或有效书面提供承诺。
- **libusb / libusb-win32 为 LGPL**；源码归档在 `WiredCapture/source/`。
- 不要移除本目录或程序内的许可文件。二次分发或商用前请核对每个上游的许可原文与版本。

本目录中的声明来自各上游项目或随包提供的构建产物，不是法律意见。
