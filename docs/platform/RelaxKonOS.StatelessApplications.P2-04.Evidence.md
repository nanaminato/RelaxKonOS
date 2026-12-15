# P2-04 隔离回归与验收证据索引

[验收方案](RelaxKonOS.StatelessApplications.P2-04.md) §5 第 0 步。P1 受限项按约定留待补验。P2 尚无完成恢复演练的 S1、三试点正式制品组合或回退证明。当前允许开展 E0、夹具和隔离原型，不能切换生产路径。

## E0 运行记录

2026-12-16，提交 `468288bb12523433b9e41852d1bf58ac6bab70ed`，Windows x64，本地开发身份，.NET SDK 10.0.400，Git 2.55.0.windows.3。使用 Debug 的 net10.0 测试 DLL、测试项目自建数据库与临时样本。未部署、未卸载，未用真实网络账号。制品指纹仅标识本地测试入口，不能充当正式包签名或设备版本。

GitWorkspace 首次通过 dotnet run 启动，在第 21 项之后因拒绝创建临时目录中断。更换到仓库外目录后子进程仍被拒绝。使用仓库内 .tmp 时第 30 项之后普通目录原生身份断言失败，该路径有仓库祖先。最终在项目同级 artifacts 下创建独立临时根并直接执行 DLL，保留原断言。其他测试使用仓库内 .tmp。下列命令在仓库根的独立 PowerShell 会话执行，要求 .tmp 和项目同级 artifacts 已存在且可写，后者的祖先不能是 Git 仓库。

```powershell
$ErrorActionPreference='Stop'
$ordinaryTemp=[IO.Directory]::CreateDirectory((Join-Path (Resolve-Path ../artifacts) ('p204-'+[guid]::NewGuid().ToString('N')))).FullName
function Invoke-IsolatedChecks([string]$project,[string[]]$filters) {
  $env:TEMP=$ordinaryTemp
  if(!$project.EndsWith('GitWorkspace.Tests')){$env:TEMP=(Resolve-Path .tmp).Path}
  $env:TMP=$env:TEMP
  dotnet build $project -m:1 -p:NuGetAudit=false -v:q | Select-String 'error |错误'
  if($LASTEXITCODE){throw "Build failed $project"}
  foreach($filter in $filters){
    $arguments=@()
    if($filter){$arguments+= $filter}
    $dll=Join-Path $project ("bin/Debug/net10.0/"+(Split-Path $project -Leaf)+".dll")
    $log=dotnet $dll @arguments 2>&1
    if($LASTEXITCODE){$log|Select-Object -Last 12; throw "Failed $project $filter"}
    "$project $filter lines=$($log.Count) $($log|Select-Object -Last 1)"
  }
}
Invoke-IsolatedChecks Tests/Server/RelaxKonOS.GitWorkspace.Tests @('')
Invoke-IsolatedChecks Tests/Server/RelaxKonOS.Server.Tests @('--git-conflicts-only','--push-preview-only','--current-nginx-only','--nginx-native-only','--webserver-only','--smb-samples-only','--file-services-only','--managed-component-cleanup-only')
Invoke-IsolatedChecks Tests/Client/RelaxKonOS.WindowPreviews.Tests @('--git-capability-only','--git-dock-only','--current-nginx-only','--nginx-native-only','--file-share-dialog-only')
Invoke-IsolatedChecks Tests/Client/RelaxKonOS.FileServices.Tests @('')
```

### 执行结果

最终一轮四个项目构建成功，以下 15 个独立进程均退出 0。计数以运行器明确报告为准，输出行数不代表断言数。冲突入口包含推送预览，单独复跑不重复计入专项。

| 入口 | 筛选项 | 观察到的结果 |
| --- | --- | --- |
| GitWorkspace | 全部 | 164 项工作树集成检查通过 |
| Server | --git-conflicts-only | 冲突、模拟身份和推送预览通过 |
| Server | --push-preview-only | 15 项通过 |
| Server | --current-nginx-only | 实例选择与证书部署通过 |
| Server | --nginx-native-only | 入口图、文件身份、启动参数、TLS、作用域观察通过 |
| Server | --webserver-only | Web 服务回归通过 |
| Server | --smb-samples-only | Samba 样本、条件补丁、隔离发布与 Windows 合成权限通过 |
| Server | --file-services-only | 文件服务回归通过，包含错误分类 |
| Server | --managed-component-cleanup-only | 清理失败与回执模拟通过 |
| WindowPreviews | --git-capability-only | SDK 外部激活与探测通过 |
| WindowPreviews | --git-dock-only | 多标签与预览通过 |
| WindowPreviews | --current-nginx-only | 当前实例及组件中心转交通过 |
| WindowPreviews | --nginx-native-only | 只读状态与迟到响应通过 |
| WindowPreviews | --file-share-dialog-only | 共享对话框通过 |
| FileServices | 全部 | 发现、授权串行化、凭据重试和安装路由通过 |

