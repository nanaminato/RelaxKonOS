# 跨宿主转交书签和订阅定义

源和目标使用各自的 `BusinessRecovery:HostId`、主体绑定与长期密钥。管理员先按[书签恢复配置](../applications/RelaxKonOS.Browser.md#独立书签恢复)在两台机器上分别核对账号、主体和密钥文件权限。宿主 UUID 必须不同。目标账号和主体由接收方明确指定，名称相同不构成授权。两端使用独立的长期密钥。不要复制源数据库、账号绑定或长期密钥到目标机。

该离线命令只接受 `bookmarks` 和 `subscription` 两种类型。每次转交只处理一个文件。源书签中可能包含敏感网址，请先审阅。订阅定义不携带来源路径、查询参数或下载内容。Guardian 任务、容器关联、证书、账号凭据和有撤销水位的状态不适用。系统版的独立证书命令见[证书离线转交](../applications/RelaxKonOS.CertificateManager.md#系统版离线转交)。

## 操作步骤

1. 源用户在客户端导出正常的加密备份。管理员从两端可信配置核对源宿主、源主体、目标宿主和目标主体四个 UUID。单独准备本次专用的 32 字节随机转交密钥。用受控的密钥交付渠道提供给接收方，和中间文件分开传递。核对接收方及转交密钥的 SHA-256 指纹。
2. 在源主机运行 `send`。输入密钥是源用户的恢复密钥，输出密钥是转交密钥。仅将生成的中间文件交给接收方。中间文件不能直接导入应用。
3. 在目标主机运行 `receive`，四个 UUID 保持原顺序。输入密钥是转交密钥，输出密钥是目标用户的恢复密钥。用目标端独立保管的指纹核对输出密钥。接收方不需要源用户的恢复密钥。
4. 目标用户登录客户端，通过原恢复入口选择目标文件。书签按 URL 合并，原有标题保留。订阅须重新提供同一 HTTPS 来源的 URL 并确认，恢复后保持停用。核对导入结果，按保管策略清理转交密钥与中间文件。一次性使用由管理员管理，命令没有服务端销毁或防重放台账。

## 标准流契约

```text
RelaxKonOS.Server business-transfer send|receive bookmarks|subscription SOURCE_HOST SOURCE_SUBJECT TARGET_HOST TARGET_SUBJECT OUTPUT_KEY_SHA256
```

程序不启动 HTTP 服务，不读取数据库，不生成丢失的恢复密钥。UUID 用带连字符的 D 格式。最后一项是输出密钥的 SHA-256 大写十六进制指纹。两端均通过二进制标准输入依次提供 32 字节输入密钥、32 字节输出密钥和加密文件内容，中间无分隔符。标准输出仅包含转交密文或目标端备份。不要通过命令行、环境变量、日志或文本管道传递密钥。Windows 使用 `RelaxKonOS.Server.exe`。

以下 Python 示例在各端分别使用，变量指向管理员核实的绝对路径。运行目录与密钥目录必须仅授权给操作账号，Linux 使用 0700 目录和 0600 文件，Windows 使用受限 ACL。指纹应从受信记录取值。示例拒绝覆盖已有输出。

```python
from pathlib import Path
import os
import subprocess

def transfer(server, action, kind, identities, fingerprint, key_in, key_out, backup, output):
    first = Path(key_in).read_bytes()
    second = Path(key_out).read_bytes()
    if len(first) != 32 or len(second) != 32:
        raise ValueError("Expected two 32-byte keys")
    result = subprocess.run(
        [server, "business-transfer", action, kind, *identities, fingerprint],
        input=first + second + Path(backup).read_bytes(),
        stdout=subprocess.PIPE, check=True, timeout=30)
    if not result.stdout:
        raise ValueError("No encrypted result")
    with open(output, "xb", opener=lambda path, flags: os.open(path, flags, 0o600)) as dest:
        dest.write(result.stdout)
```

退出码 0 表示本次转换成功，64 表示参数或重定向错误，66 表示拒绝转换或读写失败。非零退出时丢弃输出。书签备份最多 4 MiB、10,000 条，订阅备份最多 16 KiB。中间文件为认证域预留额外 256 字节。每步都认证完整清单与源载荷，检查类型和内容，再用新随机数加密。转交域绑定源宿主和主体，中间清单绑定目标宿主和主体。普通恢复端点只接受目标绑定下的原生应用备份。

## 书签转交验收

[241 版跨机记录](RelaxKonOS.StatelessApplications.Acceptance.md#241-版-ubuntu-个人版向-windows-系统版转交书签)使用两端独立安装和合成数据。测试协调进程先生成目标宿主和主体的 UUID 及随机 32 字节转交密钥。Linux 个人版验收脚本用 `--send-bookmarks`，在 PAM 登录后的专用输入提示下读取一行 JSON，字段为 `destination`、`recipient`、`key`，最后一项为 Base64。协调进程从 `Encrypted bookmark fixture ` 行取出 JSON，校验两个目标 ID，补入同一测试用 `key` 字段后通过私有标准输入交给 Windows 接收测试。不要记录输入行，生产转交时密钥与中间文件分开传递。

Windows 接收测试要求全新的系统版身份库、默认 LocalService 账号和无自定义环境的服务。它生成独立目标密钥，为临时账号 SID 绑定恢复配置，重启 Core，执行正式接收命令和恢复请求，再撤销绑定、重启并检查健康。测试退出时清除目标密钥和账号，随后直接清空一次性安装。两端的长期密钥均留在各自主机。

## 跨机订阅转交验收

以下步骤只适用于一次性隔离测试系统及合成订阅。协调进程不得打印输入包、密钥、授权头、备份或中间文件。生产交付仍须将密钥与密文分开。

1. 为 Windows 与 Ubuntu 分别生成不同的目标宿主与主体 UUID，并为两次转交分别生成独立的 32 字节随机密钥。使用 Server 测试程序 `--send-subscription WINDOWS_HOST WINDOWS_SUBJECT` 生成合成订阅，标准输入是一行首次转交密钥的 Base64。收集输出 JSON，追加 `key` 和 `forward`。前者是首次转交密钥，后者是含 Ubuntu 的 `destination`、`recipient` 和第二次转交 `key` 的对象。
2. 在全新默认 Windows 系统版中，使用已核实的安装 ID 执行 [Windows 验收入口](../../Tests/Deployment/WindowsSmbServiceAcceptance.ps1) 的 `-ReceiveSubscriptionTransfer -ConfirmMachineChanges`。通过私有标准输入提供一行上述 JSON。[Windows 脚本](../../Tests/Deployment/WindowsBusinessTransfer.ps1)核对 SID、恢复停用订阅、从已安装的 Core 重新导出，再用已安装的命令发送。只通过重定向的标准输出收集 `Forwarded subscription ` 后的 JSON，校验四个 UUID 和命令退出码。核对移除回执、恢复密钥与测试账号清理后，按原安装 ID 清空测试安装。
3. 在转交 JSON 增加 `androidRestore` 布尔值 true。将不含密钥的文件放入 SSH 操作员专用目录。按 [Linux 隔离启动脚本](../../Tests/Server/run-squid-systemd-linux.sh) 传入 `nspawn`、发布包的 `payload/linux`、`transfer`、该 JSON 路径和空的 `/var/tmp/rk-nginx-clients.XXXXXXXX` 客户端目录。目录须由 SSH 操作员持有且权限为 0700。看到 `Ready for private transfer input` 后单独写入 32 字节第二次转交密钥，关闭输入。
4. 运行[验收客户端](../../Tests/Server/drive_nginx_handoff.py)的 `exercise(ssh, directory, None, adb, emulator_serial, subscription_recovery=True)`。模拟器使用独立验收包和测试 APK。实体平板改用 `exercise(ssh, directory, None, adb, None, tablet_transport=transport_id, subscription_recovery=True)`。驱动仅在指定设备上临时映射接收端的私有服务。测试边界见 [Android 验证要求](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#跨主机订阅定义恢复)。[接收端脚本](../../Tests/Server/transfer-systemd-live.py)使用目标密钥和正式命令核验再导出文件，重启并重新登录后复核定义、审计、引用保护和移除回执。核对两侧退出状态和 `PASS systemd transfer acceptance`，清理临时文件与测试目录。
