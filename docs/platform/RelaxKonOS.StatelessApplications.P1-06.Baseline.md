# P1-06 卸载预览规则基线

## 证据边界

源码基线 ec484db89。Windows E0 运行 deployment/launcher/Build-Launchers.ps1 -Check 核对两个生成文件与各自 src 清单一致。ServerCenter.Tests --uninstall-preview-only 读取源码树脚本，复核 SHA-256 和选择矩阵。没有调用任何部署操作。尚无四模式已发布包、实际安装引擎和 P0 主机回执比对，不能从构建版本号推断现场匹配。

脚本选择顺序来自 deployment/launcher/src 下 linux/engine.inc.sh 与 windows/engine.inc.ps1。优先选部署包中可用的引擎，再按模式查已安装引擎。远端只上传 launcher 时不能因客户端有 bootstrap 而认定主机使用此副本。仅当选中的 launcher 与引擎字节都匹配且引擎来源明确时使用受检规则。匹配不代表签名、所有权或执行授权。

| 文件，相对 deployment | SHA-256 |
| --- | --- |
| launcher/relaxkonos-deploy.sh | 943938DB1F36E02314CAE8EA6DDDFE29C11FA0A9CCE6B3E34AD5D915C90214F0 |
| launcher/RelaxKonOS-Deploy.ps1 | FFF02DC46EF6A5A90ED992631804CA1DA2EEC420B2B394B9954449C15272377F |
| bootstrap/uninstall-relaxkonos.sh | 98620A0F5B8C140116F64E5B9F98D58578573A190BE6EF2FB702538192B9D065 |
| user/relaxkon，仓库 LF | 3EE6FF95C4F9C70A8ACBB333285EF6F4424924C9B66D885EB754A6221C3A06EC |
| bootstrap/Uninstall-RelaxKonOS.ps1，LF | 94E23649EF5DDA8A68CF42E3CBB7EC17303E3510573647A3B365BB9F86031A60 |
| 同一 PowerShell 源码，Windows 工作区 CRLF | A3F8DD364365D533A048FC834685DCE02016A8895359B56B98C3F602BFFF0E33 |

Windows 检出的 user/relaxkon 为 CRLF，摘要 37E50D6B45807976FA64580CAE21F892DC982A2B898D3C79A6FCBDCD626B2789。离线测试只在取仓库 LF 样本时转换，现场不转换，CRLF 的 Bash 脚本不作为已知引擎。

## 四模式脱敏预期样本

| 模式 | 已安装引擎及前提 | 正常分支与前序风险 |
| --- | --- | --- |
| LinuxSystem | R/current/deployment/bootstrap/uninstall-relaxkonos.sh，定位器和安装 ID 已核对 | R01 删除 D 命中主库、备份、MySQL。FRP 在 D 外仍可能被显式清理。R02 改址需另查原固定根，近似前缀不命中 |
| LinuxUser | 用户 D/server/current/user/relaxkon，非 root 用户的四根及状态、清单 | R03 先检查范围。停止失败也可能移除 D/server 与 D/bin。删除时另移除配置、状态、缓存根，保留时改写安装状态。没有组件步骤 |
| WindowsSystem | R/deployment/bootstrap/Uninstall-RelaxKonOS.ps1，系统记录 | R03 正常链接只解除，外来链接在移除服务后可能拒绝。R04 空选删除隐式全选，第四项残留可能在前面三项生效后阻断删根 |
| WindowsUser | 同名个人安装引擎，当前未提升身份及个人记录 | R04 个人进程可能先停，SMB 跳过，其他已选组件仍处理。另有个人启动项和 Helper 依赖。R05 身份冲突或无法核验不以历史替代现场 |

R05 适用于四模式。连接缺失、信任变化、安装冲突、服务停止与传输失效分开处理。以上为静态推导。现场样本须分别记录引擎来源、实际摘要、根别名、权限范围、未覆盖项及与既有回执的差异。

## 选择校验

RemoteSsh 保留最近一次联动的来源，冻结保留策略和四个选项，等待探测期间发生变更则停止提交。LinuxUser 发送空列表。LocalWindows 不提供组件列表。保留数据允许单独选项，显式部分选择配合删除会被拒绝。Linux 按大小写精确匹配，非空时先检查确认。Windows 先检查格式、删除组合和动作，再检查组件确认。引擎按 smb、nginx、frp、mihomo 顺序处理。四模式各 32 个直接输入及界面联动测试属于离线计算，不替代真实 launcher 参数解析。
