# 服务端独立模块候选包 v1

> 状态：2026-10-31，候选格式、纯校验器、只读维护命令、本机管理员离线目录接纳/远程目录刷新、离线/在线打包安装、进程内独立加载器、重启核实和启动失败回退/隔离已实现。完整商店服务、自动重启/健康探测、ModuleHost 仍待实施。本格式不适用于 Android、桌面或第三方隔离扩展。
>
> 独立模块安装、v1 官方进程内 / v2 第三方 ModuleHost 的宿主边界、模块商店与示例由[服务端独立模块分发与 v1/v2 宿主设计](RelaxKonOS.ServerModuleDistribution.Design.md)定义；第三方提权由[模块提权 Broker 设计](RelaxKonOS.ServerModulePrivilegeBroker.Design.md)定义。v2 实施时直接升级到唯一当前契约，不保留 v1 双解析或旧字段别名。

本文件细化[模块总设计](RelaxKonOS.ModulesAndExtensions.Design.md)的服务端包边界；交付验收仍由[模块管理设计](RelaxKonOS.ServerModuleManagement.Design.md)拥有。软件安装器及受管运行时目录不处理本格式。

## 包与签名目录

`.rkmodule` 是 ZIP，只允许根部 `manifest.json` 和清单逐一声明的 `server/<rid>/…` 普通文件。不接受显式目录、符号链接、设备、Windows reparse 标记、未声明文件或大小写冲突路径。路径只允许 ASCII 字母、数字、点、下划线、连字符和目录分隔符 `/`；拒绝空段、`.`、`..`、尾点、Windows 保留设备名及文件/目录冲突。包内没有可信公钥或可自行宣称的“官方”授权。

清单唯一当前 JSON 契约为 `Shared/RelaxKonOS.ServerModules.Packaging/ModulePackageContracts.cs` 中 `ModulePackageManifest`，使用精确 camelCase 属性，拒绝未知、重复、缺失字段和大小写别名。`schemaVersion=3`、`packageKind=server-module`；声明模块/发布/发布者身份、purpose、版本、单一 RID、Host API 半开区间、入口程序集路径及类型、构建身份、源码提交、依赖、能力、能力类别声明和每个文件的长度及 SHA-256。版本必须为无前导零的三段非负整数；不接受预发布、构建后缀或浮动版本。依赖版本使用相同的最小含端点、最大不含端点区间；安装前解析已安装依赖、版本区间和依赖环。

支持的候选 RID 为 linux-x64、linux-arm64、win-x64、win-arm64、osx-x64、osx-arm64；只接受与 `ModulePackagePlatform.CurrentRid` 完全一致的候选；Host、ModuleHost 和 Windows Helper 共用从实际 OS、进程架构及 libc 得到的可移植目标，不使用发行版 RID 或父进程环境覆盖。musl 与 glibc 保持区分，当前候选列表不支持 musl，不能将其映射成 glibc 目标。这不表示这些平台已有安装或业务验收。当前候选 Host API 版本为 `1.0.0`；`Shared/RelaxKonOS.ServerModule.Abstractions` 已提供 `IInstalledServerModule` 加载接口，校验入口类型的语法不代表已加载或发现该类型。

外部 `SignedModulePackageCatalog` envelope 使用 `schemaVersion=1`、`keyId`、Base64 `payload`、Base64 `signature`。签名输入为 UTF-8 `RelaxKonOS.ServerModuleCatalog.v1\n` 前缀（末尾为真实 LF）连接解码后的原始 payload 字节；算法 ECDSA NIST P-256 / SHA-256，签名编码为 64 字节 IEEE P1363。公钥为完整 DER SubjectPublicKeyInfo 的 Base64；拒绝尾随字节和其他曲线。不将 JSON 重新序列化后验签。

payload 为 `ModulePackageCatalog`，包含 sourceId、严格递增序号、UTC 签发/过期时间、发布条目和撤销集合。每条发布绑定完整类型化清单、归档中原始 `manifest.json` 的 SHA-256、整个 ZIP 的 SHA-256/字节数及下载地址。目录签名成功后仍检查归档与每个展开文件。下载地址只能使用 Host 配置的 HTTPS origin，无用户信息或 fragment；下载器拒绝重定向并限制 origin、长度和摘要。

边界：目录 payload/清单最多 4 MiB，envelope 最多 6 MiB，发布条目最多 2048，单清单文件最多 4096、单文件最多 256 MiB、展开合计最多 1 GiB、归档最多 1 GiB + 4 MiB；读取展开内容时重新累计长度，不能只信任 ZIP 头部。依赖和能力各最多 128；最大目录有效期由 Host 策略限制，不能超过 31 天。

