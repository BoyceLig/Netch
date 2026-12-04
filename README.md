# 个人自用，随缘更新
<p align="center"><img src="https://github.com/NetchX/Netch/blob/main/Netch/Resources/Netch.png?raw=true" width="128" /></p>

<div align="center">

# Netch
A simple proxy client

[![](https://img.shields.io/badge/自用版本Telegram-讨论组-green?style=flat-square)](https://t.me/+Se4RSc06w8QK1HiS)
[![](https://img.shields.io/badge/源Telegram-讨论组-green?style=flat-square)](https://t.me/netch_group)
[![](https://img.shields.io/badge/自用版本Telegram-公告板-blue?style=flat-square)](https://t.me/ClashR_for_Windows_Channel)
[![](https://img.shields.io/badge/源telegram-公告版-blue?style=flat-square)](https://t.me/netch_channel)
[![](https://img.shields.io/github/downloads/BoyceLig/Netch/total.svg?style=flat-square)](https://github.com/BoyceLig/Netch/releases/download/1.9.9/Netch.v1.9.9.7z)
[![](https://img.shields.io/github/v/release/BoyceLig/Netch?style=flat-square)](https://github.com/BoyceLig/Netch/releases)
</div>

## 功能

Netch 是面向 Windows x64 的代理客户端，可以按进程、路由或本地代理入口处理流量。

- `ProcessMode`：通过 Netfilter 驱动处理指定进程的流量。
- `ShareMode`：通过 pcap2socks 和 WinPcap / Npcap 共享网络；可选择随附模式文件，或编辑模式源文件调整规则。
- `TunMode`：通过 WinTUN 虚拟网卡处理流量，支持双栈路由和启动失败清理。
- 支持订阅更新、剪贴板导入、节点编辑和分享、手动及定时延迟测试。
- 主窗口分别显示核心运行状态、节点直连延迟和代理 HTTP 连通结果。
- UDP / NAT 类型及 FullCone 能力取决于协议、服务器和网络环境。

本文说明当前源码的功能。已发布压缩包可能早于这些改动，请以 [Releases](https://github.com/BoyceLig/Netch/releases) 中的发布说明为准。

## 协议与核心

当前支持的节点类型包括：HTTP、SOCKS5、Shadowsocks、ShadowsocksR、VMess、VLESS、Trojan、WireGuard、Hysteria2、TUIC、Naive、MASQUE、AnyTLS、Snell、OpenVPN 和 OpenConnect。各协议可用的字段和传输方式取决于所选核心，节点编辑器会校验不支持的组合。

| 核心 | 固定版本 | 用途 |
| --- | --- | --- |
| [Xray](https://github.com/XTLS/Xray-core) | `26.11.9` | 现有 Xray 协议、传输、TLS / REALITY 和高级参数 |
| [sing-box](https://github.com/SagerNet/sing-box) | `1.14.7` | sing-box 协议及 WireGuard、OpenVPN、OpenConnect 等端点配置 |
| [Mihomo](https://github.com/MetaCubeX/mihomo) | `1.19.34`，Windows `amd64-v1` | ShadowsocksR 出站，通过本地 SOCKS5 接入现有流量处理模式 |

节点可使用自动核心选择，也可在编辑器中指定受支持的核心。SSR 自动使用 Mihomo；当前 Xray 和 sing-box 不支持 SSR。

版本、下载来源、构建标签和 SHA-256 固定在 [Other/versions.psd1](Other/versions.psd1)。Naive 需要与 sing-box 同一发行包中的 `libcronet.dll`，请保持配套文件完整。

### ShadowsocksR（SSR）

1. 在服务器菜单选择添加 `ShadowsocksR`，或从剪贴板、订阅导入 `ssr://` 链接。
2. 填写服务器地址、端口、密码、加密方法、协议和混淆；按服务端要求填写协议参数、混淆参数。支持备注、分组和 UDP 开关。
3. 核心选择 `Auto` 或 `Mihomo`，保存后选择流量处理模式并启动。
4. 使用主窗口的代理 HTTP 检测结果确认实际连通情况。

支持 `ssr://` 导入和分享，包括 URL-safe Base64、缺失 padding、UTF-8、IPv6、备注及分组。标准 SSR 链接不能保存的选项会通过原生 `Netch://` 分享保留。`origin` + `plain` 节点仍按 SSR 保存。

Mihomo `1.19.34` 的 SSR 支持范围：

| 配置项 | 可选值 |
| --- | --- |
| 加密方法 | `none`、`rc4-md5`、`aes-128-ctr`、`aes-192-ctr`、`aes-256-ctr`、`aes-128-cfb`、`aes-192-cfb`、`aes-256-cfb`、`chacha20`、`chacha20-ietf`、`xchacha20` |
| 协议 | `origin`、`auth_sha1_v4`、`auth_aes128_md5`、`auth_aes128_sha1`、`auth_chain_a`、`auth_chain_b` |
| 混淆 | `plain`、`http_simple`、`http_post`、`random_head`、`tls1.2_ticket_auth`、`tls1.2_ticket_fastauth` |

不在上述清单中的历史 SSR 变体不属于本次支持范围。SSR 不使用 AEAD 或 Shadowsocks 2022 加密方法，编辑器也不会将 TLS、REALITY 或 Xray / sing-box 高级参数应用到 SSR。

Mihomo 只监听本地回环 SOCKS5 TCP / UDP 端口，沿用 Netch 的模式控制器，不启用 Mihomo 自身的 TUN、DNS 服务或外部控制 API。

### 延迟与连接状态

- **节点直连延迟**：通过设置中选择的延迟测试协议检测节点地址，显示未测试、测试中、毫秒数、不可达或错误。
- **核心运行状态**：表示本地核心与代理入口的启动、停止或异常退出情况。
- **代理 HTTP 连通性**：通过当前 SOCKS5 链路访问检测目标，显示测试中、可用及耗时、超时或失败。
- **NAT 检测**：独立检测 SOCKS5 UDP 链路的 NAT 类型。

节点 Ping 成功、本地 SOCKS5 已监听，都不能单独证明代理可用。切换节点、停止或重新连接后，旧连接的检测结果不会覆盖当前连接状态。

### 高级配置与设置

节点编辑器和设置窗口提供对应核心的高级字段，包括 Xray 的新传输参数、sing-box 协议和端点配置，以及 OpenVPN / OpenConnect 的连接认证界面。保存前会校验字段和核心能力，取消编辑或保存失败会保留原有数据。核心设置在下一次启动连接时生效。

## 运行要求

- Windows 10 x64（目标系统版本 `17763` 或更新版本）。
- 框架依赖构建需要 .NET 8 Desktop Runtime x64；自包含发布包附带运行时。
- 请完整解压程序，保留配套核心、运行库和驱动文件，再运行 `Netch.exe`。使用驱动或修改路由的模式需要相应系统权限。

## 源码构建

在 Windows 的仓库根目录执行。需要 Git、支持 .NET 8 Windows 目标的 .NET SDK / targeting pack、Visual Studio 或 Build Tools 的 C++ `v145` 工具集和 Windows SDK。AioDNS 的源码构建还需要 Go `>= 1.25.6` 和 MinGW-w64 `gcc`。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

默认构建 `Release`、`win-x64`、自包含单文件应用，输出到 `release`。脚本会准备 Other 依赖、执行托管项目的 clean / publish，并重建 Redirector 和 RouteHelper。

常用参数：

- `-UseCache`：复用通过校验的 Other 组件，仍会构建应用和原生项目。AioDNS 缓存必须有与当前源码和构建配方一致的来源记录。
- `-ValidateOnly`：只校验既有 Other 组件与核心版本、架构、功能和来源，不编译或生成发布包，也不改动既有构建产物。核心版本检查会创建并清理临时工作目录；该参数不能代替对应用及原生产物的验收。

只准备 Other 组件可运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Other\build.ps1 -UseCache
```

三核心下载脚本使用版本清单中的官方发行件，校验归档与可执行文件 SHA-256、架构、版本及要求的构建标签。已有核心不匹配时会拒绝复用并保留原文件，不自动覆盖或降级。

Mihomo 下载脚本默认使用 HTTP 代理 `http://127.0.0.1:7897`。根构建脚本不透传代理参数；如需其他代理，请先在 PowerShell 中单独准备 Mihomo，再执行根构建命令：

```powershell
& .\Other\mihomo\build.ps1 -Proxy http://127.0.0.1:7897
```

可用 `-Proxy $null` 取消该脚本的默认显式代理，此时仍可能使用系统默认代理。已有通过校验的 Mihomo 缓存时无需下载。

## 回归验证

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tests\Run.ps1
```

默认执行十套回归：`NodeEditor`、`Settings`、`Share`、`Endpoint`、`Xray`、`Singbox`、`Runtime`、`HistoricalApp`、`AioDns`、`Mihomo`。构建及运行产物使用隔离目录，开始和结束时比对源码与相关核心文件的指纹。

测试需要 .NET 8 Windows Desktop Runtime / targeting pack、已还原到本地缓存的 NuGet 依赖，以及 `Other/release` 下通过校验的核心文件。AioDNS 包含 Go race 测试，需要相应 Go / gcc 工具链和模块缓存。可在 PowerShell 内选择套件或跳过界面渲染检查：

```powershell
& .\Tests\Run.ps1 -Suite NodeEditor,Settings -SkipRender
```

构建脚本另有独立回归，不包含在上述十套中：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Other\build.regression.ps1
```

该脚本的 `-RecompileAioDns` 可追加真实 AioDNS 重编译及来源、缓存和编排检查；编排部分使用工具替身，不等同于完整发布构建。

验证范围：

- 覆盖节点编辑、设置保存、分享及历史数据兼容、固定核心配置检查、回环认证 API、连接状态与生命周期。
- SSR 的实际 TCP / UDP 回环转发验证使用 `aes-128-cfb + origin + plain`。其他支持项按单项配置检查覆盖，未验证全部组合的服务端互通。
- 核心配置检查不能证明远端握手成功；认证 API 回归也不等同于所有真实 VPN / SSO 流程已验证。
- 路由与驱动边界使用测试替身，未执行真实 Netfilter / WinTUN 路由、外部 SSR 节点或游戏流量验收。

## Sponsor
<a href="https://www.jetbrains.com/?from=Netch"><img src="jetbrains.svg" alt="JetBrains" width="200"/></a>
<a href="https://visualstudio.microsoft.com/"><img src="visual-studio-26-icon.webp" alt="Visual Studio" width="100"/></a>

## License
Netch is licensed under the [GPLv3](https://raw.githubusercontent.com/netchx/netch/main/LICENSE) license

第三方核心及驱动遵循各自的许可证。Mihomo 的原文许可证保存在 [Other/mihomo/LICENSE](Other/mihomo/LICENSE)，构建时随程序打包为 `bin/mihomo.LICENSE.txt`；对应源码为 [Mihomo v1.19.34](https://github.com/MetaCubeX/mihomo/tree/v1.19.34)。分发时应保留各组件的许可证，并履行适用的源码提供和其他许可义务。

机场推荐：https://github.com/BoyceLig/ProxyRecommendations

