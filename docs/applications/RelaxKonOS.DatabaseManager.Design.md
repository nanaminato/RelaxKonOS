# 数据库引擎管理规范（PostgreSQL / MySQL）

桌面和 [Android](../../Client/RelaxKonOS.Client.Android/docs/features/Databases.md) 通过同一组按主体及工作区授权的数据库观察接口读取目录。连接验证独立于服务状态和宿主维护权限。[跨端验收范围](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-android-290)按安装模式记录。

本文描述 RelaxKonOS 数据库管理应用的当前已实现架构、平台支持矩阵、实例生命周期、凭据与对象安全边界、PostgreSQL 维护与主版本迁移、MySQL 8.4 LTS 能力及剩余缺口。

---

## 1. 架构与边界

### 1.1 引擎支持与非目标范围

- **已实现原生闭环引擎**：
  - **PostgreSQL**：Linux 原生 systemd / APT（Ubuntu 24.04 PG 16、Ubuntu 26.04 PG 18、Debian 13 PG 17）。
  - **MySQL 8.4 LTS**：Linux 原生 systemd / Oracle 官方 APT 核心包（Ubuntu 24.04）。
- **外部实例策略**：外部已有数据库、集群或默认目录仅做只读冲突检测并拒绝接管，不提供自动接管，不修改、卸载或重置。
- **非目标范围**：不提供 SQL 编辑器、表浏览、ER 图、自动调优、复制/高可用、任意扩展安装或任意 SQL/shell 执行接口。

### 1.2 组件与进程边界

```mermaid
flowchart LR
    subgraph Desktop["桌面客户端 (relaxkonos.database 可选包)"]
        UI["工作区 / 视图模型\n(绑定连接, 切连取消在途请求)"]
    end

    subgraph Server["RelaxKonOS.Server"]
        Core["Core 宿主\n(HTTP 授权 / Data Protection 凭据根 / InstallationCoordinator)"]
        InProc["数据库同进程执行程序集\n(写路由 / 备份调度 / 安装适配器 / 停用门禁)"]
        ModHost["DatabaseObservation ModuleHost\n(Linux x64 ABI >= 2.4, 4 条只读路由)"]
    end

    subgraph Host["宿主系统 (root 隔离)"]
        Helper["PrivilegedHelper\n(结构化命令 / 0700 控制目录 / 原子台账与锁)"]
        Systemd["systemd 独立数据库服务\n(PostgreSQL / MySQL)"]
        Nft["实例专属 nftables 表\n(inet rkpg_<id> / MySQL guard)"]
    end

    UI -- "SDK / HTTP" --> Core
    Core -- "DatabasesRead 与 RuntimeRead 转发" --> ModHost
    ModHost -- "私有回环代理" --> Core
    Core --> InProc
    InProc -- "受控 IPC (瞬时凭据)" --> Helper
    Helper --> Systemd
    Helper --> Nft
```

- **模块停用门禁**：当共享安装台账存在在途数据库操作、原生状态无法核对、存在原生待恢复操作或 PostgreSQL 自动备份策略仍启用时，拒绝停用 `relaxkonos.database` 模块。正常停用或卸载管理应用不会停止数据库服务。
- **PrivilegedHelper 只读路径（Helper 1.2+）**：状态与备份调度查询不建控制根、不建台账、不改权限、不建锁文件、不刷新 APT 或解析候选；若台账存在但无可用锁或采样期间证据变化，则拒绝发布结果。
- **连通性与维护隔离**：端口可连或健康探针成功不等于业务认证成功，也不能替代原操作回执；主机登录权限不自动授予数据库管理权限，查看实例不授予读取秘密权限。

---

## 2. 安装、发现与生命周期管理

