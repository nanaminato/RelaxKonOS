# 待办与当前验收缺口

本文汇总跨领域未完成的功能待办与实机验收缺口。各领域详细规范见 [文档索引](docs/README.md)。

## 桌面与客户端

- 桌面交互待办：支持将文件与文件夹拖拽到桌面。
- 物理 Windows ARM64 原生桌面、预装与 WebView2 验收；物理 Linux ARM64 桌面启动与预装验收。
- Android 各领域原生观察契约与实机验证，见 [Android 文档](Client/RelaxKonOS.Client.Android/docs/README.md)。

## 服务端模块与外置分发

- 跨客户端模块生命周期：桌面与 Android 真机安装、跨版本更新、禁用重启后卸载验收，以及 Core 与不相关模块连续可用性核对。
- 物理 ARM64 上的独立 ModuleHost 运行版本、健康检查与业务请求验收；正式签名目录来源发布与客户端下载验收。

## 无状态化与卸载解耦

- 详见 [内置应用无状态化与独立运行规范 §6](docs/platform/RelaxKonOS.StatelessApplications.Design.md#6-当前待补齐缺口)：
  - 补验 SMB 原生权限、移除与 Windows 发布，扩展 Nginx 限定域名以外的原生写入，补验 TLS 和补偿、Squid 断电恢复、FRPC Windows 独立服务、非回环发布和 Helper 断电恢复、Windows 续期及订阅调度、其余持续任务跨停服验证、订阅与部署定义的原生文件选择和跨端互导、其他业务状态恢复界面及端点。
  - 四种安装模式的保留与清空重装、LinuxUser 的 Guardian 跨停服和书签跨清空恢复已通过。Linux 系统版 FRP 已验显式选择、保留配置和中断重试，Guardian 已验保留运行与两种重装交接。其余独立执行器交接、组件中断恢复及整机重启待验，见[逐项记录](docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md)。
  - Docker 受审发布、项目四种动作、独立容器七种变更、工作区控制权切换和 Firewall 原生读取已在 Ubuntu 系统版实测。补齐 Firewall 条件执行与失联恢复、Docker / Tailscale 等其余领域旧写路由下线与跨端同步。

## 平台与应用专项

- **任务编排**：生产身份验证、逐步授权与 Executor 执行器接入（见 [任务编排设计](docs/platform/RelaxKonOS.TaskOrchestration.Design.md)）。
- **数据库管理**：Windows x64 原生支持、Linux Docker 容器模式、真机全链路与物理断电验收、可移植加密备份（见 [数据库引擎管理规范 §6](docs/applications/RelaxKonOS.DatabaseManager.Design.md#6-当前待补齐缺口)）。
- **代理与运行时**：平台跳过测试项与 Windows 真实服务/TUN 端到端验收（见 [跳过测试登记](docs/testing/RelaxKonOS.ProxyManager.SkippedTests.md)）。
