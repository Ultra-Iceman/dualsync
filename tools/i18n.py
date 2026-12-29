# -*- coding: utf-8 -*-
"""
从 src/ui.html 生成 src/ui.en.html。

设计取舍：中文版 ui.html 是唯一的手写源文件，英文版是它的一份"翻译视图"。
运行时服务端按 config.lang 返回其中一份资源，因此不需要改动 HTML 结构、
也不需要给每个节点加 data-i18n —— 改了中文版后重新跑一次本脚本即可。

用法：
    python tools/i18n.py            # 生成并报告未翻译的中文片段
    python tools/i18n.py --check    # 只检查，不写文件（供 CI 使用）

替换按 key 长度降序进行，避免短词先被替换掉而破坏长句。
"""
import io
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, 'src', 'ui.html')
DST = os.path.join(ROOT, 'src', 'ui.en.html')

PAIRS = r"""
手柄扬声器跟随系统默认播放设备|Controller speaker follows the Windows default playback device
连接中…|Connecting…
同步源|Sync source
默认播放设备|default playback device
同步目标|Sync target
手柄扬声器|controller speaker
一键操作|Quick actions
用手柄听|Listen on controller
切默认设备|switch default device
还原记忆音量|restore remembered volume
切回外放|Switch back to speakers
暂停同步|Pause sync
不退出程序|keeps running
立即重新同步|Resync now
切设备后强制对齐一次|force an alignment after a device switch
同步设置|Sync settings
音量倍数|Volume multiplier
手柄喇叭偏轻时调大|raise this if the controller speaker is too quiet
采样间隔|Polling interval
越小越跟手|lower is more responsive
极灵敏|very responsive
推荐|recommended
省电|low power
端点匹配|Endpoint match
正则，可换成其它手柄|regex; change it for other controllers
防篡改|Anti-tamper
游戏改动手柄音量时拉回|pull back when a game changes controller volume
静音联动|Mute sync
系统静音时手柄归零|set controller volume to zero when the system is muted
手柄喇叭静音|Mute controller speaker
默认设备换成耳机时，手柄不发声|stay silent when the default device becomes headphones
自动（按设备形态判断）|Auto (by device form factor)
强制静音手柄|Always mute controller
关闭|Off
开机自启|Start with Windows
写一个启动文件夹快捷方式|creates a Startup folder shortcut
记忆手柄音量|Remember controller volume
手柄当默认设备时记住你调的音量|remember the volume you set while the controller is the default device
全局热键|Global hotkey
暂停|pause
恢复|resume
默认设备守卫|Default-device guard
手柄重连时不让|prevent Windows from
把手柄抢成默认设备|making the controller the default device on reconnect
首选设备|Preferred device
手柄之外，声音该落在哪台设备上|where audio should go when it is not the controller
刷新|Refresh
一键切换|One-click switch
在手柄与首选设备之间切换|switch between the controller and the preferred device
立即切换|Switch now
会记住「上次用的默认播放设备」。为了用手柄插耳机而把它设成默认之后，手柄下次一连上|remembers the last default playback device. Once you set the controller as default to use its headphone jack, the next time it connects
（哪怕没插耳机）系统就会把默认设备抢回去，声音跑到手柄喇叭上。守卫只在这两个时刻各看一眼：|(even without headphones) Windows makes it the default again and audio comes out of the tiny controller speaker. The guard checks only at these two moments:
手柄刚连上|controller just connected
手柄刚断开|controller just disconnected
；看到默认设备落在手柄身上就切回上面的首选设备。|; if the default device lands on the controller, switch back to the preferred device above.
其余时间完全不插手|It stays completely passive the rest of the time
你手动把默认设备改成手柄（要用耳机）时，它不会被推翻。|A default device you pick manually (to use headphones) is never overridden.
手动模式|Manual mode
目标设备|Target device
直接改这个设备的音量|change this device's volume directly
音量|Volume
拖动即生效|applies as you drag
手动模式直接改「设备本身的音量」，不经过映射曲线和倍数。调手柄时会自动暂停自动同步，|Manual mode changes the device's own volume, bypassing the curve and multiplier. Adjusting the controller automatically pauses sync,
想让手柄重新跟随系统就点「立即重新同步」或按|click Resync now or press
音量映射曲线|Volume mapping curve
启用自定义曲线|Enable custom curve
低音不吵、高音更足|quieter lows, fuller highs
线性|Linear
压低低音|Soften lows
强压低音|Heavy low cut
曲线|Curve
低音更响|Louder lows
横轴|X-axis
系统音量，纵轴|system volume, Y-axis
手柄输出。拖动节点改曲线，双击空白处加节点，右键节点删除。|controller output. Drag nodes to edit, double-click empty space to add one, right-click a node to remove it.
保存并应用|Save and apply
导出设置|Export settings
导入设置|Import settings
恢复默认|Restore defaults
日志|Log
清理并卸载|Clean up and uninstall
退出|Exit
开发者选项|Developer options
展开|Expand
日志写入磁盘|Write log to disk
关掉只留内存，界面照常可见|off keeps it in memory only; the UI log still works
详细日志|Verbose log
记录每次配置变更与动作|log every config change and action
诊断信息|Diagnostics
资源|Resources
单轮耗时|Time per cycle
日志占用|Log size
读取|Reading
下载报告|Download report
播放端点列表|Playback endpoint list
标出命中正则的那一个|marks the one matching the regex
列出全部端点|list all endpoints
强制重新枚举|Force re-enumeration
换了设备没被认出时用|use when a newly plugged device is not detected
重新探测端点|re-probe endpoints
立刻按「手柄刚连上」的规则检查一次|run the controller-just-connected check once now
运行一次|Run once
托盘图标|Tray icon
颜色和任务栏不一致时点一下重画|redraw when the icon color does not match the taskbar
立即重绘|Repaint now
运行日志|Runtime log
绿色运行|Portable
配置存于|Settings live in
同目录的|next to the exe
，移动文件夹后设置跟随|; moving the folder keeps your settings
运行数据（日志|Runtime data (logs
锁|lock
端口）在|port) lives in
，卸载时一并清理|; removed on uninstall
最近一次服务端配置：首选设备下拉回填用|last server config: used to repopulate the preferred-device dropdown
用户本次改过「首选设备」|the user changed Preferred device in this session
设备名太长（|device name too long (
扬声器|Speakers
），侧栏里会折成四行，显示时精简一下|) wraps to four lines in the sidebar, so shorten it for display
耳机|Headphones
耳麦|Headset
未识别|Unknown
线路输出|Line out
麦克风|Microphone
听筒|Handset
数字直通|Digital passthrough
当前默认设备形态：|Current default device form factor:
手柄静音中|controller muted
记忆音量|Remembered volume
热键的实际状态（比开关本身更能说明问题）|actual hotkey state (more telling than the toggle itself)
已关闭|Off
已记住|Remembered
手柄当前是默认设备|controller is currently the default device
还没有记录|nothing recorded yet
已注册|Registered
注册失败|Registration failed
候选键都被占用|all candidate keys are taken
手柄重连可能被系统抢成默认设备|reconnecting may let Windows make the controller default again
已开启|On
手柄重连|on controller connect
断开时自动切回首选设备|switch back to the preferred device on disconnect
还没有首选设备，正常用一次外放就会记住|no preferred device yet; it is learned the next time you use speakers
当前：|Current:
（使用中）|(in use)
还没有学到首选设备|no preferred device learned yet
热键已关闭|Hotkeys disabled
手柄|controller
外放互切|toggle outputs
热键注册失败|Hotkey registration failed
一键操作区的状态：手柄是默认设备？外放是？还是别的设备？|Quick-action state: is the controller, the speakers, or something else the default device?
还没有首选设备|no preferred device yet
恢复同步|Resume sync
当前：声音走手柄（插耳机）|Current: audio on controller (headphones)
当前：声音走外放|Current: audio on speakers
当前：默认设备是其它设备|Current: default device is something else
当前：手柄未连接|Current: controller not connected
（未找到默认设备）|(no default device found)
（手柄未连接）|(controller not connected)
已静音|Muted
未连接|Disconnected
已停止|Stopped
已暂停|Paused
运行中|Running
等待手柄|Waiting for controller
页面在后台时画布看不见，不必重绘|the canvas is hidden in a background tab, no need to redraw
日志框只在内容真的变了时重建：每|rebuild the log box only when its content actually changed: every
重建几百个节点会明显吃|rebuilding hundreds of nodes noticeably eats
曲线点从服务端回填（拖动中或本地有未下发修改时不覆盖）|curve points come from the server (do not overwrite while dragging or with pending local edits)
首选设备：自动模式下不下发|preferred device: not sent in auto mode
，让服务端继续自己学；手动指定才带| so the server keeps learning; only send when pinned manually
实时下发：始终保持「|live updates: always keep
个在途|in flight
个待发」，拖动滑块不刷屏也不丢最后一次| pending, so dragging neither floods nor loses the last value
已应用|Applied
失败：|Failed:
未知|Unknown
连接失败|Connection failed
默认设备：首选设备下拉|default device: preferred-device dropdown
自动记忆（跟随上次使用的外放）|Auto (follows the last speakers used)
未命名|Unnamed
当前默认|current default
一键操作：走和托盘|quick actions: use the same server-side actions as the tray
热键同一套服务端动作|and hotkeys
切换中…|Switching…
已切换|Switched
失败|Failed
音量映射曲线编辑器|Volume mapping curve editor
预设：坐标|Presets: coordinates
系统音量|system volume
手柄输出|controller output
，均为| , both
保形单调三次插值（与服务端|shape-preserving monotone cubic interpolation (same as the server
完全一致的实现）|implementation)
拆成「预备切线」和「求值」两步：画一条曲线要采样|split into prepare-tangents and evaluate steps: drawing a curve samples
次，|points,
切线只算一次，避免每帧重复分配数组导致|tangents are computed once to avoid reallocating arrays every frame, which caused
抖动|jitter
切线只算一次|compute tangents once
曲线未启用|Curve disabled
线性跟随|linear 1:1 follow
系统|system
拖动时用|while dragging use
合并重绘：一帧只画一次，节点跟手|coalesced redraw: one draw per frame, nodes stay under the cursor
拖动时最多|at most
次|times
秒下发（服务端每次都要落盘配置），比每个|second (the server writes config each time), much cheaper than every
都发省得多；|;
松手后会有一次补发，保证最终值一定到达|one final send on release guarantees the last value arrives
关键：立刻重绘，不再等下一次轮询|key: redraw immediately instead of waiting for the next poll
松手立刻定格|freeze on release
补发一次，确保最终值落到服务端|send once more to make sure the final value reaches the server
中文|Chinese
导出：服务端带|export: the server adds
直接下载|direct download
已导出|Exported
导入：选文件|import: pick a file
校验|validate
覆盖表单并下发|then repopulate the form and send
这个文件不是有效的|This file is not valid
这不是本程序导出的设置文件。|This is not a settings file exported by DualSync.
老配置没有这两项：默认开着磁盘日志、关着详细日志|old configs lack these two: disk logging defaults on, verbose defaults off
用这个文件的设置覆盖当前配置？|Overwrite the current settings with this file?
映射曲线|Mapping curve
自定义（|Custom (
个节点）| nodes)
开|On
关|Off
喇叭静音|Speaker mute
自动|Auto
强制静音|Always mute
守卫开|Guard on
守卫关|Guard off
首选设备自动记忆|Preferred device auto-learn
手动指定|Pinned manually
日志写盘|Log to disk
先把界面按导入值铺好，再一次性下发|populate the form with imported values first, then send once
已导入|Imported
直接写设备本身音量，不经过曲线|writes the device volume directly, bypassing the curve
倍数。调手柄时服务端会自动暂停自动同步。|and multiplier. Adjusting the controller makes the server pause sync automatically.
默认|Default
已写入|Written
（自动同步已暂停）|(sync auto-paused)
写入失败：|Write failed:
收起|Collapse
版本|Version
端口|Port
已运行|Uptime
秒|s
采样中…（启动后|Sampling… (available
秒出数）|s after start)
（单核，|(single core,
秒采样）|s sample)
线程|Threads
内存|Memory
（私有|(private
引擎：轮次|Engine: cycles
（含等音频服务，非|(includes waiting on the audio service, not
间隔|interval
占空比|Duty cycle
异常轮次|Anomalous cycles
日志：写盘|Log: disk
详细|verbose
共|total
行|lines
源设备：|Source:
形态|Form factor
手柄端点：|Controller endpoint:
已锁定|Locked
（耳机模式静音中）|(muted in headphone mode)
默认设备：守卫|Default device: guard
首选|Preferred
未学到|not learned
最近动作|Last action
无|None
静音|Muted
（没有可用的播放端点）|(no playback endpoints available)
读取诊断信息失败，服务可能已退出。|Could not read diagnostics; the service may have exited.
已触发|Triggered
已安排|Scheduled
已重绘|Repainted
浅色|Light
深色|Dark
版| theme
恢复默认：默认值由服务端|restore defaults: the server supplies the defaults
给出，界面只负责确认和回填|the UI only confirms and repopulates the form
把所有设置恢复为出厂默认值？|Restore all settings to factory defaults?
（当前曲线会被覆盖）|(your current curve will be overwritten)
耳机模式|Headphone mode
首选设备重新学习|Preferred device will be re-learned
开机自启保持不变，也不会动你的配置文件以外的东西。|Autostart is unchanged and nothing outside your config is touched.
当前设置不会自动备份|Current settings are not backed up automatically
想留一份就先点「导出设置」。|Click Export settings first if you want a copy.
允许|Allow
覆盖「端点匹配」输入框|overwriting the Endpoint match field
服务端回传的就是最终生效值，直接铺回表单|the server returns the final effective values, so just repopulate the form
已恢复默认|Defaults restored
退出后手柄音量将不再跟随系统，确定？|After exiting, controller volume will no longer follow the system. Continue?
程序已退出，可以关闭此页面。|The program has exited; you can close this page.
开机自启仍然保留，下次登录会重新运行。|Autostart remains enabled and will run again at next sign-in.
将关闭开机自启、删除运行日志和配置文件，然后退出。|This disables autostart, deletes logs and config, then exits.
剩下的只有这个|Only this
本身，直接删掉即可。确定？|remains — you can delete it directly. Continue?
已清理完成。|Cleanup complete.
开机自启快捷方式已删除|Autostart shortcut removed
已删除|Removed
现在可以直接删除这个|You can now delete this
了。|directly.
轮询：页面可见时|polling: when the page is visible
；切到后台|; in the background
最小化时降到|drop to
（此时没人看，少骚扰服务端）|(nobody is watching, so bother the server less)
已断开|Disconnected
手动模式的设备下拉：进页面时拉一次端点列表（不弹错误提示，失败就当空表）|manual-mode dropdown: fetch endpoints once on load (no error popup; treat failure as empty)
设备|device
""".strip().splitlines()


def build_map():
    d = {}
    for line in PAIRS:
        if '|' not in line:
            continue
        zh, en = line.split('|', 1)
        d[zh.strip()] = en.strip()
    return d


def translate(text, mapping):
    for zh in sorted(mapping, key=len, reverse=True):
        text = text.replace(zh, mapping[zh])
    text = text.replace('<html lang="zh-CN">', '<html lang="en">')
    return text


def remaining_chinese(text):
    frags = []
    for part in re.findall(r'[^\x00-\x7f<>"\'\n{}();,=]+', text):
        s = part.strip()
        if re.search(r'[\u4e00-\u9fff]', s) and s not in frags:
            frags.append(s)
    return frags


def main():
    src = io.open(SRC, encoding='utf-8').read()
    out = translate(src, build_map())
    left = remaining_chinese(out)
    print('dictionary entries: %d' % len(build_map()))
    print('untranslated Chinese fragments: %d' % len(left))
    for s in left:
        print('  ' + s)
    if '--check' in sys.argv:
        return 1 if left else 0
    io.open(DST, 'w', encoding='utf-8', newline='\n').write(out)
    print('written: %s (%d bytes)' % (DST, len(out.encode('utf-8'))))
    return 0


if __name__ == '__main__':
    sys.exit(main())
