# 技术细节

[← 返回 README](../README.md) · [使用说明](USAGE.md) · [常见问题](FAQ.md) · [开发笔记](DEVNOTES.md)

> 本文中的性能数字来自一台 Win11 26H1 / 16 线程机器、手柄 USB 连接下的单机实测，**仅作量级参考**，不同硬件与负载下会有两三倍浮动。测量方法与原始记录见 [DEVNOTES.md](DEVNOTES.md)。

## 音频端点模型

Windows（CoreAudio / WASAPI）把每台设备暴露为多个端点，并按「角色」区分默认设备：

| 枚举 | 角色 | 常见名称示例 |
| --- | --- | --- |
| `IMMDeviceEnumerator::GetDefaultAudioEndpoint(eRender, eConsole)` | 默认播放设备 | `扬声器 (...)`，你的外放 |
| 同上，`eMultimedia` | 默认多媒体设备 | 通常与 eConsole 一致 |
| 同上，`eCommunications` | 默认通信设备 | 游戏语音 / Discord 用，常被设成手柄端点 |

本程序读取 `eConsole` 端点的 `IAudioEndpointVolume`（`GetMasterVolumeLevelScalar` / `GetMute`），经曲线和倍数映射后写到手柄端点的 `SetMasterVolumeLevelScalar`。端点属性 `PKEY_AudioEndpoint_FormFactor` 用于判断耳机形态：`1`=扬声器、`3`=耳机、`5`=耳麦、`9`=HDMI。

几个系统层面的限制：

- 手柄端点的 `SetMute` **返回失败**（不支持写静音标志），所以静音联动用「音量归零」等价实现，取消静音后恢复。
- 当默认播放设备就是手柄自己时，写入会形成自我引用（读的就是刚写的），程序此时整块跳过同步，防篡改也一并停用。
- 切到读不出音量的设备（个别 HDMI / 独占模式）时同步暂停，每 1.2 秒重试，切回来自动恢复。

### 端点对象的生命周期与自愈

引擎按端点 ID 缓存 `IAudioEndpointVolume`，避免每 150 ms 都走一次 `GetDevice` + `Activate`。但 Windows 在设备重枚举、默认设备切换、驱动重启或休眠恢复后可能让这些 COM 对象失效。接口方法声明为 `[PreserveSig] int`：失败时**不抛异常**，只返回非 0 的 HRESULT，而 `out` 参数保留 CLR 默认值 `0` / `false`。忽略返回码时，`0` 会被当成「系统音量 0%」，程序把手柄同步到 0，且因为没抛异常，原有的「连续 5 轮失败 → 重置枚举器」自愈永远不会触发。

| 层 | 机制 | 生效时间 |
| --- | --- | --- |
| 逐次检查 | `ReadVol` / `WriteVol` / `ReadMute` 检查 HRESULT；失败就 `DropVolObj(id)`（只删这一个 ID），立刻重建对象重试一次；仍失败返回 `-1`，走既有的异常重置流程 | 同一轮 |
| 交叉校验 | 音量从正常值突然归零时，用一次全新 `ListRender` 比对：若新对象读到明显非 0，说明缓存坏了，丢弃全部缓存并把本轮读数换成新值（10 秒冷静期防刷屏；用户真的把音量调到 0 时新枚举同样是 0，不会误判） | 一轮内 |
| 兜底重建 | 每 30 秒无条件清空缓存，兜住「HRESULT 成功但读数不可信」的情况；`ForceResync()` 只置 `volatile bool`，由主循环在开头清缓存 —— 不能直接从 HTTP / 托盘线程碰 `Dictionary` | ≤ 30 秒 |

诊断上，这个故障的特征是 `/api/state` 的 `srcVol` 与 `/api/devices` 重新枚举的 `vol` 不一致，而 `tickErrors` 不增长。

## 默认设备守卫

### 问题

Windows 按「端点」持久化上次使用的默认设备（存在用户配置里，没有可关闭的开关）。为了用手柄耳机把手柄设成默认设备之后，设备重新枚举时系统会把它恢复成默认——哪怕这次没插耳机。手柄 3.5mm 插孔是模拟的，插拔不会产生新端点、不改 FormFactor，系统分不清「这次插没插耳机」。

