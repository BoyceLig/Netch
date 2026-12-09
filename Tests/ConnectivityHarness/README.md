# 网络功能冒烟

统一入口是 `Tests/DeliverySmoke.ps1` 的默认 `network-smoke` 阶段。独立调试时，在 Windows x64 PowerShell 中运行：

```powershell
& .\Tests\ConnectivityHarness\Run.ps1 `
    -AssemblyPath 'C:\TestBuild\app\Netch.dll' `
    -OutputPath 'C:\TestEvidence\network-new-run'
```

`AssemblyPath` 应指向本次源码隔离构建出的共同程序集；`OutputPath` 必须是尚不存在的绝对路径。入口不读取调试输出或用户设置，也不下载订阅。核心从 `Other/release` 复制并与 `Other/versions.psd1` 的哈希核对；可用 `-ComponentsPath <发布包bin目录>` 验证该目录中的实际组件。

## 覆盖与通过标准

- 自动生成全部 `EConfigType × CoreCapabilities.Supports` 矩阵；当前 17 种节点、36 个受支持组合，15 个不支持组合为 `notApplicable`。
- 内建六种真实协议服务端：SOCKS、HTTP、Shadowsocks、VMess、VLESS、Trojan；另有 Mihomo 原生 SOCKS 节点。它们使用随机回环端口、合成凭据和临时 TLS 证书。Mihomo 原生单节点配置不暴露证书 pin，所以它的 TLS 夹具仅绑定 loopback 并对样例设置 `skip-cert-verify`，严禁复制到任何外部远端测试配置。
- 每个受支持组合必须由真实 Netch 控制器启动核心，通过其 SOCKS 地址访问对应验证目标，并校验状态码、响应体 SHA-256 和受控后端 nonce 记录，再核验核心退出和监听端口可重绑。
- Mihomo 的 SOCKS 监听早于路由就绪。内建 HTTP 探测共用 10 秒期限，仅在后端尚未记录 nonce 且连接提前关闭／重置时重试同一请求；每格记录 `httpProbeAttempts`。后端收到请求后不再重试，状态码、响应体和清理断言仍须全部通过。
- 应用代理和 TUN 各按三核心生成一项检查，共六项。普通子进程禁止显式代理，发送 HTTP、原始 UDP、原始 UDP DNS；响应内容和受限上游夹具记录的 nonce、原始目标必须同时匹配。启用前、停止后与应用代理未匹配子进程必须不能访问受控目标。
- 缺少节点夹具、管理员权限、显式模式开关或驱动前置条件的项目为 `skipped`，总体 `partial`。失败或清理不完整为 `fail`；不允许通过删除矩阵格子、吞掉错误或使用监听就绪代替真实流量来变绿。

回环协议通过不代表真实 Internet、每个传输变体或 Mihomo 所有原生子类型通过。模式 DNS 验证的是原始 UDP DNS，不代表 Windows 系统解析器、IPv6 或 ShareMode 共享抓包行为。

## 专用节点清单

对没有内建服务端的类型，提供仓库外、限制访问的 JSON 文件。只使用自己有权测试的专用端点和凭据。节点使用 Netch 单节点对象结构；`ConfigType` 判别其协议。

```json
{
  "schemaVersion": 1,
  "probe": {
    "url": "https://your-test-host.example/smoke",
    "expectedStatus": 204,
    "expectedBodySha256": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
  },
  "nodes": [
    {
      "id": "socks-lab",
      "cores": ["Xray", "Singbox", "Mihomo"],
      "server": {
        "ConfigType": "SOCKS",
        "Address": "your-test-proxy.example",
        "Port": 1080,
        "Username": "dedicated-test-user",
        "Password": "replace-with-dedicated-test-secret"
      }
    }
  ]
}
```

以上是结构示例，不是完整验收清单；204 的示例哈希对应空响应。清单可只补齐缺失类型，也可覆盖内建样例。每个 `id` 应唯一且不含个人信息，只允许 1–40 位字母、数字、下划线、短横线。`cores` 可省略（覆盖该类型全部支持核心），提供时必须是受支持核心。完整验收要求 36 个 cell 均有成功用例。

HTTP(S) 目标必须可经专用节点访问，返回预定的 2xx 状态与固定原始响应体；不允许 URL userinfo 或 fragment。TLS 使用受信任证书或有效 pin。OpenVPN、OpenConnect 等认证流程需要可无人值守的专用服务，不能用假认证响应替代真实握手。

```powershell
& .\Tests\ConnectivityHarness\Run.ps1 `
    -AssemblyPath 'C:\TestBuild\app\Netch.dll' `
    -OutputPath 'C:\TestEvidence\network-with-manifest' `
    -ManifestPath 'C:\SecureTestData\netch-network-smoke.json'

# 同一参数通过统一入口传入：
& .\Tests\DeliverySmoke.ps1 -UseCache `
    -NetworkManifest 'C:\SecureTestData\netch-network-smoke.json'
```

入口只读清单，报告记录清单 SHA-256、脱敏夹具 ID 和阶段分类，不复制清单或原始配置。临时工作目录会短暂包含核心所需配置；不要将它加入版本控制或公开归档。

## 应用代理与 TUN 环境

仅在专用、可回滚的 Windows 管理员 VM 中显式启用：独立入口为 `-EnableModeTests`，统一入口为 `-EnableNetworkModes`。这些开关不会自动提权。

预先准备匹配的 Netfilter 驱动、Wintun 及包内 NF/RouteHelper/tun2socks 组件。预检要求无既有 Netch 适配器和同名网络 profile，测试地址没有冲突，系统状态与父进程基线一致。不能同时运行真实 Netch 或其它修改同一驱动／路由的工具。测试不负责安装、更新或卸载系统驱动。

TUN 只为 `198.18.0.11/32`、`198.18.0.12/32`、`198.18.0.13/32` 添加路由，专用适配器子网为 `198.19.254.0/24`，不接管默认路由。探测 helper 位于 Netch 安装目录以外，避免 NF 的自目录绕行规则掩盖测试。

父 Job 和超时看护终止测试后代；`ModeEnvironment.ps1` 提供独立 Snapshot、Plan、Record、Verify、Recover。恢复仅允许删除可证明为本次新增适配器和精确元组所有的三条合成 host route，不按名称批量删除，不恢复用户 DNS、profile、驱动或未知网卡状态。任何残留或环境漂移必须报告失败，并在 VM 中人工核验或回滚。

## 结果

- `0` / `pass`：所有受支持节点组合及六项模式检查均通过。
- `1` / `fail`：测试、编译、超时、来源、证据或清理失败。
- `2` / `partial`：执行项通过，但存在未执行项目；不能发布为全通过。

主要证据为 `summary.json`（逐 cell、阶段、耗时、程序集哈希）、`components.json`、构建日志及脱敏标准输出。系统模式执行时还包含 `mode-state.json`、补偿与核验日志。完整发布流程及其余验收项见 [发布与打包](../../docs/发布与打包.md)。
