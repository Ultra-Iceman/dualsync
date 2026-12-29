# DualSync

Sync the **controller's built-in speaker volume** with the **Windows default playback device**, and stop Windows from silently making the controller the default output every time it reconnects.

One portable exe, no installer, no administrator rights, no telemetry, no third-party dependencies. The settings UI is a built-in web page bound to `127.0.0.1` only.

> **Unofficial project.** DualSync is not affiliated with, endorsed by, sponsored by, or authorized by Sony Interactive Entertainment. "DualSense" and "PlayStation" are trademarks of their respective owners and are used here only descriptively. See [NOTICE.md](NOTICE.md).
>
> **Bilingual UI (中文 / English).** It follows the system language by default; the switch is in the top-right corner of the settings page and also applies to the tray menu and dialogs. Runtime logs (`app.log`), the in-page log panel and the diagnostic report follow the same language; entries already written keep the language they were produced in.

[中文](README.md) · [Usage](docs/USAGE.md) · [Technical details](docs/TECHNICAL.md) · [FAQ](docs/FAQ.md) · [Security](SECURITY.md) · [Contributing](CONTRIBUTING.md)

---

## The problem

Windows exposes a controller as audio endpoints that have nothing to do with each other. Your volume keys control the **default playback device** (your speakers), while game audio sent to the controller goes to a **separate controller endpoint**. There is no built-in way to link the two.

DualSync runs in the background (150 ms polling by default) and maps the former onto the latter through a configurable curve. Measured CPU usage is 0.1%–0.4% of a single core; Task Manager shows 0%.

It also fixes a second annoyance: Windows persists the last default device per endpoint. Once you set the controller as default to use its headphone jack, reconnecting it later — even without headphones — makes Windows restore it as default, so audio comes out of the tiny controller speaker instead of your speakers.

## Quick start

```
Double-click DualSync.exe
```

Your browser opens `http://127.0.0.1:8791`. Four one-click actions sit at the top of the page. The tray icon: **left-click** opens the UI, **right-click** shows the same actions.

| Argument | Effect |
| --- | --- |
| *(none)* | Start and open the settings UI |
| `--silent` | Start without opening a browser (used by autostart) |
| `--uninstall` | Disable autostart, remove all data, show a confirmation dialog |
| `--help` | About dialog |

## Download and verification

Download `DualSync.exe` from GitHub Releases (currently **v2.11.1**); every release ships a `SHA256SUMS.txt`.

```powershell
(Get-FileHash .\DualSync.exe -Algorithm SHA256).Hash
```

