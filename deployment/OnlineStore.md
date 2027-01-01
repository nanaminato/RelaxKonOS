# RelaxKonOS 官方应用与模块商店

## 用户入口

- **客户端应用**　打开应用安装器，列表合并预配置的 HTTPS 目录和随附应用。搜索应用名或 ID，查看已安装版本与可用版本。下载后确认权限、安装或更新。相同版本可以修复，不提供降级。源不可用时仍可使用随附应用。
- **服务端模块**　用有模块管理权限的账号进入组件中心的服务端模块商店。进入时读取服务器已经验证的目录，手动刷新可请求新目录。可安装的版本优先显示，选中已安装模块的新版本时显示版本变化。确认安装计划后才执行更新。缺少依赖、目标架构不符、宿主版本不兼容或已撤销的版本不能直接安装。

## 部署

桌面分发使用 OfficialApps/catalog-source.json 指定可信 HTTPS 应用目录。也可以按 [系统发布指南](AI_RELEASE.md) 传入 -OfficialDesktopCatalogUri。没有配置时使用随附应用。

服务端默认不信任新来源。由管理员独立核对签名公钥、模块授权范围和来源地址，再合并构建端生成的 appsettings.host.fragment.json 到服务内容根的 appsettings.host.json。重启后通过组件中心核对来源、序列及更新时间。具体信任规则见 [模块包格式](../docs/architecture/RelaxKonOS.ServerModulePackage.Format.md)。配置的自动刷新只获取签名目录，不自动安装或启用代码。

部署示例和配置文件导出命令在 RelaxKonServer 仓库的 deployment/ExtensionStore.md。
