<div align="center">

<img src="docs/assets/icon/qisland-256.png" width="96" alt="Qisland 图标">

# Qisland

**面向 Windows 开发者与学生的轻量原生灵动岛。该知道的，抬眼就知道。**

![version](https://img.shields.io/badge/version-5.4.0-ff9f0a?style=flat-square)
![platform](https://img.shields.io/badge/Windows-10%20%7C%2011-0a84ff?style=flat-square)
![.NET](https://img.shields.io/badge/.NET%208-WPF-512bd4?style=flat-square)
![license](https://img.shields.io/github/license/Qiuizi/Qisland?style=flat-square&color=30d158)

[下载最新版](https://github.com/Qiuizi/Qisland/releases/latest) · [5.0 宣传片](https://qiuizi.github.io/Qisland/#film) · [介绍页](https://qiuizi.github.io/Qisland/) · [更新日志](CHANGELOG.md) · [English](README_EN.md)

<img src="docs/media/qisland-4.3-hero.png" width="860" alt="Qisland 4.3：收起的歌词胶囊、封面取色的音乐卡片、Codex 审批卡、AI 额度页（演示数据）">

</div>

---

Qisland 把屏幕顶上的一颗胶囊变成你的状态栏：Agent 要你批准命令、AI 额度快用完、验证码到了、鼠标没电了、作业快截止了，都在这里抬眼就看到；平时只显示时间，有事才展开，事情过去就收回去。原生 .NET 8 / WPF，不带浏览器内核，依赖运行时的便携小包约 10 MB，全部在本机运行。


## 5.4.0 更新

- **M3 合成压测边界**：应用清空后不保留 `BitmapSource`/`ClipItem`/`Task` 强引用（隔离诊断下强制 GC 后 50/50 不可达）；但无强制 GC 静置时最后 2 个未终结的 4K WPF 位图（约 63.3 MiB）仍可能滞留（旧夹具计入私有提交量曾超 +50 MiB，共享节夹具计入 `MEM_MAPPED` 与工作集约 +57–62 MiB）。真实系统剪贴板下的内存上限仍待专用环境验证；本版本不宣称已杜绝所有内存泄漏。
- **内存与剪贴板稳定性**：4K 图片编码队列限制为至多 1 个编码中 + 1 个等待，缓存受限；低内存暂停后丢弃不可用条目并允许同图重试；清空历史会让排队中或延时中的旧剪贴板读取失效，旧结果不会复活，过期回写不会覆盖新复制内容。减少空闲与动画结束后的资源占用，但不宣称已杜绝所有内存泄漏。
- **便携版登录自启（仅独立便携版）**：可在启动文件夹创建指向当前副本的快捷方式，默认关闭。校验配置与实例标识一致性，冲突或损坏时显示“状态待核实”并阻止自动启动；修复路径前重新核实入口，失败时只按已核实快照回滚，不覆盖其他副本或安装版启动项。
- **扩大自动隐藏范围**：沿用兼容模式默认值（分屏避让，不默认隐藏最大化/近全屏/局部遮挡）；可选智能或严格模式，支持最大化、近全屏、小窗遮挡、顶边呼出、音量/亮度/锁屏提示与通知唤醒控制，保留手动隐藏、程序名单、热键优先级和多屏设置。严格模式禁止意外唤醒。

[完整更新说明](https://github.com/Qiuizi/Qisland/releases/tag/v5.4.0) · [SHA-256 校验值](https://github.com/Qiuizi/Qisland/releases/download/v5.4.0/SHA256SUMS-5.4.0.txt)

## 亮点

- **四个随手工具**：快捷键暂存当前窗口，点岛上图标取回；拖文字到岛上可开两行提词；从媒体/音量提示单独调应用声音；拖链接或短文本，本地转成二维码。
- **岛内便签**：右键「反馈建议」就能写一句；只在主动点击后打开邮件草稿，不自动发送，不附日志、截图或设备信息。
- **Codex / DeepSeek Harness 岛上审批**：它们要执行命令时，岛上直接点「允许」或「拒绝」；100 秒没点就照常回终端问你，从不默认同意。Claude Code 只在岛上显示「等你确认」的提示，不能在岛上审批。
- **多家 AI 编程工具额度**（4.3 新增，默认关）：Codex、豆包之外，可读取本机已登录的 Claude Code、Cursor、Gemini CLI、Kimi Code 的用量百分比，过 70% / 90% 各提醒一次，收起的胶囊上可选一圈小额度环。这几个用量接口没有公开文档，读不到就不显示；Claude Code / Cursor / Gemini CLI / Kimi Code 四家目前只按接口格式做了解析和自检，还没有用真实订阅账号验证。
- **邮箱验证码**（4.3 新增，默认关）：只读 IMAP 收件箱（QQ、163、126、Gmail、iCloud 或自定义服务器），新邮件里的验证码直接上岛、一键复制；不标已读、不删不移，授权码存在 Windows 凭据管理器。目前只用模拟 IMAP 服务器测过。
- **外设电量**（4.3 新增）：蓝牙鼠标、键盘、手柄、耳机的电量，掉到 20% / 10% 提醒；读不到电量的设备不显示。
- **封面取色的音乐卡片**（4.3 新增）：卡片后面垫一层封面主色的柔光，进度条跟着变色，颜色压在不刺眼、不影响看字的范围；切歌有方向感的过渡；歌词带逐字时间时（酷狗本机歌词、增强 LRC）逐字高亮。
- **离线国内天气城市**：国内城市从内置离线表秒搜（搜「海南」直接给海口、三亚），海外城市和预报走 Open-Meteo，免 Key。
- **点击穿透锁定**：`Ctrl+Alt+Shift+Q` 让整座岛不接鼠标，点击和滚轮都落到下面的窗口，通知照常显示。
- **按程序隐藏**：名单里的程序在前台时岛自动让开，可选「只在挡住岛时才藏」；全屏游戏和视频本来就会自动让开。
- **截图录屏时隐藏**（默认关）：截图、录屏、共享屏幕里看不到岛，自己屏幕上照常显示。
- **本地推送 API**：`http://127.0.0.1:9840` 一行 curl 把构建进度、脚本结果推上岛，只监听本机。

## 5.1 新增：WorkBuddy 每日静默签到

- **关着客户端也能签**：首次在腾讯页面绑定账号，此后只要 Qisland 运行且电脑联网，就能每天后台签到，**WorkBuddy 可以一直关着**（也无需每天重新登录；授权失效时会通知并提示重新连接，失败不回退桌面 OCR）。
- **设置入口与默认开关**：在「**设置 → 接入其他软件 → WorkBuddy 每日签到 → 静默后台**」开启「每日状态检查」「自动领取积分」并点击「绑定腾讯账号」；默认时间为 **北京时间 `09:00`**（同页可改）。新安装及从 5.0 升级均默认关闭，不会未经同意替你绑定或领取。
- **安全与桌面兼容**：绑定凭据仅支持国内个人账号（`codebuddy.cn`，拒绝国际版），使用 Windows 当前用户 DPAPI 加密存在 `%APPDATA%\Qisland\workbuddy-auth.bin`，不落盘明文、不写日志，随时可点「断开」；跨进程独占锁与待核实机制避免同一天重复提交。同页保留「桌面窗口」模式，随包附带社区脚本与 MIT 许可（`integrations/workbuddy-checkin/`），详情与隐私设计见 [docs/workbuddy-daily-checkin.md](docs/workbuddy-daily-checkin.md)。
- **实测边界**：已验证真实授权、服务端返回当日已领 100 积分、重复提交 0 次（当天实际领取由桌面模式完成）；首次跨日定时静默领取尚待实测。

## 5.0 新增：DIY、插件和安装包

详细改动见 [更新日志](CHANGELOG.md)。

<p align="center">
  <a href="https://qiuizi.github.io/Qisland/#film"><img src="docs/media/qisland-v5-poster.jpg" width="860" alt="Qisland 5.0 宣传片（52 秒，演示数据）"></a>
</p>

[在介绍页观看 5.0 宣传片](https://qiuizi.github.io/Qisland/#film)。

- **零代码 DIY**：「设置 → 提示与显示 → 布局与 DIY」可以拖动编排收起的胶囊（空闲时和放音乐时各一份）和组件页，带实时预览；`theme.json` 主题包只写想改的字段，导入时校验颜色、对比度和取值范围，附带三套官方主题；组件页可以放最多 12 个快捷按钮。
- **两级插件**：L2 安全卡片只有一个 `plugin.json`，不运行任何代码，联网由 Qisland 代发且只能访问声明过的至多 3 个公网 https 域名；L3 高级插件沿用旧版的进程插件，会运行本机程序、没有沙箱，启用前单独确认。插件更新后要的权限变多会自动暂停，等你重新确认。规范见 [plugins/README.md](plugins/README.md)。
- **插件市场**：内置 6 个官方插件、4 个起始作品与 3 套主题的离线快照目录（位于 [plugins/snapshot](plugins/snapshot/README.md)），一键安装 / 应用 / 卸载；在线索引和撤销名单都要用程序内置的公钥验过 Ed25519 签名，命中撤销名单的插件会被停用并写明原因。也可以加第三方源，界面上一直标「第三方源 · 未验签」。正式的官方与社区插件库、投稿表单与审核工作流已独立维护在 `Qiuizi/qisland-plugins`。
- **安装包**：除了两个 zip，还提供 `Qisland-<版本>-Setup.exe`（Inno Setup，中英文界面），不要管理员权限，默认装到 `%LOCALAPPDATA%\Programs\Qisland`，可选桌面快捷方式和开机自启，卸载时默认保留你的设置。

已知限制：独立插件库 `Qiuizi/qisland-plugins` 未推送上线前，插件市场默认使用内置离线快照目录；6 个官方插件只用离线样例数据测过，还没对真实接口长时间跑过；Setup.exe 的安装 / 升级 / 卸载、拖动编排和导入对话框还没逐项手动点验过，遇到问题欢迎提 Issue。

## 看起来是这样

截图都由程序自己的 `--snapshot` 模式用演示数据渲染，不含真实账号和消息。

| 收起时 | 展开后 |
|---|---|
| <img src="docs/assets/shots/4.3.0/13-lyrics-compact.png" width="380" alt="收起的歌词胶囊"><br><br><img src="docs/assets/shots/4.3.0/02-compact.png" width="380" alt="待确认的 Agent 请求"><br><br><img src="docs/assets/shots/4.3.0/10-class-compact.png" width="300" alt="上课中"> | <img src="docs/assets/shots/4.3.0/14-lyrics-home.png" width="420" alt="封面取色的音乐卡片和歌词"> |
| **Codex 审批与额度** | **AI 额度页** |
| <img src="docs/assets/shots/4.3.0/17-codex-approval.png" width="420" alt="Codex 审批卡"> | <img src="docs/assets/shots/4.3.0/19-ai-usage.png" width="420" alt="多家 AI 工具额度（演示数据）"> |

## 还能做什么

**给学生**
- 课表 `.ics`：课前 10 分钟提醒，上课时显示进度和教室，首页列出今天剩下的课。
- 作业雷达：雨课堂、学习通扫码登录后只读作业截止时间，24 / 3 / 1 小时三档提醒，交了就不再吵。
- 日历订阅（Outlook、Google、飞书、钉钉的 .ics 私密链接）和本机日程，会议链接一键加入。

**给开发者**
- 「AI」页汇总 Claude Code、Codex、DeepSeek Harness、Gemini CLI、Cursor、Qwen Code、OpenCode 等会话的状态和耗时；跑完、出错、等你确认时胶囊会变。
- 接入其他 AI 工具：在「设置 → 接入其他软件 → 接入其他 AI 工具」里逐个开启，每一个都先说明改哪个文件、改什么，你同意了才改；改前备份、记进「改动账本」，一键还原。
- 划词翻译（`Ctrl+Alt+T`）和问 AI（`Ctrl+Alt+K`），默认免 Key，也可以用自己的豆包、DeepSeek、Kimi、通义 Key 或本机 Ollama。

**日常小事**
- 麦克风 / 摄像头被占用时的橙点 / 绿点；微信、QQ、腾讯会议、钉钉、飞书、Teams、Zoom 通话时显示通话时长。
- 音乐（系统媒体控制 SMTC）：封面、进度、歌词、切歌；通知里的验证码一键复制。
- 天气、喝水 / 久坐、待办、剪贴板、倒计时、文件架等组件，开哪些、怎么排自己定；收起的胶囊可选显示 CPU / 内存 / 网速。
- 内置深色、白色、磨砂玻璃和液态玻璃四种主题。选中液态玻璃后，「玻璃背景」可选系统模糊、截屏模糊或不模糊。岛可停在顶部、左侧或右侧，极简模式下空闲时只留一小段线。

在「设置 → 提示与显示 → 岛上提示」里，每一类提示都能单独关掉。

## 隐私与边界

- 全在本机，没有服务器，不上传任何东西。
- 不读微信消息内容，只看到「有新消息」这件事。
- 不存任何密码。雨课堂、学习通只用扫码登录，登录凭据用 Windows DPAPI 加密保存；只读作业，不签到、不刷课、不答题，低频拉取。
- 验证码和剪贴板历史只在内存里，不写日志。
- 划词翻译 / 问 AI 的原文和结果只在内存里；没有选中时只替你按一次 Ctrl+C 并还原剪贴板，焦点在密码框或终端里时不按。API Key 存在 Windows 凭据管理器，不写配置、不写日志。
- 豆包额度用你自己粘贴的 Cookie（DPAPI 加密），只读额度，登录失效就停，不反复重试。
- 酷狗、汽水音乐的本机歌词缓存只读不写。
- 音乐软件的播放日志只读不写。
- 本机接口只监听 `127.0.0.1`。
- AI 额度（默认关）只读各工具登录时存在本机的令牌去查用量，不改、不刷新这些令牌，令牌和接口原文不写日志。
- 邮箱验证码（默认关）只读收件箱、不标已读，邮件内容不落盘；授权码存在 Windows 凭据管理器。
- 不碰 Claude Code 的 `~/.claude/settings.json`；Claude 的 hook 脚本需要你自己运行，Qisland 不会代劳。
- WorkBuddy 每日签到（默认关）：仅在你手动点击「绑定腾讯账号」完成授权后以 Windows 当前用户 DPAPI 加密保存凭据，凭据和令牌不写日志、随时可断开；失败不回退桌面弹窗，同一活动日至多提交 1 次。

## 安装

需要 Windows 10 或 11（x64）。在 [最新 Release](https://github.com/Qiuizi/Qisland/releases/latest) 里选择：

| 文件 | 适合 | 说明 |
|---|---|---|
| [Qisland-5.4.0-full-x64.zip](https://github.com/Qiuizi/Qisland/releases/download/v5.4.0/Qisland-5.4.0-full-x64.zip) | 大多数人 | 自带 .NET 8 桌面运行时，解压后直接运行 `Qisland.exe` |
| [Qisland-5.4.0-win-x64.zip](https://github.com/Qiuizi/Qisland/releases/download/v5.4.0/Qisland-5.4.0-win-x64.zip) | 已装 [.NET 8 桌面运行时](https://dotnet.microsoft.com/download/dotnet/8.0) | 不捆绑运行时，体积较小；官方自动更新使用此包 |
| [Qisland-5.4.0-Setup.exe](https://github.com/Qiuizi/Qisland/releases/download/v5.4.0/Qisland-5.4.0-Setup.exe) | 想用安装向导的 | 自带桌面运行时，无需管理员权限，默认装到 `%LOCALAPPDATA%\Programs\Qisland` |
| [Qisland-5.4.0-portable-x64.zip](https://github.com/Qiuizi/Qisland/releases/download/v5.4.0/Qisland-5.4.0-portable-x64.zip) | 需要配置隔离的独立便携版 | 需要 [.NET 8 桌面运行时](https://dotnet.microsoft.com/download/dotnet/8.0)，解压到有写权限的目录；配置与数据在同目录的 `PortableData` 中，不参与官方自动更新 |

ZIP 解压到有写权限的文件夹，运行 `Qisland.exe`。从 5.3.1 或更早版本手动升级，建议先退出旧版，解压到新目录并保留旧目录。官方 `win-x64` / `full-x64` ZIP 沿用常规数据目录；只有 `portable-x64.zip` 使用程序旁的 `PortableData` 隔离配置与数据。独立便携版的“登录 Windows 后启动”默认关闭，只在启动文件夹维护当前副本自己的快捷方式，不接管安装版的启动项；常规安装版沿用原有启动行为。两个官方 ZIP 已通过 Windows 11 x64 回归；Setup 未签名、未实装，岛内升级未完成端到端验收。详见[发布说明](https://github.com/Qiuizi/Qisland/releases/tag/v5.4.0)。

- Codex 审批：在「设置 → 接入其他软件 → Codex」开启「在岛上批准 Codex 请求」，或运行 `scripts\install-codex-hooks.ps1`。
- DeepSeek Harness：装上 [integrations/dsh-qisland-bridge](integrations/dsh-qisland-bridge)，见 [docs/deepseek-harness.md](docs/deepseek-harness.md)。
- Claude Code：自己运行 `scripts\install-claude-hooks.ps1`（WSL2 里用 `scripts/qisland-push`）。装了之后，等你确认时岛上会弹出提示，但不能在岛上审批。
- 豆包、Trae、WorkBuddy 的系统通知不用装即接住；如需启用 **WorkBuddy 每日静默签到**，在「设置 → 接入其他软件 → WorkBuddy 每日签到 → 静默后台」开启开关并绑定腾讯账号即可。
- 卸载：先在「设置 → 通用 → 常用」关掉「开机自启」（一个名为 Qisland 的计划任务），再删掉程序文件夹和 `%APPDATA%\Qisland\`。5.0 起用 Setup.exe 安装的，在「设置 → 应用」里卸载即可，会问你要不要一起删掉设置和数据。

## 用法

- 鼠标移上去展开，移开收起；滚轮切换主页、组件、待办、剪贴板、文件架、AI。
- `Ctrl+Alt+T` 翻译选中文字，`Ctrl+Alt+K` 问 AI；在「设置 → AI 与效率 → 翻译、AI 与快捷键」里可关掉功能、改快捷键或填 Key。
- `Ctrl+Alt+Q`：全屏时把岛叫回来，平时临时隐藏；也可以把鼠标推到岛正上方的屏幕顶边停一下。
- 右键点击托盘图标打开「随手控制」，可快速切换点击穿透、极简模式和录屏隐藏，也可进入「外观」、打开设置、检查更新或退出。左键双击直接打开设置。
- 「随手控制 → 外观」有四种主题的预览卡，可调整停靠位置（顶部 / 左侧 / 右侧）、极简模式、12 小时制时钟、OLED 防烧屏和动效（完整 / 跟随系统 / 精简）。点「排布与组件…」可直达设置里的「布局与 DIY」。
- 配置都是 `%APPDATA%\Qisland\` 下的纯文本（`todo.md`、`widgets.txt`、`countdown.txt` 等），可以直接改。
- 天气地点写在 `weather.txt`（一行一个：地名 经度,纬度），留空就按网络位置自动判断；雨课堂如果用的是专属域名，写进 `yuketang-host.txt`。

## Island API

本机 `http://127.0.0.1:9840`，只接受本机连接。默认无需鉴权。若在 `%APPDATA%\Qisland\api-token.txt` 里写了 Token，除健康检查外的普通请求要带 `X-Qisland-Token`。

```bash
# 推一张卡片（同 id 再推就是更新）
curl -X POST http://127.0.0.1:9840/v1/island/push \
  -d '{"id":"build","title":"构建中","body":"step 3/5","progress":0.6,"type":"info","priority":"normal","duration_seconds":30,"open_uri":"https://example.com"}'

# 收回
curl -X DELETE http://127.0.0.1:9840/v1/island/push/build
```

| 接口 | 作用 |
|---|---|
| `POST /v1/island/push` | 推送或更新卡片。必填 `title`；可选 `id`、`body`、`subtitle`、`icon`、`type`（info / success / warning / error）、`priority`（low / normal / high）、`progress`（0–1 或 0–100）、`duration_seconds`、`open_uri`、`source`。外部推送放在 `ext:` 命名空间，不会覆盖 Qisland 自己的活动 |
| `DELETE /v1/island/push/{id}` | 移除卡片 |
| `GET /v1/island/active` | 只读：当前外部卡片。未配置 Token 时不返回标题和正文 |
| `POST /v1/agent/{来源}` | Agent hook 事件（Claude Code / Codex 脚本在用） |
| `GET /v1/health`（或 `/v1/status`） | 健康检查，不需要 Token |
| `GET /v1/perf` | CPU、内存、帧率、各监听器的事件计数 |

更多见 [docs/push-api.md](docs/push-api.md)。

## 已知限制

- 微信 / QQ 新版的来电窗口标题没逐一核对，来电提醒可能认不出（接通后的「通话中」不受影响）。
- 设备电量依赖系统蓝牙电量属性或 BLE 电池服务，有的设备读不到，读不到就不显示。
- 常驻内存主要是 WPF 渲染本身的开销，还在优化；不同机器差别较大。
- 笔记本亮度键由固件处理，系统亮度弹窗屏蔽不掉。
- 雨课堂、学习通改版时可能读不到作业，只影响这一项。
- 学习通的页面结构如果识别不了，可能丢掉旧条目。
- 划词时，同一进程在几毫秒内连续复制两次，可能被误判为选区。
- 液态玻璃的边缘磨砂是几圈叠出来的近似渐变，做不出真正的折射；Win10 开启系统透明效果时，系统模糊会退回定时截屏模糊，背后画面变化快时会稍有滞后。
- AI 额度（Claude Code / Cursor / Gemini CLI / Kimi Code）和邮箱验证码还没用真实账号验证过，遇到读不到或读错欢迎反馈。
- WorkBuddy 静默签到已完成真实腾讯授权绑定与远端状态核对（返回当日已领 100 积分、重复提交 0 次），首次跨日无客户端进程时的定时静默领取尚待实测。
- 只在少数几台机器上测过，遇到问题欢迎提 [Issue](https://github.com/Qiuizi/Qisland/issues)。

## 构建

```powershell
git clone https://github.com/Qiuizi/Qisland.git
cd Qisland
dotnet publish src\Qisland.App\Qisland.App.csproj -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o app
# 自带运行时：把 --self-contained false 换成 true
dotnet run --project tests\Qisland.SelfTest   # 自检
```

发版用 `scripts\release.ps1`。默认用 [Inno Setup 6](https://jrsoftware.org/isinfo.php) 生成安装包，和两个 ZIP、SHA-256 清单一起保存在 `releases/<版本>/<构建>/`。`-SkipInstaller` 跳过安装包，`-DryRun` 只在本地打包。

`src/Qisland.App` 是主程序，`src/Qisland.Core` 是不依赖 WPF 的解析和数据模型（课表 / 日历重复规则、验证码等）。

## 致谢

v4 的动效、天气、健康、剪贴板置顶、停靠、系统合成玻璃等不少思路来自 [岛仔 Daozai](https://github.com/Renly1994/xiaotang-daozai)（MIT），都是 C# / WPF 自行实现，明细见 [THIRD_PARTY.md](THIRD_PARTY.md)。基于 [JudeKwong/WinIslands](https://github.com/JudeKwong/WinIslands)（MIT）起步，交互参考了 [souverth/dynamic-island-4win](https://github.com/souverth/dynamic-island-4win) 和 [FlorianButz/DynamicWin](https://github.com/FlorianButz/DynamicWin)。MIT 许可，见 [LICENSE](LICENSE)；第三方组件与数据来源见 [THIRD_PARTY.md](THIRD_PARTY.md)。
