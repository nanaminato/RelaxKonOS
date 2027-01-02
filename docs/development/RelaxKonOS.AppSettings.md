# RelaxKonOS 应用私有配置存储

应用配置接口逐次检查工作区会话和令牌角色。观察端可读取授权范围内的配置，保存与删除需要当前控制权。退出后会话失去读取权限。控制权不能替代归属、修订和文档校验。

请求固定初始登录身份，成功返回前再次授权，响应禁止缓存。私有文档在内存锁内变更前或 SQLite 写入后提交前复核控制权。撤权返回 403，已完成的提交不会因响应阶段的撤权被撤销。清空资源管理器配置时，服务端在同一 SQLite 事务删除该用户的应用私有文档并重置已有的工作区视图。注册表先等待旧刷盘结束，提交后才更新缓存和发送修订通知。内存模式在两个仓储锁内完成同一操作。详见[验收 1059](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#explorer-1059)。

Explorer 的工作空间 `view` 使用注册表受管根。未保存时 GET 返回默认文档、修订 0 和 ETag `"0"`，协议及 SDK 的 UpdatedAt 可空。首次保存使用 `If-Match: "0"`，后续保存使用实际读取的修订。注册表编辑和 Explorer 编辑共用该修订。损坏的受管文档返回 409，调用方不能将错误当成缺失。

`AppSettings` 是 RelaxKonOS 为内置应用和 `.roapp` 外置应用提供的服务端配置存储。它保存应用自己的、小型、版本化 JSON 文档；不替代 Workspace 系统偏好、可查询的业务实体或机密存储。

## 1. 何时使用

新应用默认应使用 AppSettings 保存跨登录、跨服务端重启的应用偏好，例如刷新频率、视图模式或编辑器选项。

- 系统桌面偏好（主题、壁纸、默认程序）继续使用 `WorkspacePreferencesDto`；它们影响 Shell，需要强类型校验与即时同步。
- 书签、历史、待办、文档等需要逐项查询、排序、删除的业务数据使用独立领域表/API。
- 密码、访问令牌、私钥不得写入 AppSettings；应使用专门的机密存储。
- 临时状态和未保存文件内容不应持久化。

内置应用可直接注入客户端的 `IAppSettingsClient`；不需要经过 SDK。外置应用只能通过 `IExternalAppContext.SettingsStore` 调用，宿主自动绑定其 manifest `AppId`，不会向包暴露 RelaxKonOS 登录令牌。

## 2. 隔离与范围

每份文档由 `(UserId, Scope, ScopeId, AppId, Key)` 唯一确定：

| Scope | ScopeId | 适用场景 |
| --- | --- | --- |
| `user` | 当前用户 | 所有 Workspace/设备共享的偏好 |
| `workspace` | 当前 Workspace | 默认范围；同 Workspace 的设备共享 |
| `device` | 当前设备 | 仅此客户端设备的 UI 或硬件偏好 |

服务端从 JWT 中取 UserId、WorkspaceId 与 DeviceId，客户端不能自行指定 ScopeId。AppId 必须匹配 `^[a-z0-9][a-z0-9.-]{2,127}$`；Key 必须匹配 `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`。每个 JSON 文档最大 64 KiB。

## 3. REST 契约

```
GET /api/v1.0/app-settings/{appId}/{scope}/{key}
PUT /api/v1.0/app-settings/{appId}/{scope}/{key}
DELETE /api/v1.0/app-settings/{appId}
```

`GET` 未找到返回 `404`，成功返回：

```json
{
  "scope": "workspace",
  "key": "default",
  "value": { "refreshIntervalMilliseconds": 1000 },
  "schemaVersion": 1,
  "revision": 3,
  "updatedAt": "2026-08-10T12:00:00+00:00"
}
```

`PUT` 请求体为 `{ "value": <任意 JSON>, "schemaVersion": 1 }`，并可带 `If-Match: "3"`。服务端使用 revision 乐观并发控制；若值已被另一客户端改动，返回 `409`。传 `If-Match: "0"` 可实现“仅在不存在时创建”；不传该头为无条件覆盖。

## 4. SDK 用法

外置应用从激活上下文取得存储能力：

```csharp
var current = await context.SettingsStore.GetAsync();
using var json = JsonDocument.Parse("{\"refreshIntervalMilliseconds\":2000}");
var saved = await context.SettingsStore.SetAsync(
    json.RootElement.Clone(), schemaVersion: 1,
    expectedRevision: current?.Revision);
```

默认 scope 与 key 分别是 `workspace` 和 `default`。应用升级其 JSON 格式时增加 `schemaVersion`，直接采用当前版本并更新所有调用者，不保留兼容解析；普通应用文档由服务端保存 JSON 与版本。

## 5. 服务端持久化

SQLite 的 `app_settings` 表使用上述五个隔离字段作为复合主键，另存 `ValueJson`、`SchemaVersion`、`Revision` 与 `UpdatedAt`。`Revision` 是 EF Core concurrency token。当前项目仍采用 `EnsureCreated`，所以启动逻辑额外执行 `CREATE TABLE IF NOT EXISTS`，保证已有部署会补齐新表。

外置应用的 SDK capability 是宿主 API 的隔离边界。当前 `.roapp` 仍在客户端进程内加载；若要抵抗恶意原生/托管代码，必须另外引入进程隔离，不能把它视为代码沙箱。

### Workspace 设置契约

Workspace preferences GET 返回 `revision`，PUT 必须携带读取时的 `revision`；缺失为 428、冲突为 409，不接受无版本覆盖。服务端 `Settings/WorkspaceSettingsService` 使用注册表 CompareExchange，客户端统一使用 `Services/WorkspaceSettings/IWorkspaceSettingsService`。

偏好仍存 `Workspace\Desktop`，缓存接收不等同 SQLite 落盘。AppSettings 只负责应用私有数据；宿主真实配置与其操作恢复材料不放入 AppSettings 或 Workspace 偏好。设计与验收边界见 [Settings.Design](../desktop/RelaxKonOS.Settings.Design.md)。


内置 `relaxkonos.explorer/workspace/view` 当前使用 schemaVersion=3，完整字段为 `SortField`、`SortDescending`、`ShowHiddenFiles`、`IsCompactView`、`ViewMode`、`FileListCacheEnabled`。该文档由注册表 `Workspace\Explorer` 的 `(Default)` 值统一读写，PUT 必须包含 If-Match，字段类型、枚举范围和当前 schema 由服务端校验。注册表单字段编辑与应用设置 API 共享 revision；其他应用私有文档仍按上面的通用契约存储。

桌面 AppSettingsClient 对读取、保存和清空请求绑定登录会话、服务地址、用户、设备及工作区。在取得令牌、刷新重试和交付响应时复核，切换后丢弃旧响应，包括表示文档不存在的 404。观察端可读，保存和清空需要当前控制权。使用 WindowPreviews.Tests 的 `--app-settings-session-only` 验证请求和条件写入。