## Host 信任与历史

可信部署配置 `ModulePackages:Sources:<sourceId>` 使用 `ModulePackageTrustPolicy` 的字段：schemaVersion、sourceId、revision、enabled、publisherId、purpose、artifactOrigin、authorizedModuleIds、publicKeysSpki、maximumValiditySeconds、developmentServiceId。sourceId 必须与配置键一致。公钥 ID 到 SPKI 的映射和授权模块集合由部署方提供，不读取候选包内的授权。

`purpose=official` 要求 developmentServiceId 为 null。开发来源必须 `purpose=development`，明确绑定本机稳定 serviceId，同时 Host 环境为 Development 且 `ModulePackages:DevelopmentInstance=true`。生产实例不能接纳开发来源；开发包也不能因 manifest 字段自行升级成官方包。

### 启用官方来源

Server 的默认配置声明了 `official-modules`，目录地址为 `https://modules.relaxkon.com/stable/catalog.json`。默认策略修订 9 授权四个云存储模块、`relaxkonos.database` 和下文列出的十个官方执行包。来源默认停用。拿到发布方通过独立可信渠道交付的 ECDSA P-256 公钥后，在服务内容根目录的 `appsettings.host.json` 合并以下配置。键名须与发布工具的签名 KeyId 一致。已有自定义来源策略的部署需自行更新授权模块和策略修订。

```json
{
  "ModulePackages": {
    "Sources": {
      "official-modules": {
        "Enabled": true,
        "PublicKeysSpki": {
          "module-release-key": "<发布方提供的 Base64 DER SPKI>"
        }
      }
    }
  }
}
```

重启 Server 后，管理员可在桌面组件中心的模块商店刷新目录。首次验签通过后，搜索才会显示发布条目。若要定期刷新的话，可设置 `ModulePackages:Refresh:Enabled=true`，默认间隔为 3600 秒。增加授权模块或轮换密钥时，需随策略变更提高 `Revision`。

纯校验器接受既有 `ModulePackageTrustHistory`，返回独立的 `NextHistory`，不改写输入、不写文件。历史绑定 sourceId、serviceId 和 purpose；保护策略修订、同序号目录内容、发布身份及 moduleId/version/rid 的不可变内容。移除的 keyId 永久退休，不能重新引入或换绑公钥；撤销 releaseId/digest 取历史并集，后续目录遗漏不会恢复信任。策略同修订内容变化、目录降序/同序号不同 payload、发布或版本内容变更均拒绝。历史证据容量有界，不能以静默裁剪历史解决超限。

**接纳方必须先原子持久保存返回历史，再让任何发布可用于安装。** 本机离线接纳将完整签名 envelope、每来源历史、跨来源 moduleId/version/rid 内容身份和操作者/幂等键/精确摘要/修订/operationId 回执共同写入 `data/module-management/package-catalogs.json`。使用与 Host 相同的 host.lock，拒绝在 Host 运行时执行；精确 expectedRevision 冲突及文件外部修改均拒绝。相同操作者、幂等键和原始 envelope/目标修订只返回原回执，重签名文件或改目标不视为原请求。原回执是历史事实，不能绕过当前有效期检查。

首次保存前持久写入绑定 serviceId 的 `package-catalogs.initialized` 标记，此后标记或状态单独丢失均要求恢复，不能当作空历史重新初始化。单个状态文档最多 32 MiB、来源最多 16、跨来源版本证据和接纳回执各最多 10000，不自动裁剪证据。文件 WriteThrough、Flush(true) 后原子替换；现阶段覆盖进程退出与原子文件可见性，尚无断电/文件系统故障注入验收。目录沿用模块管理的受保护 ACL/0700，Linux 文件为 0600，提权执行按现有服务 state.json 保留所有者；离线写入当前只支持 Windows/Linux。

跨来源不能重新定义同一模块版本/RID 的清单或归档；相同内容可由另一已授权来源镜像。候选资格合并所有已接纳来源的 releaseId/digest 撤销，releaseId 的已知历史摘要也参与撤销，镜像不能恢复已撤销字节。来源停用或其目录过期不会清除既有撤销证据。读取已接纳目录仍重新验签、检查有效期及当前 Host 策略；策略修订变化须先持久接纳刷新，不能在只读查询中悄然接受新信任状态。

