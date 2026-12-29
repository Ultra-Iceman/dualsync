## 改了什么

一句话说明，以及为什么需要这个改动。关联 issue：`Closes #`

## 测试环境

| 项 | 值 |
| --- | --- |
| Windows 版本 | |
| 手柄 / 连接方式 | |
| 编译命令 | `.\build.ps1` |

## 验证步骤

```powershell
.\build.ps1
.\DualSync.exe --silent
curl.exe --noproxy "*" http://127.0.0.1:8791/api/ping
```

实际观察到的结果：

## 提交前自查

- [ ] `.\build.ps1` 编译通过，exe 能启动、托盘和 WebUI 都正常
- [ ] `.cs` / `.ps1` 仍是 **UTF-8 with BOM**（没被编辑器偷偷去掉）
- [ ] 没有提交 `config.json`、`DualSync.exe`、`*.log` 或编辑器配置
- [ ] 如果改了 `Config.Default()`：已同步 `config.example.json` 与 `docs/USAGE.md` 的默认值表
- [ ] 如果改了曲线插值：C# 与 WebUI 两份实现都改了，九个采样点误差 < 0.1%
- [ ] 如果改了端口、自启、注册表、设备切换等行为：已同步 `NOTICE.md`、`SECURITY.md` 与 README 的系统改动一节
- [ ] 如果改了用户可见行为：已更新 `CHANGELOG.md` 的 Unreleased 段
- [ ] 如果改了界面中文文案：已运行 `python tools/i18n.py`，`ui.en.html` 已重新生成且中文残留为 0
- [ ] 如果新增/改了日志或状态文案：已运行 `python tools/i18n_log.py --check`，字典无缺失与占位符错配
- [ ] 如果改了版本号：`VERSION` 与 `CHANGELOG.md` 一致
- [ ] 新增/修改写接口时沿用了 POST + token 校验，没有开 GET 后门
- [ ] diff 里没有顺手格式化整个文件