| 测试入口 | SHA-256 |
| --- | --- |
| RelaxKonOS.GitWorkspace.Tests.dll | A0C29AB065181C409613EB46B6F35DF77271B3682EE4452910B0564016D679BF |
| RelaxKonOS.Server.Tests.dll | 6E98E117B7AE17BA13E7CD36733DE23793DE5FB50929E8A51B566FD59184D97C |
| RelaxKonOS.WindowPreviews.Tests.dll | 479F834A9264580C31A72078ECCC182B51975A14F6AAE8C5AABDADAE45B47805 |
| RelaxKonOS.FileServices.Tests.dll | 2424553782183021CA4D6BD1F08637563BB6B45568CA45011FE99B4414C98B09 |

## 38 个覆盖格

按总表 §4 展开。Git 专项 01-T15 还要求 X02–X05，故 X03、X04 同时纳入 01-T15。各行均未签核。

| 试点 | 场景 | 专项 | 状态 |
| --- | --- | --- | --- |
| Git | X01 | 01-T14 | 待分域验证 |
| Git | X02 | 01-T08、01-T15 | 待分域验证 |
| Git | X03 | 01-T06、01-T07、01-T15 | 待分域验证 |
| Git | X04 | 01-T09、01-T10、01-T11、01-T12、01-T15 | 待分域验证 |
| Git | X05 | 01-T15 | 待分域验证 |
| Git | X06 | 01-T14 | 待共同重装 |
| Git | G01 | 01-T01、01-T02 | 待分域验证 |
| Git | G02 | 01-T03、01-T04 | 待分域验证 |
| Git | G03 | 01-T05、01-T06 | 待分域验证 |
| Git | G04 | 01-T07、01-T08 | 待分域验证 |
| Git | G05 | 01-T09、01-T10、01-T11 | 待分域验证 |
| Git | G06 | 01-T02、01-T12、01-T13 | 待分域验证 |
| Nginx | X01 | 02-T01 | 待分域验证 |
| Nginx | X02 | 02-T04 | 待分域验证 |
| Nginx | X03 | 02-T05 | 待分域验证 |
| Nginx | X04 | 02-T08、02-T12 | 待分域验证 |
| Nginx | X05 | 02-T10、02-T13 | 待分域验证 |
| Nginx | X06 | 02-T14 | 待共同重装 |
| Nginx | N01 | 02-T01、02-T02 | 待分域验证 |
| Nginx | N02 | 02-T03、02-T04、02-T13 | 待分域验证 |
| Nginx | N03 | 02-T06、02-T07 | 待分域验证 |
| Nginx | N04 | 02-T08 | 待分域验证 |
| Nginx | N05 | 02-T09、02-T10 | 待分域验证 |
| Nginx | N06 | 02-T11 | 待分域验证 |
| Nginx | N07 | 02-T12 | 待分域验证 |
| SMB | X01 | 03-T01 | 待分域验证 |
| SMB | X02 | 03-T02 | 待分域验证 |
| SMB | X03 | 03-T03 | 待分域验证 |
| SMB | X04 | 03-T08、03-T10 | 待分域验证 |
| SMB | X05 | 03-T11 | 待分域验证 |
| SMB | X06 | 03-T14 | 待共同重装 |
| SMB | S01 | 03-T01 | 待分域验证 |
| SMB | S02 | 03-T04、03-T05 | 待分域验证 |
| SMB | S03 | 03-T06、03-T07 | 待分域验证 |
| SMB | S04 | 03-T08、03-T13 | 待分域验证 |
| SMB | S05 | 03-T07、03-T09 | 待独立网络验证 |
| SMB | S06 | 03-T05、03-T10、03-T11 | 待分域验证 |
| SMB | S07 | 03-T12、03-T13 | 待分域验证 |

## 43 条专项的待验项

下表列出每条至少一项必须补齐的证据。完整操作与断言沿用 [Git](RelaxKonOS.StatelessApplications.P2-01.md)、[Nginx](RelaxKonOS.StatelessApplications.P2-02.md)、[SMB](RelaxKonOS.StatelessApplications.P2-03.md) 各专项原表。E0 入口通过不能直接关闭专项。