后续安装、修复和回滚都必须依据当前信任及撤销状态重新检查；有效期过后，已有文件也不能凭缓存自动成为新的可安装候选。当前已实现 v2 清单的离线安装与按 runtime 选择加载器；在线版本目录、自动重启核实、更新/回退事务仍须在后续阶段完成。安装成功不等于模块已启用或已生效。

## 只读维护命令

```text
RelaxKonOS.Server modules verify-package --content-root <绝对服务目录> --source-id <已配置来源> --catalog <本地签名目录> --archive <本地候选.rkmodule> --release-id <精确发布ID>
```

命令读取已有模块管理 state.json 的稳定 serviceId，按照普通 Host 配置优先级及 appsettings.host.json 读取来源；不创建服务身份。读取唯一 package-catalogs.json 中的既有历史和跨来源撤销；首次接纳前只进行候选检查。结果显式包含 `readOnly=true`、trustHistoryPresent、`trustHistoryCommitted=false`、`installed=false`，不能作为已安装、已生效、健康或可信目录已持久接纳的回执。

命令不创建目录、保存历史、提取文件、加载程序集、初始化模块、下载、启动软件或修改运行中的服务。安装类动作必须使用下面的独立命令；`verify-package` 本身不安装。

## 离线接纳命令

```text
RelaxKonOS.Server modules catalog-status --content-root <绝对服务目录>
RelaxKonOS.Server modules accept-catalog --content-root <绝对服务目录> --source-id <已配置来源> --catalog <本地签名目录> --service-id <精确本机身份> --expected-revision <catalog-status返回修订> --idempotency-key <本次请求键>
RelaxKonOS.Server modules refresh-catalog --content-root <绝对服务目录> --source-id <已配置来源> --expected-revision <catalog-status返回修订> --idempotency-key <本次请求键> [--catalog-uri <HTTPS目录地址>]
```

catalog-status 只读报告已保存目录及修订，首次为 `uninitialized`；观察范围为 persisted-catalogs，不把未重新验签的状态摘要作为可安装清单。accept-catalog 要求本机管理员/root、已有服务身份、Host 已停止和精确修订，不自动停服务或取得新信任根。成功仅返回 `trustHistoryCommitted=true`、`installed=false` 和原子保存的目录接纳回执。

refresh-catalog 使用显式 `--catalog-uri` 或配置 `ModulePackages:Sources:<sourceId>:CatalogUri`，只接受 HTTPS、无用户信息/片段、无重定向、最大 6 MiB 的签名目录；要求同样的本机管理员、Host 停止和精确修订，下载后走与 accept-catalog 相同的验签/历史/撤销接纳路径。

Linux 隔离进程验证入口为 `Tests/ServerModules/verify-linux-module-catalogs.sh <自包含构建目录>`；只使用随机临时目录和测试生成的签名候选，不修改生产配置、服务或信任根。

## 离线打包命令

```text
RelaxKonOS.Server modules pack-package \
  --publish-dir <dotnet publish输出目录> --output-dir <打包输出目录> \
  --module-id <模块ID> --version <x.y.z> --release-id <发布ID> \
  --publisher-id <发布者ID> --purpose official --rid <RID> \
  --entry-assembly <publish内相对路径> --entry-type <入口类型> \
  --build-id <构建ID> --source-commit <40或64位小写十六进制> \
  --source-id <来源ID> --sequence <目录序号> --artifact-origin https://<origin>/ \
  --private-key <ECDSA P-256 PKCS#8 PEM> --key-id <公钥ID> --validity-seconds <1..2678400>
```

可选参数：`--runtime in-process|module-host`、`--metadata <JSON文件>`（包含 `privileges`、`ui` 和可省略的 `capabilityContractVersions`）、`--host-api-min`、`--host-api-max`、`--capabilities a,b`、`--dependencies id:min:max,...`。命令把 publish 目录下所有普通文件放到 `server/<rid>/`，生成 `manifest.json`、`.rkmodule`、`catalog.json` 和 `public-key.spki`；私钥只用于本次签名，不写入输出或日志。它不读取/写入 Host 状态，也不安装模块。

`capabilityContractVersions` 将已列入 `capabilities` 的能力名称映射到显式契约版本字符串。版本值为 1 至 128 个 ASCII 字符，可使用字母、数字、点、连字符、下划线或加号。发布目录和安装后的模块清单提供声明值，联合部署按精确值比较应用要求的版本。省略版本的能力只能满足无版本要求。`module-host` 仍受 Core 能力声明限制。

