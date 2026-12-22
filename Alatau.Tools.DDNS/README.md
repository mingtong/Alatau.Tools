# Alatau.Tools.DDNS

基于 **.NET 10** 的 Cloudflare 动态域名解析（DDNS）工具，以 **IPv6（AAAA）本机网卡/MAC 精准匹配**为主，同时兼容 **IPv4（A）公网 API 获取**、**多域名记录**、**自动解析 `ZoneId`/`RecordId`**、**记录不存在时自动创建**以及 **Windows Service / 跨平台后台服务**运行。

## 功能特性

- **.NET 10 现代架构**：使用 `IHttpClientFactory`、`IOptionsMonitor`、`PeriodicTimer`、`Channel` 防抖、标准 `BackgroundService` 与启动时配置校验。
- **可靠的本机 IPv6 & MAC 选择策略**：
  - 支持按 **MAC 地址**（忽略大小写与 `: - .` 分隔符）或 **网卡名称** 精确绑定目标网卡。
  - 自动模式会过滤虚拟网卡（WSL、Hyper-V、Docker、VMware、Tailscale、VPN 等）、链路本地地址（`fe80::`）、内网地址（`fc00::/7` / ULA）、特殊隧道地址（Teredo、6to4、文档地址等）以及已过期的地址（`PreferredLifetime == 0`）。
  - 默认优先选择**非临时（非 `Random` 后缀）**的全球单播 IPv6 地址（如 SLAAC EUI-64 / `LinkLayerAddress`、手动或 DHCPv6 分配的地址），也支持 `PreferTemporaryIpv6: true` 切换偏好。
  - 在 Linux/macOS 等 `SuffixOrigin` 不可用的平台上自动回退到 EUI-64 模式检测。
- **零硬编码、开箱可配置**：所有密钥、域名和网络参数均通过配置文件（支持 gitignored 的 `appsettings.Local.json`、`--config`）或环境变量注入。
- **最小化 Cloudflare 权限**：只需一个仅具备 `Zone:Read` + `DNS:Edit` 权限的 API Token，无需填写 Email 或 Global API Key。
- **实用 CLI 命令**：
  - `--list-interfaces` / `-l`：列出本机所有网卡、MAC 地址以及每个 IPv4/IPv6 地址的类型分类，并标注自动选中的 IPv6。
  - `--dry-run`：预览将要执行的创建/更新操作，不实际修改 Cloudflare 记录。
  - `--once`：执行一次同步后立即退出（适合计划任务 / cron）。
  - `--config <path>`：加载指定的额外 JSON 配置文件。
- **智能比对与防抖**：远端记录的 IP、`TTL` 与 `Proxied` 未变化时跳过写入；监听 `NetworkChange.NetworkAddressChanged` 并做防抖合并，同时保留定时轮询兜底。

## 快速开始

### 1. 创建 Cloudflare API Token

前往 Cloudflare Dashboard → **My Profile → API Tokens → Create Token**，使用 **Edit zone DNS** 模板（或自定义权限）：
- `Zone` → `Zone` → `Read`
- `Zone` → `DNS` → `Edit`
- Zone Resources 选择目标域名

### 2. 查看本机网卡、MAC 与 IPv6 地址

```powershell
cd D:\code\mycode\Alatau.Tools\Alatau.Tools.DDNS
dotnet run --project src\Alatau.Tools.DDNS -- --list-interfaces
```

输出会显示每张网卡的 `MAC Address`、`Virtual`/`Physical` 标识以及各 IPv6 地址的作用域与后缀来源，并标出 `[AUTO-SELECTED]` 推荐地址。

### 3. 编写本地配置（不会提交到 Git）

复制 `src\Alatau.Tools.DDNS\appsettings.example.json` 为 `src\Alatau.Tools.DDNS\appsettings.Local.json`（已被根目录 `.gitignore` 忽略），填入你的 `ApiToken`、`Name`、`ZoneName` 以及可选的 `MacAddress`：

```json
{
  "Ddns": {
    "Cloudflare": {
      "ApiToken": "your-cloudflare-api-token"
    },
    "Network": {
      "MacAddress": "AA:BB:CC:DD:EE:FF"
    },
    "Records": [
      {
        "Enabled": true,
        "Name": "home.example.com",
        "Type": "AAAA",
        "ZoneName": "example.com",
        "Proxied": false,
        "Ttl": 300,
        "IpSource": "LocalInterface",
        "CreateIfMissing": true
      }
    ]
  }
}
```

