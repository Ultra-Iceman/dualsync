# 参与贡献

谢谢你愿意帮忙。中文或英文都可以，不用在意措辞。

## 最需要的几类贡献

| 类型 | 说明 |
| --- | --- |
| 设备兼容性报告 | 不同声卡、不同手柄（Xbox / 蓝牙连接 / USB）下的行为差异最有价值，请附诊断报告 |
| 翻译校对 / 更多语言 | 已有中英双语，欢迎校对措辞或按同样方式加第三种语言 |
| 其他手柄支持 | 端点匹配是可配正则，欢迎提交验证过的匹配规则与实测结果 |
| 文档纠错 | 尤其是「默认值」「系统改动」这类容易被写错的地方 |
| 安全加固 | 本地 API 的鉴权问题见 [SECURITY.md](SECURITY.md)，欢迎直接提 PR |

## 开发环境

不需要装 Visual Studio 或 .NET SDK：

- Windows 10 / 11（x64）
- Windows PowerShell 5.1（系统自带）
- .NET Framework 4.x 的 `csc.exe`（系统自带，位于 `%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\`）

```powershell
git clone <your-fork-url>
cd dualsync
Copy-Item config.example.json config.json   # 可选：程序首次启动也会自己生成
.\build.ps1
.\DualSync.exe
```

浏览器打开 `http://127.0.0.1:8791`。改完代码重新执行 `.\build.ps1` 即可，`-Clean` 会先删掉旧 exe。

**验证清单**（提 PR 前至少跑一遍）：

```powershell
.\build.ps1
.\DualSync.exe --silent
curl.exe --noproxy "*" http://127.0.0.1:8791/api/ping
```

注意最后一行的 `--noproxy "*"`：如果机器设了系统代理，不带这个参数会把 `127.0.0.1` 转发出去得到 502。程序内部已经显式设置 `Proxy = null`，但命令行验证时要自己绕开。

## 代码约定

这几条是项目特有的，踩过坑，请务必遵守：

1. **`.cs` 与 `.ps1` 必须保存为 UTF-8 with BOM**。Windows PowerShell 5.1 和 `csc.exe` 依赖 BOM 正确读取中文；去掉 BOM 会直接编译报错。`.gitattributes` 已把这两个扩展名标成 `-text`，Git 不会做转换。
2. **C# 5 语法**，只能用系统框架程序集（`System.dll` / `System.Core.dll` / `System.Drawing.dll` / `System.Windows.Forms.dll`）。目标是「clone 下来就能编译」，不引入 NuGet 包。
3. **保持单文件**：`src/DualSync.cs` + `src/ui.html`（编译时作为嵌入资源），产物是一个 exe。不要拆成类库。
4. **WebUI 是原生 JS + Canvas**，不引入框架、不引 CDN、不发外部请求——离线可用是设计前提。
5. **曲线算法双写**：PCHIP 插值在 `DualSync.cs` 和 `ui.html` 里各有一份，改动必须同步，并保证九个采样点上两者误差 < 0.1%。
6. **默认值只有一处**：`Config.Default()`。改默认值时请同步 `config.example.json` 和 `docs/USAGE.md` 的表格，并确认「恢复默认设置」的结果与删掉 `config.json` 重启一致。
7. **界面文案只改中文源文件** `src/ui.html`；改完运行 `python tools/i18n.py` 重新生成 `src/ui.en.html`（字典在脚本顶部的 `PAIRS`，新增中文片段会被报出来，补上译文直到残留为 0）。**不要直接编辑 `ui.en.html`**，它会被下次生成覆盖。托盘菜单和对话框的文案在 `src/DualSync.cs` 的 `L` 类里。
8. **日志/状态文案只写中文模板**：调用 `Log.Write("中文模板 {0}", 参数)`，不要再手工拼接字符串；英文译文补进 `L.En`（key 就是中文模板）。`L.F()` 会自动翻译 string 类型的参数（短词、异常消息），已经渲染过的状态文本用 `Log.WriteRaw()` 避免二次翻译。新增模板后跑 `python tools/i18n_log.py --check`，CI 会拦下漏译、占位符错配和英文译文里残留的中文。
9. **版本号只改根目录 `VERSION`**：`build.ps1` 把它嵌成资源，程序运行时读取；同时更新 `CHANGELOG.md`。打 tag 时 CI 会校验 `v<VERSION>` 是否一致。
10. **本地 API 有鉴权**：写操作必须是 POST、带 `X-DualSync-Token`，且 `Host` 为回环地址。新增写接口请沿用 `WebServer` 里的统一校验，别开 GET 后门；自调用用 `HttpPostJson(..., ReadToken(), ...)`。
11. **改系统行为要写进文档**：任何新增的注册表写入、自启项、端口监听、设备改动，都要同步 [NOTICE.md](NOTICE.md)、[SECURITY.md](SECURITY.md) 和 README 的「它对系统做了什么」一节。

## 不要提交的文件

`.gitignore` 已经排除，但请再确认一次：

- `config.json`（含你本机的音频端点 ID 和声卡名）
- `DualSync.exe`（二进制走 GitHub Release，CI 自动构建）
- `*.log`、`app.lock`、`port.txt`、`token`、`.workbuddy/`、编辑器配置

## 提交 PR

- 一个 PR 只做一件事，标题写清楚改了什么、为什么。
- 关联对应的 issue；没有 issue 也行，在描述里写清复现场景。
- 说明测试环境（Windows 版本、手柄型号、USB 还是蓝牙）和验证步骤。
- 不要顺手格式化整个文件，diff 越短越容易合并。

## 行为准则

对事不对人，不要求你是 Windows 音频方面的专家。报告问题的人比修问题的人同样重要。维护者可能会因为「保持绿色单文件、低占用」这个定位而拒绝一些合理但会显著增加体积或依赖的改动，这不是否定你的工作，会在 PR 里说明理由。
