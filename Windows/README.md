# 余量 · QuotaFlow for Windows

Windows x64 客户端使用 C#、WPF 和 .NET Framework 4.8。建议使用 Windows 10 或 11。程序运行在屏幕上沿和系统托盘，默认只读本机日志。

## 启动

解压便携包后打开 `QuotaFlow.exe`。如果旧版还在运行，请先右键系统托盘中的余量图标，选择「退出余量」。程序限制同一用户会话内只能运行一个监控实例。

首次打开时优先读取最近的 Codex 额度快照和 Claude 桌面端的额度记录，再从新到旧汇总本地日志。进度条显示已读取的文件数，汇总完成前统计值可能不完整。没有快照时保留可读的用量。在「设置 → 数据源」中查看各工具最近一次更新、记录数和读取问题。

## 浮岛

- 鼠标悬停临时展开，移开收起。单击收起的浮岛可固定展开。右上角依次是设置、图钉和收起。拖动两侧短竖条单独调整收起与展开宽度，双击复位。
- 在左上角选择项目，点击工具图标筛选任务、额度与统计。项目筛选仅影响本地使用量，订阅余量始终使用该工具的账号快照。
- 任务概览保留四张主会话卡。单击其他会话选中，点击已选卡片或右侧箭头查看任务进展、子任务、操作记录、用量和耗时。点击正文展开，向上回看时可暂停跟随。「全部记录」保留本轮最近 120 条动作。
- 右键卡片可设为优先、查看统计、打开客户端或复制用量。若有 Codex 协议处理程序和有效会话编号，支持跳转到对应会话。找不到客户端时尝试定位本地项目。隐私模式下隐藏跳转入口。
- 选中任务结束后默认保留结算 3 秒，再接续范围内未完成的主会话。待确认优先，同级优先加星会话。手动改选会取消接续。
- 点击额度周期可切换消耗预测、重置时间和 Codex 周期 API 等值。重置后未写入新快照时显示待更新。收起时，鼠标滚轮可在下方胶囊切换额度、消耗、缓存、速度、风险和自定义指标。胶囊宽度达到 248 点时可同时显示两个周期。
- 统计支持今天、本周、本月、近 7 / 30 / 90 天、累计和自选日期。点选趋势柱查看当天数据，再点返回。点击统计页右上角展开按钮或选择托盘「用量统计」，进入总览、用量、缓存、额度、任务分析。用量分析包含小时分布和 53 周活动图。
- 在「设置 → 外观」切换透明玻璃、跟随系统、浅色和深色，调整状态球、动画和高光。在「监控」开启可拖动的桌面面板，点击面板进入统计。托盘支持直接切换隐私模式。

## 数据和隐私

| 来源 | 本机位置与读取方式 |
| --- | --- |
| Codex | `%USERPROFILE%\.codex\sessions\**\rollout-*.jsonl`、`session_index.jsonl`。支持 `CODEX_HOME` 本地绝对路径。优先使用 token_usage_record，并按 response_id 去重，旧格式使用 token_count 累计增量。 |
| Claude Code | `%USERPROFILE%\.claude\projects\**\*.jsonl`、`history.jsonl`。支持 `CLAUDE_CONFIG_DIR` 本地绝对路径。按消息 ID 去重。尝试读取 `%APPDATA%\Claude\plan-usage-history.json` 中的 fh、sd 样本。桌面账号可能与 CLI 不同。 |
| Antigravity | `%USERPROFILE%\.gemini` 下的 `antigravity` 和 `antigravity-cli`。用 Windows 自带的 winsqlite3 读取 conversation_summaries.db 和 conversations 中的生成步骤元数据。 |
| DeepSeek DSH | `%USERPROFILE%\.dsh\sessions\**\*.v4.jsonl.zstd`。使用同目录的 [zstd.exe](https://github.com/facebook/zstd/releases)，也可通过 `QUOTAFLOW_ZSTD` 指向可信解压程序的绝对路径。 |

Codex 和 Claude Code 使用文件变更通知和定时检查，按换行增量读取。尚未写完的行等待下次写入，损坏或超过 16 MiB 的行计入读取异常。Antigravity 和 DSH 在文件变化时重新读取对应会话。没有登录和远程查询，不写入客户端日志。

应用只在内存中保留解析出的会话及统计。界面可能显示本地项目、会话标题和助手公开进度，不展示用户提示正文或内部推理。命令输出片段默认关闭，手动允许后最多展示前 600 个字符。自动遮盖可能遗漏敏感内容，分享屏幕前请打开隐私模式。偏好保存在 `%LOCALAPPDATA%\QuotaFlow\preferences.json`，项目和所选会话仅保存摘要。登录启动默认关闭，手动开启时写入当前用户的启动项。

状态和耗时取自客户端写出的事件，普通活动超过 10 分钟、待确认超过 1 小时没有更新会显示「暂无更新」。同编号的非重叠文件段会合并，重叠段、缺失或已归档日志可能影响汇总。API 等值按照仓库内置的模型价格估算，不能作为账单或余额。缺价、数据不足、快照过期或波动较大时不外推。Antigravity 和 DSH 不从本地 Token 反推订阅百分比。

## 从源码构建

从仓库根目录运行 PowerShell。使用 Windows 自带的 .NET Framework 编译器，不需要安装 Visual Studio、.NET SDK 或 NuGet 包。脚本使用仓库的四个 SVG 图标，按原版图标绘制参数生成 Windows 多尺寸图标。

```powershell
.\Windows\build.ps1 -Test
.\dist\Windows\QuotaFlow.exe
```

如需与旧构建并存，使用 `-OutputDirectory Windows-Local` 输出到 `dist\Windows-Local`。自行构建时 zstd.exe 需另备。运行 `QuotaFlow.exe --demo` 可仅用内置示例查看界面，不访问本机日志或保存设置。

`-Test` 使用临时日志、模拟 SQLite 数据库、WPF 控件、文件监听以及大文件样本。设置 `QUOTAFLOW_ZSTD` 后同时执行 DSH 压缩往返检查。可设置 `QUOTAFLOW_TEST_PREVIEW` 为现有临时目录以输出模拟界面渲染图。

## 平台差异

Windows 版用 WPF 的透明窗体、渐变、高光和矢量动画实现浮岛，使用系统托盘、Windows 登录项和独立桌面面板。Windows 字体、玻璃材质、系统菜单、动效与 macOS 的 Liquid Glass 存在差异。没有 macOS WidgetKit 扩展。实际客户端版本的日志兼容性、多显示器和不同缩放比例需按设备确认。