### 实现

守卫是**事件触发**，不是持续纠偏：

| 时刻 | 动作 |
| --- | --- |
| 手柄刚连上（端点从无到有） | 开 8 秒观察窗；期间发现默认设备变成手柄就切回首选，最多 3 次，失败写一行日志提示手动切 |
| 手柄刚断开（断开时它是默认设备） | 等 1.2 秒让端点列表稳定，若默认没回到首选就切回去 |

持续强制会把「为了耳机手动切到手柄」在 150 ms 内改回去，等于把功能做成 bug。所以**手动选择永远优先**。相应地：

- 程序**启动时的首次探测不算「刚连上」**：如果开机时手柄已经连着且正好是默认设备，守卫不动手 —— 那通常是你真的在用耳机，程序没资格替你决定。
- **首选设备**默认自动记忆：只要发现默认设备不是手柄且不是虚拟声卡，就记为首选（存 `config.json` 的 `guardPref`）。也可手动钉死，钉死后不再自动改。
- 首选设备被拔掉/禁用时，守卫临时挑一台「不是手柄、也不是虚拟声卡」的扬声器顶上并写日志。
- **切换当轮不写音量**：`RunGuard()` 返回本轮是否切换了默认设备；若已切换，本轮缓存的 `srcId` / `sv` 都是切换前的旧值，主循环直接跳过后续同步与记忆学习，下一轮重查默认设备后再处理。否则守卫刚把默认设备切回外放的那一轮会误把手柄当时的 100% 初始音量记成「用户记忆音量」。
- **记忆音量的生效范围**：只在 `_targetId != null && _targetId == srcId`（手柄已连接且手柄为默认设备）时执行，写入目标必为手柄端点；手柄断开时只跟踪源音量，不写任何音量。进入该状态后需稳定 1.5 秒才学习或还原 `ctlMemo`，避免把 Windows 刚连上给的瞬态 100% 当作用户音量。
- 「恢复默认设置」清空首选重新学，但**不改动系统当前的默认设备**。

开销可以忽略：同一台机器上守卫关/开分别测到 1753 / 1762 µs 墙钟，每轮只做几次字符串比较，只有「默认设备刚变」那一刻才多读一次设备名。

## 切换默认设备用的未公开接口

Windows **没有公开的**「设置默认播放设备」API。程序使用音频策略服务里的内部 COM 接口 `IPolicyConfig::SetDefaultEndpoint`：

```
CLSID 870AF99C-171D-4F9E-AF0D-E63DF40C2BC9
IID   F8679F50-850A-41CF-9C72-430F290290C8
```

接口定义（GUID 与 vtable 顺序）来自社区公开资料，本项目不分发、不反编译、不捆绑任何微软专有代码，只在运行时调用操作系统已提供的 COM 对象。实测 Win11 26H1 返回 `S_OK` 且立即生效，Win7～Win11 各版本社区长期使用同一接口。

**这个动作只写「默认设备」这一项用户级设置**，不涉及注册表写入、不改系统策略，等价于在声音设置里点一下。（注意区分：「开机自启」功能会写 Run 键，那是另一回事。）切换同时设置 `eConsole` 与 `eMultimedia`，**故意不动 `eCommunications`**（改了会连带影响语音/麦克风路由）。

风险与兜底：

- 未公开接口可能在未来的系统更新中失效。真失效时守卫写日志「切换默认设备失败（系统接口拒绝）」并在界面提示，**不会假装成功**，也不会反复刷屏（只记一次）。此时退回热键/托盘手动切换。
- 完整免责见 [NOTICE.md](../NOTICE.md)。

## 为什么不能检测手柄插没插耳机

手柄插拔 3.5mm 耳机时，Windows 侧：

- 播放端点的数量、ID、名称**全都不变**（还是那一个「扬声器 (…)」）；
- 不触发 `IMMNotificationClient` 的任何设备事件；
- 端点 `FormFactor` 始终是 `1`（扬声器），不会变成 `3`（耳机）。

