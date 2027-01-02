# RelaxKonOS 证书管理器设计

## 管理权限与取消

证书预检、签发、变更、取消、Kestrel 恢复计划和卸载交接要求当前工作区控制权。取消操作进入台账锁后先复核管理权限，再查找操作。控制权失效返回 403，不能据此判断操作是否存在。已受理任务继续执行，直到后台记录终态。桌面把登录、设备、工作区、传输地址和原授权修订绑定到请求，提权后仍核对原上下文。HTTP 401 不触发写请求重发，明确要求提权时沿用原幂等键。读取和撤销回执时核对相应操作或计划标识。

本机私有 ACME 回归可以在 Debug 构建 Server.Tests 后运行 `Tests/Server/run-acme-isolated-linux.ps1`。脚本使用已存在的断网测试镜像及两份已固定摘要的 Pebble 二进制，缺少依赖时退出。见[分模式验收](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#certificate-control-1136)。

## 离线密钥输入

证书版本密钥、Nginx 私钥、ACME 账号密钥和跨主机证书或撤销记录传输使用独立的 32 字节恢复密钥。命令从标准输入读取密钥后先拒绝全零值。跨主机传输还要匹配操作者提供的密钥指纹。校验失败返回 66，不读取后续材料，也不取得宿主执行锁。密钥仍须由操作者随机生成并单独保管。

## 桌面证书操作的回执核对

证书管理器对签发、自签、Kestrel 部署、续期、吊销和删除检查受理回执的动作和证书 ID。针对已有证书时还须与选中的 ID 一致。后续轮询和取消只接受原操作 ID、证书 ID 和动作完全一致的回执。取消回执不匹配时仍观察原任务，允许用户再次请求取消。服务端终态决定操作结果。

已获操作 ID 后，轮询断线、记录缺失或回执不匹配时显示原操作 ID 和结果未确认提示。关闭工作区会停止本地观察，连接失效后禁止通过旧工作区取消操作。客户端不会自动重提或代为取消。若提交时未取得操作 ID，应核对服务端记录后再决定是否重试。

主窗口绑定启动时的账号、工作区与连接。收到会话失效通知后关闭主窗口和附属对话框，独立的续期历史窗口也随主窗口关闭。重新登录后须重新打开证书管理器。未提交的输入不会带到新会话。

### 从设置更换服务器 HTTPS 证书

设置使用自己的三语资源显示指纹、操作进度和结果。只有所选证书的 `deploy-kestrel` 操作可以确认本次换绑。轮询固定使用受理时的操作 ID，并核对证书 ID、动作以及读写权限。回执丢失、标识不符或轮询中断时，需要先刷新列表并查看服务器当前使用的证书。刷新成功后仍需重新勾选确认。连接失效会停止本地观察并关闭换绑对话框。

## 主域名冲突与登记边界

Core 按全局存储设置解析证书、操作历史、续期尝试、部署和 Nginx 绑定。省略或留空 `Storage:Provider` 均使用 SQLite。SQLite 安装以 `certificate_records` 为证书清单和按 ID 查询的依据。签发和换版在同一个写事务中先校验主域名唯一性，写入版本、Nginx 稳定路径和当前索引后再提交。另一个 ID 已占用同一主域名时，操作返回 `certificate.primary_domain_conflict`，不会为冲突的签发写入证书、私钥或索引。相同 ID 的正常换版仍受支持。不同证书可以包含相同的备用名称。

文件写入异常时数据库事务回滚。文件系统与数据库没有联合原子提交。若中断留下未登记的材料，按 ID 查询和清单均不会因文件存在而自动恢复登记，空库也遵守同一规则。须停服核对操作记录、证书版本、指纹、索引和引用关系，禁止直接删除未知材料。仅文件存储的测试环境仍读取文件索引。

## 导入证书的权限边界

`kind=imported` 表示仅在本机管理部署的证书。管理员须核对指纹、主机名、信任链及签发方吊销状态，并在到期前手动更换。手动续期、自动扫描和吊销均不使用这类证书访问 ACME。部署和删除仍需各自的授权。

### 系统版离线转交

从安装版本的 Server 目录运行，使用与本机服务相同的生产配置。Linux 使用服务账号和服务环境文件，Windows 使用管理员终端。停止 Core 及可能争用宿主锁的工作进程。源端在导出和确认转交期间保持停服，阻止并发换版或撤销。只处理内置证书模块已启用的 SQLite 系统版。两端的 `data` 均须指向该安装自己的数据库与受保护的 `managed-certificates` 目录。

```text
RelaxKonOS.Server certificate-transfer export <源实例> <目标实例> <证书ID> <源版本> <源修订> <叶摘要> <链摘要> <密钥指纹>
RelaxKonOS.Server certificate-transfer import <源实例> <目标实例> <证书ID> <源版本> <源修订> <叶摘要> <链摘要> <密钥指纹>
```

- 两个实例分别取自两端的 `Observability:InstanceId`，和证书 ID 一样使用带连字符的 GUID。源版本和正整数修订取自停服后 `certificate_records` 的 `current_version` 与 `revision`。版本是 32 位小写十六进制。源记录必须有效、未登记撤销、与文件索引一致，且来源为 ACME 或自签。
- 三个摘要依次对叶证书 DER、该版本 `fullchain.pem` 原始字节和独立随机 32 字节转交密钥计算 SHA-256，使用大写十六进制、无分隔符。目标管理员必须通过可信渠道独立核对这些参数，导入前复查来源记录与吊销情况。命令不会联机向 CA 查询，也无法察觉源机导出后发生的撤销。
- 导出只从二进制标准输入接收密钥，标准输出为加密包。目标从二进制标准输入依次读取相同密钥和包，包上限 2 MiB。密钥与包分开保管，勿放入命令行、日志或环境变量。两端校时后在 15 分钟内完成，目标最多容许源端时钟快一分钟。成功退出 0，参数或配置不符返回 64，宿主锁忙返回 75，模块或操作历史不满足要求返回 78，其他失败返回 66。
- 目标校验材料配对、SAN、有效期、用途、算法与摘要，在新版本下写入两份私钥，保留原证书 ID。相同 ID、指纹、既有部署或该 ID 的历史操作会阻断导入。SQLite 的 `certificate_transfer_receipts` 记录源实例、证书标识、版本、修订、摘要和导入时间，即使后来删除证书也不接受旧包。整个目标数据库被清空或回滚后不能依赖该回执。
- 导入不复制账户、订单、自动续期状态和任何部署选择。管理员需重启 Core 后核对指纹，再显式绑定 Kestrel 或网站并验证实际握手。如果在目录发布、数据库提交和索引改名之间中断，须停服核对源摘要、目标目录中的 `pending.json`、元数据与导入回执，禁止直接覆盖目录重试。未提交的材料没有可供回退读取的 `current.json`。

### 已转交 ACME 证书的吊销同步

源端已收到 CA 成功响应并完成本地清理后，可将这次吊销同步给持有同一叶证书的目标系统版。沿用离线转交的停服和目录要求。目标管理员应先准备替代证书，确认所有依赖该叶证书的站点与默认 HTTPS 入口。

```text
RelaxKonOS.Server certificate-transfer export-revocation <源实例> <目标实例> <证书ID> <原源版本> <原源修订> <叶摘要> <链摘要> <通知密钥指纹>
RelaxKonOS.Server certificate-transfer import-revocation <源实例> <目标实例> <证书ID> <原源版本> <原源修订> <叶摘要> <链摘要> <通知密钥指纹>
```

1. 从原转交记录核实前七项。源修订使用原转交时的数值。通过可信渠道另行提供新的随机 32 字节通知密钥及其 SHA-256 指纹，不能凭通知文件本身认定来源。
2. 源端从标准输入读取通知密钥，输出加密通知。源证书须仍为该版本，状态已吊销，修订高于转交时，且存在已成功完成的吊销记录。状态不明、清理未完成、已换版或删除时均不能导出。通知中不含证书私钥。
3. 目标端从标准输入依次读取通知密钥与通知。仅处理已导入、原转交回执匹配且现有叶证书和链摘要吻合的记录。一次 SQLite 事务标记吊销并移除该证书的 Kestrel 域名和默认绑定。随后更新文件索引。提交后索引写入中断可用同一通知重试，已吊销记录不会再次增加修订。
4. 重启后核对状态、绑定及实际 TLS 握手。单独替换 Nginx 等外部使用者的证书并验证重载。同步不删除私钥文件，不修改外部站点，也不向 CA 发起第二次吊销。

这是一项管理员显式操作。目标端不会自动接收源端通知。未导入时无法预先登记吊销，导入原转交包前仍须独立复查来源与吊销状况。目标端的转交回执被清空或回滚后不能依赖本流程。

### 在两台隔离系统版上复验吊销

使用安装器创建关闭 Guardian 的 WindowsSystem 回环 HTTPS 测试安装，在首次定时扫描前停止 Core、证书续期与订阅刷新服务。使用受限暂存目录，按 [WindowsAcmeAcceptance.ps1](../../Tests/Deployment/WindowsAcmeAcceptance.ps1) 的固定摘要准备 Pebble 和挑战服务，将自包含 Windows 验收程序封装为 `stateless-cert.zip`。把 [WindowsCertificateFixtureClient.ps1](../../Tests/Deployment/WindowsCertificateFixtureClient.ps1) 放在同目录。测试只对新建的私有目录 CA、`renewal.mb05.test` 和本轮刚签发的证书执行吊销，不安装全局信任根。

1. 在 Ubuntu 上用 [linux_system_guardian_boot.sh](../../Tests/Deployment/linux_system_guardian_boot.sh) 的 `--certificate-import` 模式启动独立 systemd。准备仅 root 可访问的全新 0700 交换目录，启动前在其中创建空文件 `synchronize-revocation`。从 `target` 读取目标实例 GUID。
2. 通过私有管道运行 Windows 脚本，传入 `-ExpectedInstallationId`、`-Bundle`、`-FixtureSha256`、`-TransferTarget`、`-ConfirmMachineChanges` 和临时本机管理员的 `-RevocationCredential` 对象。向标准输入写入 32 字节随机密钥并保持管道打开。从 `TRANSFER` 行解码 Base64 后核对 JSON 中的源、目标和密钥指纹。将原始密钥和这段 JSON 顺序写入受保护的临时文件，原子改名为 `incoming`。
3. 确认 `deployed` 文件中是本次证书 ID 后，再向同一管道写入独立生成的 32 字节通知密钥并关闭输入。核对 `REVOCATION` 行前七项参数与首次转交一致及新密钥指纹匹配。按前一步格式原子交付 `notice`。两次密钥、密文和测试凭据均不写入日志，结束后清理临时身份和交换目录。

不传 `-RevocationCredential` 时，首次密钥后直接关闭输入，Windows 仅执行转交。接收侧不设置标记时，仅验收到重启握手。

## 到期提醒

开启证书模块和事件中心后，Core 在启动、证书操作成功时和每小时核对已登记的 ACME、自签与导入证书。提醒期沿用 `Certificate__RenewalFallbackDays`，默认 30 天。进入提醒期发出警告，过期升级为严重。重复检查同一状态不增加次数。换证后有效期超过提醒期、确认吊销或成功删除后自动解除。变更提醒期会影响下一次核对。

证书列表和详情的 `renewalWindowStart`、`renewalWindowEnd` 仅向仍受管理的 ACME 证书提供续期窗口。登记的 CA 建议窗口完整、顺序正确且尚未结束时采用该窗口。其余情况从到期日期减去配置的提前天数，范围限制为 1 至 90 天。到期风险提醒独立使用相同的提前天数。自签、导入和已吊销的证书不展示自动续期窗口。

自动扫描在查询 CA 建议前记录叶证书版本、指纹、域名、联系地址、验证方式、算法、到期时间和原窗口。写回时重新核对这些字段和吊销状态。查询期间换证或窗口被另一轮更新时，跳过本次结果。无建议、建议已结束或起止颠倒时清除旧建议，恢复配置的提前天数。创建新续期操作前再次核对证书和本轮采用的窗口，已受理的幂等请求仍返回原回执。

[事件中心](RelaxKonOS.EventAlertCenter.md)只接收证书标识、级别和结果。扫描不读取私钥、不签发证书。系统版独立进程在每日扫描开始处理续期之前，按同一规则检查证书库。仅在检测到临近过期或已过期时，将扫描时间和两组证书标识写入 `certificate-renewal-runs.json` 的 `OfflineExpiry`。同一次扫描中断后继续时保留首次记录，交接时核对两组标识。Core 重启后先补报保留期内的风险，再按当前登记状态核对是否恢复。独立进程无需事件库权限。未被扫描采集的变化无法回放。

## 续期所需的独立材料

SQLite 安装在启动证书模块、停服续期和离线密钥操作前先核对证书操作历史。每条已入库的操作都必须在文件中找到唯一的操作号、请求键、目标证书和动作。已经完成的结果、阶段和完成时间也须相同。文件先写入，数据库后写入，因此文件可包含尚未入库的新操作或比数据库更新的进度。两个记录同时退回旧版本时无法仅凭这项检查识别。

操作文件和续期扫描文件仅接受普通单链接文件。每次更新独占创建新的临时文件并替换，在 Linux 上限制为 0600 并同步父目录。停服执行器无法核实扫描文件时退出 78。

自动扫描的归属保存在 `certificate-renewal-runs.json`。Core 记为 `certificate.core`，Linux 停服命令和 Windows 独立服务记为 `certificate.offline`。已结束的扫描到次日才允许领取新时段。尚未结束的扫描在接回时保留原编号、开始时间、请求键、操作和拒绝记录。已有历史没有执行者信息时，先核对原回执，再登记实际领取者。只读查询和未到期检查不会改写归属。

宿主 SQLite 迁移 41 将每次尝试是否首次达到重试上限和该次结果一并提交。安装升级时应先让 Core 完成迁移；升级前的失败记录保留，不根据新策略推断旧的耗尽事件。停服执行器不写事件库，Core 在启用事件中心和证书模块时[补读续期失败、重试耗尽和成功恢复](RelaxKonOS.EventAlertCenter.md#82-证书)，推送中断不会重发证书订单。

成功或失败的续期操作先将当时的重试上限和基础延迟写入操作记录的 `pendingAttempt`（取消或结果未确认的操作不创建此标记），提交尝试后才移除标记。未完成补记时拒绝离线接管和清空，由 Core 在启动时复查操作历史并补写本地结果。新尝试的主键使用原操作号，重复提交须核对证书号、操作号、起止时间和问题码，不匹配时保留待处理状态，补记不会调用 CA。

扫描结束表示本批提交结束。发起下一批或切换执行者之前，要核对已关联的续期和已入队但尚未关联的同一请求键操作。操作必须已结案，内存和文件中的目标、请求键及状态必须一致。未确认时保留原扫描，Core 稍后重试，停服命令返回 75。旧执行者不能补写或结束已交接的扫描。关联操作缺失或类型错误时，扫描列表返回 HTTP 503。一次扫描的公开结果不包含本机执行者标识。

若数据库已有历史，丢失或清空操作文件会阻止恢复。须先核对并恢复与本安装匹配的记录。离线续期此时退出 75，密钥命令退出 78，不会发起新订单。

证书列表继续显示已知的公有信息。续期资格需要 ACME 签发记录、联系邮箱、当前版本的证书链和对应私钥。服务端校验文件索引中的域名、版本、账户邮箱、挑战类型、密钥算法及证书指纹。缺少私钥、无法配对或索引不符时，列表关闭自动续期，扫描跳过该项，手动续期返回 `certificate.material_unavailable`。操作入队后在签发前再次核对。已存在的幂等回执可照常查询。

仅初次签发允许在没有账户文件时注册 ACME 账户。续期、撤销和 ARI 查询、更新只能使用已有账户。恢复时需独立保管证书目录、原账户密钥和续期关系，不能仅凭域名重新注册后声称恢复了原身份。实测范围见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。

### Linux 系统版离线修复当前叶证书私钥

在受信的本机终端停止 Core，使用 Server 服务账号、该安装的工作目录与服务环境运行以下命令。命令读取 Production 的内置证书模块配置、SQLite 路径、证书根目录和 Observability 实例 ID。它与 Core 和停服续期共用宿主排他锁。不要把密钥写进命令行或环境变量。密钥须是独立保管的 32 个随机原始字节，和备份包分开存放。示例中的变量都是文件路径或证书 ID。

```sh
umask 077
set -C
./RelaxKonOS.Server certificate-key export "$id" < "$key_file" > "$new_bundle"
cat -- "$key_file" "$new_bundle" | ./RelaxKonOS.Server certificate-key restore-version "$id"
cat -- "$key_file" "$new_bundle" | ./RelaxKonOS.Server certificate-key restore-nginx "$id"
```

导出后检查退出码并保留成功生成的加密包。后两行是发生丢失时按需选择的修复操作，每次只补一个文件。第一种补当前版本的 private.key，第二种补 nginx-private.key，并额外要求 Nginx 稳定路径的证书链与当前版本逐字节相同。写入以 0600 临时文件落盘，不覆盖现有文件，也不重载 Nginx。退出码 64 表示参数、输入或宿主条件不符，75 表示宿主忙，78 表示模块或操作记录阻止执行，66 表示证据、密钥、文件或处理错误。

恢复包绑定安装实例、证书 ID、版本与证书链摘要，要求数据库修订号与导出时完全一致。当前文件索引和数据库须一致，叶证书在有效期内，指纹与私钥配对通过。发现撤销请求记录也会拒绝修复。续期沿用最初的创建时间，当前版本的签发时间和最近续期时间单独记录。更新续期窗口或结果会改变修订号，须重新导出。该操作信任当前宿主和操作记录，无法鉴别整套数据库与材料同时回滚，也不查询外部 CA。它不恢复 ACME 账户密钥、已删除的索引、证书链、部署关系或另一安装的身份。

### 348 版受管证书的稳定文件

证书存储向 Nginx 等使用方提供稳定文件路径前，检查可用状态、有效期、当前版本索引、登记指纹和域名。稳定证书链必须与该版本的 `fullchain.pem` 逐字节一致，`nginx-private.key` 只允许一把与叶证书匹配的私钥。路径包含符号链接、文件缺失、登记版本不一致或材料不匹配时拒绝交付路径。对当前版本文件和稳定文件的检查不会恢复丢失的文件，也不会改变正在运行的 Nginx 工作进程。

自动续期准备重载时，在 Nginx 配置测试后再次核对稳定文件。受管 HTTPS 站点的发布修订包含证书 ID 和版本。更换证书版本后应重新获取发布计划并导出新的部署描述符。单独配置的本地 PEM 文件没有受管版本索引，此项核对不覆盖这些文件。

### Linux 系统版离线修复 ACME 账户密钥

使用上节相同的运行身份、配置和停服条件。准备单独保管的 32 字节恢复密钥及新的备份路径。两条命令均针对配置中的 Certificate:DirectoryUrl，操作员无需指定密钥路径。先导出，确认退出码为零并将加密包移至独立存储。只有原账户的 account.key 丢失时才执行恢复命令。

```sh
umask 077
set -C
./RelaxKonOS.Server acme-account-key export < "$account_recovery_key" > "$new_account_bundle"
cat -- "$account_recovery_key" "$new_account_bundle" | ./RelaxKonOS.Server acme-account-key restore
```

初次注册或成功使用已有账户后，证书执行模块向 Core 提交账户公钥指纹。SQLite 的 acme_account_records.key_reference 保存公钥 SPKI 的 SHA-256，不保存私钥或密钥路径。缺少公钥指纹的记录不能用于恢复。若原文件仍在，正常通过 CA 验证该账户后可重新导出。账户地址、联系人或公钥变化会更新账户修订号，需要重新备份。同一账户、同一联系人正常续期不使原备份失效。

命令仅处理本安装中具有匹配数据库记录的 ECDSA P-256 账户。加密包绑定主机、CA 目录、账户地址、联系人、公钥和修订号。要求原账户目录存在，导出时文件权限为 0600 且仅有一个硬链接。恢复时必须缺少目标文件，禁止覆盖文件或符号链接。命令不联系 CA，不新注册账户，也不能还原整套已丢失的数据库或检测整机回滚。恢复后应核对下一次续期记录。叶证书备份和账户备份不可互换。

### 在线删除单张证书

先读取 `GET /api/v1.0/certificates/{id}` 的详情。列表不生成评审，详情禁止缓存。仅在详情的 `deletionReview` 非空时可继续。核对主域名、叶证书 SHA-256 指纹、将删除的版本数 `versionCount` 以及 Kestrel 活动和默认绑定标记 `registered`、`isDefault`。删除不会向 CA 发起吊销。申请目标 `certificates/{id:D}/delete/{revision}` 的 `CertificateDelete` 提权后，向同一详情路径发送 DELETE，正文同时提供 `confirmed=true` 和 `expectedRevision=deletionReview.revision`，携带唯一的 `Idempotency-Key`。

评审修订为 64 位大写十六进制摘要，覆盖目录和文件身份、文件内容、数据库修订、Kestrel 部署及选择器。摘要不授予权限，未发生变化时可重复读取，无独立到期时间。授权独立有效 5 分钟，当前管理员和已记住的管理员也须在提权入口取得精确授权。原请求键只可配原摘要查询同一操作。202 表示已受理，须查询操作回执。执行中发现修订变化时回执为 `certificate.removal_changed`，刷新详情重新确认后使用新请求键。用旧请求键更换摘要返回 409。

[删除实现](../../RelaxKonOS.Server/Certificate/CertificateMaterialRemoval.cs)在证书存储锁内检查请求进入队列时读取的那张证书。检查范围包括当前索引、Nginx 稳定路径和该证书目录内的全部普通版本。每个普通版本须有规范版本号、相同的两份证书链及可配对的私钥。当前版本与 Nginx 稳定路径还须匹配记录的叶证书指纹、有效期和同一份链。目录中有未知文件、链接、缺失文件、未完成的发布、仅有链和私钥的 Kestrel 恢复版本或超过 128 个版本时，拒绝整张删除。自动清理旧版本也逐个检查，未识别的目录原样保留，不占普通版本回滚名额。

系统版在生成删除评审和执行队列任务时，都检查[入站代理引用](../../RelaxKonOS.Server/Certificate/CertificateInboundGuard.cs)。停用草稿、已发布、可回滚或待发布配置中仍引用此证书，或入站账本无法核验时，详情保留证书信息但不提供删除评审。对已有评审发起的操作也会在入站发布锁内复核，失败时保留私钥及 Kestrel 绑定。须先解除所有相关版本的引用。移除一条入站凭据不会解除入站配置对证书的引用。

启用 SQLite 时，写事务内另行比对元数据并检查 `nginx_certificate_bindings`。有登记站点时先解除引用。材料或引用检查失败返回 `certificate.material_unavailable`，保留 Kestrel 选择器和部署记录。核对通过后只逐项移除身份和摘要匹配的文件及已经为空的目录，提交证书记录和 Kestrel 部署记录的删除，再解除运行时绑定。不会删除 ACME 账户、转交回执、操作记录或其他证书。

此检查依赖专用目录的写权限和平台内写入者互斥。它无法识别手工配置中的外部引用，也无法证明普通历史版本的来源。文件与 SQLite 不能跨介质原子提交，开始移除后遇到断电或 I/O 错误可能遗留不完整材料，需要检查和恢复。在线评审不能作为卸载第 6 阶段的授权。可用 `--certificate-binding-only` 运行[专项测试](../../Tests/Server/RelaxKonOS.Server.Tests/CertificateRemovalChecks.cs)。

### 卸载时逐张授权删除证书

适用于保留平台数据的 Linux 系统版和 Windows 两种安装模式。每份评审只对应一张叶证书。卸载器可在同一计划内按传入顺序选择多张，各自绑定证书 ID、材料目录与修订，各自生成回执。通过[卸载参数](../../deployment/README.md#certificate-uninstall)提交同一控制会话的独立授权。执行前会重新检查尚未处理的所有目标。中途失败时已完成的删除不回滚，须按计划逐张核对回执与材料。Linux 个人版、整库清空和指定旧计划续跑均不接受此授权。该流程会删除所选证书的全部普通版本、私钥、稳定路径材料、主记录及 Kestrel 部署，不会向 CA 请求吊销。ACME 账户和其他证书保留。外部站点的手工引用须另行核实。

Windows 个人版仍须按证书、计划和修订单独提权。仅允许当前所有者的固定数据根，授权时本实例不得存在入站发布、未决写入或处置记录。停服封存、离线预检及删除前均复核入站记录仍为空。无法核实目录、发生替换或出现新的入站材料时拒绝处置。[第 668 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#windows-user-certificate-668)已在个人版普通桌面和真实专属 Helper 验证 Kestrel 换绑、按序移除两张自签叶证书、未选证书保留、重装回执及旧授权拒绝。

系统版授权时在入站发布锁内核对引用并绑定入站加密账本与授权头的文件身份和摘要。无入站账本时也绑定空状态。签发后若账本发生变化，即使只是无关的入站编辑，也应重新申请证书授权。停服封存和离线执行均会复核，离线删除在发布锁内进行，无需解密入站凭据。两种系统版的[联合卸载实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#inbound-uninstall-495)核对了同一计划中的证书和凭据选择、两份回执与保留项。

桌面证书管理器 1.0.4 在证书列表提供“授权卸载时删除”。筛选后有多张证书时，按删除顺序勾选，最多 16 张。逐张核对主域名、指纹、版本数量、Kestrel 影响和计划号，全部确认后按提示分别提权。任一项签发失败时不展示部分授权，并尝试撤销已收到的授权。完整列表用半角逗号分隔，按最早截止时间隐藏。在受控终端准备好卸载命令再显示一次性码，交接期间保持窗口打开。关闭窗口会尝试撤销未使用的授权。若服务已停止或网络中断，请依计划号核对回执，等待授权过期后再决定是否重试。应用不保存授权码。

1. 当前工作区控制端向 `/api/v1.0/certificates/{id}/uninstall/review` 发起 POST，核对计划号、证书 ID、主域名、指纹、版本数量、Kestrel 影响及到期时间。评审最长五分钟，绑定进程与原登录，不能替换评审字段。
2. 确认后申请 `CertificateDelete` 权限，精确目标为 `certificates/{id:D}/uninstall/{planId}/{material.revision}`。向同一证书的 `uninstall/authorize` 提交 POST，正文为原始 `review` 与 `confirmed=true`。同一计划只能签发一次。新授权使同张证书的前次授权失效。到期时间取评审、令牌及控制租约的最早期限。
3. 在受控终端按[卸载说明](../../deployment/README.md#certificate-uninstall)交接返回的 `authorizationId`。不得把授权写到日志、命令历史或工单。取消时在停服前以原登录向 `/api/v1.0/certificates/uninstall/revoke` 提交 POST，仅传 `authorizationId`。204 表示撤销成功，连接中断时须核对回执。
4. Core 正常停服时复核控制权、管理员授权、选择器和材料。卸载器从安装数据内的默认目录与已登记的自定义目录重新定位，检查 SQLite、证书操作和续期台账。存在未结操作、已登记的 Nginx 站点引用、材料变化或未封存授权时停止。外部目录无法交接。
5. 第 6 阶段以 `certificates.leaves.{id:N}` 为目标。回执、主记录和 Kestrel 部署的删除、授权消费在同一 SQLite 事务中完成。保留重装后，原账号同一工作区的控制端可通过 `GET /api/v1.0/certificates/uninstall/receipts/{planId}` 核对计划、证书号和已删除版本数。回执不含域名、路径和密钥。

文件移除无法和 SQLite 原子提交。若报告 `certificate_removal_uncertain`，停止后续移除，先检查实存材料、备份和回执。无回执不能证明材料完整。保留数据重新启动不会继承上一次进程签发的授权。

### 卸载时保留证书

Core 在 SQLite 宿主迁移 42 中登记平台数据树内自定义的 `Certificate:StorageRoot`。登记使用证书存储实际解析的目录，表 `certificate_material_roots` 只保存相对路径，最多 128 项。停用模块或者修改配置不会删除原登记。默认的 `server/managed-certificates` 始终检查。升级前已停用且从未登记的自定义目录，或丢失宿主数据库后没有重新配置的旧目录，仍须在清空前人工核对。

平台清空在停服前和删除前核对默认及已登记的证书目录，并在同一 SQLite 读取事务内检查目录登记、证书、ACME 账户和部署记录。受管目录有内容或任一表仍有记录时，卸载器只允许保留相应平台数据。目录为链接、无法确定状态或表被视图替换时也拒绝清空。检查不读取私钥，不导出证书，也不核实平台数据树外的独立目录。目录登记仅供保留检查，不允许据此删除文件。安装器的 bootstrap.pfx 仍属于平台启动身份，显式清空会移除该副本。清空保护不能代替账户和密钥的独立备份。

## Linux 系统版停服期间续期

开启自动启动的 Linux 系统版安装 `relaxkonos-certificate-renewal.timer`，每 15 分钟调用一次 `certificate-renewal-once`。正常运行时仍由 Core 主持每日扫描。独立进程打开现有 `data/module-management/host.lock`，只有独占成功后才能读取续期状态、处理到期任务并等待操作回执落盘。运行中的 Core 及其他正在扫描的进程持锁时，记录 `certificate.renewal_owner_busy` 后退出。重复运行以同一份扫描完成时间和请求键判断是否到期，不开管理监听。

独立通道要求生产环境、SQLite、已启用且由发行包内置的证书模块、可读取的旧账户和密钥。模块恢复、挂起的证书操作、独立安装的证书执行包不能交给该通道。运行用户与 Server 相同，不授予绑定特权端口的额外权限。HTTP-01 仍需可用的挑战路径。启用自动启动的主机若要计划性暂停全部续期，请先停止该定时器，等待正在执行的单次服务完成，再停止 Core。卸载前也会校验服务注册与任务状态。

独立续期仍依赖已安装的程序和平台数据目录，不涵盖卸载后执行、跨机恢复或外部站点自动重载。Windows 系统版的实测范围见[独立续期入口](#windows-系统版的独立续期入口)。

> MB-05A（2026-11-04）：证书后台操作已有实际 Task owner、真实 resident 工作租约与 Host 排空，续期扫描也持有自己的执行保护。取消 API 只记录 `cancel-requested` 并通知动作，动作与终态持久化实际结束后才报告 Cancelled；未知挑战清理或终态写入失败保留租约、隔离该代并阻止新副作用。Anvil 不支持取消的调用直接等待真实 Task 后核验取消，不以 `WaitAsync` 丢弃网络工作；挑战发布前即登记清理责任，清理失败不能当作成功签发。Core TLS 存储、Kestrel 选择器与已部署 HTTPS 仍独立存续。此阶段不等于管理域休眠、真实 CA 未知结果恢复或生产内存收益，整体状态由[模块边界设计](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)拥有。

> 此阶段的启动恢复由显式 HostedService StartAsync 在工作租约内执行；构造与禁用检查不改写操作账本。HTTP 准入取消和后台动作停止分开，断开已受理请求不会丢失动作。桌面点击取消后继续观察原 OperationId 的实际终态，停止本地观察只表示结果未知，不显示为服务端 Cancelled。Android 交互与验收由 [Android 文档](../../Client/RelaxKonOS.Client.Android/docs/README.md) 拥有，不在本文件复制。

> 证书账本恢复失败会记录并隔离证书工作，保持未就绪，相关业务与依赖的网站发布拒绝新任务；不会为了管理域恢复失败而关闭 Core TLS 或其他独立管理面。停机仍会报告未解决责任，不清坏文件、不自动重放。

> **模块归属（2026-10-28）**：ACME 签发、ARI 续期循环、操作账本与 `/api/v1.0/certificates` 归官方模块 `relaxkonos.certificates`，默认启用。**Kestrel 启动证书不随模块走**：`ICertificateStore`、`CertificateDeploymentRepository`、`KestrelCertificateRegistry`、`KestrelCertificateStartupService` 与 HTTP-01 WebRoot 存储留在 Core，禁用模块不会让 HTTPS 监听起不来，已部署到 Kestrel 的证书继续生效。网站发布模块硬依赖本模块，因此单独设置 `Modules:Certificates:Enabled=false` 会让启动失败并给出「requires enabled module」诊断；需两者一起关闭。详见[模块设计实施记录](../architecture/RelaxKonOS.ModulesAndExtensions.Design.md#certificate-与-webserver-模块2026-10-28)。

> 状态：**后端核心 V1 与基础管理界面已实现，待目标平台验收**。已提供 ACME v2、HTTP-01（Direct/WebRoot）、受保护的 PEM 存储、RSA/ECDSA、Kestrel 部署、ARI 优先的自动续期、HostGlobal SQLite 元数据，以及包含概览/证书列表和申请对话框的客户端界面。DNS-01、Wildcard、IIS/Nginx/Apache 部署仍属后续阶段；Ubuntu 24.04 与 Windows Server 的真实 CA/监听/ACL 验收仍须在目标主机执行。

## 1. 项目背景

RelaxKonOS 是一个**仅管理当前主机**的服务器管理程序，后端采用 **.NET 10**，客户端采用 **Avalonia**，通过 HTTP/HTTPS 远程连接 RelaxKonOS 服务端。

当前设计目标：

- RelaxKonOS 只管理自己所在的服务器，不管理其他远程服务器。
- 支持 **Linux** 和 **Windows**。
- 支持自动申请、安装和续期 TLS 证书。
- 优先支持 ACME 协议，例如 Let's Encrypt。
- RelaxKonOS 本身可以运行在 `443`、`8443` 或其他 HTTPS 端口。
- 不要求 RelaxKonOS 永久占用 TCP 80 端口。
- 应兼容服务器上已经存在的 IIS、Nginx、Apache、Caddy 等 Web Server。
- 后续可以扩展 DNS-01、Wildcard 证书和更多 ACME CA。

---

## 2. 总体设计原则

RelaxKonOS 的证书管理器应定位为：

> **本机证书生命周期管理器（Local Certificate Lifecycle Manager）**

不需要采用 Controller / Agent、多服务器调度、跨服务器私钥分发等复杂架构。

推荐总体结构：

```text
Avalonia Client
       │
       │ HTTPS / HTTP
       ▼
┌───────────────────────────┐
│      RelaxKonOS Server      │
│         .NET 10           │
│                           │
│  ┌─────────────────────┐  │
│  │ Certificate Manager │  │
│  └──────────┬──────────┘  │
│             │             │
│        ACME Client        │
│             │             │
└─────────────┼─────────────┘
              │
              ▼
        ACME Certificate
            Authority
```

核心原则：

1. **私钥始终在本机生成和保存。**
2. **ACME 协议层与 RelaxKonOS 业务层解耦。**
3. **证书管理与证书部署分离。**
4. **HTTP-01 不要求 RelaxKonOS 自己永久监听 80。**
5. **Windows / Linux 尽量采用统一存储模型。**
6. **自动续期优先采用 ACME ARI，而不是固定“剩余 30 天续期”。**
7. **不要把 Let's Encrypt 写死，应通过 ACME Directory URL 支持不同 CA。**

---

## 3. 推荐技术选型

### 3.1 ACME

推荐：

```text
Webprofusion.Certify.ACME.Anvil
```

但 RelaxKonOS 不应让业务代码直接依赖该库。

建议定义自己的抽象：

```csharp
public interface IAcmeService
{
    Task<AcmeOrder> CreateOrderAsync(
        IReadOnlyCollection<string> identifiers,
        CancellationToken cancellationToken);

    Task<AcmeChallenge> GetChallengeAsync(
        Guid orderId,
        AcmeChallengeType type,
        CancellationToken cancellationToken);

    Task ValidateAsync(
        Guid orderId,
        CancellationToken cancellationToken);

    Task<byte[]> FinalizeAsync(
        Guid orderId,
        byte[] csr,
        CancellationToken cancellationToken);

    Task<RenewalInfo?> GetRenewalInfoAsync(
        X509Certificate2 certificate,
        CancellationToken cancellationToken);
}
```

具体实现内部再调用 Anvil。

这样未来即使替换 ACME SDK，RelaxKonOS 其他模块也不需要修改。

---

## 4. 模块结构

建议第一版保持适度简单：

```text
RelaxKonOS.Server
│
├── Api
│
├── Certificate
│   │
│   ├── ICertificateManager.cs
│   ├── CertificateManager.cs
│   ├── IAcmeService.cs
│   ├── AnvilAcmeService.cs
│   ├── CertificateStore.cs
│   ├── CertificateRenewalWorker.cs
│   │
│   └── Challenges
│       ├── IHttp01ChallengeProvider.cs
│       ├── DirectHttp01ChallengeProvider.cs
│       ├── WebRootHttp01ChallengeProvider.cs
│       └── IDns01ChallengeProvider.cs
│
├── Security
│
└── Platform
    ├── Windows
    └── Linux
```

不要在第一版拆出过多接口和服务。

当功能增加后，再进一步拆分：

```text
Certificate
├── Acme
├── Challenges
├── Storage
├── Renewal
└── Deployment
```

---

## 5. 证书签发流程

推荐流程：

```text
Avalonia Client
       │
       │ 申请 example.com
       ▼
RelaxKonOS API
       │
       ▼
CertificateManager
       │
       ├── 创建 / 加载 ACME Account
       │
       ├── 创建 ACME Order
       │
       ├── 完成域名验证
       │
       ├── 本机生成 Private Key
       │
       ├── 生成 CSR
       │
       ├── Finalize Order
       │
       ├── 下载 Certificate Chain
       │
       ├── 保存证书
       │
       └── 更新 HTTPS 服务
       │
       ▼
Avalonia Client
    显示签发结果
```

私钥绝不需要离开当前服务器。

---

## 6. HTTP-01 设计

### 6.1 80 端口的真正要求

HTTP-01 的关键要求是：

> ACME CA 必须能够通过公网访问
> `http://example.com/.well-known/acme-challenge/{token}`

外部访问端口固定为：

```text
TCP 80
```

但这**不代表 RelaxKonOS 必须自己监听 80**。

RelaxKonOS 可以正常运行在：

```text
https://example.com:8443
```

而 HTTP-01 验证由其他服务的 80 端口完成。

---

## 7. IIS / Nginx 在 HTTP-01 中的角色

IIS / Nginx 本身通常**不会主动与 CA 协商证书**。

真正与 Let's Encrypt 等 CA 通信的是：

```text
RelaxKonOS ACME Client
```

IIS / Nginx 的任务只是：

> 把 RelaxKonOS 生成的 challenge 内容通过公网 80 端口返回给 CA。

流程如下：

```text
RelaxKonOS ACME Client
        │
        │ 创建 ACME Order
        ▼
Certificate Authority
        │
        │ 返回 challenge
        ▼
RelaxKonOS
        │
        │ 写入 token
        ▼
IIS / Nginx :80
        │
        │ 响应：
        │ /.well-known/acme-challenge/{token}
        ▼
Certificate Authority
```

因此：

```text
Nginx / IIS 占用 80
```

并不会阻止 RelaxKonOS 申请证书。

---

## 8. HTTP-01 的三种实现模式

建议 RelaxKonOS 支持以下三种模式。

| 模式 | RelaxKonOS 自己监听 80 | 说明 |
|---|---:|---|
| Direct | 是，临时 | 80 空闲时由 RelaxKonOS 临时监听 |
| WebRoot / WebServer | 否 | IIS / Nginx 等已有 Web Server 提供 challenge |
| DNS-01 | 否 | 完全不依赖 80 端口 |

推荐默认提供：

```text
验证方式

● 自动
○ HTTP-01
○ DNS-01
```

---

## 9. Direct HTTP-01

当 TCP 80 空闲时，RelaxKonOS 可以临时监听：

```text
0.0.0.0:80
```

只处理：

```text
/.well-known/acme-challenge/*
```

流程：

```text
RelaxKonOS
   │
   ├── 临时监听 :80
   │
   ├── 返回 ACME token
   │
   ├── CA 完成验证
   │
   └── 释放 :80
```

RelaxKonOS 主服务仍可以运行：

```text
:8443
```

这种方式适合作为一个 fallback，但不应成为唯一实现。

原因包括：

- Linux 低端口权限问题。
- Windows 服务权限。
- 防火墙。
- 已有 Web Server 占用端口。
- Docker / NAT 等网络环境。

---

## 10. WebRoot HTTP-01

当服务器已经运行：

```text
Nginx
IIS
Apache
```

推荐采用 WebRoot 模式。

RelaxKonOS 创建一个固定目录：

### Linux

```text
/var/lib/relaxkonos/acme-challenge/
```

### Windows

```text
C:\ProgramData\RelaxKonOS\acme-challenge\
```

RelaxKonOS 只需要：

```text
token
    ↓
写入文件
```

例如：

```text
acme-challenge/
├── abc123
├── def456
└── ...
```

定义接口：

```csharp
public interface IHttp01ChallengeStore
{
    Task PutAsync(
        string token,
        string keyAuthorization,
        CancellationToken cancellationToken);

    Task RemoveAsync(
        string token,
        CancellationToken cancellationToken);
}
```

---

## 11. Nginx 示例

可以让 Nginx 将 ACME 路径映射到 RelaxKonOS 的 challenge 目录。

```nginx
server {
    listen 80;
    server_name remote.example.com;

    location /.well-known/acme-challenge/ {
        root /var/lib/relaxkonos;
    }

    location / {
        return 301 https://$host$request_uri;
    }
}
```

关键目标是让：

```text
http://remote.example.com/.well-known/acme-challenge/{token}
```

能够返回 RelaxKonOS 写入的：

```text
keyAuthorization
```

---

## 12. DNS-01

DNS-01 应作为 RelaxKonOS 的重要后续能力。

它完全不依赖：

```text
TCP 80
TCP 443
```

RelaxKonOS 可以运行：

```text
https://remote.example.com:8443
```

同时通过 DNS TXT Record 完成验证：

```text
_acme-challenge.remote.example.com
        ↓
TXT <challenge-value>
```

DNS-01 适合：

- 80 端口无法暴露。
- 服务器位于 NAT 后。
- 使用非标准 HTTPS 端口。
- 需要 Wildcard Certificate。
- 不希望修改 IIS / Nginx 配置。

建议抽象：

```csharp
public interface IDns01ChallengeProvider
{
    Task PresentAsync(
        string domain,
        string value,
        CancellationToken cancellationToken);

    Task CleanupAsync(
        string domain,
        string value,
        CancellationToken cancellationToken);
}
```

后续可以实现：

```text
CloudflareDnsProvider
AliyunDnsProvider
TencentCloudDnsProvider
Route53DnsProvider
AzureDnsProvider
```

---

## 13. 自动验证策略

可以设计：

```text
                   Auto
                    │
              Port 80 free?
               /          \
             Yes          No
              │            │
        Direct HTTP-01   已有 Web Server?
                         /           \
                       Yes           No
                        │             │
                   WebRoot         DNS-01
```

注意：

RelaxKonOS 不一定能够安全、可靠地自动修改所有 IIS / Nginx 配置。

因此第一版更适合：

```text
Direct HTTP-01
+
WebRoot HTTP-01
+
手动配置 Web Server
```

后续再开发：

```text
Nginx 自动配置
IIS 自动配置
Apache 自动配置
```

---

## 14. 证书与端口的关系

证书本身与端口无关。

例如证书包含：

```text
remote.example.com
```

它可以用于：

```text
https://remote.example.com:443
https://remote.example.com:8443
https://remote.example.com:9443
```

证书验证的是：

```text
Hostname
```

不是：

```text
Hostname + Port
```

HTTP-01 固定使用 80，仅仅是 ACME 的**域名所有权验证过程**。

---

## 15. Windows / Linux 跨平台存储策略

不建议把 Windows Certificate Store 作为 RelaxKonOS 的核心证书存储方式。

推荐使用统一的文件存储模型。

### Linux

```text
/var/lib/relaxkonos/
└── certificates/
```

### Windows

```text
C:\ProgramData\RelaxKonOS\
└── certificates\
```

目录示例：

```text
certificates/
│
├── acme/
│   └── account.key
│
└── remote.example.com/
    ├── private.key
    ├── certificate.pem
    ├── chain.pem
    ├── fullchain.pem
    └── metadata.json
```

推荐内部 canonical format：

```text
PEM
```

---

## 16. 私钥保护

### Linux

建议：

```text
Directory: 700
Private Key: 600
```

并确保 owner 为：

```text
relaxkonos
```

或 RelaxKonOS service account。

### Windows

使用 NTFS ACL，仅允许：

```text
RelaxKonOS Service Account
SYSTEM
```

访问私钥目录。

原则：

> 私钥不应通过 RelaxKonOS API 返回给 Avalonia 客户端。

正常管理接口只返回：

```text
Domain
Issuer
Serial Number
Not Before
Not After
Status
Thumbprint
Renewal Status
```

---

## 17. Certificate Store

建议统一封装：

```csharp
public interface ICertificateStore
{
    Task SaveAsync(
        ManagedCertificate certificate,
        CancellationToken cancellationToken);

    Task<ManagedCertificate?> GetAsync(
        Guid certificateId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ManagedCertificate>> ListAsync(
        CancellationToken cancellationToken);

    Task DeleteAsync(
        Guid certificateId,
        CancellationToken cancellationToken);
}
```

底层：

```text
Windows
   │
   └── FileCertificateStore

Linux
   │
   └── FileCertificateStore
```

尽量避免核心逻辑出现：

```csharp
if (OperatingSystem.IsWindows())
{
    ...
}
else
{
    ...
}
```

平台差异应尽量封装在：

```text
Platform/
```

模块中。

---

## 18. 证书部署

证书签发和证书部署应保持逻辑分离。

### Certificate Manager

负责：

```text
ACME
↓
Private Key
↓
CSR
↓
Certificate
```

### Deployment

负责：

```text
Certificate
      │
      ├── RelaxKonOS Kestrel
      ├── Nginx
      ├── IIS
      └── Apache
```

第一版只需要支持：

```text
RelaxKonOS 自身 HTTPS
```

后续再考虑：

```text
Nginx Deployment
IIS Deployment
Apache Deployment
```

---

## 19. RelaxKonOS 自身 HTTPS

RelaxKonOS 可以使用：

```text
certificate.pem
private.key
```

或转换为：

```text
certificate.pfx
```

供 Kestrel 使用。

建议 CertificateManager 完成续期后通知 HTTPS 层：

```text
Certificate Updated
        │
        ▼
Reload Certificate
```

应优先采用可热更新的方式。

如果无法热更新，再考虑：

```text
Graceful Restart
```

不要让证书续期过程直接强制终止 RelaxKonOS。

---

## 20. ACME Account

建议独立保存 ACME Account：

```text
AcmeAccount
├── DirectoryUrl
├── AccountUrl
├── ContactEmail
├── AccountKey
└── CreatedAt
```

其中 Account Key 同样属于敏感信息。

不要每次签发证书都创建新的 ACME Account。

---

## 21. 不要写死 Let's Encrypt

错误设计：

```csharp
public class LetsEncryptService
{
}
```

推荐：

```csharp
public interface IAcmeService
{
}
```

配置：

```json
{
  "Certificate": {
    "Acme": {
      "DirectoryUrl": "https://acme-v02.api.letsencrypt.org/directory"
    }
  }
}
```

以后可以支持：

```text
Let's Encrypt
ZeroSSL
Google Trust Services
Private ACME CA
Enterprise CA
```

---

## 22. 自动续期

不要使用简单逻辑：

```text
每天检查一次
↓
证书剩余 < 30 天
↓
Renew
```

推荐采用：

```text
ACME ARI
```

即：

```text
ACME CA
   │
   │ 返回建议续期窗口
   ▼
RelaxKonOS
   │
   ├── RenewalWindowStart
   └── RenewalWindowEnd
```

RelaxKonOS 在窗口中选择合适时间执行续期。

---

## 23. Renewal Worker

推荐结构：

```text
CertificateRenewalWorker
          │
          ▼
      Load Certificate
          │
          ▼
       Query ARI
          │
          ▼
    Renewal Window?
       /       \
     Yes       No
      │         │
  Schedule   Fallback
      │
      ▼
     Renew
      │
   ┌──┴───┐
   │      │
 Success Failure
   │      │
 Deploy  Retry
   │      │
 Reload Alert
```

即使支持 ARI，也应保留：

```text
NotAfter
```

作为兜底机制。

---

## 24. 重试策略

续期 Worker 在服务启动约一分钟后读取持久扫描台账。到期时才创建续期执行作用域，已完成扫描的下一次计划为完成后一天。重启时未完成的扫描继续使用原扫描 ID 和固定准入键，按原操作台账找回已经准入但尚未关联的回执。扫描和作用域清理完成后才落盘完成时间。

扫描本身发生错误时保留原扫描，稍后从原状态继续。已准入的续期继续受原操作回执、退避和未知结果门禁约束。分钟级退避会在下一次每日扫描时重新核对。

读取 ARI 发生传输错误且无法取得有效窗口时，扫描按 `NotAfter` 兜底判断。若进程在 ARI 读取期间退出，启动后沿用原扫描 ID，必要时重新读取只读 ARI 资源。续期成功后的 ARI 替换通知属于提示，通知失败时保留成功的替代证书与原回执。见[ARI 断流与原扫描恢复](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

ACME 请求失败时，应支持：

```text
Exponential Backoff
Jitter
Retry-After
Maximum Retry Count
```

例如：

```text
1 min
2 min
4 min
8 min
...
```

再增加随机 jitter，避免所有实例在同一时刻重试。

如果 CA 返回：

```text
Retry-After
```

应优先尊重该值。

---

## 25. 建议的数据模型

第一版不需要复杂数据库。

可以采用：

```text
CertificateRecord
────────────────────────
Id
PrimaryDomain
SANs
Issuer
SerialNumber
Thumbprint
NotBefore
NotAfter
Status
CertificatePath
PrivateKeyPath
CreatedAt
UpdatedAt
RenewalWindowStart
RenewalWindowEnd
LastRenewalAt
LastRenewalStatus
```

以及：

```text
AcmeAccountRecord
────────────────────────
Id
DirectoryUrl
AccountUrl
ContactEmail
AccountKeyPath
CreatedAt
```

如果 RelaxKonOS 已经有 SQLite 等内部数据库，则建议元数据进入数据库，证书和私钥仍然保存为文件。

---

## 26. 建议的状态模型

Certificate：

```text
Pending
Validating
Issued
Active
Renewing
Failed
Expired
Revoked
```

ACME Order：

```text
Pending
Ready
Processing
Valid
Invalid
```

UI 不应该只显示：

```text
Success / Failed
```

应该让用户知道失败发生在哪一步。

---

## 27. Avalonia 管理界面

管理器采用与 Docker 管理器一致的“左侧导航 + 右侧工作区”多页结构，当前页面为：

```text
概览
证书
续期记录
```

概览展示受管理证书数量、刷新状态和申请入口；证书页展示列表，并按当前选择提供部署、续期、吊销和删除操作。详情、部署目标、续期历史、ACME 与 DNS 设置应以新增页面加入导航，而不是继续堆叠到列表页面。

“申请新证书”使用模态对话框。域名、联系邮箱、验证类型、密钥算法、条款和公网可达性确认均在可滚动的内容区内；预检结果与签发进度也显示在该区域。预检、申请证书和取消按钮固定在对话框右下角、滚动区之外。取消会请求取消服务端 `OperationId`，不会仅停止客户端轮询。

证书页面可以展示：

```text
证书

域名
remote.example.com

状态
有效

签发机构
Let's Encrypt

有效期
2026-08-01 ～ 2026-10-30

自动续期
已启用

验证方式
HTTP-01 / WebRoot

HTTPS 端口
8443
```

操作：

```text
[申请证书]
[立即续期]
[重新部署]
[删除]
[查看详情]
```

高级设置：

```text
ACME Directory
Challenge Type
WebRoot Path
DNS Provider
Key Algorithm
Renewal Policy
```

---

## 28. 第一版推荐范围

### V1

实现：

```text
ACME v2
HTTP-01
Direct HTTP-01
WebRoot HTTP-01
PEM Certificate Store
RSA / ECDSA
RelaxKonOS HTTPS Deployment
Automatic Renewal
ARI
```

目标：

> RelaxKonOS 可以独立为自己的 HTTPS 服务申请和自动续期证书。

---

## 29. 第二阶段

增加：

```text
DNS-01
Wildcard Certificates

Cloudflare
Aliyun
Tencent Cloud
Route53
Azure DNS
```

此阶段解决：

```text
*.example.com
80 无法开放
NAT
非标准网络环境
```

---

## 30. 第三阶段

增加：

```text
Nginx 自动集成
IIS 自动集成
Apache 自动集成
Caddy 检测
多 ACME CA
私有 CA
证书导入 / 导出
证书吊销
证书监控 / 告警
```

---

## 31. 最终推荐架构

```text
                         Avalonia
                            │
                            │ HTTPS
                            ▼
                    ┌───────────────┐
                    │   RelaxKonOS    │
                    │    .NET 10    │
                    └───────┬───────┘
                            │
                   CertificateManager
                            │
             ┌──────────────┼──────────────┐
             │              │              │
             ▼              ▼              ▼
        AcmeService   ChallengeProvider  CertificateStore
             │              │              │
             │       ┌──────┴──────┐       │
             │       │             │       │
             │    HTTP-01       DNS-01     │
             │       │             │       │
             │   ┌───┴────┐        │       │
             │   │        │        │       │
             │ Direct   WebRoot   DNS API   │
             │                              │
             └──────────────┬───────────────┘
                            │
                            ▼
                    Deployment Service
                            │
                            ▼
                     RelaxKonOS HTTPS
```

---

## 32. 最重要的设计结论

### 证书签发

```text
RelaxKonOS
   ↓
ACME Client
   ↓
Certificate Authority
```

---

### HTTP-01

外部验证必须经过：

```text
TCP 80
```

但：

> **不要求 RelaxKonOS 自己占用 TCP 80。**

已有 IIS / Nginx 可以继续监听 80。

RelaxKonOS 只需要让：

```text
/.well-known/acme-challenge/*
```

能够返回正确 challenge。

---

### DNS-01

```text
完全不依赖 80 / 443
```

因此是 RelaxKonOS 后续非常重要的能力。

---

### 私钥

```text
只在当前服务器生成
↓
只保存在当前服务器
↓
不返回给 Avalonia Client
```

---

### 跨平台

统一：

```text
PEM + File Certificate Store
```

避免让 Windows Certificate Store 成为核心依赖。

---

### 自动续期

优先：

```text
ACME ARI
```

而不是：

```text
固定剩余 30 天续期
```

同时保留证书到期时间作为 fallback。

---

## 33. 推荐开发顺序

```text
1. IAcmeService
2. AnvilAcmeService
3. CertificateStore
4. Private Key / CSR
5. HTTP-01 Direct
6. HTTP-01 WebRoot
7. CertificateManager
8. Kestrel HTTPS Deployment
9. Renewal Worker
10. ARI
11. DNS-01
12. DNS Provider Plugins
13. IIS / Nginx 自动集成
```

这样可以避免一开始为了 IIS、Nginx、DNS Provider 等外围能力拖慢核心证书流程的实现。

---

## 34. 总结

RelaxKonOS 当前只管理本机，因此证书管理功能应保持为一个**本地化、跨平台、协议解耦**的证书生命周期模块。

推荐最终方案：

> **RelaxKonOS 自身作为 ACME 客户端，使用 Anvil 实现 ACME 协议，本机生成和保存私钥，以 PEM 作为统一证书格式；HTTP-01 支持临时监听 80 和 WebRoot 两种方式，已有 IIS / Nginx 只负责暴露 challenge，而不是负责与 CA 协商；后续增加 DNS-01 和 Wildcard；续期采用 ARI 驱动，并保留到期时间兜底。**

该方案既能够满足 RelaxKonOS 当前“单机服务器管理器”的需求，也为未来扩展更多 Web Server、DNS Provider 和 ACME CA 保留了清晰的边界。

---

## 35. 落地约束（当前管理员模式）

### 35.1 操作者与高权限

在证书列表按 Ctrl+F 聚焦筛选框并选中已有输入。以空格分隔的关键词可匹配同一张证书的主域名、备用域名、颁发者和序列号。筛选仅使用当前列表，概览统计保持不变。按 ↓ 选中首条结果，Esc 清除筛选。选中项不再匹配时收起操作区，不自动选择其他证书。通过概览打开证书时，若筛选阻挡目标则清除筛选。

续期任务页按开始时间倒序显示各次运行。表格宽度不足时，选中行后可在任务 ID 上方查看成功、失败、进行中和取消的数量。按 Enter 选中完整任务 ID，Ctrl+C 复制，Esc 返回表格。刷新后按 ID 保留仍存在的任务。

证书列表选中证书后，点击“续期记录”打开独立窗口，按证书 ID 读取完整续期任务历史，显示自动/手动、开始/完成时间、状态与失败原因。未选择证书时按钮禁用，窗口打开后固定查看原证书，刷新重新读取服务器记录。列表不再内嵌折叠历史。

左侧“续期记录”页显示自动续期每次扫描和手动续期的执行时间、完成时间、成功、失败、进行中及取消数量。自动扫描记录独立持久化，按实际操作 ID 去重，并从持久任务账本计算结果；扫描已结束但任务仍执行时不显示完成时间。没有到期证书的扫描显示零计数。手动续期每次作为一条执行记录。点击刷新更新统计。

新增 `GET /api/v1.0/certificates/renewal-runs` 和 `GET /api/v1.0/certificates/{id}/renewal-history`；现有 `CertificateDto.renewal` 仍作为证书摘要提供最近五个任务及重试策略。

自签证书不参与自动续期，私钥与 ACME 凭据不进入记录 DTO。历史自动扫描无法从旧任务准确还原，因此新增扫描汇总从升级后的执行开始记录。

RelaxKonOS 面向单台服务器的网站管理员。证书、ACME account 和部署目标均为**当前宿主机全局资源**，客户端入口受声明的证书读取和管理应用权限约束，服务端还验证宿主能力和操作授权。

申请、自签名创建、续期、吊销、删除与服务器 HTTPS 换证均通过 HTTP 入口的精确资源会话授权执行，材料写入服务账号拥有的存储，不依赖管理员 Server 进程。申请使用 `CertificateIssue` / `certificates/issue`；续期和吊销分别使用 `CertificateRenew` 和 `CertificateRevoke`，目标为 `certificates/{id:D}/renew` 和 `certificates/{id:D}/revoke`。删除要求[与评审修订匹配的授权](#在线删除单张证书)，其他操作的授权不能代替它。Direct HTTP-01 预检仍要求实际绑定 TCP 80 的权限。

读取元数据和 Kestrel 部署事实仍按当前宿主 feature/JWT 提供；客户端不得伪造提权 capability、收集 sudo/UAC/服务账号密码或把 HTTP API 变成任意命令执行入口。私钥永不出现在 DTO、日志、审计或错误详情中。

### 35.2 HTTP-01 可用性预检

“本机 80 端口空闲”不是 Direct HTTP-01 的充分条件。每次申请前需进行预检并返回结构化结果：

- 域名格式、IDN/Punycode 规范化、重复 SAN 和 wildcard 规则校验；wildcard 只能选择 DNS-01。
- 解析 A 与 AAAA 记录；任一会被 CA 访问的地址都必须能正确提供 token。
- 检查 TCP 80 的监听权限、占用、宿主防火墙、云防火墙/NAT/CDN 或上游反向代理。
- Direct 模式仅在管理员权限可用时短暂监听，并且仅路由 `/.well-known/acme-challenge/{token}`；签发完成、取消或超时后确定性释放监听器和 token。
- WebRoot 模式在写入后读取回 token，并在 CA 验证结束后清理；已有 Web Server 的重定向、默认站点和 IPv6 路由必须在预检中显示，不假定本地路径映射一定可公网访问。

预检不能伪造“公网可达”的保证。DNS、NAT 或 CDN 状态无法确定时，UI 必须标识为需要管理员确认，并允许选择 WebRoot 或 DNS-01。

### 35.3 Kestrel 启动、部署与轮换

Kestrel 部署必须先实现，不能只在签发成功后尝试替换文件。实现应明确以下闭环：

1. 首次启动没有受信证书时，按部署配置运行 HTTP、管理员提供的初始证书或显式开发证书；不得宣称已经提供受信 HTTPS。
2. 证书文件写入版本目录后完成权限设置和完整性校验，再以原子指针/rename 切换“当前版本”；不可覆盖正在使用的文件。
3. HTTPS 层通过受控的证书选择器或等价机制读取当前完整版本。新连接使用新证书，已有连接自然结束；若运行时不支持热加载，执行有健康检查和回退的 graceful restart。
4. 部署失败保留前一可用版本，记录稳定问题码与关联操作 ID；证书签发成功不等同于部署成功。
5. 一张证书可具有多个 DNS 名称和部署目标；SNI、端口、绑定、目标版本和最后一次健康检查均应作为部署元数据保存。

当前部署查询 `GET /api/v1.0/certificates/{id}/deployments/kestrel` 返回 `KestrelCertificateDeploymentDto`：元数据存在、HTTPS 配置、选择器注册/默认、实际 SNI 名称、运行时材料 SHA-256 与有效期、观察时间；无私钥、PEM 或服务器文件路径。已删除/未知 ID 也返回事实，区分元数据与运行时注册，不将签发状态当作部署状态。

部署要求 Issued/Active 且当前有效，选择器校验实际材料私钥与有效期。精确名称优先，再匹配单层 DNS 通配符，最后使用默认证书。服务器 HTTPS 换证显式切换并持久化默认选择；其他证书续期保持原默认，删除默认后选择剩余证书。新连接使用新选择，已建立连接可保留旧材料。启动恢复跳过已撤销记录，失败不替换现有有效选择。实际选择器事实不证明公网前端或客户端信任；部署不改变监听地址/端口，也不改客户端 URL 或证书信任。

Kestrel 随选中的活动叶证书发送对应中间链。Linux URL 与命名 HTTPS 端点通过仅信任私有 CA 根的握手验收，覆盖续期期间的旧连接、替代证书的新握手，以及确认撤销后对新握手的影响。Windows 托管 TLS 和 HTTP/3 仍待实机验证。见[Kestrel 动态证书链](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Nginx 的稳定 PEM 文件随续期更新。使用 SQLite 并启用 WebServer 管理模块时，协调器会为绑定该证书的受管实例提交独立重载。原续期与原重载各有操作回执，证书指纹变化本身不能确认重载终态。见[Nginx 续期自动部署](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

停用 WebServer 管理模块期间，成功续期仍在证书台账保留待部署版本。重新启用后协调器可接续原续期。见[准入前进程中断验收](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

目标已保存而重载未能写入 WebServer 台账时，证书台账保留原续期回执、版本和目标。Linux 实测确认进程重启后接续原回执，CA 无新增订单或签发提交。见[目标检查点恢复](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

自动重载已分配持久回执但在派发前中断时，证书续期保留成功回执，部署记录指向原重载的失败终态。见[派发前的原回执恢复](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Nginx 的受管证书站点绑定在配置副作用前校验状态/有效期与每个绑定的 SAN 覆盖，IDN/IP 规范化，通配符仅覆盖一层 DNS 名称；宿主 PEM 路径仍由配置语法/文件校验，不能把该模式当作受管元数据已核实。

### 35.4 Protocol 与操作模型

Certificate 模块新增的路由常量、DTO、枚举和 JSON 约定必须位于 `Shared/RelaxKonOS.Protocol/Certificates/`，不得在 UI 或 Endpoint 中硬编码字符串。所有变更请求携带 `Idempotency-Key`，并返回：

```text
OperationId
State: queued | running | succeeded | failed | cancelled
Stage
ProblemCode
StartedAt / CompletedAt
```

签发、续期、部署、导入、删除和撤销属于长任务。Client 可轮询 operation 端点或订阅后续定义的事件契约；关闭窗口、断线和取消不得丢失服务端操作状态。审计记录操作者、目标、确认、结果和 OperationId，但绝不记录私钥、account key、DNS token、CSR 或完整 CA 响应。

当前签发与自签名的请求身份由账号、动作和原 `Idempotency-Key` 决定，不包含每次尝试临时生成的证书 ID；重试返回原证书/操作 ID，不重复创建。续期、撤销、删除和 Kestrel 部署的身份另包含目标证书 ID。客户端必须冻结原请求内容并复用原键；更改请求应等待原任务核实后再建立新意图。取消端点不要求幂等键，按原操作 ID 返回实际状态；预检也不要求幂等键。

撤销进入 `revocation-dispatched` 后，取消返回原回执，CA 响应仍由 Server 排空。CA 已确认而本地清理未完成时返回 `Running / revocation-cleanup-required`，原证书退出 Kestrel 选择器，Server 启动时继续清理对应部署记录。CA 结果未知时返回 `Running / revocation-recovery-required`，保留原部署事实，阻止同一证书的新写入。使用原 operationId 或原键查询，Server 不会再次提交撤销。见[撤销确认与本地恢复](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

当前只有按操作 ID 查询和取消，没有操作集合或按请求键查询接口。在宿主权限检查后，先查询当前账号/动作/目标/原键的持久账本；已知请求直接返回原任务，再次预检或目标已删除不会遮蔽原结果。首次请求才执行当前预检和目标有效性校验。权限拒绝或记录缺失不能据此推断原任务失败或成功。记录取消不证明副作用已回滚，仍需读取证书及关联服务事实。

### 35.5 持久化、并发与保留期

证书元数据进入 SQLite，PEM 和私钥仍保存在受保护文件系统。新增实体必须通过版本化迁移创建，而不是依赖 `EnsureCreated()`：

```text
certificate_records              certificate_deployment_records
acme_account_records             certificate_operations
certificate_renewal_attempts     certificate_audit_entries
```

记录需包含 schema version、创建/更新时间、当前版本、上次成功版本、部署目标、问题码和乐观并发 revision；对同一 ACME account、同一证书和同一部署目标使用互斥锁，避免手动续期与后台 Worker、重复请求或重试并发执行。挑战文件、失败任务和旧证书版本应定义保留期；删除先解除部署并二次确认，私钥清除使用平台允许的安全删除策略或记录为无法保证物理擦除。

### 35.6 ACME 与秘密管理

- ACME Directory 由管理员配置，生产与 staging account/order 严格分离；首次使用必须确认 CA 条款和联系方式。
- 处理 CA 的 `Retry-After`、速率限制、ARI 不可用、订单失效、撤销和换钥；`NotAfter` 兜底必须有明确的最晚重试截止时间和告警状态。
- 文件型私钥/account key 目录需要同时满足 RelaxKonOS 与实际部署目标（Kestrel/Nginx）的最小读取 ACL。密钥版本、DNS Provider 凭据或导入密码不得写入 SQLite 明文、appsettings、导出包或日志；后续 DNS Provider 使用 OS 安全存储引用。
- 反向代理或 WebRoot 配置中的域名、路径、证书路径均由服务端规范化和白名单校验，拒绝相对路径、符号链接逃逸和 URI 中的凭据。

### 35.7 平台范围与验收

V1 的支持目标为 **Ubuntu 24.04 LTS** 与 **Windows Server 2016 及以上**。实现前分别验证：管理员检测、文件 ACL、短暂 TCP 80 监听、Kestrel 换证、证书目录恢复、IPv4/IPv6 WebRoot、取消/断线恢复和权限不足降级。Anvil 引入前还需在中央包管理中锁定版本，并记录许可证、.NET 10 与两个目标平台的兼容性、离线部署和升级策略。

自签名证书创建在 HTTP 入口验证 `CertificateCreateSelfSigned` 能力、`certificates/self-signed` 精确目标的会话授权。服务器 HTTPS 换证验证 `CertificateReplaceServerHttps` 能力与 `certificates/{id:D}/server-https` 精确证书目标。

所有证书写入动作缺少授权均返回 HTTP 403 / `elevation-required`，桌面与 Android 客户端通过统一提权流程认证后以原幂等键重试一次；不要求 Server 进程以 root/Administrator 运行。

Linux 服务部署在 `server.env` 中设置 `Certificate__StorageRoot=$DATA_ROOT/server/managed-certificates`，目录由服务账号拥有，权限为 `0700`，用于证书管理器创建的 PEM、私钥及版本记录。该目录在 HTTP 和 HTTPS 部署中均创建。

启动用的 `$DATA_ROOT/server/certificates/bootstrap.pfx` 保持 root 所有、服务账号只读，不作为证书管理器的写入目录。已有安装如未配置存储路径，应备份 `server.env` 后补充该配置、创建对应目录并重启 Server；不得通过放宽整个数据根目录权限解决。

Windows 服务与个人模式均在 `appsettings.host.json` 设置 `Certificate.StorageRoot=$DataRoot\server\managed-certificates`。服务模式下受管证书目录授予 SYSTEM 和 Administrators 完全控制，Server 和独立续期服务各自的 SID 获得修改权限；个人模式授予安装用户、SYSTEM 与 Administrators。管理证书与部署时生成的 `certificates\bootstrap.pfx` 分开存储。

桌面端服务器换证入口位于“设置 → 系统 → 服务器 HTTPS”，证书管理器列表仅提供证书申请、创建、续期、吊销和删除。换证界面展示域名、到期时间和 SHA-256 指纹，提示重连或重新信任证书；只有用户点击“更换服务器 HTTPS 证书”才提交。成功换证同时更新 SNI 绑定与无 SNI 连接使用的默认证书，默认选择独立持久化并在重启时恢复；普通续期保持原默认选择。当前默认证书成功换发时，同一事务更新绑定与默认选择记录的当前和上次成功版本。其他 SNI 证书续期及失败换发不改变默认选择的版本。该操作不会修改部署用启动 PFX，也不会把 HTTP 监听自动改为 HTTPS。


2026-11-06 MB-05 隔离预检：当前共享测试机 PATH 中未发现 Pebble 或 step-ca。真实 ACME 中断恢复需提供可控 ACME 目录、受信 CA 及专属挑战名称和解析。 [验收台账 §50](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)

既有 Linux 测试机通过隔离 Pebble 的真实 HTTP-01 签发和取消。取消持有原工作租约直至实际响应排空，复开台账后同键返回原回执，CA 未收到新增订单。见边界设计 §52。

真实 ACME HTTP-01 请求在途时强制终止操作进程后，原回执会在重启时持久化为 interrupted，同键不会再向 CA 提交订单。见边界设计 §52。

隔离 Pebble 也通过了挑战响应期间进程退出，以及 CA 已签发、下载响应尚未交给 Anvil 时进程退出的恢复验收。两条路径均释放挑战监听器并保留原 operationId 和中断回执。CA 已签发的证书未在本地激活，同键恢复未提交新订单。证据见边界设计 §52。

证书操作的 HTTP 202 在响应执行期间持有证书模块租约。Windows Release 证书绑定与回执专项已通过。

Linux Release 证书 HTTP 绑定与原回执回归已通过。证书响应在真实断线时的排空仍待联合验收。

Linux Release 证书绑定 HTTP 回执已通过真实客户端断线验收。原操作成功后，同键响应在断线后仍持有租约，实际响应退出后归还，重试取回原终态。

自动续期换日后仍查询同一证书的原在途或中断回执。中断回执保留原 operationId，后续明确成功的续期解除自动续期阻止。Linux 私有 Pebble 实测覆盖 CA 已签发、续期进程未接收证书的情况。重启以原键和下一日键查询，原活动证书指纹保持，CA 无新增订单。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

CA 已接单或签发后遇到无法确认结果的传输失败，证书操作等待真实 SDK Task 和挑战清理，再记录原 operationId 的中断回执。自动续期用下一日键也返回原回执，保留原活动证书。Linux 私有 Pebble 已验证订单和证书响应截断，以及重开台账后的原回执。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

已有中断回执可用认证的 `GET /api/v1.0/certificates/operations/{operationId}/acme-order` 查询。响应包含原 `operation` 和 `remoteStatus`。状态为 `pending`、`ready`、`processing`、`valid`、`invalid`、`identity-unavailable` 或 `unavailable`。查询使用相同 CA 和原账户密钥，只读取已记录的原订单。订单创建响应丢失且无身份时返回 `identity-unavailable`。远端状态单独呈现，原中断回执与当前证书保持，自动续期继续遵守原门禁。实测见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Server 切换到不同 CA 目录后，查询旧订单返回 `identity-unavailable`，同键仍取得原操作回执，活动证书保持。恢复原目录和账户身份后可再次读取同一原订单。见[双 CA 实机验收](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

已记录同源订单时，Server 在提交 CSR 前为原操作加密保存证书密钥。证书响应未知时保留检查点供核验，原活动证书继续使用。检查点不随操作回执返回。部署原订单证书仍需独立授权与证据。见[原密钥实机证据](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

对已有原订单和原密钥检查点的中断回执，可用认证的 `GET /api/v1.0/certificates/operations/{operationId}/acme-order/certificate` 核验。Server 从原 CA 读取已签发证书链，核对原订单的 DNS 名称、叶证书密钥和链路。`verified` 返回原操作及叶证书 SHA-256。其他状态保留原回执。响应只包含核验结果，活动证书与部署保持。见[原证书链实机证据](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

已有 Kestrel 绑定的续期中断时，具备该证书 HTTPS 部署授权的操作者可在上述地址后追加 `/kestrel-plan` 获取恢复计划。`ready` 返回绑定该操作者、原操作、活动版本和签发指纹的保护令牌。活动版本、材料索引或部署记录发生漂移时返回 `active-version-changed`。缺少原恢复基线时返回 `baseline-unavailable`。此入口只生成计划。见[Kestrel 恢复计划实机证据](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

同一操作者可向原证书核验地址追加 `/kestrel-recovery` 发起 POST，提交 `planToken` 和 `confirmed: true`。Server 重新检查当前证书的 HTTPS 部署授权、计划与活动绑定。HTTP 200 的 `applied` 返回原中断回执及实际部署的叶证书 SHA-256。恢复范围限计划中的 Kestrel 绑定，包括原绑定的默认选择状态。证书目录活动索引与 Nginx 稳定材料独立管理。

待核验检查点阻止同证书的新变更及证书模块停用。重启用原操作版本、持久部署记录、证书链摘要和恢复后的 Kestrel 选择核实已提交的效果，核实后补齐原恢复终态。同一计划可取得已持久化的应用结果，原续期键仍返回原中断回执。HTTP 409 的 `recovery-required` 表示仍待核验。若证据只确认旧绑定完整保留，须由操作者显式提交同一计划才能继续。见[Kestrel 应用及恢复实机证据](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

已暂存但部署未提交时，启动保留旧绑定及原恢复租约。暂存证书链缺失或摘要不符时，应用返回 `recovery-required`。精确原材料恢复后，操作者重新授权并确认同一计划即可继续切换，沿用已暂存的原 CA 材料。

显式应用恢复计划时，Kestrel 部署记录随绑定保存原证书链摘要。重启时若链缺失、经符号链接替代、摘要不符、读取权限不足或私钥与叶证书不匹配，Kestrel 继续使用可用的配置启动证书，原恢复保持待核验。恢复精确原材料后重启可再次核验原部署并补齐终态。

WebRoot 签发和续期在发布 HTTP-01 文件前，在原证书操作记录挑战文件名及内容摘要。任务等待挑战清理后才提交终态。跨进程恢复在写入原中断回执前清理内容匹配的原文件。路径或内容无法确认时保留文件和恢复责任，并隔离证书工作准入。网站自动签发使用此路径，网站发布与原证书操作的关联同样持久化。CA 返回 `valid` 时仍应通过原发布和证书回执核实本地签发、部署各自的状态。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

挑战文件内容已变化时，原回执保持 `Running / challenge-cleanup-required`。重启仍可查询原操作及已知 CA 订单，新证书操作返回 `certificate.challenge_ownership_unconfirmed`。确认文件归属后，原清理在下次启动接续，原操作 ID 保持。见[挑战文件归属验收](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

自动续期扫描遇到上述阻塞时保留原扫描的待处理状态。隔离 Linux 上的生产 worker 在恢复后沿用同一扫描并关联原续期回执，未新增 CA 订单。见[续期扫描跨阻塞验收](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

用户取消或 Server 停机时，已记录的 CA 订单仍可按取消回执的原 operationId 只读查询。任务完成并清理挑战后才写入 Cancelled。若被取消的续期已有订单身份，自动扫描沿用原回执，后续经明确授权完成的成功续期才解除该门禁。

Linux 完整认证 Server 已通过真实 CA 断流与重启验收。专属 Nginx 承载 HTTP-01，重启后须重新登录查询原订单。同键重试返回原回执，原活动证书指纹保持，CA 无新增订单或签发提交。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

Linux 私有 Pebble 实测覆盖自动续期已准入、扫描尚未关联原回执时的进程中断。恢复完成原扫描并持久化下次到期，未提交新订单。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

完整 Server 的自然续期停机路径已在 Linux 私有 Pebble 和 Nginx 上通过验收。收到 SIGTERM 后，Server 等待原 CA 挑战响应和清理完成，再提交原取消回执。重启后读取原下次到期时间，保留当前证书和原回执。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

认证用户取消正在进行的自然续期时，原回执先进入 `Running / cancel-requested`，待挑战清理后成为 Cancelled。Linux 实测中，重启后重复取消返回相同终态，按原 operationId 只读查询原订单返回 `ready`，活动证书与下次扫描时间保持，CA 未创建新订单。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

认证原订单观察使用一个工作租约，覆盖 CA 调用、HTTP 响应和异步清理。客户端断线或 Server 停机时，仍在途的 CA 调用排空后才释放责任。Linux 私有 CA 已验证断线与停机后按原 ID 读取同一回执，活动证书保持。见[原订单观察](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

ACME SDK 在签发、撤销、订单观察或 ARI 工作开始时按需加载。最后一个 SDK 调用及挑战清理结束 30 秒后可卸载，新工作会唤醒执行代码。原账户、证书存储、回执和 TLS 部署仍由 Server 原服务负责。见[ACME SDK 独立执行程序集](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

网站发布的自动签发采用所选 Nginx 的 WebRoot HTTP-01 集成。旧 Direct HTTP-01 发布路径曾因缺少经能力授权的生产监听入口而返回 `certificate.port80_elevation_required`。当前路径的签发、挑战清理及中断恢复已通过私有 Pebble 实测。见[模块边界台账](../architecture/RelaxKonOS.ServerModuleBoundaries.Design.md)。

## Windows 系统版的独立续期入口

certificate-renewal-worker 只接受 Windows 服务管理器以 LocalService 和 RelaxKonOSCertificateRenewal 服务 SID 启动的无附加参数进程。启动两分钟后首次尝试取得 Core 的宿主锁，之后每 15 分钟重试，未取得时不加载证书模块。执行时读取程序目录内独立的 appsettings.renewal.json，核实系统模式、数据目录、SQLite 文件和证书目录，不加载 Core 的专属 Helper 和登录密钥。仅运行内置证书模块的到期扫描，复用在线服务的日计划和操作回执，不启动管理监听器。已安装替代模块、有未决操作或恢复模式时不签发。Windows 系统安装器注册此服务。Windows 11 Home 实机已经验证服务身份、Core 停止时按原定时周期完成一次空扫描、Core 接回时不重复扫描。[验收脚本](../../Tests/Deployment/WindowsOfflineRenewalAcceptance.ps1) 要求全新回环安装、关闭 Guardian、首次扫描前停止 Core。168 版另通过[私有 CA 实机验收](../../Tests/Deployment/WindowsAcmeAcceptance.ps1)，使用专用测试程序首次申请 110 秒有效的证书，由正式服务在 Core 停止期间完成 WebRoot HTTP-01 复验与换发。测试程序提供挑战文件端点。170 版在自签引导的 HTTPS 安装上预置首次 Kestrel 绑定，实测换发前后的 SNI 和默认证书握手。175 版在 Windows 系统版上验证了受管 Nginx 的续期接回。独立服务先换发并保存待部署版本，Core 停机期间 Nginx 仍使用旧证书。Core 恢复后核对绑定、原生配置与 Helper 管理的实例状态，经 Helper 测试并重载。实测 Kestrel 和 Nginx 都能以新证书完成 SNI 和无 SNI 握手。生产重载回执和验收程序的握手结论应分别核对，前者不包含外部 TLS 探测。

可在无既有安装的隔离 Windows 系统机运行[证书到期验收](../../Tests/Deployment/WindowsStatelessAcceptance.ps1)，参数为 `-Mode windowsSystem -Bundle <已解压目录> -ExerciseCertificateExpiryOnly -ConfirmMachineChanges`。为防止监护进程重新启动 Core，本组在安装时设置 `GuardianEnabled=false`，检查服务缺席和安装记录后，再用临时测试账号经回环 HTTPS 创建 45 天自签证书。Core 使用默认 30 天提醒期，停服期间临时把独立进程的提醒期改为 60 天，扫描完成后还原文件。首次启动核对补报的扫描号、证书号与恢复顺序，再次启动核对不增次。最后按评审移除叶证书、卸载并清空本次安装。提醒期差异用于区分两次观察的来源。该场景不执行 ACME 换发。

Windows 系统安装器在复制或切换版本、停止服务之前读取目标程序的 runtimeconfig.json。升级及回滚还要核对原版本能否由同一个服务安装器重新激活。两端的 RelaxKonOS.CertificateRenewalService 必须都是布尔值 true。缺少该标记的系统版不能参与本次原地切换。使用完整包修复时检查包内的目标配置，个人版不启用这一服务。能力核对不能代替 SCM 与运行进程健康检查。

Windows 系统版维护时先验证 PFX 文件。复用已安装的同一路径不再复制到自身。激活健康检查明确传入预期版本，分别核验服务注册路径、实际进程路径和 Guardian。启用 Guardian 时还要调用该版本的健康命令。

升级和回滚共用版本切换过程。激活失败后，安装器以切换前的监听地址、文件策略、白名单、Guardian 和自启动设置重新安装原服务。原来启用 TLS 时还要核对原 PFX 摘要。只有原版本健康检查通过时才能声明已恢复，原操作仍报告失败。原 PFX 被替换、服务无法启动或验证不通过时需要人工处理。该过程没有跨断电的版本事务日志，也不还原被外部改写的密钥。

Windows 系统安装器从 appsettings.host.json 的 Certificate 节生成 Core 与续期服务的配置。切换版本及保留数据卸载后重装时保留 HTTPS DirectoryUrl、本地绝对路径 ChallengeRoot、续期提前天数、失败上限、重试间隔与版本保留数。目录 URL 不能带凭据、查询或片段。未指定时安装器写入默认 Let's Encrypt 生产地址。修改私有 CA 策略前先停止两个服务，通过安装器重新生成配置并核对两份 Certificate 一致后再运行。自定义挑战目录需预先授予两个服务 SID 写入权限及前端只读权限。离线服务不接受缺少 DirectoryUrl 的配置，遇到未知字段或非法地址时不会建立日计划。

私有 ACME 服务可设置 Certificate.DirectoryRootDer，内容为一张公开 CA 证书的标准 Base64 DER，不含 PEM 头尾或私钥。设置后签发、续期、撤销和原订单查询仅信任此根，限制为目录 URL 的同一 HTTPS 主机及端口，仍验证证书链、名称和有效期。请提供完整服务端链。此模式不下载中间证书，不查询吊销状态，不改 Windows 信任库。所有 ACME 目录禁用自动重定向。此项与管理端 HTTPS、签发的业务证书及 ACME 账户密钥相互独立。

Windows 上供 Kestrel 握手使用的 PEM 证书通过内存 PKCS#12 临时导入当前服务身份的密钥容器。导入后清零缓冲区，不指定 PersistKeySet。替换期间已选定证书的握手继续使用旧版本。Core 正常停止或独立扫描作用域结束时，注册表释放当前及仍被引用的旧证书。异常终止进程后的临时容器回收未验证。业务版本文件和 ACME 账户密钥仍在受管目录内，不注册到系统信任库。
