# Notice / 声明

## 1. 商标与非关联声明（Trademarks and affiliation）

**中文**

DualSync 是一个独立的、非官方的开源项目，由社区维护。本项目与 Sony Interactive Entertainment Inc.、Sony Group Corporation 及其关联公司**没有任何关联、未获得其认可、赞助或授权**。

"DualSense"、"PlayStation" 以及相关的名称、标识、外观设计均为其各自权利人的商标或注册商标。本项目中出现这些词，仅用于**描述性地指代用户手中的硬件设备**，以及引用 Windows 音频子系统枚举出来的设备名称（例如端点匹配正则 `DualSense|Wireless Controller`）。本项目不以这些名称作为产品名，不使用其标识、配色或产品图片，也不宣称兼容性认证。

本项目的名称、图标与界面均为原创。

**English**

DualSync is an independent, unofficial open-source project. It is **not affiliated with, endorsed by, sponsored by, or authorized by** Sony Interactive Entertainment Inc., Sony Group Corporation, or any of their affiliates.

"DualSense", "PlayStation" and related names, logos and designs are trademarks or registered trademarks of their respective owners. They appear in this project solely for **descriptive purposes**: to refer to the user's hardware and to quote device names enumerated by the Windows audio subsystem (e.g. the endpoint matching pattern `DualSense|Wireless Controller`). This project does not use them as a product name, does not use their logos, trade dress or product imagery, and claims no compatibility certification.

The project name, icon and user interface are original.

---

## 2. 关于未公开的 Windows 接口（Undocumented Windows interface）

切换默认播放设备使用了音频策略服务中的内部 COM 接口 `IPolicyConfig::SetDefaultEndpoint`（CLSID `870AF99C-171D-4F9E-AF0D-E63DF40C2BC9`）。Windows 目前没有提供设置默认音频端点的公开 API。

- 该接口**未公开、未文档化**，其 GUID 与 vtable 布局来自社区公开资料；微软可能随时更改或移除它，本项目不对其可用性作任何保证。
- 本项目不分发、不反编译、不捆绑任何微软的专有代码，只在运行时调用操作系统已提供的 COM 对象。与微软之间不存在任何背书或合作关系。
- 接口失效时，程序会在日志中记录「切换默认设备失败（系统接口拒绝）」并停止重试，**不会假装成功**；此时可改用托盘菜单、热键或 Windows 设置手动切换。详见 [docs/TECHNICAL.md](docs/TECHNICAL.md)。
- 该接口只修改默认播放设备（console / multimedia），**不修改默认通信设备**。

This interface is undocumented and may stop working after a Windows update. No Microsoft proprietary code is distributed or bundled. The project calls a COM object already provided by the operating system, and is not endorsed by Microsoft.

---

## 3. 系统改动与数据（System changes and data）

程序在**用户主动开启相应功能后**才会做出以下改动，全部可逆，逐项说明见 [README.md](README.md#它对系统做了什么)：

| 改动 | 触发条件 |
| --- | --- |
| 写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `DualSync` 值、在启动文件夹创建 `DualSync.lnk` | 开启「开机自启」后 |
| 注册两个系统级全局热键（`RegisterHotKey`） | 开启「全局热键 / 一键切换热键」后 |
| 修改系统默认播放设备 | 使用一键切换、热键，或默认设备守卫触发时 |
| 在 `127.0.0.1` 上监听一个本地 HTTP 端口（默认 8791） | 程序运行时，用于内置设置界面 |

程序**不联网、不上报遥测、不收集使用数据、不需要管理员权限、不安装服务、不注入其他进程**。产生的文件只有 exe 同目录的 `config.json` 和 `%LOCALAPPDATA%\DualSync\` 下的日志、单实例锁与每次启动随机生成的本地 API 凭据 `token`（退出即删）。`DualSync.exe --uninstall` 或设置界面里的「清理并卸载」可清除全部内容。

The program makes no network requests beyond opening the local settings page in your browser, ships no telemetry, requires no administrator privileges, installs no service, and injects nothing into other processes.

---

## 4. 免责（Disclaimer）

本软件按「现状」提供，不附带任何明示或暗示的保证。使用未公开系统接口、修改系统音量与默认设备所带来的风险由使用者自行承担。代码采用 **MIT 许可**，完整条款见 [`LICENSE`](LICENSE)。

---

Copyright (c) 2026 DualSync contributors.