桌面 [数据库权限入口](../../Client/RelaxKonOS.Client/Services/AppPermissions/ServerDatabaseCapability.cs) 对 MySQL 和 PostgreSQL 及其账号、恢复和维护任务分别核对服务。创建回执须匹配操作类型，活动查询仅接纳排队或运行任务，空操作号不派发查询或取消。取消前按原号读取可见任务，取消响应须匹配原号、服务与操作类型。工作区恢复和延迟结果处理遵循[共用任务规则](../services/RelaxKonOS.InstallationServices.Goal.md#7-授权审计与-client)。这些检查不改变数据库安装适用平台或版本范围。

[数据库桌面入口](../../Applications/RelaxKonOS.App.Databases/DatabasePackageApp.cs)在开始恢复 11 组任务前，先注册窗口关闭和连接失效处理。账号、服务器、登录会话或工作区失效时关闭原窗口，释放维护、备份策略、远程访问及账号管理等面板，取消尚在等待的客户端查询。已受理的宿主任务继续执行。新窗口从当前工作区重新读取。

### Linux 受管实例的台账恢复

管理员可在主机上以 root 运行已安装的 PrivilegedHelper。只接受已经受管、正在运行且可验证的 PostgreSQL 主集群、附加集群和 MySQL 实例。每个实例应在最后一次维护完成后重新导出。用受信任的本地目录保存密文，限制访问，避免覆盖已有备份。以下命令在 root shell 中执行，`helper` 指向已安装的 Helper，`id` 为去掉连字符的 32 位小写实例标识，`kind` 取 `postgresql`、`postgresql-extra` 或 `mysql`。

```bash
umask 077
set -C
"$helper" --database-control export "$kind" "$id" > "$archive"
```

仅当导出退出码为 0 时才保存该文件。每次成功生成新密钥都会撤销上一次导出，输出重定向失败时应在原台账仍在的情况下重新导出。任意后续台账写入（含进入待办、计划自动执行和账号变更）都先撤销对应密钥。恢复文件仅含加密的控制记录和原生身份摘要，业务数据需另外备份。

仅在该实例的台账文件已丢失，原控制目录、锁、同名 `.authority-key` 文件、数据目录与运行实例均完好时执行以下命令。

```bash
"$helper" --database-control restore "$kind" "$id" < "$archive"
```

恢复使用引擎独占锁。AES-256-GCM 绑定本机标识、实例、固定台账路径及控制目录、锁和数据目录的设备、inode、权限和创建时间。文件系统不提供创建时间时拒绝操作。Helper 验证包、服务、配置、本地连接、已登记库与账号，复核 PostgreSQL 系统标识或 MySQL 服务器 UUID。PostgreSQL 还核对同机台账的实例、端口、包及待办。只有原路径为空时才提交，恢复后重新读取并逐字节比较。原来启用的自动备份授权也会随记录恢复，恢复前应核对其执行范围。

[第 685 轮实测与未通过项](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-control-685)分别记录 PostgreSQL 双集群、WSL2 下 MySQL 的同机恢复和 Ubuntu 上受限初始化的结果。该入口不接管外部数据库，不接受任意路径。无预先导出、密钥丢失、现有文件损坏、两份关联台账同时缺失、实例停机或身份漂移时不支持此恢复流程。实例列表仍可通过原生发现展示候选。留有密钥却缺主台账时，Linux 系统版卸载无法证明备份授权已撤销，须先恢复并核实授权。

## 原生实例与维护资格

桌面数据库窗口绑定连接地址、登录、工作区和权限修订。账号确认期间替换实例将中止本次提交。PostgreSQL 还核对两次密码输入。MySQL SDK 的 `StageCredentialAsync` 直接返回 `Task`，与 PostgreSQL 共用校验。仅接受 HTTP 200、`Cache-Control: no-store` 且引用与请求一致的回执。仅当 403 的问题标题为 `elevation-required` 时允许提示提权，重试前重新核对目标。见[回环和真实数据库转交记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-grants-1137)。

工作区控制权交接后，原登录仍可按读权限观察原生实例和查看本人任务。PostgreSQL 和 MySQL 的凭据暂存要求当前数据库管理权限，安装协调器的变更操作还须通过实时工作区控制权与服务安装权限检查。

两种引擎在查询受管实例后、取得凭据存储锁后、加密刷盘并发布前，以及返回引用前复核当前主体、控制权、账号管理提权和受监督模块准入。目标须为同一已安装实例，无待处理操作，PostgreSQL 还要求受管且未删除数据或卸除软件。拒绝发布时清理本次临时文件。相同引用仅允许原主体、原实例、相同内容重放。此前已完成发布的不可变引用不会因响应丢失而删除。

受管状态及 PostgreSQL 维护和迁移计划仍服务安装协调器与客户端，读取同时要求 `DatabasesRead` 和 `RuntimeRead`。Core 在查询后复核，受监督路径还会复核私有请求上下文、会话和提供方代次，收到完整模块响应后才决定是否转发。原生实例观察不依赖安装记录。

Linux 探测不到 systemd 且缺乏 MySQL 本地配置和单元文件时，不生成默认实例，使用 `database.unitDiscoveryUnavailable` 表示部分观察。Docker 管理模块启用且当前会话有 Docker 读取权时，实例清单也读取所选本机引擎。仅将 Docker Hub 官方 postgres 和 mysql 镜像名作为容器候选线索，容器运行态不代表 SQL 就绪。缺少运行中守护进程的证据或容器清单不完整时报告容器来源不可用。[容器发现复验](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-containers-1103)使用单条引擎连接，在两次身份检查间只读容器清单，逐次复核当前权限。镜像、网络和卷清单不参与数据库发现。候选读取校验完整且不重复的容器编号、唯一主名称、镜像引用、镜像编号与运行状态。镜像编号参与修订计算。容器标签、挂载、端口和详情均不参与该判断。只有官方仓库名及格式有效的可选标签、SHA-256 摘要能形成提示。见[混合容器实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-neighbor-1115)。复核引擎身份和进程修订后，仅展示容器名称与状态。候选不继承授权配置，不提供连接、对象访问、备份或宿主维护能力。即使显示名称相同，已显式授权的远程连接也有独立实例引用。

实例观察的第一个来源为 `database.postgresql` 或 `database.mysql`。仅启用 Docker 管理且取得 Docker 读取权时追加同一引擎名称加 `.containers` 的第二来源。容器空清单也报告成功。任一来源失败而另一来源成功时汇总为部分可用。两个来源均失败时汇总为不可用。容器行仅允许出现在容器来源成功的响应中，三项动作均拒绝。对象查询维持单一 `.objects` 来源。测试证据见[数据库授权和容器观察](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-observation-1024)。

实例响应必须带 `credentialRef`。仅在连接测试可用时返回当前范围和实例修订绑定的不透明引用，其他情况为 null。桌面测试按钮只使用选中行的引用。Server 在测试连接和读取对象时重新发现实例并复核引用，切换账号、会话、工作区、模块代次或配置后须重新观察和测试。

内置模块和受监督的独立数据库模块均通过 Core 注册 `/api/v1.0/databases/{engine}/instances`、`connections/test` 和 `objects`，后两者使用相同的引擎前缀。三者要求 `DatabasesRead`，维护决定另行检查 `DatabasesManage`。独立模块要求可信提供方处于运行状态且允许当前账号，缺少运行实例时返回 503。原生实例引用和连接引用绑定当前 ModuleHost 运行代次，重启或换代后必须重新观察。原生发现不主动发起 SQL 连接，只有显式测试和对象读取才会使用当前用户和工作区的授权配置。

#### 配置只读连接

由运维人员以 Core 服务账号、相同主机名和密钥环环境运行 `RelaxKonOS.Server database-observation-seal`。标准输入和输出均须重定向。输入为不超过 32 KiB 的 UTF-8 JSON，字段大小写固定。使用受限管道传入秘密，不要将密码放入命令行、日志或版本库。以下为字段示例，所有占位值均须替换。

```json
{
  "Binding": {
    "SubjectId": "<账号 UUID>",
    "WorkspaceId": "<工作区 UUID>",
    "Engine": "postgresql",
    "Name": "inventory",
    "NativeIdentity": "linux/postgresql/16/main"
  },
  "Login": {
    "Host": "127.0.0.1",
    "Port": 5432,
    "Database": "inventory",
    "Username": "inventory_reader",
    "Password": "<由秘密管理器提供>",
    "ServerIdentity": "<从可信管理连接核对的集群标识>"
  }
}
```

将输出对象加入 Core 的 `DatabaseObservation:Profiles` 数组并重启。配置输出中的绑定字段和密文，省略值为 null 的配置键。例如第一个条目的密文可使用 `DatabaseObservation__Profiles__0__Protected` 注入。应用读取时禁用密钥自动生成。单独保管服务账号的 Data Protection 密钥环和密文，限制文件访问。缺失密钥或绑定被篡改时显示密钥不可用。主机或账号重建后须核实目标并重新授权封装。此域与安装、账号重置和备份凭据隔离。

MySQL 使用私有证书时，管理员可在对应的服务端配置项指定 `MySqlCaFile`，例如 `DatabaseObservation__Profiles__0__MySqlCaFile`。它是独立的主机信任配置，不放入登录封装输入或客户端请求。使用本地绝对路径，文件由管理员维护，仅允许服务账号读取，目录不得由非受信用户写入。只接受至多 64 KiB 的 PEM 证书集合。文件缺失、不可读、格式无效或将其用于 PostgreSQL 时，所选授权不可用。更换文件内容后应重新读取实例并验证连接。MySQL 驱动仍使用 `VerifyFull` 验证主机身份，附加信任只作用于该配置，不替代系统信任，也不修改操作系统证书库。

- 本机条目使用回环 IP 和完整原生标识，Linux 例如 `linux/mysql/mysql.service`，Windows 格式为 `windows/{postgresql|mysql}/{服务名}`。封装时显式填入 `NativeIdentity: null` 可登记独立目标，仅接受单个规范 IP 地址。此类条目没有维护权限。不扫描网段，重复绑定禁止连接。
- PostgreSQL 使用 [Npgsql](https://www.npgsql.org/doc/security.html) 的 VerifyFull 和 SCRAM，需允许只读账号执行 `pg_catalog.pg_control_system()`，将其 `system_identifier` 十进制文本作为标识。MySQL 使用 [MySqlConnector](https://mysqlconnector.net/connection-options/) 的 VerifyFull，标识取 `@@server_uuid`。证书须受 Core 信任并匹配目标 IP。[MySqlConnector 2.6.1 的 VerifyFull](https://github.com/mysql-net/MySqlConnector/blob/5802bd06d4e0787215b9f7acc4c8f8cf4ee8de8a/src/MySqlConnector/Core/ServerSession.cs#L1681-L1690) 启用在线吊销检查，私有 CA 要为服务账号提供可验证的吊销信息。使用仅能查看目标表的专用账号。不得将管理员或安装账号授给观察配置。
- 对象查询在同一条新建连接上复核实例标识及库名，然后只查授权可见的基础表名，最多 256 条。截断或名称无法表示时报告部分覆盖。当前仅支持顶层清单，不支持任意 SQL、用户数据读取和子级导航。

Linux 实例列表独立读取 PostgreSQL 版本及集群目录、默认 MySQL 服务和符合固定命名规则的 MySQL 单元。即使控制台账丢失也保留原生候选。PostgreSQL 对照 Helper 列出的实例标识、端口和主版本生成预期集群名，附加实例逐个查询自己的状态。每次 Helper 查询单独持有读锁。[维护证据与只读发现验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-authority-684)分别覆盖合成 Helper 冲突和外部 MySQL 服务。各次返回的实例标识与端口集合须一致，顺序和各实例的独立修订号可以不同。实例标识和保留端口各自唯一。已初始化的主实例必须在清单中匹配自身端口，附加查询必须返回被选实例、原端口、相同软件包版本和有效的正修订号。任一身份矛盾均使整批维护证据失效。仅安装软件包、尚未初始化集群时允许空清单。附加查询失败或清单不一致时，保留本轮原生发现结果，报告维护信息不可用，丢弃本轮尚未发布的维护资格与计划。只有对应实例通过核验，才显示该实例的维护资格和自动备份计划。默认 `mysql.service` 不继承 `relaxkonos-mysql-<实例标识>.service` 的版本或维护权。仅凭名称、相同主版本或端口都不能接管实例。

MySQL 启动、停止、验证及管理员恢复都必须提交当前状态的 `instanceId` 和 `revision`。桌面确认期间状态改变时放弃提交。Helper 在持有控制锁时核对实例与修订号，任一不符均在记录意图前拒绝。按原操作号恢复时不得指定替代实例，挂起的上述命令也须与已记录实例一致。

MySQL 状态查询只打开已有的控制锁，在观察前后核对台账快照、控制目录归属和权限。控制目录不存在时不创建，台账存在但缺锁、出现链接、权限异常或读取失败时拒绝确认。仅安装 MySQL 软件包而未初始化时不授予任何服务维护资格。已初始化的 MySQL 实例必须具有非空标识、正修订号和维护策略支持的版本。Helper 读取失败或身份信息矛盾时实例列表保留原生行并报告部分覆盖。服务状态不一致、待处理事务和原生核验错误均不能授予维护权。

### 2.1 来源冻结与安装门禁

- 显式安装计划使用私有 APT 索引与缓存，校验固定发行版/官方签名密钥指纹，冻结引擎包、客户端包、服务脚本包及完整依赖闭包的版本、长度与 SHA-256；**不修改宿主全局 APT 源**。
- PostgreSQL 登记为组件中心 APT 组件，但不加入通用包执行映射，必须经专属适配器与安装服务执行；首装前拒绝已有包/集群/配置/dpkg 待恢复状态，仅在空白共享范围临时写入 `create_main_cluster=false` 抑制默认 `main` 集群并在安装后原样清理。

### 2.2 事务状态机与恢复

```mermaid
stateDiagram-v2
    [*] --> Planned: 生成计划 (冻结修订 / 依赖 / 停机影响)
    Planned --> Running: 提权提交 (planId + 幂等键)
    Running --> Verifying: 检查点持久化执行完成
    Verifying --> Succeeded: 实测验证通过并写回执
    Running --> Failed: 前置失败 / 安全终止
    Verifying --> NeedsRecovery: 未知阶段中断 / 需原操作核对
    Running --> Cancelled: 受理前/安全点取消
```

- 不同领域（实例生命周期、账号管理、管理员恢复、远程访问、维护、自动备份）使用独立安装服务与提权能力，共享资源锁，禁止跨能力越权恢复待定事务。
- 应答丢失按原操作 ID 与规范化请求摘要对账，不重放 `Dispatched` 等结果未知的副作用；维护、修复、恢复、关闭远程访问及主版本迁移完成后均**保持停机**，由用户显式启动。

### 2.3 多实例（PostgreSQL 同主版本，Ubuntu 24.04）与卸载策略

- **单宿主双实例**：共享引擎包，各实例按实例 ID 派生独立数据目录（`/var/lib/relaxkonos/databases/<id>/data`）、配置目录（`/etc/postgresql/<major>/rk<id>`）、Unix socket（`/run/postgresql/rk<id>`）、端口（默认 5432，范围 1024–65535，停机仍保留端口）及独立 systemd 单元（`postgresql@<major>-rk<id>.service`，`manual` 启动策略）。两实例共用 `postgres` 系统身份，提供连接与数据归属隔离而非不互信租户边界。
  - 主实例支持自动备份与远程访问；第二实例支持本机生命周期、建库、账号、手工备份/恢复及独立删除（不调用包管理器，不中断主实例）。
  - 存在未删除的附加实例时，阻止共享包更新/修复/卸载/迁移（返回 `database.maintenance_invalid`）。
- **保留数据卸载（默认）**：仅移除引擎包，保留实例记录、配置、备份与加密凭据；重装复用原目录与身份，不重新初始化。
- **删除数据卸载**：须二次输入完整无连字符实例 ID；校验路径归属（不跟随符号链接/不跨挂载点），删除数据、配置、备份与自有防火墙 guard，并由 Server 按实例 ID 幂等清理全部加密凭据引用（清理未完成不得报成功）；禁止全局 `purge`/`autoremove`。

---

## 3. 连接、凭据与对象管理

### 3.1 凭据存储与通道安全

- 密码经专属提权接口暂存至 Core 托管的加密凭据存储（ASP.NET Data Protection，Linux 文件 `0600`、目录 `0700`），返回不可变随机凭据引用（绑定实例 ID 与暂存操作者，同引用同密码重试幂等，无回显接口）。
- 安装请求、状态、台账和客户端日志仅携带凭据引用；Helper 经受控 IPC 获取瞬时凭据，以子进程 stdin 执行固定 SQL，密码不进命令行或日志；PostgreSQL 认证探测使用 `/run` 中 `0600` 临时 passfile 并在返回时删除。密码限 16–128 位不含空格的可打印 ASCII。

### 3.2 对象、角色与授权边界（PostgreSQL）

- 仅操作本应用创建且实例身份与 OID 匹配的库和账号（名称 1–40 位小写字母/数字/下划线，字母开头，禁系统名及 `pg_`/`rk_` 前缀；单实例上限 32 库、64 账号）。
- 每库创建独立 `NOLOGIN` 所有者 `rk_owner_<db>` 与 `app` schema；回收托管库、`postgres`、`template1` 的 `PUBLIC` 连接权限。
- 三类账号模板（无超级用户、建库、建角色、复制、绕过 RLS 能力）：
  - **只读**：`app` schema `USAGE` + 现有/未来表 `SELECT`。
  - **读写**：额外 `INSERT`/`UPDATE`/`DELETE` + 序列 `USAGE`/`SELECT`（无 DDL/TRUNCATE/临时表）。
  - **迁移**：需显式 `SET ROLE rk_owner_<db>` 执行所有者 DDL，使未来对象默认权限生效。
- **改密与管理员恢复**：改密后用独立新连接验证新密成功、旧密失败再提交引用（不断开已有会话，标记“依赖应用待更新”）。固定管理员 `postgres`（OID 10）走 Unix socket `peer` 认证，管理员恢复经持久 systemd `/dev/null` mask 停机 + 单用户模式修复角色属性并清密 + 无 TCP 私有进程复核后保持停机，不建临时 `trust` 规则或临时密码。

### 3.3 指定来源 TLS 远程访问（PostgreSQL）

- 默认仅回环监听。开启仅支持单主机非回环 IP（IPv4/IPv6）、单托管库与单只读/读写账号（禁迁移账号），最多 16 个规范 CIDR（禁 `/0`、通配、回环、多播、链路本地）。
- 证书取自证书中心，冻结证书 ID 与 SHA-256 指纹，复核私钥配对、SAN DNS 名（不支持通配符 SAN 与仅 IP 证书）、剩余有效期 ≥ 1 天与服务器 EKU；TLS ≥ 1.2，HBA 限 `hostssl ... scram-sha-256`，客户端须 `sslmode=verify-full`。
- 防火墙使用实例专属 nftables 表 `inet rkpg_<instance>` + systemd 启动前 guard。开启顺序：收紧防火墙 → 停机写配置与 `0600` TLS 文件 → 启动验证 → 放行指定来源；关闭顺序：收紧防火墙 → 停机恢复原配置并删 TLS 副本 → 保持停机。异机可达性由独立工具 `Tools/postgresql-remote-probe.py` 实测。

---

## 4. PostgreSQL 维护：补丁、自动备份与主版本迁移

### 4.1 补丁更新、修复与停机备份恢复

- 支持同主版本跨补丁更新（如 Ubuntu 24.04 `16.2` → `16.15`）及同版本修复（不计作升级）。
- 前置门禁：须关闭远程访问；拒绝外部集群、其他主版本/扩展包、未托管库、非 `plpgsql` 扩展、复制槽、订阅、外部表空间、符号链接及数据树内挂载点；空间预留 ≥ 当前数据 4 倍 + 512 MiB；总备份上限 8 份（达上限拒绝新增，不静默淘汰）。
- **停机物理备份与恢复演练**：持久 systemd mask 停机 → 完整复制数据/WAL/配置并生成逐文件 SHA-256 清单 → 将备份的数据和配置一起复制到独立演练目录，核对配置摘要并执行 `pg_checksums --check` → 显式使用演练目录的主配置、HBA 与 ident，关闭 TCP 和 TLS，查询实例实际使用的文件、数据目录、套接字和监听设置 → 普通表读取及库/角色 OID 与权限核验 → 清理演练实例后再核对原清单摘要及两组文件，成功后标记可恢复。演练不验证远程 TLS，也不授权恢复旧凭据。
- **恢复门禁**：恢复前先为当前数据生成已验证备份，严格校验同实例、同精确包版本、同配置摘要及同账号/凭据引用（备份后改密或账号变更将拒绝恢复，防止复活旧凭据；禁止跨版本降级）。

- **目录切换与接回**：要求待切换目录的父目录位于独立支持目录改名的文件系统。叠加文件系统可能在第一次改名时返回 EXDEV，恢复预检与接回均拒绝 overlayfs。此限制只针对 PostgreSQL 物理恢复。备份演练仍可在叠加层运行。切换前核对本次停机备份和指定恢复点的文件清单，接回时只接受第一次改名前、两次改名之间、第二次改名后的目录组合。未知文件或摘要漂移时保留隔离和原事务。核实新实例后记录清理阶段，只删除仍与原清单一致的旧文件。该检查不提供跨进程的文件系统原子快照，未验证供电中断。

#### 异机逻辑数据转交

`RelaxKonOS.Server postgresql-transfer` 在 Core 启动前独立运行。源端和目标端分别使用本机数据库角色，不依赖平台登录或 Helper，不改动停机物理恢复门禁。适用于两个受信任的 PostgreSQL 18 UTF-8 集群之间转交一个数据库的 `public` 普通表数据。数据库操作员先在目标建好同结构空表，保持两端结构稳定，在可信回环端口上使用独立的 SCRAM 凭据。禁止向不可信实例提供凭据或数据。操作员需有 `pg_control_system()` 的执行权限并拥有各自全部目标表。拒绝超级用户、复制、绕过行策略、建库或建角色权限。

```text
RelaxKonOS.Server postgresql-transfer send    <源> <目标> <批次UUID> <源本地端口> <密钥指纹>
RelaxKonOS.Server postgresql-transfer receive <源> <目标> <批次UUID> <目标本地端口> <密钥指纹>
RelaxKonOS.Server postgresql-transfer verify  <源> <目标> <批次UUID> <目标本地端口> <密钥指纹>
```

两端分别以实际角色在各自连接内运行下列查询。按原样核对并交换两个结果、同一随机批次 UUID 与独立 32 字节高熵密钥的 SHA-256 大写十六进制指纹。两个系统标识必须不同。端点、批次与指纹在文件清单中可见，不应包含机密。密钥通过独立安全渠道交付。只使用受控的二进制重定向，避免命令行、环境变量、文本管道或日志传递密钥和密码。

```sql
SELECT concat_ws('/', system_identifier, d.oid, r.oid, d.datname, r.rolname)
FROM pg_catalog.pg_control_system(), pg_catalog.pg_database d, pg_catalog.pg_roles r
WHERE d.datname = current_database() AND r.rolname = current_user;
```

- stdin 依次输入密钥原始 32 字节、1 字节无符号密码长度、本端密码 UTF-8 字节（1–128，无 NUL）。发送端到此结束，接收和核验时还需紧接完整密文文件。只有发送成功的 stdout 可作为转交文件。仅接受退出 0。退出 64 表示用法错误，66 表示拒绝或执行失败，75 表示提交结果待核对。遇到进程中断、丢失响应或 75，先用原包及目标角色运行 verify，不自动重试 receive。
- verify 对目标库开启只读、可重复读事务，按顺序取得 ACCESS SHARE 锁，核对端点、表清单、列、索引与 COPY 导出的每一行。忽略行顺序，保留重复次数。要求目标角色有读权限，核验不使用写权限。成功仅表示核验快照符合原包，无法归因于某次提交，也无法保证随后没有新写入。66 可能来自认证、连接、权限或内容差异，不能据此认定可以重放。
- 发送端只读可重复读快照，接收端先认证独立域、来源、目标、批次、指纹和零撤销水位，再用本机实际连接核实身份。仅处理 `public` 下 1–64 张持久普通堆表，限定数据库名、角色名与表名为小写 ASCII 字母、数字、下划线且首位非数字。拒绝分区、继承、触发器、行级策略、规则、序列、视图、默认值、生成列、删除列、外键和自定义类型等。支持布尔、整数、浮点、定点、文本、二进制、UUID、日期时间、间隔、JSON 和 JSONB 等内置类型，列使用默认排序规则。只支持普通内置 B-tree 索引。目标端逐表比对列和索引定义，跨系统排序行为仍取决于目标数据库。
- 每表至多 10 万行，结构描述至多 4096 字符，全部 COPY 文本至多 4 MiB，文件至多 12 MiB。目标端在单事务内按序独占锁表，全部为空才允许 COPY，回读逐表比较含重复项的每一行再提交。表名取自本地目录，文件不提供可执行 SQL。已有数据阻止再次导入。清空后的同一目标仍可经操作员重新导入，批次号不充当防重放账本。
- 仅转交所选数据库的上述表数据。其他 schema、账号、口令、服务配置、授权、DDL、平台状态和物理备份不随之迁移。业务表中的敏感字段仍属于数据，发送前需确认目标有权接收。演练方法见 [PostgreSQL 验收](../../Tests/PostgreSql/README.md#portable-logical-transfer)。

#### 整个 PostgreSQL 18 实例的离线加密转交

`postgresql-cluster` 从正常停机的原生数据目录导出完整物理集群，在另一台 Linux x64 机器的全新隔离目录还原。业务库、系统目录、角色、授权、序列、WAL 和库内的凭据摘要都属于敏感数据。仅接受可信来源，目标管理员须有权读取全部内容。严禁直接用导入目录替换在线实例。平台令牌、安装台账、外置配置和外部扩展程序不随集群转移。原 Helper 的同实例恢复限制保持不变。

```text
RelaxKonOS.Server postgresql-cluster export  <源主机摘要> <目标主机摘要> <批次UUID> <控制文件摘要> <工具摘要> <密钥指纹> <本机bin目录> <源PGDATA>
RelaxKonOS.Server postgresql-cluster restore <源主机摘要> <目标主机摘要> <批次UUID> <控制文件摘要> <工具摘要> <密钥指纹> <本机bin目录> <新目录>
```

1. 使用独立的非 root 操作系统账号。要求两台机器的 PostgreSQL 18 工具完全一致，并由操作员独立核对主机、软件包、依赖及扩展，确保编码、排序环境和数据格式匹配。主机摘要取各自 `/etc/machine-id` 去除首尾空白后的 ASCII 字节，工具摘要按顺序拼接同一目录的 `postgres`、`pg_controldata` 和 `pg_checksums` 文件内容后计算。所有摘要及密钥指纹均为大写十六进制 SHA-256。主机摘要仅用于防止误投，主机真实性由可信传输渠道保证。
2. 停止源实例，保持数据目录独占且静止。复查集群身份及检查点，取 `global/pg_control` 全文件摘要，生成新的批次 UUID 和独立 32 字节随机密钥。两端预先核对参数，密钥使用独立受保护的渠道。禁止把密钥放入参数、环境变量或日志。两端均需重定向二进制 stdin 和 stdout，使用规范绝对路径。源目录和目标新目录的父目录均须受本账号控制且为 0700，避免其他进程改动路径。
3. 导出输入为密钥后紧跟 EOF。只有退出 0 的完整 stdout 才可作为加密包。先写入私有临时文件，成功后核对整包摘要再交付。每块明文数据最多 512 KiB，使用业务保险库独立认证。认证范围包括两端、批次、控制文件与工具摘要、帧序号及首帧标识。缺少认证的结束帧或者其后还有数据均拒绝。导出前后复核清单、文件身份、长度、摘要和停机检查，不能替代稳定快照。
4. 恢复端确认批次仍有效、独立复查原始控制文件摘要和密文摘要后，输入密钥紧接完整密文。临时目录中的数据须通过工具摘要、控制文件、正常停机状态、检查点 WAL 段长度以及 `pg_checksums --check`。完成后一次改名发布，全程不覆盖已有路径。退出 64 表示命令或环境不符合要求，66 表示拒绝或执行失败。中断后先检查目标和同级 `.pg-recovery-*` 私有目录。它们可能含敏感数据。此命令没有长期防重放台账或断电原子性保证，同一包可恢复到其他新目录。
5. `data/` 保留物理文件。随目录携带的主配置、自动配置、HBA、ident 及启动参数单独存放在 `source-settings/`。命令不会执行 SQL、启动 PostgreSQL 或登记服务。仅在隔离环境使用新配置复查，禁用 TCP，限制为私有 Unix 套接字和单一操作员的 peer 认证。对照源端复核集群标识、业务数据、对象和授权。恢复的旧角色凭据、成员关系、复制和外部连接等可能已失效或撤销，启用任何业务访问前须停用旧登录、轮换凭据并重新评审授权。切勿直接恢复原访问配置。

PostgreSQL 和 MySQL 物理恢复在解密时按文件累计明文摘要，记录新建文件和目录的本机身份。引擎检查及源配置隔离后、目录改名发布前，重新遍历整个暂存目录，核对成员集合、对象身份、属主、0700 目录和 0600 文件权限、长度和内容。源配置移动后也必须匹配原文件。额外文件、遗漏、链接、同内容替换或内容变化均拒绝发布。这一步需要额外读一遍恢复数据，仍要求独占私有目录，无法代替文件系统快照或断电保护。参见[离线恢复实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-transfer-1025)。

支持启用页校验的标准目录布局，最多 20 万项、128 GiB 原始文件。拒绝额外根文件、链接、嵌套挂载、外置表空间、复制槽内容及恢复信号。页校验和检查点检查不能证明每个对象均可用，仍需隔离启动并执行独立业务查询。实测范围见[双机演练步骤](../../Tests/PostgreSql/README.md#offline-physical-cluster-transfer)。

### 4.2 自动停机恢复点与保留策略

调度器核对系统调度身份，结算时原子比对计划、实例、到期秒、操作、执行方和未附摘要的 Pending 状态。执行方限于 `postgresql.core` 和 `postgresql.offline`。Completed 的清单摘要要求 64 个大写十六进制字符且占 64 字节，Failed 必须为 SQL NULL。调度新时段和删除平台数据共用这条检查，带 NUL 后缀或失败附摘要都保留现场。格式检查不能替代恢复点内容核验。[验收边界](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#backup-settlement-1026)

- 策略绑定实例、当前包版本与配置操作 ID：间隔 1–168 小时、保留 1–6 份自动备份、是否授权停机（默认仅备份已停止实例，授权停机时备份后恢复原运行状态；远程访问开启时跳过）。更新或卸载自动停用策略。
- Core 后台每分钟经只读路径轻量查询到期策略，按“策略 ID + UTC 时段”幂等键提交共享安装队列；不补跑历史错过时段，时钟前跳最多合并一次。
- Linux 系统版启用自动启动后，`relaxkonos-postgresql-backup.timer` 每 5 分钟尝试执行一次 `postgresql-backup-once`。只处理生产 SQLite 和已启用的内置数据库模块。独占已有 `host.lock`，与 Core、证书续期互斥。发现模块变更未完成、独立模块包或安装任务未完成时不派发。执行器不启动 HTTP，使用同一审计库和本地 Helper 套接字。主动暂停离线检查可停止该计时器，撤销持续授权应在数据库管理器关闭策略。系统版卸载前会检查固定控制目录内的授权和待处理事务，保留与清空两种选择都要求先撤销授权、完成事务。
- Core 和停服执行器在实例的下一次实际领取时检查交接。SQLite 的 `db_backup_executors` 按实例保存最近领取的操作号与执行者 `postgresql.core` 或 `postgresql.offline`，与 `db_backup_claims` 的新占位在同一写事务提交。仅查询、重放或重启不转移归属。首次登记仍受全部已有占位约束。执行者变化时通用协调器核对原操作结案、当前到期条件、目标占位和归属回读。核对失败会回滚事务，提交之后若队列写入失败则保留未决占位。Helper 在真正执行前再次验证策略。这里记录的是最近一次领取，不是永久授权。
- `db_backup_claims.DueAtUtc` 保留按秒去重。`db_backup_executors.DueAtUtcTicks` 在同一事务保存队列使用的 UTC tick。结案按原策略 ID 和精确时刻重建请求，核对系统执行主体、队列幂等键、请求指纹、实例及操作号。成功和失败都要求一致。失败结案或摘要写入时再次核对执行者和原始 tick。升级既有执行者表只新增列，缺精确证据的待结案记录保持阻断，须人工核对原操作，不能从秒值猜测时刻。已完成记录保留。
- 策略已推进时，缺少唯一、自动且还原验证通过的同号副本会返回未核实。独立进程在派发后复查也使用退出码 75。见[精确回执验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#postgresql-slot-1109)。
- 每次新领取先在同一 SQLite 写事务中核对本实例的领取历史。已有历史却找不到执行者、执行者指向同策略较早的操作、原始 tick 缺失或与时段不符，均阻止同执行者继续派发和另一执行者接手。即使已结案，缺失时间也不能按首次领取处理。另一实例的未决操作不参与本实例判定。见[双进程验证](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#postgresql-owner-1111)。
- 清空平台前在同一只读快照中核对两张备份表。未启用过时允许两表都不存在。出现单表、孤立执行者、同一实例多个执行者、无效操作号、重复领取、当前操作未归属该实例或不是同策略最新时段时阻止清空。执行者原始 UTC tick 必须存在且与领取秒一致。不同策略之间允许时钟回退。预检不升级表、不补造时间，缺证据需先保留数据核查。见[卸载实测](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#postgresql-purge-1110)。
- 入队先校验请求与资源冲突，再用实际操作 ID 占用 SQLite 的实例、策略、到期时段。缺少入队回执的占位保持待核对，自动调度不会重做。同一实例存在未决占位或已完成记录的清单摘要格式不合法时，SQLite 在写入新占位前拒绝派发，后续时段与替换策略也受限。同一策略不能倒退领取更早的时段。其他实例独立检查。离线执行器遇到调度宿主无法确认的情况返回 database.backup_unverified 和退出码 75。查询时核对上次操作和 Helper 返回的同 ID 自动副本。只有通过恢复演练且带有效清单摘要的成功操作才记为完成。时段已推进或策略已停用时也会核对已有记录。
- **保留淘汰**：新副本校验通过后优先保留本次副本，按时间与稳定 ID 仅淘汰超额已验证自动备份（不淘汰手工或更新/修复前备份）；删除前先将归属写入 root 持久清理清单并从可恢复列表移除，再安全删除目录，中断后由原事务续清。

### 4.3 主版本迁移（Ubuntu 24.04 PG 16 → PGDG PG 18）

```mermaid
flowchart LR
    Pre["前置检查\n(关远程 / 空间>=4x+512MiB / PGDG指纹与CA)"] --> Bak["停机物理备份\n+ 独立演练核验"]
    Bak --> Pkg["私有 APT 索引\n安装冻结 PG 18 包"]
    Pkg --> Upg["pg_upgrade 复制模式\n(--check 后复制, 禁 link/swap)"]
    Upg --> Ver["校验和 / OID / 权限\n/ 索引与统计核验"]
    Ver --> Cut["切换目录 -> 移除旧引擎与配置\n停用旧自动备份 -> 保持停机"]
```

- 持久化 `MajorPackageDispatched`、`MajorUpgraded`、`MajorSwitchDispatched`、`Verified` 检查点；在 `MajorInitializeDispatched` / `MajorUpgradeDispatched` 等未知原生阶段中断时保持隔离并返回 `database.migration_uncertain`，不盲目重跑；新版开始服务后不提供数据格式降级或自动回退。

---

## 5. MySQL 8.4 LTS 能力与引擎差异

- **MySQL 8.4 LTS（Ubuntu 24.04 x64 / systemd 单实例）**：
  - 使用 Oracle 官方 Noble 签名源 3 个核心包（`mysql-community-server-core`、`mysql-community-client-core`、`mysql-community-client-plugins`）+ Ubuntu 签名依赖，无发行版默认实例；专用 systemd 单元与实例派生低权限账户，默认仅私有 Unix socket，关闭 TCP、X Plugin 与 `--secure-file-priv=NULL`；`root@localhost` 绑定 `auth_socket`。
  - 初始化失败时，Helper 仅在命令明确返回 1、前后服务账号和原空目录身份一致时写入 `InitializeRetryable`，状态显示 `database.mysql_initialize_retry`。管理员检查目录访问和主机安全策略后，使用原操作号显式恢复。Helper 核对安装修订、软件包、外部实例、账号和组、目录属主和权限、设备号、inode 和创建时间。拒绝替换目录、链接或非空目录，不重建账号，不清空已有文件。
  - 已派发但结果未知时保留 `InitializeDispatched`，返回 `database.mysql_initialize_uncertain`，桌面禁用重试。包括进程丢失、超时、无法证明目录身份或命令失败后存在部分数据。管理员需要单独核查，产品不会更改宿主 AppArmor 策略。
  - 支持建库、单库单账号（只读/读写两档，库名/用户名限小写字母与数字）、改密验证、`--init-file` 私有网络命名空间管理员恢复、单精确 IPv4 TLS 远程访问（独立 `user@<IPv4>`、`REQUIRE SSL`、`VERIFY_IDENTITY`、重启后入站默认拒绝并标未验证）、慢停机物理备份/演练（含 `CHECK TABLE`）、同版本补丁更新（`8.4.11` → `8.4.13`）、修复及保留/删除数据卸载。

| 维度 | PostgreSQL | MySQL 8.4 LTS |
| --- | --- | --- |
| 账号与授权 | 集群级角色 + `pg_hba.conf`；每库 `rk_owner_<db>` + `app` schema；只读/读写/迁移三档 | `(user, host)` 二元组；单账号单库；只读/读写两档；远程访问建独立 `user@IPv4` |
| 管理员恢复 | 单用户模式修复固定 `postgres`（OID 10）并清密 | 私有网络命名空间 + `--init-file` 修复 `root@localhost` 的 `auth_socket` |
| 远程访问 | IPv4/IPv6，最多 16 CIDR；关闭后停机 | 仅单精确 IPv4；开关均重启，systemd 重启后入站拒绝并标未验证 |
| 平台与高级能力 | Ubuntu 24.04/26.04、Debian 13；自动备份、PG 16→18 主版本迁移、同主版本双实例 | 仅 Ubuntu 24.04 单实例；不含自动备份、主版本迁移与多实例 |

### MySQL 8.4 整库离线加密转交

恢复还使用与 PostgreSQL 共用的[暂存目录发布前核验](#整个-postgresql-18-实例的离线加密转交)。[第 1025 轮](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#database-transfer-1025)使用匹配的 MySQL 8.4.13 与 `innochecksum` 完成独立容器间的整库恢复、旧登录锁定及两次启动核验。

独立 Core 命令只处理已停机的可信 Linux x64 实例。它不依赖安装台账、Helper 或平台账号，不更改数据库服务注册，也不替换本机数据目录。MySQL 与 PostgreSQL 使用不同的认证域，不能互换归档。实测为 Ubuntu 26.04 的 MySQL 8.4.13 发行包，受管安装支持范围仍按上表。

```text
RelaxKonOS.Server mysql-cluster inspect <工具摘要> <工具前缀> <数据目录>
RelaxKonOS.Server mysql-cluster export  <源主机摘要> <目标主机摘要> <批次UUID> <清单摘要> <工具摘要> <密钥指纹> <工具前缀> <数据目录>
RelaxKonOS.Server mysql-cluster restore <源主机摘要> <目标主机摘要> <批次UUID> <清单摘要> <工具摘要> <密钥指纹> <工具前缀> <新目录>
```

- 两端须使用相同可信构建，分别验证软件包、运行库、插件与数据格式。工具前缀例如 `/usr`，工具摘要为依次拼接 `sbin/mysqld`、`bin/innochecksum` 内容后的 SHA-256。主机摘要取去除首尾空白的 `/etc/machine-id` 的 ASCII 内容。密钥指纹取独立 32 字节随机密钥的摘要。全部使用大写十六进制 SHA-256，批次使用新的非空 UUID。两端通过可信渠道独立核对身份及参数。
- 使用非 root 账号和规范绝对路径，源目录及新目录的父目录须私有且权限为 0700。先核实所有表空间都在本目录内、没有外部组件、复制或未处理的授权变动。设置 `innodb_fast_shutdown=0` 完成慢停机，核对进程退出，阻止服务自动重启。整个导出期间保持独占、静止。命令对 `ibdata1` 请求 Linux 打开文件描述锁并运行 `innochecksum`，无法单凭这两项证明上次关机正常。
- 重定向 stdout 运行 inspect。按区分大小写的名称顺序计算目录、文件名、长度与逐文件摘要的清单摘要，再复核文件和页校验。成功仅输出一行清单摘要。确认该清单仍符合预期后运行 export。标准输入为密钥原始字节和 EOF，标准输出为密文。只在成功退出后交付完整密文并核对整包摘要。独立交付密钥，禁止将密钥或登录凭据写入日志、命令行及环境变量。
- restore 的标准输入为密钥紧接完整密文，标准输出也须重定向。认证、清单、布局、引擎版本及页校验通过后，才将私有暂存目录整体改名为指定新目录。目标已存在时拒绝覆盖。退出 64 为用法或环境不符，66 为拒绝或操作失败。中断后保护并核对目标及同级 `.mysql-recovery-*` 目录。没有长期防重放台账，同一包可用于其他新目录。不要据此恢复旧权限。
- 支持 16 KiB 页、标准 InnoDB 文件、独立表文件、两个默认 undo 文件及本地 redo 的限定布局。业务库和表文件名仅接受 ASCII 字母、数字和下划线。拒绝链接、嵌套挂载、二进制日志及不支持的文件布局。共享传输上限为 20 万项、原始数据 128 GiB，单块最多 512 KiB。页校验不等于完整业务验证。
- 数据在 `data/`。原 UUID、持久设置及标准 TLS、RSA 文件在 `source-settings/`，启动时不得直接沿用。数据库内部仍包含账号、凭据摘要和授权，整份备份及还原目录均需保护。只在隔离环境以全新配置启动，禁用 TCP、X Plugin、复制自启动、事件调度及外部文件访问，仅限私有套接字。使用独立授权的管理员身份轮换凭据、停用旧登录并审查权限，检查表、外键、视图、授权和新实例标识，重启后再次核对。生产命令不执行 SQL 或自动启动服务。自动接管及在线恢复尚未实现。

---

## 6. 当前待补齐缺口

- **实机范围**：Linux 系统版/个人版与 Windows 系统版的双引擎（PostgreSQL / MySQL）原生观察、按用户授权 TLS 表清单、独立观察 ModuleHost 包换代、保留与清空重装以及桌面/Android/实体平板交接的逐轮实测见[无状态验收记录](../platform/RelaxKonOS.StatelessApplications.Acceptance.md)。[Linux 系统版受管 PostgreSQL](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#postgresql-maintenance-398)已验证双集群维护资格、控制端交接、离线备份和单集群恢复。起点预置发行版软件包记录，集群均由正式接口初始化。[Linux 系统版受管 MySQL 8.4.13](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#mysql-maintenance-399)在 WSL 2 内从空白 Ubuntu 副本安装并初始化，已验证控制权交接、错误目标拒绝、冷备恢复、保留数据与凭据重装和确认清空。[初始化中断与恢复](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#mysql-initialize-400)在 WSL 2 内验证原目录恢复和启动续跑。另一 Ubuntu 宿主的 AppArmor 拒绝 mysqld 读取消息文件与实例目录，已实测拒绝后的保护和进程中断，初始化未通过。台账丢失后的归属恢复、Windows 个人版联调和物理断电仍待验。
- **平台与模式扩展**：Windows x64 原生支持、Linux Docker 容器部署模式、ARM64 及更多发行版（含 Ubuntu 26.04 / Debian 13 补丁与远程访问、MySQL 多发行版适配）均待实施；其他引擎（MariaDB、Redis/Valkey、SQLite、SQL Server、MongoDB）未实现。
- **备份与凭据体系**：已提供 PostgreSQL 18 限定普通表的异机加密逻辑转交。Linux x64 同工具版本已接入 PostgreSQL 18 与 MySQL 8.4 完整物理实例的停机加密转交和隔离还原。受管实例自动接回、在线 `pg_basebackup`/PITR、加密凭据引用自动轮换/清理以及 Helper 异常强杀后 `/run` 临时 passfile 崩溃清扫待补齐。
- **运维自动化**：证书续期/吊销自动同步、外部探测 CLI 结果回传、多实例共享包维护与第二实例自动备份/远程访问、单个逻辑库/账号删除等尚未实现。