离线维护命令 `remove-installed` 取得独占宿主锁后读取当前模块管理状态。桌面应用或其他已安装模块仍依赖目标时，命令拒绝移除。目标也必须已从期望启用集合中移除。

离线打包读取入口程序集的 CLR 元数据，核对清单中的完整入口类型名。程序集缺少该类型时，打包会在生成归档和签名前失败。

发布多个模块、版本或 RID 时，将各次 `pack-package` 标准输出 JSON 中的 `release` 对象汇入同一 `ModulePackageCatalog` 的 `releases` 数组。填写来源、递增序号、UTC 有效期及撤销集合，再生成签名目录。

```text
RelaxKonOS.Server modules sign-catalog --payload <合并后的JSON> --policy <启用的官方源策略JSON> --private-key <离线PEM> --key-id <keyId> --artifact-dir <归档暂存目录> --output <新catalog.json>
```

策略包含目标部署所用的授权模块、HTTPS origin 及签名公钥。签名前校验模块 ABI 下限及内置模块替换契约。暂存目录收集所有未撤销发布的原始归档，沿用打包产生的 `<模块ID>-<版本>-<RID>.rkmodule` 文件名。写出前验证签名、目录条目，以及各 RID 归档的长度、摘要、清单和逐文件摘要。缺包或校验失败时不会写出目录。目标路径必须尚不存在。部署时仍由宿主根据自身已接纳的历史核验目录序号、不可变版本和撤销记录。

使用 `pack-package` 打包以下随 Core 发行的执行代码时，从该发行的 `Modules/<目录>` 或同级精简发行签名输入 `RelaxKonOS-<version>-<runtime>-<module>-module-publish/` 取指定 RID 的文件，使用 `--purpose official --runtime in-process`。打包、商店和安装共用内置模块替换检查。部署方需在已信任来源策略中显式授权相应模块 ID。

执行入口检查会在打包进程中加载程序集。官方精简发行的托管执行程序集以 AnyCPU 编译，因此可在 x64 Core CLI 上签名 Windows ARM64 的执行包。归档仍须使用实际发行 RID，Core、Helper 和 ModuleHost 的可执行文件仍针对该 RID 构建。

| 模块 ID | 目录 | 入口类型 | 能力 |
| --- | --- | --- | --- |
| `relaxkonos.tailscale` | `Tailscale` | `RelaxKonOS.ServerModule.Tailscale.TailscaleExecution` | `server.tailscale` |
| `relaxkonos.firewall` | `Firewall` | `RelaxKonOS.ServerModule.Firewall.FirewallExecutionModule` | `server.firewall` |
| `relaxkonos.git` | `Git` | `RelaxKonOS.ServerModule.Git.GitExecutionModule` | `server.git` |
| `relaxkonos.docker` | `Docker` | `RelaxKonOS.ServerModule.Docker.DockerComposeExecutor` | `server.docker` |
| `relaxkonos.application-deployments` | `ApplicationDeployments` | `RelaxKonOS.ServerModule.ApplicationDeployments.ApplicationArchiveExtractor` | `server.application-deployments` |
| `relaxkonos.webserver` | `WebServer` | `RelaxKonOS.ServerModule.WebServer.WebsitePublicationExecutor` | `server.web-server` |
| `relaxkonos.certificates` | `Certificates` | `RelaxKonOS.ServerModule.Certificates.AnvilAcmeExecutor` | `server.certificates` |
| `relaxkonos.proxy` | `Proxy` | `RelaxKonOS.ServerModule.Proxy.ProxyOverviewExecutor` | `server.proxy,server.gateway-proxy,server.proxy-server` |
| `relaxkonos.tunnels` | `Tunnels` | `RelaxKonOS.ServerModule.Tunnels.TunnelExecution` | `server.tunnels` |
| `relaxkonos.system-performance` | `SystemPerformance` | `RelaxKonOS.ServerModule.SystemPerformance.WindowsPerformanceSource`（Windows）或 `RelaxKonOS.ServerModule.SystemPerformance.LinuxPerformanceSource`（Linux） | `server.metrics,server.processes` |
| `relaxkonos.terminal` | `Terminal` | `RelaxKonOS.ServerModule.Terminal.Execution.LocalTerminalPtyFactory` | `server.terminal` |

