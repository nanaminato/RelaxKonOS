# 桌面应用优化包设计

本文描述拟议的桌面应用包模型。Standard 已按 [七项首装应用](RelaxKonOS.DesktopApplicationDistribution.Design.md#首版预装名单)缩减随包交付范围，后续将在同一组应用上实现和验证优化 `.roapp`。

## 当前载荷

Windows x64 的 29 个官方 `.roapp` 都含 `Avalonia.Base.dll`。29 份内容与该发行宿主中的文件 SHA-256 相同，在各 ZIP 中约占 24.0 MB。这是本次官方制品的测量结果。DevCli 目前将应用发布目录整体写入 `.roapp`，独立制品的构建依赖可以各不相同。

宿主加载器统一提供 Avalonia、CommunityToolkit.Mvvm 及一组 RelaxKonOS 程序集。ManagedWindow 的关闭命令公开 IRelayCommand，宿主和包必须解析到同一份 CommunityToolkit.Mvvm，否则在登出关闭窗口时可能抛出 MissingMethodException。检测还发现，样本中应用所附的 `RelaxKonOS.UI.dll` 与 `RelaxKonOS.Protocol.dll` 的摘要与该宿主不同，需要逐项核实构建差异与兼容性。WebView 实现只出现在 Browser 的归档里，由应用负责交付。 [DevCli 打包](../../Tools/RelaxKonOS.DevCli/Program.cs) · [桌面包加载器](../../Client/RelaxKonOS.Client/Services/Developer/DeveloperPackageManager.cs)

## 发布与交付

借鉴 Google Play 从发布包生成适合设备配置的安装制品，以及将可选功能按需交付的方式。RelaxKonOS 发行端按目标 OS、架构和宿主共享程序集清单生成交付包。 [Android App Bundle](https://developer.android.com/guide/app-bundle) · [Play Feature Delivery](https://developer.android.com/guide/playcore/feature-delivery)

| 交付项 | 内容与来源 |
| --- | --- |
| 桌面基础发行包 | 启动、恢复、App Installer 和宿主提供的共享程序集，每个目标仅带所需原生文件。Standard 同时携带七项首装应用的归档。 |
| 优化 `.roapp` | 保留现有扩展名和每应用独立的 ID、版本及升级生命周期。包含入口、私有依赖、资源及声明的宿主依赖。跨架构文件仅在实际需要时按目标生成。 |
| 按需与离线交付 | 在线目录公布当前平台的版本和制品摘要。已实现的 [离线软件包](RelaxKonOS.OfflineSoftwareBundle.Design.md)可携带同一批原始、已校验的 `.roapp`。 |

发布时从编译产物生成交付包。初版只省略加载器确实从宿主解析、且目标宿主提供字节完全一致程序集的文件。比较程序集名称、公钥身份、版本和 SHA-256，生成包清单上的宿主依赖声明，并校验整条依赖链仍可解析。版本名称相同但摘要不一致的程序集逐项验证后再扩大优化范围。应用专有的 WebView 和原生依赖随应用交付，构建符号单独保存。

宿主共享程序集以发行端生成的清单为权威。包只能引用该清单中允许共享的身份，不能用本地文件替换宿主版本或自行扩大共享范围。首版每个目标和应用版本只发布一份权威制品，重新生成不同字节时发布新版本。包清单和安装器契约变更时同步更新 DevCli、两类安装入口、离线包、目录工具及仓库内各调用方。

## 安装、升级与兼容性

1. App Installer 与首次预装共用验证逻辑。解包前检查来源、制品摘要、目标平台、宿主依赖和应用所需能力。错误显示缺少或不兼容的具体依赖，离线操作保持本地执行。
2. 通过既有安装计划确认后，只将应用私有文件解包至暂存目录。入口和私有依赖通过包加载上下文解析，共享依赖通过受限的宿主解析规则提供。探测通过后才切换当前版本并写安装回执。
3. 客户端升级前检查现有优化包声明的宿主依赖。在同一个计划中准备兼容应用版本或明确报告受影响的应用。应用升级失败时保留可用的旧版本；回滚目标也须通过当前宿主兼容性检查。卸载只清除应用拥有的文件和登记。

## 实施顺序

1. **落实七项 Standard。** 发行打包与首装配置共用名单，从全新数据目录完成断网安装。按目标架构测量最终 Setup、ZIP 或 MSIX，并确认按需目录仍提供其他官方应用。
2. **优化一款应用后扩展。** 从 Notepad 开始省去已经证实相同的宿主依赖。核对包内资源及剩余依赖，通过同一安装器验证首次安装、启动、升级、卸载和失败回退，再扩展到七项 Standard。
3. **覆盖兼容性和离线入口。** 验证错误 RID、缺失宿主依赖、摘要不符、宿主升级与离线导入的行为。记录每个独立 `.roapp`、整套离线包与标准 Setup 的实际字节数。

## 记事本试点

DevCli 的 `optimize-roapp` 从已有归档生成新版本。它只处理入口程序集同目录中由宿主加载器共享的 DLL。工具核对文件名、程序集名称、长度和完整字节，并保留原有依赖清单，供宿主按现行规则解析。试点使用指定的 Windows x64 Release 宿主。正式发布所需的宿主依赖声明、平台检查和发行流程接入仍待实现。

```powershell
dotnet run --project Tools/RelaxKonOS.DevCli -- optimize-roapp ./relaxkonos.notepad.roapp --host ./desktop-publish --version 1.1.0 --output ./relaxkonos.notepad-1.1.0.roapp
```

试点归档省略 15 个 DLL，从 7,605,498 字节降至 5,271,570 字节，减少 30.7%。逐项核对确认省略文件与宿主对应文件字节相同，归档中保留的文件除 manifest 版本字段之外均与输入一致。

Windows 无头验收使用测试签名的 `.rkoffline`，分别覆盖原始归档升级到优化归档，以及优化归档首次安装后再升级。两条路径都打开了对应版本安装目录中的实际记事本编辑器，测试传输记录的网络请求数为零。沿用原有的篡改和旧目录回放拒绝检查。

## Windows x64 批量优化

使用同一 Windows x64 Release 宿主优化全部 29 个官方归档。批处理脚本为每个输出递增补丁版本，并生成 SHA-256 文件和 `sizes.json`。输入目录中的归档继续作为发行基线。优化产物只与本次核对的宿主组合验收。

```powershell
./deployment/packaging/New-RelaxKonOSOptimizedApps.ps1 -DevCli ./Tools/RelaxKonOS.DevCli/bin/Release/net10.0/RelaxKonOS.DevCli.dll -HostPublishDirectory ./desktop-publish -ArchiveDirectory ./official-apps -OutputDirectory ./optimized-apps
```

29 个归档总计从 223,829,017 字节降至 156,146,211 字节，减少 30.2%。逐项核对了省略的 435 项 DLL 和宿主文件字节一致，包内保留文件除 manifest 版本字段外保持原内容，Browser 的私有 WebView 继续随包交付。批量优化产物尚未接入正式发行目录。
