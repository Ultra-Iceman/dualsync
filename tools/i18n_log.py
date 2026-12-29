# -*- coding: utf-8 -*-
"""
校验 C# 侧的日志 / 状态文本双语字典（src/DualSync.cs 里的 L.En）。

中文模板就是字典的 key，运行时由 L.F() 按当前语言选模板再填参数。
漏补一条英文，那条日志在英文界面下就会掉回中文，而且不会报编译错误，
所以需要在 CI 里静态检查：

    python tools/i18n_log.py            # 打印报告
    python tools/i18n_log.py --check   # 有问题时退出码 1（供 CI 使用）

检查项：
  1. 所有 Log.Write / Log.V / L.F / L.T 的第一个字面量（模板）都有对应英文条目；
  2. 中英模板的 {N} 占位符索引集合一致（格式子句如 {0:0.0} 也算）；
  3. 英文译文里没有残留中文；
  4. 调用里其它含中文的字面量（参数短词、三元分支）也有译文；
     PARAM_WORDS 另补上只以变量形式传入、静态扫不到的词；
  5. 字典没有重复 key。
"""
import io
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, 'src', 'DualSync.cs')

# 字典条目：{ "中文", "English" },
ENTRY = re.compile(r'^\s*\{\s*"((?:[^"\\]|\\.)*)"\s*,\s*"((?:[^"\\]|\\.)*)"\s*\}\s*,?\s*$', re.M)
# L.Pick 故意不列入：长段落直接给中英两份文本，不走字典。
CALL_START = re.compile(r'\b(?:Log\.Write|Log\.V|L\.F|L\.T)\(')
STR = re.compile(r'"((?:[^"\\]|\\.)*)"')
PLACEHOLDER = re.compile(r'\{(\d+)(?::[^}]*)?\}')
HAN = re.compile(r'[\u4e00-\u9fff]')

# 以 string 参数身份进入 L.F() 的中文短词：靠 F() 自动 T() 翻译，也必须收录。
PARAM_WORDS = [
    '浅色', '深色', '是', '否', '自动', '强制静音', '关闭', '开', '关', '无',
    '自定义', '线性', '未就绪',
    '（系统静音）', '（默认设备是耳机）',
    '没有默认播放设备', '读取系统音量失败', '目标端点失效',
    '手柄已断开', '手柄重连后系统抢回了默认设备',
]


def unescape(s):
    return s.replace(r'\"', '"').replace(r'\\', '\\').replace(r'\n', '\n')


def build_dict(text):
    d = {}
    dup = []
    for m in ENTRY.finditer(text):
        zh, en = unescape(m.group(1)), unescape(m.group(2))
        if zh in d:
            dup.append(zh)
        d[zh] = en
    return d, dup


def call_bodies(text):
    """按括号配平取出每个调用的参数串，能正确处理嵌套调用与字符串里的括号。"""
    for m in CALL_START.finditer(text):
        i, depth, in_str, esc = m.end(), 1, False, False
        while i < len(text) and depth > 0:
            c = text[i]
            if in_str:
                if esc:
                    esc = False
                elif c == '\\':
                    esc = True
                elif c == '"':
                    in_str = False
            else:
                if c == '"':
                    in_str = True
                elif c == '(':
                    depth += 1
                elif c == ')':
                    depth -= 1
            i += 1
        yield text[m.end():max(m.end(), i - 1)]


def main():
    src = io.open(SRC, encoding='utf-8-sig').read()
    d, dup = build_dict(src)

    templates, params = set(), set()
    for body in call_bodies(src):
        lits = [unescape(x) for x in STR.findall(body)]
        if lits:
            templates.add(lits[0])
        for x in lits[1:]:
            if HAN.search(x):
                params.add(x)
    templates = sorted(templates)

    missing = [t for t in templates if t not in d]
    mismatch = []
    chinese_left = []
    for zh, en in d.items():
        a, b = PLACEHOLDER.findall(zh), PLACEHOLDER.findall(en)
        if sorted(a) != sorted(b):
            mismatch.append((zh, en))
        if HAN.search(en):
            chinese_left.append((zh, en))
    words_missing = sorted(w for w in (set(PARAM_WORDS) | params) if w not in d)

    print('dictionary entries: %d' % len(d))
    print('log/state templates: %d' % len(templates))
    print('missing translations: %d' % len(missing))
    for t in missing:
        print('  MISSING  ' + t)
    print('placeholder mismatches: %d' % len(mismatch))
    for zh, en in mismatch:
        print('  MISMATCH %s  ->  %s' % (zh, en))
    print('Chinese left in English text: %d' % len(chinese_left))
    for zh, en in chinese_left:
        print('  ZH-LEFT  %s  ->  %s' % (zh, en))
    print('parameter literal words scanned: %d' % len(params))
    print('missing parameter words: %d' % len(words_missing))
    for w in words_missing:
        print('  PARAM    ' + w)
    print('duplicate keys: %d' % len(dup))
    for k in dup:
        print('  DUP      ' + k)

    bad = missing or mismatch or chinese_left or words_missing or dup
    if '--check' in sys.argv:
        return 1 if bad else 0
    return 1 if bad else 0


if __name__ == '__main__':
    sys.exit(main())