入口程序集文件名为 `RelaxKonOS.ServerModule.<目录>.dll`，Terminal 使用 `RelaxKonOS.ServerModule.Terminal.Execution.dll`。Terminal 的 Hub、授权和会话驻留由 Core 处理。Core 和 Helper 各自随发行物提供 PTY 原语和用户执行 worker。Git 的 `capabilityContractVersions` 必须声明当前 `GitApiRoutes.CapabilityContractVersion`。Web Server 的依赖声明必须包含 `relaxkonos.certificates` 的受支持版本区间。Certificates 的发布目录须包含 `Certify.ACME.Anvil.dll`、`BouncyCastle.Cryptography.dll` 和 `Newtonsoft.Json.dll`。这些执行包的版本切换在 Core 重启时生效。离线 CLI 对这些官方执行包在归档和签名前执行与安装相同的入口契约检查。

Proxy 包解包并验证文件摘要后，宿主检查总览、连接快照、订阅解析、排队订阅、Mihomo 发布和 Squid 回执入口的接口和公开构造签名。检查在提交版本目录前完成，无需创建执行器实例。重用或激活暂存版本、回退至历史版本时重新验证文件摘要与执行契约。执行契约不兼容时返回 `module-package-execution-contract`，保留当前选中的版本。

Firewall 包在相同的安装、暂存复用和回退边界校验 `IFirewallExecutionModule` 接口及接收 `FirewallExecutionContext` 的公开构造函数。执行模块直接实现 IUfwObservation 和 IWindowsFirewallObservation，加载时只接收平台和只读宿主端口。共享契约已变更，需同步构建 Core、Helper 与执行包。
Tailscale 包在这些边界校验 `ITailscaleExecution` 接口及公开无参构造函数。
Tunnels 包在这些边界校验 `ITunnelExecution` 接口及公开无参构造函数。
Application Deployments 包在 CLI 打包、安装、已选版本重试、激活、回退和启动时校验公开静态 `PrepareBuildContextAsync` 和 `PruneBuildContexts` 入口。打包时入口不兼容会在写出归档和签名前返回 `module-package-execution-contract`。该执行包无模块依赖，需随目标 Core 契约重新打包并签名。
Docker 与 Web Server 包在这些边界复用启动时的全部入口检查。Docker 覆盖 Compose、Engine 控制、镜像源、代理投影和操作结果。Web Server 覆盖站点发布、Nginx 集成、重载、网站根目录和生命周期。
Certificates 包校验 ACME 服务及续期信息接口、公开构造签名和私有依赖程序集。Git 包在暂存和激活时均校验 `IGitExecutionModule` 接口，唯一公开构造函数依次接收 `GitExecutionContext` 与 `Lazy<IGitRepositoryHost>`。后者负责原生派发前的当前请求授权。宿主、共享契约和执行包需一起构建及更新，拒绝单参数入口。

## 在线上传与安装 API

```text
POST /api/v1.0/server/module-packages/upload
Content-Type: application/octet-stream
<body: .rkmodule>

POST /api/v1.0/server/module-packages/plans
{ "sourceId": "official", "releaseId": "…", "uploadId": "<32位十六进制>" }

POST /api/v1.0/server/module-packages/plans/auto
{ "uploadId": "<32位十六进制>" }

POST /api/v1.0/server/module-packages/plans/{planId}/apply

POST /api/v1.0/server/module-packages/rollback
{ "moduleId": "…", "version": "…" }

POST /api/v1.0/server/module-packages/install
{ "sourceId": "official", "releaseId": "…", "uploadId": "<32位十六进制>" }

GET /api/v1.0/server/module-store/search?q=…&sourceId=official&offset=0&limit=25

GET /api/v1.0/server/module-store/sources

POST /api/v1.0/server/module-store/refresh
{ "sourceId": "official", "expectedRevision": "<sources.catalogRevision>", "idempotencyKey": "…", "catalogUri": "https://…" }

POST /api/v1.0/server/module-store/download
{ "sourceId": "official", "releaseId": "…" }

GET /api/v1.0/server/module-health

GET /api/v1.0/server/module-hosts

GET /api/v1.0/server/module-hosts/{moduleId}/{**path}
```

上传要求服务器管理授权，原始 body 最大 1 GiB，返回 uploadId/字节数/SHA-256；上传本身不验证包。plans 重新按已接纳签名目录验证 sourceId/releaseId/上传文件，生成十分钟有效的冻结计划，绑定 module/version/publisher/归档摘要/manifest 摘要；plans/auto 通过上传摘要在所有已接纳来源中查找唯一 release，找到多个不同模块/版本时返回 `module-package-upload-ambiguous`。plan apply 重新验证计划和上传文件仍为同一目标，然后安装；重复 apply 返回原 operationId，不重复安装。rollback 重新核对目标版本文件哈希，切换 `installed.json` 当前版本。

