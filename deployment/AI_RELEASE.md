# RelaxKonOS 系统本体 AI 发布指南

适用于在 RelaxKonOS 仓库内协助维护者发布桌面宿主、服务端及安装介质的 AI。日常独立更新的 Applications/ 和 ServerModules/ 保留原位，交给 RelaxKonBuild。不要为单个扩展改动默认重发系统。若变更涉及核心注册、宿主契约、Helper 或部署协议，先说明需要一起升级的组件。

## 1. 确定发布范围

1. 记录维护者指定的版本、提交或标签、包类型、目标 RID、渠道、下载域和应用目录地址。未指定正式发布时只生成隔离候选，不改线上清单。不能猜测生产版本、证书或签名身份。
2. 从仓库根运行 `git status --short`、`git rev-parse HEAD`、`dotnet --version` 和 `python --version`。按 global.json 选 SDK。用专用干净检出，保留用户现有改动。每个工作树串行执行，避免多个 DevCli 共享 bin/obj。
3. 通过 `pwsh Tools/verify.ps1 -List` 查看测试，运行与改动相关的套件。服务端部署至少检查 server-deployment-definition，模块协议变更还需 server-modules。记录退出码和日志，缺工具、测试失败或缺目标设备均须明确标注。
4. 使用新的独立输出目录。打包脚本会删除同名旧目录与文件。输出目录不得指向源码、官网 Content、活动发布目录或旧版归档。日志、签名材料与公开文件分开保存。

## 2. 选择入口

| 产物 | 入口与边界 |
|---|---|
| Windows、Linux 客户端和服务端 ZIP | [New-RelaxKonOSRelease.ps1](packaging/New-RelaxKonOSRelease.ps1)，win-x64、win-arm64、linux-x64、linux-arm64。可用 client、server、all |
| Linux 原生构建 | [package-relaxkonos.sh](packaging/package-relaxkonos.sh)，用 bash 执行，传入版本、RID、Release、输出目录和包类型，确认 Python 3 可用 |
| macOS Apple Silicon 便携客户端 | PowerShell 入口仅允许 osx-arm64 与 client。必须在 Mac 上验证架构、权限、启动、签名与公证。未通过前不得标为正式可分发 |
| Windows 安装程序 | [Setup](packaging/New-RelaxKonOSClientSetup.ps1) 需要 RelaxPack CLI 和引擎，[MSIX](packaging/New-RelaxKonOSClientMsix.ps1) 需要确认身份、版本与签名。先读取脚本参数和 [客户端分发说明](ClientDistribution.md) |
| Android | 遵循 [Android 项目发布流程](../Client/RelaxKonOS.Client.Android/docs/development/android-release.md)，移动端命令和证书策略只在该文档维护 |

## 3. 构建与检查

以下是 PowerShell 单目标演练模板。替换示例版本、RID 与包类型。示例下载域只供测试。正式构建前设置真实 HTTPS 地址，若需要桌面在线应用源，传入 `-OfficialDesktopCatalogUri`，其值应指向固定 HTTPS catalog.json。仅服务端任务不要传桌面目录参数。

```powershell
$ErrorActionPreference = 'Stop'
$version = '0.0.1'
$rid = 'win-x64'
$kind = 'client'
$out = Join-Path ([IO.Path]::GetTempPath()) ("relaxkon-release-" + [guid]::NewGuid())
pwsh -File deployment/packaging/New-RelaxKonOSRelease.ps1 -Version $version -Runtime $rid -PackageKind $kind -Configuration Release -OutputDirectory $out -DownloadBaseUri https://downloads.invalid/relaxkonos/stable
if ($LASTEXITCODE) { throw '打包失败' }
$bundle = Join-Path $out "RelaxKonOS-$version-$rid-$kind"
$zip = "$bundle.zip"
$descriptor = Get-Content "$zip.json" -Raw | ConvertFrom-Json
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
if ($descriptor.sha256 -ne $hash -or ((Get-Content "$zip.sha256" -Raw) -split '\s+')[0] -ne $hash -or
    $descriptor.runtime -ne $rid -or $descriptor.packageKind -ne $kind -or $descriptor.version -ne $version) {
    throw '发布描述、版本或摘要不符'
}
$check = Join-Path $out "verify-$rid-$kind"
Expand-Archive -LiteralPath $zip -DestinationPath $check
python deployment/verify-release-inventory.py $check $kind $rid
if ($LASTEXITCODE) { throw '解压文件清单验证失败' }
if ($kind -eq 'server') {
    dotnet run --project deployment/packaging/RelaxKonOS.ReleaseVerifier -c Release -- verify $zip server $rid
    if ($LASTEXITCODE) { throw '服务端归档验证失败' }
}
```

- 选 all 时分别对 client 和 server 执行检查，不要把 all 当成实际文件名或校验类型。ReleaseVerifier 仅支持 server。不要跳过文件清单校验。
- 桌面检查入口程序、内置 OfficialApps、目录地址、模块契约和启动。打包脚本会调用 Tests/Client/verify-desktop-distribution.py。Linux 和 macOS 还要用原生解压工具验证可执行权限。
- 服务端确认 Server、Guardian、PrivilegedHelper、ServerModuleHost 来自同一提交，检查 payload 下 server/module-host、Linux 用户入口、LF 脚本及校验器。验证安装、启动、升级、卸载和失败恢复。不得将额外生成的模块签名输入目录当成发布包。
- 在隔离目标机做原生检查。交叉编译成功仅证明已生成文件。对已签名介质校验证书身份和有效性。签名改变文件后必须重新生成受影响的清单、摘要和归档，不能复用旧摘要。

## 4. 官网交付与回退

1. 只把已验证的 ZIP、同名 .zip.json 与 .zip.sha256 放进独立交付输入目录。不要将临时目录、测试日志或整个构建工作区交给下载站点。
2. 官网仓库的 deployment/Publish-RelaxKonOSRelease.ps1 负责导入成品。先复制当前完整交付数据到隔离候选，显式指定 -SourceDirectory、-DeliveryRoot、-WebsiteDownloadsPath、-PublicBaseUri。该脚本默认路径会写官网源码目录，禁止用默认路径演练。
3. 比较原清单和候选清单，检查版本路径没有被覆盖，只有服务端更新对应 RID 的 latest。确认没有测试域、私有文件或无关删除。先交付不可变文件，再切换清单。没有发布授权时停在候选目录。
4. 获准上线后从用户入口检查 /api/downloads、版本文件 HEAD、Range、完整下载摘要与服务端 latest。检查缓存刷新。失败时恢复上一份清单及 latest，保留既有版本文件，避免中断正在下载的用户。
5. 返回发布报告，列出提交、工具链、版本与目标、输出位置、SHA-256、测试和签名结果、未验证项、实际部署状态及回退位置。没有线上探测结果时不得报告已上线。