插头检测发生在**手柄固件内部**，Windows 只是继续往同一个端点送立体声。理论上 DualSense 的 HID 输入报告里可能带插孔状态位，但那需要另起一套 HID 通路（枚举设备、解析 64 字节报告、区分 USB 与蓝牙两种格式），且位偏移在不同固件版本上并不稳定，属于「另一个量级的工程 + 无法保证在别人机器上成立」。所以没有做「插耳机自动切」，改为**你按一下热键/托盘按钮**。

实际影响有限：插上耳机后声音本来就会全部走耳机口、机身喇叭静音，同步逻辑（只管端点音量）完全不受影响。真正需要「记住上次音量」的场景由「记忆手柄音量」解决。

## 为什么没有做「把柄音频转发到默认设备」

技术上只有一条路：WASAPI 回环采集手柄端点 → 重采样 → 渲染到默认设备。评估后不做，三个硬伤：

1. **采集点在音量之前还是之后取决于驱动**。若 loopback 采到的是含端点音量的信号，把手柄音量归零就等于把要转发的源也掐了，整个前提失效，只能先写原型实测才知道。
2. **两台设备时钟不同步**。手柄与扬声器晶振差 10–100 ppm，每秒漂 0.5–4 ms，不做自适应重采样就会周期性爆音、延迟越积越大。
3. **延迟 30–80 ms**。游戏里的短音效（拾取、换弹、UI 音）延后这么多会明显对不上。

这需要 600–800 行实时音频代码（格式协商、FIFO、漂移校正），收益面却很窄：PC 上真正往手柄端点送音效的游戏屈指可数。真遇到丢音效，把「手柄喇叭静音」切到「关闭」最快。

## 后台占用

数字来自进程自身 `TotalProcessorTime` 与引擎轮次计数，每次取 45–62 秒窗口、连测多组，避开 Windows 15.6 ms 时钟精度带来的误差。

| 指标 | 实测 |
| --- | --- |
| 每轮 CPU | 0.18–0.66 ms（随机器负载浮动两三倍） |
| 单核占用（150 ms 间隔） | 0.11%–0.44%，任务管理器显示 0% |
| 墙钟单轮 | 约 2 ms，其中大部分在等音频服务 RPC（占空比约 1.5%） |
| 内存 | 工作集约 65 MB、私有约 33 MB，托管堆只有几 MB |
| 线程 | 空闲 12–15，请求密集时临时到 20 出头后自行退回 |
| 界面开着 | 额外约 0.09%（单请求 0.86 ms，主要是 HTTP 固定开销） |

内存里大部分是 .NET Framework 运行时、WinForms 和 HTTP 监听的固定开销：同样的引擎代码跑一个无界面控制台程序，工作集也有 33 MB。真要再降只能把托盘改成纯 Win32（`Shell_NotifyIcon`），预期省 10–15 MB，代价是托盘菜单重写，风险大于收益，未做。

做过三处优化：

| 改动 | 省下 | 说明 |
| --- | --- | --- |
| 默认设备改为每 4 轮确认一次 | ~127 µs/轮 | `GetDefaultAudioEndpoint` 要走音频服务策略求值，是一轮里最贵的一步；设备切换是低频事件，600 ms 内跟上即可，读不到音量会立刻重问 |
| 日志写入按 500 ms 合并 | 拖音量条时最明显 | 原来每次事件都开关一次日志文件 |
| 曲线插值缓存切线 | ~3 µs/轮 | 原来每轮重算三个数组 |
| 线程池最小线程数压到 4 | 空闲线程数 | .NET 默认把下限设成 CPU 核数（16 核），一次并发请求就铺出十几条常驻线程 |
| 手柄断开时先查端点数量 | 断开时开销 | 数量不变就不做全量匹配 |

100 次请求、300 次轮询、200 秒重绘的压力测试下没有句柄或内存泄漏；并发 8 个 `/api/state` 都在 6 ms 内返回。

## 单实例与冲突场景