精确来源的包计划先验证签名、来源、版本与归档身份，可在联合部署的前置依赖尚未安装时生成。应用计划时重新验证归档和实际已安装依赖，再写入版本目录。随宿主编译的模块使用宿主程序集版本的前三段校验依赖区间。替换活动版本或回退时，服务端还会读取已安装使用方的完整性校验清单，检查目标版本是否满足其已声明的区间。

对已启用且由监督器管理的 `module-host` 应用另一版本时，`module-packages/plans/{planId}/apply` 使用 [ModuleHost 在线生命周期](RelaxKonOS.ServerModuleDistribution.Design.md#modulehost-在线生命周期)。`module-package-operations` 可查询 `update` 回执及其 `Applying`、`Succeeded` 或 `Failed` 状态。应用结果中的 `record.active` 指示该候选是否已被选为生效版本。首次安装及进程内模块继续使用待 Core 重启回执。

`module-store/search` 只读已接纳签名目录，不执行包；`module-store/sources` 只读报告已接纳来源的 sequence/policy revision/release 数/撤销数、`catalogRevision` 和是否配置远程刷新 URI。`module-store/refresh` 使用 `catalogUri` 或配置的 `CatalogUri` 获取 HTTPS 签名目录，要求精确 `expectedRevision` 和幂等键；它只持有独立的目录锁，因此可在 Host 运行时安全接纳签名目录，不改启用集合、不重启。配置 `ModulePackages:Refresh:Enabled=true` 和 `ModulePackages:Refresh:IntervalSeconds`（60–86400）后，Host 会周期刷新所有配置了 `CatalogUri` 的来源；已是最新 sequence 时跳过，失败仅记录日志，不阻断 Host。`module-store/download` 按 sourceId/releaseId 从策略允许的 HTTPS origin 下载，拒绝重定向、超过 1 GiB、字节数或 SHA-256 不一致的内容，成功后才写入 staging。客户端不能提交任意下载 URL。

`module-health` 返回内置模块和已安装模块的启用状态/版本/来源/health status。已安装模块可实现可选的 `IInstalledServerModuleHealth`；未实现时报告 `loaded`，不冒充健康。隔离模块报告 `quarantined`，加载失败报告 `load-failed`。该接口只读，不改变启用集合、不重启 Host。`module-hosts` 只读报告 v2 ModuleHost 条目状态；`module-hosts/{moduleId}/{**path}` 在认证后反向代理到该 ModuleHost 的 loopback 路由。`AllowedUsers` 为空时仅已认证的 Controller 可访问，配置用户 ID 时仅这些用户可访问；Server 传递 `X-RelaxKonOS-Module-User`、`X-RelaxKonOS-Module-Role`、`X-RelaxKonOS-Module-Request-Id`，不转发 Authorization/Cookie。每个 ModuleHost 还要求随机服务令牌 `X-RelaxKonOS-Module-Token`，由 Server 代理自动附加；令牌通过子进程环境变量传递，不写入命令行或日志。

可选看门狗配置 `ModuleHealth:Enabled=true`、`ModuleHealth:StopOnUnhealthy=true`、`ModuleHealth:ProbeIntervalSeconds`（10–3600）、`ModuleHealth:StopExitCode`（1–255，默认 1）：启动后周期检查启用模块，发现 `unhealthy`/`load-failed`/`quarantined` 时写 `health-stop.json`、设置非零退出码并请求 Host 停止；外部服务监督器负责重启。示例见[进程监督与健康停机恢复](../services/ServerProcessSupervision.md)。

plan apply / direct install / rollback 都写 `package-operations.json` 的 `AwaitingRestart` 回执，并删除已消费的上传文件。安装成功不等于已启用或已生效；重启后的启动核实把操作标为 `Succeeded`/`Failed`。

服务端提供 plans 与 plans/auto 路由；桌面组件中心已接入“安装模块包”按钮：选择 `.rkmodule` 后上传并 auto plan，再确认 apply；已安装版本列表旁提供“回退到所选版本”，模块商店区域支持搜索已接纳来源并“从商店安装”。direct install 是无计划路径，优先使用 plans。

## 离线安装与移除命令

```text
RelaxKonOS.Server modules list-installed --content-root <绝对服务目录>
RelaxKonOS.Server modules list-versions --content-root <绝对服务目录> --module-id <模块ID>
RelaxKonOS.Server modules list-package-operations --content-root <绝对服务目录>
RelaxKonOS.Server modules rollback-installed --content-root <绝对服务目录> --module-id <模块ID> --version <目标版本>
RelaxKonOS.Server modules install-package --content-root <绝对服务目录> --source-id <已配置来源> --archive <本地候选.rkmodule> --release-id <精确发布ID>
RelaxKonOS.Server modules remove-installed --content-root <绝对服务目录> --module-id <模块ID>
RelaxKonOS.Server modules host-probe --content-root <绝对服务目录> --package-root <模块版本目录> --module-id <模块ID> [--data-path <私有数据目录>] [--host-executable <ModuleHost路径>]
```

install-package 要求本机管理员/root、Host 已停止、目录已通过 accept-catalog 接纳；它重新验证签名目录/归档/清单，解包到 `data/module-management/packages/<moduleId>/<version>/`，写入每版本 `install.json` 和顶层 `installed.json`。安装前还会检查依赖：未知/缺失依赖、自依赖、已安装依赖版本不满足范围、依赖被隔离或依赖成环都会拒绝。它不修改 `state.json` 的期望启用集合，也不自动重启；`installed=true` 不代表 effective。同一 release 重装幂等；同版本不同摘要拒绝。模块被启用并加载前，Host 还会重新核对安装清单和每个文件的长度/SHA-256。

`host-probe` 是本机管理员诊断命令（开发诊断不提供 OS 隔离承诺）：要求 Host 已停止，启动独立 ModuleHost 骨架、完成 `ready`/`health`/`shutdown` 行协议后退出；不安装、不启用、不写 `installed.json`，当前也不提供 HTTP 路由或提权。缺少 ModuleHost 可执行文件时返回 `module-host-executable-missing`。

安装/回退同时写入 `package-operations.json` 的 `AwaitingRestart` 回执；Server 启动完成、`ApplicationStarted` 后按 `installed.json` 的精确版本/releaseId/artifactSha256 核对为 `Succeeded` 或 `Failed`。这不是自动重启；更新操作的启动崩溃回退见下。

Host 在加载已安装模块前写 `package-startup.json` 标记，成功到达 `ApplicationStarted` 后删除。若上次进程未删除标记，Host 会把带 `previousVersion` 的待重启更新回退到旧版本并标记 `module-package-operation-startup-rollback`；首次安装没有历史版本时把安装记录标为 `quarantined`，不发布能力、不加载程序集，并标记 `module-package-operation-startup-quarantined`，避免启动循环。

list-versions 只读版本目录的 `install.json`，不加载程序集。rollback-installed 要求 Host 已停止、管理员/root，重新核对目标版本文件哈希后把 `installed.json` 当前版本切回该版本；不修改期望启用集合、不自动重启。

remove-installed 只移除 `installed.json` 记录，默认保留版本文件；模块仍在期望启用集合中时拒绝移除。list-installed 是只读安装事实，不读出生效状态。


## 当前唯一清单（schemaVersion=3，2026-11-01）

`ModulePackageManifest` 只接受 schemaVersion=3，必填 `runtime`、`privileges`、`ui`。旧 v1/v2 清单、缺字段、未知运行模式、未知能力类别或未知字段都拒绝；不保留双解析。发布者身份继续使用 `publisherId`，不接收 `publisher` 别名。签名目录 envelope/payload、来源策略仍是其各自的 schemaVersion=1 与 `ServerModuleCatalog.v1` 签名域；它们不是模块清单版本。

- `runtime=in-process` 只接受 `purpose=official`，继续使用进程内 ABI 1.0.0。
- `runtime=module-host` 当前使用 ModuleHost ABI 2.6.0，不能公布 Core capabilities；来源可为 Host 授权的 `third-party`、`development` 或 `official`。开发来源仍需绑定服务身份与开发环境；第三方不得使用 `relaxkonos.*` 前缀。module-host 允许不声明任何提权能力。`cloud-storage` 和 `cloud-baidu` 需要 ABI 2.3.0，`cloud-webdav` 和 `cloud-s3` 的最低 ABI 仍为 2.2.0。
- `relaxkonos.database` 的 `module-host` 包需要 ABI 2.6.0。Core 的私有 broker 为 PostgreSQL 状态查询返回 Helper 状态和备份操作候选，由独立观察入口组装公开状态。打包、目录和安装兼容性检查均要求 `hostApiMinimum` 至少为 `2.6.0`。签名入口运行备份调度循环，经私有 broker 查询和提交到期时段。Core 负责时段复核、幂等受理和操作台账，Helper 保留特权执行。
- Databases 观察包的入口旁须有非空的 `.deps.json` 和 `RelaxKonOS.Protocol.dll`。`pack-package` 与 `sign-catalog` 均检查待发布归档的这两项文件。
- `privileges` 是 **能力类别 + 类型化资源范围** 的数组，最多 64 项，由 `kind` 判别。类别、字段、动作枚举和范围都按共享 `ModuleCapabilityCatalog` 校验；未知类别或未知字段直接拒绝。
  - 每个声明必须带 `platforms`（`linux`/`windows`/`macos`），且必须包含清单 `rid` 对应的平台。
  - `service.manage`：`services[{serviceId, actions}]`，动作限 `start`/`stop`/`restart`。已验证可执行的类别。
  - `package.manage`：`manager`（`apt`/`windows-msi`）、`sourceRef`（Host 已独立批准的来源引用，不接受 URL/公钥/摘要）、`packages`、`versions{minimum, maximumExclusive}`、`actions`（`install`/`update`/`repair`/`remove`）。apt 已接线：Host 在计划阶段通过 Helper 解析并冻结精确版本/架构/仓库/制品摘要/依赖闭包，Helper 执行前再独立重解；版本区间按 Debian 版本序比较。`windows-msi` 仍只可声明。
  - `file.manage`/`data.manage`：绝对限定根 `root`、`actions`，文件另带 `maximumBytes`。Linux 已执行 `file.manage` 的 `write`/`delete` 与 `data.manage` 的 `preserve`/`backup`/`delete`；`set-mode`/`set-owner`/`restore` 仍只可声明。
  - `account.manage`：`accounts`、`groups`、`actions`（`create`/`delete`/`grant`）。
  - `network.manage`：`interfaces`、`ports[{minimum, maximumExclusive}]`、`actions`。
  - `secret.reference`：`secrets[{purpose, target, permissions}]`；只声明引用，清单不含秘密值。
  - `setting.manage`：Host 定义的 `keys`、`registryRoots`、`scheduledTasks` 和 `actions`。
  - `app.manage`：`protocols`、`instances`、`actions`；MySQL `mysql-admin` 的 `query`/`rotate-credential` 已执行，`configure`/`recover-credential` 及其他协议仍只可声明。实例与凭据由 Host 的 root 应用策略拥有，模块只提交目的限定的 `secret.reference`。
  - 除 `service.manage`、apt `package.manage`、上述 Linux `file.manage`/`data.manage` 子集与 MySQL `app.manage` 的 `query`/`rotate-credential` 外，其余类别和动作只作为冻结的声明契约接受，执行时明确返回 `module.privilege_unsupported`，不退化为 shell 或逐应用专用枚举。
- `ui` 必含 `name`、`summary`、`description`、可空 `homepage`、`license`。homepage 非空时只允许 HTTPS。它们不参与来源授信判断。
- 安装事实 `installed.json` 保持 schemaVersion=2；冻结安装计划 `package-plans.json` 升级为 schemaVersion=3，Broker 计划存储为 schemaVersion=8（含包计划的冻结来源与制品身份、文件/数据冻结身份、应用实例/秘密 revision/策略摘要 policyRevision），后台许可存储为 schemaVersion=2。这些都是不同契约。每版本 install.json 必须保留 runtime；已安装清单按原始 manifest SHA-256 和全部文件摘要复查。旧安装事实与旧计划不会静默转换。
- 在线 ModuleHost 安装必须使用冻结计划；直接 install 路由拒绝它。apply 是对预览中精确版本、摘要、运行模式和结构化能力声明的代码信任确认，写入独立的 module-trust.json。离线安装仅记录文件事实，不自动信任或执行代码。管理员可通过冻结计划为同一归档首次确认代码信任，随后由 Host 启动流程验证，回执为 AwaitingRestart。回退/更新不能借用其他摘要的代码信任。
- `POST /api/v1.0/server/module-trust/{moduleId}` 使用 `{artifactSha256,manifestSha256,trusted}` 修改精确安装的代码信任；要求 ServerModulesManage 且 managed 管理模式。撤销立即阻断代理和 Broker，监督周期内关闭原进程。

能力类别与资源范围的扩展方向见[第三方模块声明式特权能力](RelaxKonOS.ModuleDeclarativePrivileges.Direction.md)。Linux 隔离启动、Broker 实施证据和未完成项见 [v2 实施记录](RelaxKonOS.ServerModuleDistribution.Design.md)。
