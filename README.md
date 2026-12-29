# 绿联云每周归档

在 Windows 上选好**源文件夹、绿联云目标路径和每周执行时间**。程序会把新增文件连同子目录结构上传到 NAS，回读核对内容，再逐个清理对应的源文件。

**[下载 Windows 安装包](https://github.com/laolishou/ugreen-weekly-archive/releases/latest/download/ugreen-weekly-archive-windows.zip)**　·　[查看 Skill](skills/ugreen-weekly-archive/SKILL.md)　·　[版本和校验值](https://github.com/laolishou/ugreen-weekly-archive/releases/latest)

## 安装和设置

1. 在 Windows 10/11 上解压整个安装包，双击 **Install.cmd**。安装会把 Skill 复制到当前用户的 Codex 技能目录并打开设置窗口。只想运行工具，也可以直接双击 `skills\ugreen-weekly-archive\Start.cmd`。
2. 选一个本地 NTFS 磁盘上的专用文件夹。目标填写绿联 NAS 的 SMB 共享路径，例如 `\\NAS\共享\每周归档`，或选择映射的网络盘。先用资源管理器登录并确认有读写权限。
3. 选择星期和时间，点 **只看预览**。检查两端路径和文件数量，再点 **预览并启用**。确认后才会登记计划，每周按这台电脑的本地时间执行。

> **永久删除提醒**　校验通过后，源文件会直接删除，不进回收站。默认保护首次启用时已有的文件及其原相对路径。勾选“也归档并清理启用前已有的文件”会取消该保护。建议首次用专用测试文件夹确认效果。

![设置窗口，路径和时间为示例](docs/setup.png)

## 通过 Codex 安装

也可以把下面这句话发给 Codex。两种安装方式任选一种。

```text
请用 $skill-installer 安装 https://github.com/laolishou/ugreen-weekly-archive/tree/main/skills/ugreen-weekly-archive
```

安装后重新打开 Codex，输入 `$ugreen-weekly-archive 打开每周归档设置`。运行时不需要保持 Codex 打开。程序由 Windows 自带的 .NET Framework 4.8 编译，无需额外安装 Python 或上传账号密码。

## 文件怎样处理

| 情况 | 处理方式 |
| --- | --- |
| 新增文件 | 递归扫描，不按最近七天截断。新近创建或写入不足 10 分钟的文件，以及被占用的文件，留到后续运行。 |
| 同名文件 | 内容一致时回读校验后复用。内容不同时，新增带哈希后缀的版本，保留原文件。 |
| 上传过程 | 先写临时文件，刷新并回读比对长度和 SHA-256，通过再改为正式文件名。整批上传阶段有错误时，本批不清理。 |
| 清理过程 | 再次锁定两端文件，复核源文件身份、长度及两端 SHA-256。逐一删除已验证的本地文件，不删文件夹。中途有异常就停下，已清理的文件仍在 NAS 上。 |
| 网络断开或位置变化 | 无法验证目标共享、目录标记或源目录身份时停止。未清理的文件保留，后续运行重新核对。 |

<details>
<summary>使用限制、暂停和卸载</summary>

- 只支持当前 Windows 用户可以直接访问的在线 SMB 共享。网页链接、分享链接和云盘客户端的本地同步缓存无法证明 NAS 已收到文件。工具不识别设备品牌，请核准目标。
- 每个 Windows 用户一个计划。执行时需要开机、登录该用户并能访问共享。错过时间由 Windows 尝试补跑。只读、隐藏、系统、临时、加密、离线、硬链接、重解析点及带附加数据流的文件会保留在原处。目录过深或权限不足会中止处理，请查看日志。
- `.ugw-*.id` 是 NAS 目标目录的识别标记，请保留。异常中断可能留下 `.ugw-*.partial` 文件。程序不会把它们视作正式归档，也不会对共享执行镜像删除。
- 重新打开 `Start.cmd` 可以修改时间、暂停、移除计划或查看日志。修改时间保留原保护名单。移除计划后重新设置会重新记录已有文件。若配置损坏，可在 Windows 任务计划程序中核对当前用户的 `UgreenWeeklyArchive-<用户 SID>`。
- 运行副本、计划配置及日志保存在 `%LOCALAPPDATA%\UgreenWeeklyArchive`。卸载前先移除计划，再按需删除本机运行目录和 Codex 技能目录中的 `ugreen-weekly-archive`。移除计划不会删除归档文件。
- 清理后 NAS 可能是文件的唯一副本。重要文件请另留备份。

</details>

<details>
<summary>本地验证</summary>

在 Windows 上运行 `tests\Run.cmd` 可验证安装、路径限制和一周七天的任务定义。若已有可访问的本机管理共享，可用 `tests\Run.cmd --smb` 验证真实 SMB 读写、故障和重试。测试只使用新建的临时样本，不注册计划。仅测试构建允许本机 SMB 回环。无需为测试开启管理共享。

</details>