The exe is **not code-signed**, so SmartScreen may show "Unknown publisher" on first run, and a few antivirus products may flag the combination of autostart, global hotkeys and a local HTTP listener. CI builds the release artifact with `build.ps1` on a clean `windows-latest` runner, and you can always [build it yourself](#build-from-source).

## One-click actions

| Action | What it does |
| --- | --- |
| **Listen on controller** | Switch the default playback device to the controller and restore the remembered volume |
| **Switch back to speakers** | Switch to the preferred device, shown in the button subtitle |
| **Pause sync** | Stop following; the controller volume stays where it is |
| **Resync now** | Force one alignment after a device switch |

`Ctrl+Alt+D` toggles between the two outputs; `Ctrl+Alt+P` pauses/resumes sync (both fall back to candidate keys if already taken). Switching only changes the default **console** and **multimedia** devices — the default **communications** device is left alone, so voice chat routing is unaffected.

## Default-device guard

The guard checks only at two moments and stays completely passive otherwise:

| Moment | Action |
| --- | --- |
| Controller just connected | An 8-second window; if the default device becomes the controller, switch back, at most 3 attempts |
| Controller just disconnected | After 1.2 s, switch back if the default did not recover |

It is **event-triggered on purpose**: continuously enforcing would undo your manual choice within 150 ms. A default device you pick yourself is never overridden. The preferred device is learned automatically and can be pinned manually.

## What it changes on your system

All of the following is listed explicitly because the combination can look suspicious to security software:

| Item / behavior | When | Cleanup |
| --- | --- | --- |
| `config.json` next to the exe | Created at runtime | `--uninstall` or delete |
| `%LOCALAPPDATA%\DualSync\`: logs, `app.lock`, `port.txt`, `token` | At runtime (`token` is a per-launch random local API credential, deleted on exit) | `--uninstall` or delete the folder |
| Startup folder `DualSync.lnk` + `HKCU\...\Run` value `DualSync` | **Only when autostart is enabled** | Turn autostart off, or `--uninstall` |
| Two system-wide hotkeys (`RegisterHotKey`) | When hotkeys are enabled; released on exit | Disable the switches |
| Local HTTP listener on `127.0.0.1:8791` | While running | Exit the program |
| Default playback device | One-click switch / hotkey / guard | Switch back manually, or disable the guard |

Other than that: **no other registry writes, no service, no process injection, no admin rights, no network requests, no telemetry.** Logs are capped at 512 KB (256 KB × 2 generations) and produce 0 bytes/sec while idle.

> Security note (since v2.11.0): write endpoints require **POST + same-origin + a per-launch random token**, and `Host` is restricted to loopback addresses, so browser cross-site requests and DNS rebinding are blocked. Any **local process** can still read the token file and call the API — an accepted boundary, see [SECURITY.md](SECURITY.md). Avoid long-running use in shared or multi-user sessions.

## Known limitations

1. The controller endpoint does not support writing the mute flag; muting is implemented by setting volume to zero.
2. When the controller itself is the default playback device, writes are skipped to avoid a self-reference loop.
3. **It cannot detect whether headphones are plugged into the controller's 3.5 mm jack.** Detection happens inside the controller firmware; endpoint count, ID and FormFactor never change on the Windows side. There is no "auto-switch on headphone plug" mode.
4. It does **not** capture and forward audio sent to the controller endpoint. Capture-point ambiguity, clock drift between two devices, and 30–80 ms latency make this impractical — see the [FAQ](docs/FAQ.md).
5. Changing the default device relies on the **undocumented `IPolicyConfig::SetDefaultEndpoint` interface**, because Windows offers no public API for it. It may stop working after an OS update. On failure the program logs it, stops retrying, and never reports false success; use the tray/hotkey to switch manually.
6. The guard is event-triggered, not a continuous enforcer; it also does nothing at startup if the controller is already the default (you are probably using headphones).
7. A few games set controller volume through private HID reports and may fight the anti-tamper feature — turn that off if so.

## Build from source

No SDK needed; uses the C# compiler shipped with Windows:

```powershell
.\build.ps1
```

Sources: `src/DualSync.cs` (C# 5) and `src/ui.html` (embedded as a resource at compile time). `.cs` and `.ps1` files **must be UTF-8 with BOM**. See [CONTRIBUTING.md](CONTRIBUTING.md).

## Documentation

| Doc | Contents |
| --- | --- |
| [USAGE.md](docs/USAGE.md) | All settings, curve editor, tray menu, import/export, developer options |
| [TECHNICAL.md](docs/TECHNICAL.md) | CoreAudio internals, undocumented interface, guard logic, benchmarks, cleanup |
| [FAQ.md](docs/FAQ.md) | Headphones, why audio forwarding is not implemented, autostart, false positives |
| [DEVNOTES.md](docs/DEVNOTES.md) | Development notes and single-machine measurements |
| [SECURITY.md](SECURITY.md) | Threat model, known boundaries, vulnerability reporting |
| [NOTICE.md](NOTICE.md) | Trademarks, non-affiliation, undocumented-interface disclaimer |

## Contributing

Device compatibility reports, translation review and additional languages, match patterns for other controllers, documentation fixes and security hardening are all welcome — see [CONTRIBUTING.md](CONTRIBUTING.md). For bugs, please attach the `DualSync-diag.json` produced by *Developer options → Download report* (remove any device names you would rather not publish first).

## License and disclaimer

Licensed under **MIT**; see [`LICENSE`](LICENSE). Trademark, non-affiliation and undocumented-Windows-interface disclaimers are in [NOTICE.md](NOTICE.md).

Provided "as is", without warranty of any kind. Using undocumented system interfaces and modifying system volume or default devices is at your own risk.
