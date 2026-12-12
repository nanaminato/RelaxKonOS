# Android 界面与流程复审要求

当前登录、首页和应用目录采用 [应用桌面与最近服务器登录](../design/ApplicationDesktop.md)。旧界面的逐页进度、历史执行日志与验收计数已清理，不能用于证明当前界面通过验收；既有行为回归测试保留，历史变更由 Git 保存。

## 复审方法

以当前生产入口重新建立清单，逐项检查主要任务、正常和错误路径、子页与对话框，再进行设备视觉与真实业务验收。源码检查、编译、隔离模型测试和模拟器测试分别记录覆盖范围，不能互相替代。

- 登录：最近服务器、无记录、直连、SSH 配置与受管安装；保存凭据、手动覆盖、取消认证、失效密钥、证书和主机密钥确认；失败后保持目标并可重试。
- 导航：首页、文件、应用、我的；应用能力门控、终端入口、详情返回、切换服务器、退出清空会话和导航。
- 布局：手机、平板、横屏、分屏、大字体、键盘、长地址及长应用名称；中文、英文、日文、浅深色、高对比度与 TalkBack。
- 领域操作：草稿离页保护、确认实例归属与一次消费、刷新及后台撤销旧确认、旧回调和迟到响应隔离、未知结果只读核实及禁止自动重放。
- 状态：未查询、加载、失败、过期、空集合与真实成功分别展示；不把连接成功当作所有服务健康，不把定义备份当作业务数据备份。

真实宿主副作用与设备矩阵按照 [验证要求](Verification.md) 执行。Git 不属于 Android 支持范围，其余功能边界见 [移动端功能精简](../design/MobileSimplification.md)。

## 首页指标刷新

`HomeViewModelTest` 的 4 项单元测试和 `HomeFeedbackFlowTest` 的 6 项模拟器测试通过。延迟刷新场景在 emulator-5580 的 360 × 640 dp 测试区域、英文浅色、1.6 倍字体下检查提示换行、旧值可见、刷新禁用与重复请求拦截。响应返回后提示消失，CPU 从 12.5% 更新到 50%。截图为 `home-refreshing-large-font.png`。测试使用模拟网关，未验证真实服务器或 TalkBack 朗读。

## 首页登录隔离

`RecentOperationJournalTest`、`UploadCoordinatorTest`、`HomeViewModelTest` 和 `ManageViewModelTest` 共 29 项单元测试通过。覆盖记录容量、退出清理、旧订阅清空、拒绝迟到写入、续传完成状态归属和指标归属。emulator-5580 的 `HomeFeedbackFlowTest` 和 `ProcessFeedbackFlowTest` 共 14 项通过。首页以英文浅色、360 × 640 dp、1.6 倍字体测试同账号重新登录，验证旧目标消失、新目标可见。使用模拟网关和测试记录，未执行真实跨服务器文件传输或终止进程。

## 续传上传的登录隔离

`UploadCoordinatorTest` 的 19 项单元测试覆盖同账号重新登录、旧取消动作、会话监听器执行前收到迟到分块回执，以及显式放弃和中断保留的区别。emulator-5580 上 `FilesNavigationTest`、`HomeFeedbackFlowTest`、`ProcessFeedbackFlowTest` 共 17 项通过。进度卡用模拟状态验证更换登录后旧文件名与取消按钮消失，新任务可取消。未覆盖系统通知栏实测或真实跨服务器上传。

## 上传通知与进度卡

emulator-5580 上 `UploadNotificationTest` 和 `FilesNavigationTest` 共 7 项通过。检查 Android 通知对象的通用标题、正文、进度字段和取消动作，覆盖请求码碰撞、准备、总量未知、核对与提交。Compose 进度卡验证 25% 在核对与提交阶段消失，总量未知时显示已传字节。`UploadCoordinatorTest` 另验证过期任务标识无法取消当前传输。模拟器未授予通知权限，未验证系统通知栏渲染。

## 文件进度卡

emulator-5580 的 `FilesNavigationTest` 和 `UploadNotificationTest` 共 10 项通过。英文浅色、320 dp 宽、1.8 倍字体下检查长路径、收起后仍显示进度、单次停止、重新展开及失败后两个操作的目标。截图 `batch-expanded.png`、`batch-collapsed.png`、`upload-actions.png`。无续传记录时另验关闭入口和提示。使用模拟状态，未发送文件写入请求。

## 外观设置

在 emulator-5580 上运行 `SettingsGroupsTest`，4 项通过。外观页在 320 × 360 dp、1.6 倍字体下验证配色标题首屏可见，配色、语言、终端类型依次包含 3、4、2 个单选操作，每组恰有一项选中。高对比度开关独立于单选组，滚动可达语言说明和末项。

在 emulator-5580（API 36）运行 `AppearanceLanguageTest` 通过。测试在真实 `MainActivity` 中以紧凑布局挂载“我的”，仅首次进入时选择该导航项。依次切换简体中文、日语、英语，验证 Activity 重建、外观页路由保留、语言分组标题、单选项与持久化语言一致，最后返回“我的”。测试结束后核对应用偏好和系统应用语言均恢复，模拟器原设置为跟随系统。未接入远程会话，未验证登录保留、API 33 以下设备或 TalkBack 朗读。