也可以通过环境变量覆盖（优先级最高，适合 Docker / systemd）：

```powershell
$env:Ddns__Cloudflare__ApiToken = "your-cloudflare-api-token"
```

### 4. 演练与单次运行

```powershell
# 预览变更，不修改 Cloudflare 记录
dotnet run --project src\Alatau.Tools.DDNS -- --once --dry-run

# 实际执行一次同步
dotnet run --project src\Alatau.Tools.DDNS -- --once
```

## 配置参考

配置优先级（从高到低）：
1. 环境变量（如 `Ddns__Cloudflare__ApiToken`）
2. `--config <path>` 指定的 JSON 文件
3. `appsettings.Local.json`（默认 gitignore）
4. `appsettings.{Environment}.json`
5. `appsettings.json`

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| `Ddns:Cloudflare:ApiToken` | 必填 | Cloudflare API Token |
| `Ddns:Cloudflare:ApiBaseUrl` | `https://api.cloudflare.com/client/v4/` | API 地址 |
| `Ddns:Network:MacAddress` | `""` | 默认绑定的网卡 MAC 地址（支持 `:` / `-` / `.` / 无分隔符） |
| `Ddns:Network:InterfaceName` | `""` | 默认绑定的网卡名（仅在未指定 `MacAddress` 时生效） |
| `Ddns:Network:PreferTemporaryIpv6` | `false` | 是否优先选择临时 IPv6 地址 |
| `Ddns:Network:ExternalIpv4Urls` | ipify / icanhazip | 公网 IPv4 查询接口列表（依次回退） |
| `Ddns:Network:ExternalIpv6Urls` | ipify / icanhazip | 公网 IPv6 查询接口列表（依次回退） |
| `Ddns:Schedule:PollingIntervalMinutes` | `5` | 定时轮询间隔（分钟，1–1440） |
| `Ddns:Schedule:EnableNetworkChangeTrigger` | `true` | 是否监听本机网络地址变化事件 |
| `Ddns:Schedule:NetworkChangeDebounceSeconds` | `5` | 网络变化事件防抖等待时间（秒，1–300） |
| `Ddns:Records[].Name` | 必填 | DNS 记录完整域名（如 `home.example.com`） |
| `Ddns:Records[].Type` | `AAAA` | `AAAA`（IPv6）或 `A`（IPv4） |
| `Ddns:Records[].ZoneName` | 可选 | 根域名；未填且无 `ZoneId` 时会尝试从 `Name` 逐级推导 |
| `Ddns:Records[].ZoneId` | 可选 | 若直接填写则跳过 Zone 查询 |
| `Ddns:Records[].RecordId` | 可选 | 若直接填写则跳过按域名查找记录 |
| `Ddns:Records[].Proxied` | `false` | 是否开启 Cloudflare 代理（小黄云） |
| `Ddns:Records[].Ttl` | `300` | `1`（Auto）或 `60`–`86400` 秒 |
| `Ddns:Records[].IpSource` | AAAA=`LocalInterface`，A=`ExternalApi` | `LocalInterface` / `ExternalApi` / `LocalThenExternal` |
| `Ddns:Records[].MacAddress` | 可选 | 单条记录覆盖全局 `Network:MacAddress` |
| `Ddns:Records[].InterfaceName` | 可选 | 单条记录覆盖全局 `Network:InterfaceName` |
| `Ddns:Records[].CreateIfMissing` | `true` | 记录不存在时是否自动创建 |

## 部署为 Windows 服务

```powershell
# 1. 发布
dotnet publish src\Alatau.Tools.DDNS -c Release -r win-x64 --self-contained false -o C:\Services\Alatau.Tools.DDNS

# 2. 将你的配置文件放到 C:\Services\Alatau.Tools.DDNS\appsettings.Local.json

# 3. 以管理员身份注册并启动服务
sc.exe create "Alatau.Tools.DDNS" binPath= "C:\Services\Alatau.Tools.DDNS\Alatau.Tools.DDNS.exe" start= auto
sc.exe start "Alatau.Tools.DDNS"
```

卸载服务：

```powershell
sc.exe stop "Alatau.Tools.DDNS"
sc.exe delete "Alatau.Tools.DDNS"
```

## 构建与测试

```powershell
dotnet build Alatau.Tools.DDNS.sln -c Release
dotnet test Alatau.Tools.DDNS.sln -c Release
```