单实例靠 `%LOCALAPPDATA%\DualSync\` 下的 `app.lock` + `port.txt` + `/api/ping` 探测，与 exe 路径无关。所有 HTTP 内部请求显式设置 `Proxy = null`，否则系统代理会把 `127.0.0.1` 转发出去返回 502（命令行验证用 `curl.exe --noproxy "*"`）。

| 场景 | 结论 |
| --- | --- |
| 重复启动 | 不会双开。第二个实例探测到已运行进程后直接退出（双击启动时会顺手打开界面） |
| exe 被移动 / 复制到别处 | 不冲突。锁与数据目录都在 `%LOCALAPPDATA%`，副本目录里不留文件 |
| 移动后自启失效 | 启动时 `Autostart.Repair()` 检查两条自启通道是否存在、是否指向当前 exe，缺哪条补哪条，指向旧路径就改写 |

新增的两个自启通道若同时生效，会跑出第二个实例，由单实例锁在约 1 秒内退出，不会有两份引擎在同步。

## 绿色运行与清理

程序本体是单个约 131 KB 的 exe，依赖系统自带 .NET Framework 4.x（Win10/11 都有），不需要运行时、管理员权限或服务。**产生的东西只有这些**：

| 位置 | 内容 |
| --- | --- |
| exe 同目录 `config.json` | 你的设置 |
| `%LOCALAPPDATA%\DualSync\` | `app.log` / `app.1.log`、`app.lock`、`port.txt` |
| 启动文件夹 `DualSync.lnk` | 仅当开启「开机自启」 |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `DualSync` 值 | 仅当开启「开机自启」，第二条兜底通道 |

**一键清理**（推荐）：设置界面右下角「清理并卸载」，或 `DualSync.exe --uninstall`。它会删掉上面四样，然后弹窗告诉你「剩下的只有 exe 本身」。

**手动清理**（四步）：

```powershell
Remove-Item "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Startup\DualSync.lnk"
Remove-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" DualSync
Remove-Item "$env:LOCALAPPDATA\DualSync" -Recurse
Remove-Item .\config.json
```

### 为什么自启挂了双通道

曾出现过一次「快捷方式在、目标路径有效、没有要求管理员权限、没有崩溃记录、安全软件也没拦，但整次登录都没被启动」，而同机其他 Run 键项都正常起来；日志里一个字节都没有，说明 Windows 压根没执行它，系统性原因未查明。应对三条：

1. 除启动文件夹 `.lnk` 外，同时写一条 `HKCU\...\Run` 的 `DualSync` 值（`"…\DualSync.exe" --silent`）。任一条生效即可。
2. 每次启动 `Autostart.Repair()` 自检补齐，搬目录后也能自动纠正。
3. 第一行日志 `进程已启动（参数：…）` 写在所有端口探测与锁逻辑之前。再遇到「没自启」，只要这行都没有，就能确认是 Windows 没执行，而不是程序起来又退了。

诊断面板的 `auto` 字段直接给出现场：`{"lnk":true,"run":"\"…\\DualSync.exe\" --silent","target":"…","exe":"…"}`。

## 本地 API 鉴权

内置 HTTP 服务是自己实现的极简 `TcpListener`（只绑 `IPAddress.Loopback`），不是 `HttpListener`，所以请求头检查都在 `WebServer.HandleClient()` 里做：

| 校验 | 作用 |
| --- | --- |
| `Host` ∈ {`127.0.0.1`, `localhost`, `::1`}（所有请求） | 挡 DNS rebinding：外部域名解析到回环地址时，Host 仍是那个域名 |
| 写路由（`/api/action`、`/api/config`、`/api/manual`）**只接受 POST** | 挡 `<img>` / `<script>` 之类的简单 GET 请求 |
| `Origin` 存在时同源且端口等于当前端口 | 挡跨域表单 POST |
| `X-DualSync-Token` 等于本次启动的随机 token | 跨域页面读不到响应体，拿不到只注入同源主页的 token |

token 是两个 GUID 拼成的 64 位十六进制串，启动时写入 `%LOCALAPPDATA%\DualSync\token`，退出时删除。服务端返回 `/` 时把 HTML 里的 `__DS_TOKEN__` / `__DS_LANG__` 占位符替换掉；程序自调用（`--uninstall` 通知主进程退出）用 `HttpPostJson(..., ReadToken(), ...)`，同样走这套校验。单实例探测用的 `/api/ping` 是只读 GET，只需通过 `Host` 校验。

**仍然接受的边界**：任意本机进程都能读 token 文件并调用 API，详见 [SECURITY.md](../SECURITY.md)。

## 界面语言与版本管理

- **语言**：中文 `src/ui.html` 是唯一手写源，`tools/i18n.py` 按 `PAIRS` 字典（按 key 长度降序替换）生成 `src/ui.en.html`。`build.ps1` 把两份都嵌成资源，`WebServer` 按 `Lang` 返回对应那份；托盘菜单与对话框走 `src/DualSync.cs` 里的 `L` 类（用 `Tag` 记住中文原文，所以中 ↔ 英可以来回切）。改了中文文案就运行 `python tools/i18n.py`，CI 用 `--check` 确保没有未翻译残差。
- **日志与状态文本**：C# 侧的日志、引擎状态、一键操作提示共用 `L.En` 字典（key 就是中文模板，带 `{0}` 的用 `Log.Write(模板, 参数)` 传入）。`L.F()` 按当前语言选模板、用 `InvariantCulture` 填参数，并自动翻译 string 参数里的短词与异常消息；已渲染好的状态文本走 `Log.WriteRaw()` 避免二次翻译。渲染发生在日志产生时，因此写盘、界面日志面板、`/api/diag/export` 报告三者语言一致；切换语言不改写历史条目。启动时 `L.Cur` 在任何日志之前初始化（`_cfg` 尚未加载时从 `config.json` 直接读 `lang`），保证第一行「进程已启动」也跟随语言。`tools/i18n_log.py --check` 校验模板译文、占位符索引和短词。
- **版本**：根目录 `VERSION` 是唯一事实源。`build.ps1` 读它并嵌成 `version.txt` 资源，`Program.Version` 在运行时读取；启动日志、关于框、`/api/ping`、配置导出、诊断报告全部统一。CI 在 tag 推送时校验 `v<VERSION>` 一致。
- **发版流程**：改 `VERSION` → 更新 `CHANGELOG.md` → commit → `git tag vX.Y.Z` → push tag，工作流自动编译、生成 SHA256 并创建 Release。

## 从源码编译

不需要装 SDK，用系统自带的 .NET Framework 编译器：

```powershell
.\build.ps1
```

`build.ps1` 按 `%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（不存在则回退到 32 位）编译 `src/DualSync.cs`，并把界面、英文界面与版本号作为嵌入资源打进 exe：

```
/target:winexe /optimize+ /platform:anycpu
/resource:src/ui.html,ui.html
/resource:src/ui.en.html,ui.en.html
/resource:VERSION,version.txt
/reference:System.dll, System.Core.dll, System.Drawing.dll, System.Windows.Forms.dll
```

前置条件：Windows PowerShell 5.1 + .NET Framework 4.x，无网络下载步骤。GitHub Actions 在干净的 `windows-latest` 上跑同一脚本并产出 Release artifact。

> **不能承诺 bit-for-bit 可复现**：`csc.exe` 默认非确定性编译，PE 头带时间戳，同一份源码两次编译的 SHA256 可能不同。CI 的作用是证明「这个产物出自这份源码」，而不是给出可逐字节复现的哈希。若需要完全确定性，可研究 `/deterministic` 开关（当前脚本未启用）。

两个容易踩的坑：

- `.cs` / `.ps1` 必须是 **UTF-8 with BOM**，否则 PS 5.1 与 `csc.exe` 读取中文注释/字符串会报错。`.gitattributes` 已把这两个扩展名标为 `-text`。
- `src/ui.html` 是原生 JS + Canvas，不引框架、不引 CDN，编译后进 exe，离线可用。
