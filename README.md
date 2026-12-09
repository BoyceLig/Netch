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
| [Mihomo](https://github.com/MetaCubeX/mihomo) | `1.19.34`，Windows `amd64-v1` | 常见协议及原生单节点配置，通过本地 SOCKS5 接入现有流量处理模式 |

可在“设置 → 内核 → 默认核心”选择自动（按协议）、Xray、sing-box 或 Mihomo。节点的核心选项为 `Auto` 时，优先使用全局默认核心；若默认核心不支持该节点类型，则按现有协议规则自动回退。比如默认 Xray 时，SSR 使用 Mihomo、OpenVPN 使用 sing-box；默认 Mihomo 时，VLESS 使用 Mihomo，Naive 使用 sing-box。选择“自动（按协议）”保持原有选择规则。

节点编辑器中明确指定的核心优先于全局默认；不支持当前协议的显式节点选择仍需在编辑器纠正。默认核心设置保存后，在下一次启动连接时生效，不会改写节点保存或分享的 `Auto` 选项。当前 Xray 和 sing-box 不支持 SSR，SSR 自动使用 Mihomo。

版本、下载来源、构建标签和 SHA-256 固定在 [Other/versions.psd1](Other/versions.psd1)。Naive 需要与 sing-box 同一发行包中的 `libcronet.dll`，请保持配套文件完整。

### Mihomo 节点与 Clash 订阅

HTTP、SOCKS5、Shadowsocks、ShadowsocksR、VMess、VLESS、Trojan、WireGuard、Hysteria2、TUIC、AnyTLS 和 Snell 节点可在编辑器中选择 Mihomo。TLS、传输及协议选项按该核心支持的格式生成；不兼容的组合在保存或核心配置检查时报告。

服务器菜单中的 `Mihomo` 入口用于编辑一个原生 proxy JSON 对象。支持 `ss`、`ssr`、`socks5`、`http`、`vmess`、`vless`、`snell`、`trojan`、`hysteria`、`hysteria2`、`wireguard`、`tuic`、`shadowquic`、`gost-relay`、`ssh`、`mieru`、`anytls`、`sudoku`、`masque`、`trusttunnel`、`openvpn`、`tailscale`、`zerotier` 和 `easytier`。连接字段及嵌套协议选项保留在节点中，并可通过 `Netch://` 分享。现有 OpenVPN 编辑器仍使用 sing-box endpoint 字段；现有 MASQUE 编辑器使用 Xray 的用户名、密码字段，与 Mihomo 的密钥认证格式不同。Mihomo OpenVPN 和 MASQUE 请使用原生单节点配置，分别提供 CA 证书及 ECDSA 密钥。Naive 和 OpenConnect 继续使用原有核心。

订阅地址可直接返回 Clash / Mihomo YAML 或 JSON。更新订阅从根级 `proxies` 导入独立节点，VMess、VLESS、Trojan、SSR、AnyTLS 等使用各自的协议类型及编辑器，可选择兼容的运行核心。Mihomo 会使用保留的原协议选项，多 peer 等需要原生结构的节点仍使用 Mihomo 原生编辑器。根级规则、策略组、监听和 TUN 设置不进入运行配置；根级 `dns` 只提取解析节点域名所用的服务器（见下节）；不会抓取 `proxy-providers`。依赖其他代理节点的链式配置不能作为独立节点导入。未知类型和无效节点会跳过；零有效节点或更新失败时保留原订阅节点。原有 URI / Base64 订阅继续可用。

运行时仅向本地回环开放 SOCKS5 入口，选择节点后仍使用 Netch 的流量处理模式。导入订阅不会切换为 Clash 的规则或分组模式。

### 订阅 DNS 与 Clash DNS 覆写

节点地址是域名时，由 Netch 在启动连接和延迟测试前解析，同一份结果用于核心连接和 TUN 模式的直连绕行路由。解析节点地址所用的 DNS 按下表决定：

| 情况 | 使用的 DNS |
| --- | --- |
| 节点编辑器里填写了「节点 DNS」 | 节点 DNS（须为 IP / 域名 / `udp://` / `tcp://` / `tls://` / `https://` 形式） |
| 「DNS 覆写」开启 | 设置 → 网络中“DNS 覆写”的现有选项 |
| 覆写未开启，节点来自 Clash 订阅且订阅提供了节点域名的解析服务器 | 订阅中的 DNS |
| 订阅没有 DNS（包括 URI / Base64 订阅和手动添加的节点），或节点地址是 IP | 同上的现有选项；未启用出站域名解析 DNS 时使用系统 DNS |

「DNS 覆写」位于设置 → 网络 → DNS 覆写，是 DNS 覆写功能的主开关：

- **开启**：无论订阅是否自带 DNS，上网域名一律使用下方设置的 DNS 服务器解析（替换订阅内的 DNS）。
- **关闭**：优先使用订阅自带的 DNS；订阅没有 DNS 的节点仍使用下方设置。

下方还可编辑两组服务器：**DNS 服务器**（主 DNS，覆写开启时生效、订阅没有 DNS 时兜底，首条同时用于预解析节点地址）和**引导 DNS**（`default-nameserver`，用于解析 DoH / DoT 服务器自身的域名）。设置里不配置 hosts，静态 hosts 始终来自节点订阅快照，没有时交给系统。

更新 Clash 订阅时，从根级 `dns` 按下面的优先级选择适用的解析服务器列表。节点编辑器的「节点解析 DNS」用逗号显示这些地址。解析失败时按列表顺序尝试下一项，取得可用地址后停止。

1. `proxy-server-nameserver-policy` 中与节点域名匹配的条目（仅当 `proxy-server-nameserver` 非空时生效）
2. `proxy-server-nameserver`
3. `nameserver-policy` 中与节点域名匹配的条目
4. `nameserver`
5. `fallback`

`dns.enable` 为 `false` 时视为订阅没有 DNS。策略支持完整域名、`+.example.com`（含本身及全部子域名）、`.example.com`（全部子域名）和 `*.example.com`（仅一级子域名）四种写法；`geosite:`、`rule-set:` 无法判定，直接跳过。服务器支持 IP、域名以及 `udp://`、`tcp://`、`tls://`、`https://` 地址；`system`、`dhcp://`、`quic://` 等形式会跳过，`#` 之后的参数不使用。

使用订阅 DNS 的节点不受“启用出站域名解析 DNS”和“使用域名 / 使用解析后的 IP 地址”两个选项影响。Netch 用它解析节点连接地址，再把结果交给核心；TLS 继续使用原节点域名或显式 SNI。解析失败时报告错误。目标站点的 DNS 仍按核心和流量模式的原设置处理。

默认情况下这里只提取解析节点域名的服务器。Clash 的分流、`fake-ip`、`fallback-filter` 和监听设置不导入。代理条目内部的 `dns` 字段（例如 WireGuard 的 `remote-dns-resolve` + `dns`，用于解析经隧道访问的目标域名）原样保留在节点中，与节点地址的解析互不影响。

### 订阅全量 DNS / hosts 导入与 TCP 保活

DNS 注入核心由「DNS 覆写」开关与订阅快照共同决定（见上节），无需单独开关。公共解析层 `EffectiveDnsProfile` 与核心无关，按「节点级覆盖 > 覆写开启时的设置 DNS / 覆写关闭时的订阅快照 > 设置里的 DNS 兜底」取值，对 Xray、sing-box 和 Mihomo 及未来新增内核同样适用：Mihomo 写入根级 `dns` 与 `hosts`（强制 `redir-host`，避免与预解析的节点 IP 冲突），Xray 写入 `dns.servers` 与 `dns.hosts`，sing-box 写入 `dns.servers`（域名型解析器自动补 bootstrap）与 `dns.rules`（静态映射用 `predefined` 规则）。节点编辑器里的「节点 DNS」标签框可为一个节点单独指定 DNS 列表（优先于订阅快照与设置）。DNS 服务器地址里的 `#proxy` 等参数会被丢弃；分流规则、策略组、TUN、监听端口不导入。节点地址仍由 Netch 预先解析。静态 hosts 只在订阅快照提供时注入，节点没有时交给系统 hosts 处理。

- **启用 TCP 保活**：开启后按 `keep-alive-idle`（空闲多久开始探测）与 `keep-alive-interval`（探测间隔）秒数向核心写入 TCP keep-alive，避免长时间空闲连接被 NAT / 防火墙回收后重新握手。对应 Xray 的 `streamSettings.sockopt.tcpKeepAliveIdle/Interval`、sing-box 的 `tcp_keep_alive` / `tcp_keep_alive_interval`、Mihomo 的 `keep-alive-idle` / `keep-alive-interval`。节点编辑器中可为单个节点覆盖这三个值（跟随全局 / 强制开启或关闭、自定义秒数）。

设置页的出站 DNS 列表与节点编辑器里的 DNS / hosts 列表均使用标签式输入框（输入后回车添加，点 × 或退格删除）。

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

Mihomo 只监听本地回环 SOCKS5 TCP / UDP 端口，沿用 Netch 的模式控制器，不启用 Mihomo 自身的 TUN、DNS 模块或外部控制 API。节点域名由 Netch 预先解析并写入 `hosts`。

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

默认执行十一套回归：`NodeEditor`、`Settings`、`Share`、`Endpoint`、`Xray`、`Singbox`、`Runtime`、`HistoricalApp`、`AioDns`、`Mihomo`、`Dns`。构建及运行产物使用隔离目录，开始和结束时比对源码与相关核心文件的指纹。

测试需要 .NET 8 Windows Desktop Runtime / targeting pack、已还原到本地缓存的 NuGet 依赖，以及 `Other/release` 下通过校验的核心文件。AioDNS 包含 Go race 测试，需要相应 Go / gcc 工具链和模块缓存。可在 PowerShell 内选择套件或跳过界面渲染检查：

```powershell
& .\Tests\Run.ps1 -Suite NodeEditor,Settings -SkipRender
```

构建脚本另有独立回归，不包含在上述套件中：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Other\build.regression.ps1
```

该脚本的 `-RecompileAioDns` 可追加真实 AioDNS 重编译及来源、缓存和编排检查；编排部分使用工具替身，不等同于完整发布构建。

验证范围：

- 覆盖节点编辑、设置保存、分享及历史数据兼容、固定核心配置检查、回环认证 API、连接状态与生命周期。
- SSR 的实际 TCP / UDP 回环转发验证使用 `aes-128-cfb + origin + plain`。其他支持项按单项配置检查覆盖，未验证全部组合的服务端互通。
- 核心配置检查不能证明远端握手成功；认证 API 回归也不等同于所有真实 VPN / SSO 流程已验证。
- 订阅 DNS 回归使用本机回环 UDP 应答器的固定答案，覆盖解析优先级、覆写开关、三个核心生成的配置和固定核心的配置检查；未使用真实订阅、远端 DNS 或真实路由。
- 路由与驱动边界使用测试替身，未执行真实 Netfilter / WinTUN 路由、外部 SSR 节点或游戏流量验收。

## 交付冒烟与发布

交付前请按 [docs/发布与打包.md](docs/发布与打包.md) 执行。文档包含 AI 执行约定、构建和打包命令、自动检查范围以及需要在真实环境补齐的验收。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tests\DeliverySmoke.ps1 -UseCache
```

统一入口串联发布构建、十一套回归、构建脚本回归、隔离 UI 冒烟、网络冒烟和归档校验；每次在 `artifacts/delivery-smoke` 下保存独立日志、截图、布局及 JSON 报告。网络冒烟包含全部节点类型 × 支持核心矩阵、三核心应用代理及 TUN 功能检查；缺少节点清单、管理员权限或系统驱动环境的格子明确记录为未执行，总体为部分验证。完整矩阵使用仓库外专用节点清单；真实 Process/TUN 实测须在可回滚管理员测试环境显式开启。退出码 `0` 表示自动阶段全部通过，`1` 表示失败，`2` 表示存在未执行阶段或网络项目。干净机启动、真实 DPI 和网络受限项仍需另行记录。

## Sponsor
<a href="https://www.jetbrains.com/?from=Netch"><img src="jetbrains.svg" alt="JetBrains" width="200"/></a>
<a href="https://visualstudio.microsoft.com/"><img src="visual-studio-26-icon.webp" alt="Visual Studio" width="100"/></a>

## License
Netch is licensed under the [GPLv3](https://raw.githubusercontent.com/netchx/netch/main/LICENSE) license

第三方核心及驱动遵循各自的许可证。Mihomo 的原文许可证保存在 [Other/mihomo/LICENSE](Other/mihomo/LICENSE)，构建时随程序打包为 `bin/mihomo.LICENSE.txt`；对应源码为 [Mihomo v1.19.34](https://github.com/MetaCubeX/mihomo/tree/v1.19.34)。分发时应保留各组件的许可证，并履行适用的源码提供和其他许可义务。

机场推荐：https://github.com/BoyceLig/ProxyRecommendations

