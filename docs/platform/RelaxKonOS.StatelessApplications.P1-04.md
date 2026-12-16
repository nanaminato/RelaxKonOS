# P1-04 · 文件条件写入与会话隔离实施设计

> 待实施，基线代码 `3023dfeb1`。承接 [P1 总方案](RelaxKonOS.StatelessApplications.P1.md)、[P1-01 容量与冲突基线](RelaxKonOS.StatelessApplications.P1-01.md)和 [P1-02 授权与请求失效](RelaxKonOS.StatelessApplications.P1-02.md)。本文为静态分析和实施规格。未测量现有编辑容量，未验证 SSH 目标能力，未改变任何运行行为。

## 1. 范围与首先需要纠正的判断

P1-04 覆盖 A01–A08，重点改造 A02、A03 的打开、保存、另存和响应丢失处理。A04、A05 提供存储与传输边界，A01、A06–A08 以会话回归及查漏为主。Git 项目编辑器因共用模型纳入回归，不提前改变仓库登记或部署机制。

**独立代码编辑器目前不能视为已接通条件保存。** [CodeEditorPackageApp](../../Applications/RelaxKonOS.App.CodeEditor/CodeEditorPackageApp.cs#L38) 创建实现 IEditorFileWriter 的 SdkEditorWorkspaceFiles，但构造模型时未传 conditionalWriter。[模型构造函数](../../Applications/RelaxKonOS.App.CodeEditor/CodeEditorViewModel.cs#L31)直接保存可空参数，[普通保存](../../Applications/RelaxKonOS.App.CodeEditor/CodeEditorViewModel.cs#L585)在该参数为空时调用普通 WriteFileAsync。另一方面，[新建文件动作](../../Applications/RelaxKonOS.App.CodeEditor/CodeEditorViewModel.Actions.cs#L142)会尝试将文件服务转换为写入器，[Git 项目入口](../../Applications/RelaxKonOS.App.Git/ProjectEditorViewModel.cs#L31)显式传入工作区写入器。三条路径必须分别测试。仅测试注入 writer 的模型会漏掉独立包入口。

| 代码证据 | 风险 | 本期决定 |
| --- | --- | --- |
| [NotepadApp](../../Applications/RelaxKonOS.App.Notepad/NotepadApp.cs#L99)只把读取的内容交给模型，写入使用 WriteAsync | 丢失原始版本，保存时无法识别外部编辑 | 保留 SDK 读取版本，原文件覆盖必须匹配版本 |
| [ExternalAppContextFactory](../../Client/RelaxKonOS.Client/Services/AppPermissions/ExternalAppContextFactory.cs#L1001) 的 ReadAsync 已按原始字节计算版本，WriteConditionalAsync 成功后检查 IsServerSession | 接口已存在，直接在 SSH 增加 writer 仍可能把成功当作不可用 | 比对捕获的具体文件来源与授权，在发起、完成、读回三个时点分别检查 |
| [SshExplorerClient](../../Client/RelaxKonOS.Client/Services/ServerCenter/SshExplorerClient.cs#L66)实现 IExplorerClient，写入调用允许覆盖的 UploadFile，未实现 IEditorFileWriter | 普通 SFTP 覆盖没有期望版本语义 | 明确区分条件提交与普通文件传输。不能把读后再上传标为条件写入 |
| [GitTextFileWrite](../../Shared/RelaxKonOS.Protocol/Git/GitTextFileWrite.cs)限制 256 KiB，以排他句柄核对内容后原位写入 | 直接启用 writer 会改变大文件可编辑性。中断时不能承诺原子替换 | 先测两编辑器的真实入口容量，再确定是否扩展文件提交能力。Git 专用限制独立保留 |

**退出约束。** 现有可用的编辑范围不能静默缩小。若普通 Server 大文件或某 SSH 提供者尚无等价安全提交路径，对应切换保持阻塞，不能靠隐藏入口、改成只读、自动普通覆盖或测试跳过宣布完成。P1-01 缺失的容量结果、目标平台并发能力必须先补证。与 P1-03 无组件接口依赖。

## 2. 现有链路与目标分层

```mermaid
flowchart TD
    UI[记事本、独立代码编辑器、Git 项目编辑器] --> Doc[文档基线与一次保存快照]
    Doc --> Gate[应用声明、当前许可、来源与会话校验]
    Gate --> Cap[按目标选择已验证的写入能力]
    Cap --> Server[Server 条件写入]
    Cap --> SSH[具备条件语义的 SSH 提供者]
    Cap --> No[能力不足时明确阻止提交]
    Server --> API[文件端点与有效用户文件服务]
    API --> Local[本地或 Helper 执行]
    Local --> Result[成功、冲突、确定失败或结果未知]
    SSH --> Result
    Result --> Check[复核原文档与请求归属]
    Check --> Publish[更新对应文档或保留草稿]
```

### 2.1 当前 Server 路径

1. [IServerFiles](../../Framework/RelaxKonOS.App.SDK/ServerFilesContracts.cs) 提供 OpenReadAsync、ReadAsync、GetEntryAsync、WriteAsync 和 WriteConditionalAsync。流读取由调用者释放；完整文件读取已返回 ServerFileContentResult，包含内容和可空 Version。只有确认成功的缺失结果可作为不存在的线索，权限错误、未连接和读取异常均不代表文件缺失。
2. [ExplorerClient.WriteEditorFileAsync](../../Client/RelaxKonOS.Client/Apps/Explorer/ExplorerClient.cs#L129) 使用 PUT FileApiRoutes.ConditionalContent。[协议](../../Shared/RelaxKonOS.Protocol/Files/ConditionalFileWrite.cs)要求 path、content、expectedVersion 均出现，null 表示独占创建。成功返回 version。[端点](../../RelaxKonOS.Server/Endpoints/FileEndpoints.cs#L65)要求文件写策略，冲突返回 409 text-file-changed，请求体限制 1 MiB。JSON 和 Base64 开销计入传输限制。
3. [ConditionalFileEditor](../../RelaxKonOS.Server/Files/ConditionalFileEditor.cs)先校验绝对路径、内容大小和版本格式。新建在同目录建立暂存文件，写入后以 overwrite=false 移动并在 finally 清理。覆盖走 IFileService.WriteFileIfMatchAsync。独占创建不依赖客户端事先查空。
4. [LocalFileService](../../RelaxKonOS.Server/Files/LocalFileService.cs#L28) 和 [Helper 执行器](../../RelaxKonOS.PrivilegedHelper/UserExecutionExecutor.cs#L118)使用同一 GitTextFileWrite.ReplaceIfVersion。跨身份链路还涉及 [UserExecutionFileService](../../RelaxKonOS.Server/UserExecution/UserExecutionFileService.cs)、[直接执行分派](../../RelaxKonOS.Server/UserExecution/DirectUserExecutionOperations.cs)和 [请求约束](../../Shared/RelaxKonOS.Protocol/UserExecution/UserExecutionRequestPolicy.cs#L62)。不得因提交需要读取旧内容而改用权限更高的进程身份。

### 2.2 版本、身份与能力

下面为拟议逻辑接口，优先放在共享 SDK 的编辑器抽象与客户端宿主。能复用现有 DTO 的部分不另建平行格式。应用只能持有宿主签发的本地不透明引用，不能指定主机身份、系统用户或提升范围。

| 类型或调用 | 字段与责任 | 生命周期 |
| --- | --- | --- |
| FileSessionBinding | 来源种类、宿主稳定标识、连接代次、主体、工作空间、设备、应用、权限修订、提升范围及到期。SSH 另绑定已验证端点、账号、会话实例和主机信任代次 | 宿主内存。复用 P1-02 的 Begin、Invalidate、TryPublish 约束，不写平台数据库，不把令牌或密码存入键 |
| EditorWriteCapabilities | CanCreateExclusive、CanReplaceIfMatch、MaximumReadBytes、MaximumWriteBytes、ReasonCode。按来源和目标求值，未知限制不能表示无限制 | 拟由 IServerFiles 与工作区文件适配层提供只读查询，结果只能收紧界面，提交时再次验证 |
| EditorDocumentBaseline | SourceBinding、DocumentId、TargetPath、Version、Encoding、Bom、Newline、SavedText。版本从实际读取的原字节产生，路径按来源的大小写规则比较 | 每文档一份。未命名文档明确标记 New；已打开文件缺版本属于读取失败，不得混为新建 |
| EditorSaveAttempt | AttemptId、DocumentId、文档代次、编辑修订、来源票据、目标、操作种类、期望版本、提交文本及其编码字节快照 | 每次提交冻结一次。保存期间换标签、重开同名文档或迟到回执不能改变目标 |
| IEditorFileWriter.WriteEditorFileAsync(path, content, expectedVersion, ct) | 复用[现有接口](../../Framework/RelaxKonOS.App.SDK/IEditorFileWriter.cs)及 ServerFileWriteResult。覆盖传目标基线，创建传 null。成功返回实际提交字节版本，冲突走明确冲突类型 | 所有可编辑入口显式注入。模型中删除“无 writer 就普通写”的分支；无工作区的预览构造不获得写能力 |
| EditorSaveOutcome | 客户端统一结果 Saved、VerifiedContent、Conflict、Rejected、Unconfirmed、Superseded，携带可选新版本和稳定错误原因 | 仅编辑器内部归一化，不另加 REST 成功状态。Superseded 表示禁止发布，不能推断远端未写 |

保留普通文件传输使用的 WriteAsync。编辑器保存、编码转换保存、快捷键、菜单、新建和另存统一经过同一意图校验。若新增 SDK 能力成员，同步实现宿主、工作区适配器、包调用方和测试替身，不增加默认放行实现或旧 API 回退。

## 3. 条件提交和文档状态机

### 3.1 打开、修改、另存

| 操作 | 提交条件 | 完成与失败 |
| --- | --- | --- |
| 打开、按另一编码重开 | 先核对同一来源和读权；从收到的原始字节计算 SHA-256，再解码。重开有未保存内容时先处理草稿 | 同一次读取的版本与文本一起发布。禁止先读内容再单独读取较新版本配给旧文本 |
| 保存原文件 | 使用上次成功打开或成功保存时的版本。不可在提交前悄悄刷新基线 | 目标已删、被替换为目录或内容变化时保持草稿，提示重读或另存。不得改成新建 |
| 新建、另存到新路径 | 目标路径和权限有效，显式使用 null 独占创建，包括零字节文件 | 目标抢先出现时冲突，不覆盖他人文件。旧文件及当前文档路径在成功前保持原值 |
| 另存到已有路径 | 明确允许该交互的入口必须先读取目标版本并确认覆盖，再以目标版本提交。仅支持独占创建的入口继续拒绝已存在目标 | 不传来源文件的版本。拒绝读取或无法核实时不覆盖，确认后目标改变仍须冲突 |
| 保存编码或 BOM 变化 | 保留原基线，以选定编码严格生成提交字节。不可表示字符在本地拦截 | 成功才切换已保存编码和基线。无法编码不能替换为问号或触发远端写入 |

版本是内容摘要，不是文件实体 ID。相同字节的删除重建、改名后新文件、符号链接或挂载变化不能仅凭摘要识别。必须重新验证实际授权范围和路径归属。需保证实体未换时，使用提供者可证明的目标身份，无法确认则标明能力不足。不能声称 SHA-256 能发现内容曾变更又恢复的历史。

### 3.2 结果分类与读回

1. 成功回执须属于原来源和文档，返回版本与提交字节相符。更新 SavedText 为提交快照，不能取回执时的当前文本。若同一文档又有输入，推进已提交版本但保留新编辑与脏标志。若文档已重开或被销毁，丢弃旧结果。
2. 明确 409 或 EditorWriteConflictException 不进入不确定读回。保留用户文本与原基线，不自动提交。选择重新加载前确认放弃修改。选择另存必须创建新的保存意图。
3. 权限拒绝、无效路径、目标消失、容量超限、未支持的写入能力分别提示。区分目标 404 和 ExplorerClient 已识别的 editor-endpoint-unavailable，禁止在路由不可用时改发普通写入。
4. 超时、断连或发送后取消可能已经提交。[EditorWriteVerification](../../Framework/RelaxKonOS.App.SDK/EditorWriteVerification.cs)可在原会话仍有效、目标一致且有读权时读回一次，与提交字节逐字节比对。相符仅说明此刻内容一致，不能证明作者或事务执行次数。不符、无权限、再次失败均保留草稿并标记结果未确认；不重发。
5. 撤权、换主机、切换 SSH 端点、窗口关闭时先失效旧票据再取消。不得用新连接读回旧目标，禁止旧 finally 清除新请求的忙碌状态。原用户的未保存内容不向新主体展示，不为恢复草稿自动写明文缓存。

### 3.3 容量与原子性门槛

- 用 P1-01 第 6.3 节矩阵测量 A02、独立 A03、Git 嵌入编辑器在各支持通道的读取、覆盖和另存上限。测量编码后字节数，含 BOM。不能由 1 MiB HTTP 限制推算可编辑大小。先确认普通路径现有能力，不能把 256 KiB 当作全部入口的现状。
- 若基线超过当前条件路径上限，先扩展普通编辑器提供者。优先在现有条件写操作内按**有界**大小校验、分块传输和目标同卷暂存，把来源、用户、目标、长度、内容摘要及期望版本绑定到同一提交。最终在有效用户边界重验权限和版本，只有成功提交才清理会话。超时和失败清理仅限自有暂存。不能把普通上传的 overwrite 开关当条件，也不全局提高 Git 冲突文件限制。
- 若现有单次请求和 Helper 消息容量无法覆盖实测范围，再设计单一分段提交契约，明确开始、追加、提交、取消的幂等和续传语义，先评审传输上限，再切换相应入口。未取得容量证据前不新增未经验证的路由。
- 现行 ReplaceIfVersion 使用 FileShare.None、FileMode.Open、读写同一句柄、截断和 Flush。需实测并发打开、外部非协作写者、路径替换、磁盘满和中断。排他打开失败应报告占用或冲突，不能宣称所有文件系统都具有原子比较交换。若采用暂存切换，还须验证权限、所有者、链接和锁语义；无法可靠核对时不覆盖。

## 4. A01–A08 应用改造

### A01 ImageViewer · 图片加载与重试

[ImageViewerApp](../../Applications/RelaxKonOS.App.ImageViewer/ImageViewerApp.cs)通过 ServerFiles 读取图片，[模型](../../Applications/RelaxKonOS.App.ImageViewer/ImageViewerViewModel.cs)已有加载取消、状态版本和重试路径。将选图和重试绑定文件来源、窗口代次与路径。异步打开流、解码和 UI 提交后都检查票据，失效时释放流和不再使用的位图，清除旧重试路径。SSH 的 OpenReadAsync 继续限于宿主交给查看器的文件，不能借用编辑器工作区权限。

### A02 Notepad · 从普通保存迁移

- [NotepadApp](../../Applications/RelaxKonOS.App.Notepad/NotepadApp.cs)将只返回 byte[] 的委托改为携带内容与版本的读取结果。写入委托接收目标、字节、期望版本和取消令牌，返回提交版本或明确错误。维持原应用声明，不新增 SSH 入口。
- [NotepadViewModel](../../Applications/RelaxKonOS.App.Notepad/NotepadViewModel.cs)保留 _documentRevision 对本地异步操作的保护，另存文件基线。OpenPathAsync、SaveDocumentAsync、SaveToPathAsync 和编码选择共用第 3 节流程。新文档清除旧目标，取消另存不丢旧版本。当前 CanEditDocument 在保存中禁用，仍需防止模型变更和回调竞态。
- 沿用[文本编码实现](../../Framework/RelaxKonOS.UI/TextEditing/TextFileEncodings.cs)，验证 BOM、混合换行和不可表示字符。冲突、目标不存在、权限变化和结果未确认分别本地化。未确认时保持窗口与脏状态。

### A03 CodeEditor · 独立包与 Git 嵌入

- [SdkEditorWorkspaceFiles](../../Applications/RelaxKonOS.App.CodeEditor/SdkEditorWorkspaceFiles.cs)保留 SDK 状态和原始字节版本，校验成功版本非空且格式正确。冲突异常不能按一般 I/O 失败处理。
- 独立包显式提供经能力确认的写入器。不要仅靠底层对象实现接口推断可写。将与 _conditionalWriter 是否为 null 绑定的大小判断改为按来源能力判断，打开、外部刷新与另存一致。
- 各标签独立保存版本、提交快照和刷新代次。外部刷新发现本地脏文档时提示差异，不自动刷新旧基线。重命名或移动后使旧路径提交失效，迟到回执不能修改新标签。
- Git 嵌入继续使用工作区范围与写入器，不绕过仓库校验。分别测试真实包激活、Git 入口和无文件服务的预览构造。

### A04 Explorer · 编辑代理、上传和媒体

[ExplorerClient](../../Client/RelaxKonOS.Client/Apps/Explorer/ExplorerClient.cs)承担 Server 编辑提交，普通复制和传输保留独立的覆盖确认。选择器返回、上传完成和媒体展示均须核对原会话。

| 对象 | 当前边界 | 实施要求 |
| --- | --- | --- |
| [上传服务](../../RelaxKonOS.Server/Files/UploadSessionService.cs#L466)及[索引](../../RelaxKonOS.Server/Files/UploadSessionStore.cs) | IdentityKey 取 sub 或 NameIdentifier。另存目标、偏移、暂存路径、提权来源和幂等信息 | 每次继续、追加、提交和取消复核归属及必要授权。重连恢复核对原目标、长度、偏移和有效权限。提升过期不得沿用旧授权。若调整范围字段，同步检查 [Sweeper](../../RelaxKonOS.Server/Files/UploadSessionSweeper.cs) 使用原用户身份清理自有暂存的逻辑 |
| [云上传](../../ServerModules/RelaxKonOS.ServerModule.CloudStorage/CloudUploadSessions.cs) | Owner、Connection、Revision 与远端目标关联 | 换连接、凭据修订变化或所有者不符时停止旧会话，核对已发布结果后决定是否重建。相同对象名不能跨账号续传 |
| [媒体租约](../../RelaxKonOS.Server/Files/MediaLeaseStore.cs) | 租约 ID 是持有即可使用的短期能力。活动检查包含到期与用户安全版本，续期和撤销另验用户、工作空间及设备 | 停止播放、切换主体或撤权时停止使用并撤销原租约。要保证旧 URL 跨会话失效，需在服务端绑定可验证的签发会话并在失效后拒绝，覆盖[签发与续期](../../RelaxKonOS.Server/Endpoints/AppCapabilityEndpoints.cs)和实际读取。仅清 UI 或等 TTL 不算通过，禁止记录租约 URL |

### A05 SshFiles · 文件交接与连接边界

[SshFileOpener](../../Client/RelaxKonOS.Client/Services/ServerCenter/SshFileOpener.cs)转交图片查看器或代码编辑器。[应用上下文](../../Client/RelaxKonOS.Client/Services/AppPermissions/ExternalAppContextFactory.cs#L226)对 SSH 代码编辑器使用专门工作区判断。不得将此例外扩大到其他应用。

1. 以 [SshDesktopSession](../../Client/RelaxKonOS.Client/Services/ServerCenter/SshDesktopSession.cs) 的实际连接与已验证指纹绑定读写。同名路径、主机别名或复用端点对象不能证明仍是旧连接。连接代次变化后清除旧目录、预览、选择和进度。
2. 分开处理仅选择文件的流读取和获准的编辑工作区。读写完成后统一检查捕获来源，替换当前成功后只看 IsServerSession 的判断，不能改成任意工作区在线即可。
3. 提供者分别证明独占创建、条件覆盖和容量。普通 UploadFile、先读再写、先查存在再 RenameFile 都不能证明条件覆盖。优先核查目标已有的原生条件提交能力，不要求安装 Server 或静默部署脚本。没有可靠能力时提示限制，保留编辑内容并提供用户明确选择的安全副本去向。原有能力等价性未解决前不发布该路径的切换。
4. 分别验证断连、上传取消、主机指纹变化和同名文件并发修改。重连须重新验证身份，不自动向新会话提交旧操作。

### A06 TaskManager · 进程身份与提升重试

[ProcessTerminationFlow](../../Client/RelaxKonOS.Client/Apps/TaskManager/ProcessTerminationFlow.cs)已有 isCurrent 和 RequiresElevation 分支，[Server 端点](../../RelaxKonOS.Server/Endpoints/SystemMonitorEndpoints.cs#L81)要求 ExpectedStartTime。冻结主机、PID 与原启动时间，确认框返回、普通提交、提权重试及刷新均核对原目标。除用户明确选择管理员模式外，仅明确要求提升的拒绝结果允许进入提升流程。缺启动时间、目标消失或连接错误时不得重试。PID 复用使用模拟数据验证。

### A07 Terminal · 重连与重新附加

[TerminalSessionManager](../../RelaxKonOS.Server/Terminal/TerminalSessionManager.cs)按终端 ID 管理内存中的 PTY 并核对 UserId，[TerminalHub](../../RelaxKonOS.Server/Hubs/TerminalHub.cs)处理附加和关闭。保留同一主体获授权的重新附加能力。连接代次变化时取消旧输入和输出订阅，新连接在重新验证主机、主体、终端 ID、执行身份和管理员权限后再绑定。旧帧不得写进新标签。断开传输与显式结束 PTY 分开验证。Server 重启后旧引用不能恢复原 PTY，新建须明确显示为新会话。

### A08 PortForwarding · 本地监听所有权

[PortForwardingService](../../Client/RelaxKonOS.Client/Apps/PortForwarding/PortForwardingService.cs)为桌面单例，维护本机转发进程；[能力封装](../../Client/RelaxKonOS.Client/Services/AppPermissions/PortForwardingCapability.cs)检查授权和生命周期。区分从 Server 推导的目标与独立配置目标。

- 每条记录绑定创建主体、所属会话、实际 SSH 目标和启动代次。List、Update、Stop 与变更通知按归属过滤。
- 拟将管理窗口关闭与所属会话结束分开。前者解除订阅，后者及撤权、显式停止、应用退出须释放对应监听和自有进程。独立目标按其自身所有者清理，不误停其他会话。
- 核对启动中退出、端口冲突、替换失败、迟到退出事件和重复停止。维持主机信任要求，偏好不得保存密码或活动转发。

## 5. 实施顺序与代码范围

| 工作项 | 改造内容 | 退出条件 |
| --- | --- | --- |
| 04-1 | 固定真实包入口、Git 嵌入、Server 与 SSH 调用计数、原容量和冲突结果 | P1-01 基线可复核。普通写、条件写和未提供能力分列 |
| 04-2 | 接入 P1-02 的客户端代次与许可失效，定义 SDK 能力、文档基线、保存快照和结果分类 | 模拟提供者可复现撤权、切换、迟到回执及冲突，普通与 SSH 上下文不互相放行 |
| 04-3 | 核对 ExplorerClient、FileEndpoints、有效用户与 Helper，独立验证 SSH 和大文件方案 | 证明支持的条件操作与原能力等价。能力不足记阻塞，不用普通覆盖兜底 |
| 04-4 | 接通独立 A03，回归 Git，再切换 A02。同步调整编码保存、另存、新建、文件树及中英日提示 | 编辑器真实入口不再普通覆盖。交叉冲突、草稿保留和容量回归通过 |
| 04-5 | 核查 A01、A04、A05 资源边界和 A06–A08 运行会话，仅对确认缺口改生产逻辑 | 旧会话不能影响新主体，合法续传和重新附加仍可用 |
| 04-6 | Windows、Linux 支持模式与独立 SSH 目标联调 | 按平台和提供者归档差异、能力和故障证据，逐项判定 |

接口变化须同步更新所有仓库调用方、测试替身、示例及应用文档，不引入旧格式解析或备用路由。涉及共享协议、Core、Helper 时部署相匹配的受影响组件并记录原因。仅云模块变化时按仓库最小部署方式核对签名包、回执、运行版本及健康。Android 若涉及共同协议，同步调用方，专项说明仅放[Android 自有文档](../../Client/RelaxKonOS.Client.Android/docs/)。

## 6. 验收矩阵

所有用例均待执行。复用 P1-01 的 H1/H2、用户 A/B、连接代次 g1/g2 与根外可丢弃文件。在同名不同主机、不同用户、同一端点重连三种环境下分别复测。用可控完成信号制造竞争，记录读取、普通写、条件写、重试次数及写前后摘要，禁止采集正文、密码、租约链接与终端输出。

| 编号 | 输入与操作 | 通过条件 |
| --- | --- | --- |
| 04-T01 | 通过真实包入口打开 A02、独立 A03 和 Git 嵌入文档，各保存一次 | 每次条件提交一次，普通写零次，期望版本来自打开时的原始字节。核对实际写入路径 |
| 04-T02 | 两窗口打开同一目标，轮换 A02 与 A03 先后保存，再用原生工具改文件 | 后提交者冲突，第一次内容完好，脏文本保留，不重试。重新加载须明确确认 |
| 04-T03 | 空文件、目标抢先出现、原文件被删、另存覆盖确认后目标变化 | 空文件有有效摘要。独占创建仅一个成功。旧覆盖不创建文件，不误用来源版本，临时文件按归属清理 |
| 04-T04 | 编码、BOM、中文、LF、CRLF、混合行尾和不可编码字符 | 未修改范围按原语义保留。编码失败零写入，取消编码对话框不改变基线 |
| 04-T05 | 0、1、262143、262144、262145、524288、1048576 字节及实测上限两侧 | 分通道列出打开、覆盖、另存和读回结果。按最终字节计量，无静默截断或容量回退。Git 限制与普通编辑器分开 |
| 04-T06 | 提交后丢响应，分别模拟读回一致、不一致、撤权和读回失败 | 原授权下最多读回一次，无重发。仅字节相符可标内容已验证，其余保留未确认结果。撤权后零新读取 |
| 04-T07 | 保存中换标签、关闭并重开同名文档、更新模型文本、移动文件、重连或切用户 | 旧回执不能清除新脏状态、改变新路径或发布给另一主体。同一文档后续保存引用最新已证实的版本 |
| 04-T08 | Server 直接执行与 Helper 路径分别测试访问拒绝、目标占用、外部替换、磁盘满和中断 | 无权限回退、无错误成功。区分未写入与可能部分写入，记录实际磁盘状态及恢复证据。无法满足保护要求的路径保持阻塞 |
| 04-T09 | A01 慢图先请求、快图后返回，撤权后旧流到达，SSH 尝试读取非交接文件 | 仅显示当前图片，旧流释放，越界读取拒绝，源目录无旁路元数据 |
| 04-T10 | A04 中断续传后切用户、提升到期、云连接修订改变、撤销媒体租约后再访问 | 新主体不能追加、提交或取消他人上传，旧租约实际读取失败。合法原主体重新授权后按原进度继续，不覆盖完整文件 |
| 04-T11 | A05 无 Server 的 SSH 主机，变更主机指纹、断连、同名目标竞争、重新连接 | 重新验证目标，旧连接零自动提交。缺条件能力时不宣称冲突保护，实测提供者能力达标后才通过切换 |
| 04-T12 | A06 PID 复用、提升确认时换主机、普通网络错误 | 不操作替代进程，不自动提权，重试保持原启动时间 |
| 04-T13 | A07 断线重附、跨用户附加、管理员权限失效、Server 重启后旧帧到达 | 原主体按授权重新附加，越权拒绝。旧输出不串流，新终端不冒充恢复的旧 PTY |
| 04-T14 | A08 创建中退出、关闭管理窗口、结束所属会话、撤权、重复停止、目标替换失败 | 监听按真实归属存续或释放，其他会话不受影响，无孤儿转发，偏好不含密码 |

### 测试落点与完成判定

- 桌面优先扩展 [NotepadWorkspaceChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/NotepadWorkspaceChecks.cs)、[EditorDraftStateChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/EditorDraftStateChecks.cs)、[ProjectEditorChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ProjectEditorChecks.cs)。增加真实包入口和提供者调用计数，不能仅在模型测试注入 writer。
- A01、A05–A08 复用 [ImageViewerWorkspaceChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/ImageViewerWorkspaceChecks.cs)、[SSH 文件界面检查](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/SshFileBrowserLayoutChecks.cs)、[任务管理器测试](../../Tests/Client/RelaxKonOS.TaskManager.Tests/)、[TerminalDisconnectChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/TerminalDisconnectChecks.cs)、[PortForwardRuntimeChecks](../../Tests/Client/RelaxKonOS.WindowPreviews.Tests/PortForwardRuntimeChecks.cs)。界面快照不能代替连接、权限及端口实测。
- 服务端扩展[有效用户检查](../../Tests/Server/RelaxKonOS.Server.Tests/ServerCoreChecks.UserExecution.cs)、[上传检查](../../Tests/Server/RelaxKonOS.Server.Tests/UploadSessionChecks.cs)、[终端 Hub 检查](../../Tests/Server/RelaxKonOS.Server.Tests/TerminalHubContractChecks.cs)，新增条件提交、租约读取与撤销反例，注册到实际测试入口。
- 每条证据记录提交、安装模式、应用入口、来源及能力、身份代号、文件规模、预期与实际、磁盘摘要、调用次数和清理结果。阻塞、失败、未执行、不适用单列。出现越权、静默覆盖、普通写兜底、丢失草稿、会话串用、原编辑容量下降或未验证的 SSH 能力时，不关闭 P1-04。