| 专项 | 场景 | 待验证或尚缺实现 |
| --- | --- | --- |
| 01-T01 | G01 | 正式包无收藏开根和子目录 |
| 01-T02 | G01、G06 | 收藏读故障及取消后重开 |
| 01-T03 | G02 | 实机关联、嵌套和子模块索引独立 |
| 01-T04 | G02 | 异常仓库、裸仓库与工具缺失对照 |
| 01-T05 | G03 | 受限账号下替换链接与越界 git-dir |
| 01-T06 | X03、G03 | 模块重载、跨账号与私有 HOME |
| 01-T07 | X03、G04 | 脏树搜索前后原生索引对照 |
| 01-T08 | X02、G04 | 断网、超时及无后台构建证据 |
| 01-T09 | X04、G05 | 双窗同一物理目标并发 |
| 01-T10 | X04、G05 | 外部切分支与冲突阶段实测 |
| 01-T11 | X04、G05 | 编辑器交叉保存并断连换树 |
| 01-T12 | X04、G06 | E5 改上游、丢回执与撤凭据 |
| 01-T13 | G06 | 停用模块时在途任务与部署拒绝 |
| 01-T14 | X01、X06 | 新库重授权及四时点保留重装 |
| 01-T15 | X02、X03、X04、X05 | 错包、锁超时及重启后恢复 |
| 02-T01 | X01、N01 | 三数据组下同入口与伪造元数据对照 |
| 02-T02 | N01 | 双入口实际进程及停止态核验 |
| 02-T03 | N02 | 生产入口通配展开与真实监听对照 |
| 02-T04 | X02、N02 | 受限身份、拒读与无权零调用 |
| 02-T05 | X03 | 正式客户端延迟回送与预览零写 |
| 02-T06 | N03 | 实机切换后逐字节比对 |
| 02-T07 | N03 | 新建和移除单块正例及 ACL 对照 |
| 02-T08 | X04、N04 | 链接替换、并发与无重载记录 |
| 02-T09 | N05 | 候选隔离及切换后失败现场 |
| 02-T10 | X05、N05 | 中断恢复、健康与外改冲突 |
| 02-T11 | N06 | 共用证书实测指纹、续期与内容 |
| 02-T12 | X04、N07 | 停止态、提升过期与丢回执 |
| 02-T13 | X05、N02 | 首次引导外改、收据丢失 |
| 02-T14 | X06 | 依赖保留和四时点 HTTP/TLS |
| 03-T01 | X01、S01 | 无专属文件、无台账实机重新授权 |
| 03-T02 | X02 | 双平台拒绝、部分、空和超时对照 |
| 03-T03 | X03 | 真实双客户端会话与延迟回送 |
| 03-T04 | S02 | Linux testparm 与继承、非目标字节 |
| 03-T05 | S02、S06 | Linux 创建正例未开放，停服和重载待验 |
| 03-T06 | S03 | Windows 实机分页、备注与 DACL 保真 |
| 03-T07 | S03、S05 | 权限发布未放行，实测拒绝项与目录 ACL |
| 03-T08 | X04、S04 | 双平台同名替换及提升过期 |
| 03-T09 | S05 | E5 三账号断开重连及撤权 |
| 03-T10 | X04、S06 | 真实断连、重复提交与原生调用计数 |
| 03-T11 | X05、S06 | EF 重启、外改、审计和台账恢复 |
| 03-T12 | S07 | 完整引用对照与清理模拟 |
| 03-T13 | S04、S07 | 缺身份连续证明，移除正例未开放 |
| 03-T14 | X06 | 双平台四时点及独立网络拒绝 |

## 跨应用

| 场景 | 所需对照 | 状态 |
| --- | --- | --- |
| 04-I01 同机身份隔离 | E1、E3-S、E6 双主机晚到响应和跨领域授权 | 未执行 |
| 04-I02 同一文件多入口 | 同一 public 文件的 SMB 写入、旧编辑冲突和 HTTP 回读 | 未执行 |
| 04-I03 跨服务故障 | EF 三类故障及 Core、无关模块对照探针 | 未执行 |
| 04-I04 契约与版本 | 错配拒绝、匹配部署、失败回退及实际请求 | 未执行 |
| 04-I05 引用风险 | 根路径交叉引用清单与零删除记录 | 未执行 |
| 04-I06 共同重装 | E1、E3-S 共同重装及 E2、E4 用户范围复测 | 未执行 |

正式验收前按方案 §6 为每个适用环境、数据组、身份、故障分支另建执行行。P2 签核仍缺实机四时点证据、故障恢复及逐项复核。P3 可使用这些反例构建独立夹具，不继承试点的领域引用或操作授权。
