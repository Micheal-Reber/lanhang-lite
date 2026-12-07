#!/usr/bin/env python3
"""语言包装守卫：每个 Activity 必须重写 attachBaseContext 走 LocaleHelper.wrap。

用法：
    python tools/check_locale_wrap.py            # 有遗漏时退出码 1
    python tools/check_locale_wrap.py --root .   # 指定仓库根

只依赖 Python 标准库。

为什么需要这个守卫：
    本项目的界面语言**不用**系统的 per-app locale（`AppCompatDelegate.setApplicationLocales`，
    切换时会有约 0.4s 纯黑 relaunch 帧），而是给每个 Activity 的 base context 包一层
    `createConfigurationContext`（见 `core/LocaleHelper`）。这套方案是"每个入口自己包"，
    漏一个 Activity 不会编译失败、不会崩、日志也没有痕迹——表现是**该页面一直用系统语言**：

        系统英文 + App 内选中文 → 其它页面中文，漏包的那页全英文

    2026-10-25 `PublishMomentActivity` 就是这么漏的（发表页只有英文），所以补了本检查。

判定：
    - 源文件里出现 Activity 继承（AppCompatActivity / FragmentActivity / ComponentActivity /
      AppCompat 任意子类）或 Activity 直接调用的 `setContentView(`，就要求同文件出现
      `LocaleHelper.wrap(`。
    - `setContentView` 只认不带接收者的写法（Activity 里的惯例）：`dialog.setContentView(...)`
      是 Dialog 的用法，出现在 Fragment 里不代表这是页面（课表选周 BottomSheet 曾因此误报）。
    - 不解析 Kotlin 语法，只看文本特征，宁可少报也不误报：
      自定义基类请在 `IGNORED` 里登记，或直接在基类里 wrap（子类自然继承）。
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

ACTIVITY_RE = re.compile(
    r"class\s+(\w+)\s*(?:<[^>]*>)?\s*(?:\([^)]*\))?\s*:\s*"
    r"([A-Za-z_][\w.]*Activity)\s*\(",
)
SET_CONTENT_RE = re.compile(r"(?<![.\w])setContentView\s*\(")
WRAP_RE = re.compile(r"LocaleHelper\.wrap\s*\(")

# 已经在自己内部处理语言、不继承 Activity 的文件（相对 app/src/main/java 的路径片段）
IGNORED = {
    # 小部件渲染：各处已显式 LocaleHelper.wrap(appContext) 后再渲染
    "widget/ScheduleWidgetRenderer.kt",
}

DEFAULT_SRC = "app/src/main/java"


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", default=None, help="仓库根，默认按脚本位置推断")
    args = parser.parse_args()

    root = Path(args.root).resolve() if args.root else Path(__file__).resolve().parent.parent
    src = root / DEFAULT_SRC
    if not src.is_dir():
        print(f"找不到源码目录：{src}")
        return 1

    errors: list[str] = []
    checked = 0

    for path in sorted(src.rglob("*.kt")):
        rel = path.relative_to(src).as_posix()
        if rel in IGNORED:
            continue
        text = path.read_text(encoding="utf-8", errors="replace")

        is_activity = bool(ACTIVITY_RE.search(text)) or bool(SET_CONTENT_RE.search(text))
        if not is_activity:
            continue

        checked += 1
        if not WRAP_RE.search(text):
            name = ACTIVITY_RE.search(text)
            label = f"{name.group(1)}（{name.group(2)}）" if name else "含 setContentView 的页面"
            errors.append(
                f"{rel}: {label} 没有 LocaleHelper.wrap —— 该页面会一直用系统语言，"
                f"App 内切换语言时此处不跟随。\n"
                f"    修法：override fun attachBaseContext(newBase: Context) {{\n"
                f"              super.attachBaseContext(LocaleHelper.wrap(newBase))\n"
                f"          }}"
            )

    print(f"检查 {checked} 个页面（Activity / setContentView）")
    if errors:
        print(f"\n发现 {len(errors)} 处语言包装缺失：\n")
        for err in errors:
            print(f"  ✗ {err}\n")
        return 1

    print("✓ 所有页面都已包 LocaleHelper.wrap")
    return 0


if __name__ == "__main__":
    sys.exit(main())
