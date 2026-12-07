#!/usr/bin/env python3
"""动效守卫：时长/缓动必须走 M3 token，且液态玻璃豁免区之外不得散写。

用法：
    python tools/check_motion.py             # 全量检查，有违规时退出码 1
    python tools/check_motion.py --root .    # 指定仓库根（默认按脚本位置推断）
    python tools/check_motion.py -v          # 列出每个文件的命中行（默认只列违规）

只依赖 Python 标准库，不引入任何第三方包，也不占用 Gradle 构建时间。

检查项（扫描 app/src/main/java 下的 .kt）：
  1. 裸写的动画时长：`duration = 220` / `.setDuration(300)` / `tween(300)` / `tween(durationMillis = 300)`
     —— 必须改为 `Motion.duration(context, R.integer.motion_*)` 或直接引用 `@integer/motion_*`；
  2. 非 M3 的 Framework 缓动：`DecelerateInterpolator` / `OvershootInterpolator` / `BounceInterpolator` 等
     —— 必须用 `Motion.emphasizedDecelerate/emphasizedAccelerate/standard`
     （或 `@interpolator/m3_*`）；
  3. `crossfade(false)`：图片加载关掉淡入属于「硬替换」，背景图换色会闪；
  4. Compose `spring(...)` / `tween(...)` 只允许出现在液态玻璃豁免区。

豁免区（AGENTS.md 第 5 节明确的范围）：
  - app/src/main/java/com/lanhang/lite/ui/navigation/liquid/   液态玻璃底栏内部实现
  - app/src/main/java/com/lanhang/lite/ui/navigation/LiquidGlassBottomBar.kt  底栏本体
  - app/src/main/java/com/lanhang/lite/moments/LiquidGlassFab.kt 同款玻璃悬浮按钮
  - app/src/main/java/com/lanhang/lite/ui/Motion.kt              动效统一出口本身
"""

from __future__ import annotations

import argparse
import re
import sys
from dataclasses import dataclass
from pathlib import Path

# 豁免区：按路径片段匹配（相对 app/src/main/java/com/lanhang/lite/）
EXEMPT_SUBSTRINGS = (
    "ui/navigation/liquid/",
    "ui/navigation/LiquidGlassBottomBar.kt",
    "moments/LiquidGlassFab.kt",
    "ui/Motion.kt",
)

# duration = 220 / .setDuration(300)
RAW_DURATION_RE = re.compile(
    r"(?<![\w.])(?:duration\s*=\s*|durationMillis\s*=\s*|\.setDuration\s*\(\s*)(\d+)"
)
# tween(300) / tween(durationMillis = 300) / tween<Float>(300)
TWEEN_RE = re.compile(r"\btween\s*(?:<[^>]*>)?\s*\(\s*(?:durationMillis\s*=\s*)?(\d+)")
# Compose spring(...)
SPRING_RE = re.compile(r"\bspring\s*\(")
# Framework 遗留缓动
LEGACY_EASING_RE = re.compile(
    r"\b(DecelerateInterpolator|AccelerateInterpolator|OvershootInterpolator|"
    r"BounceInterpolator|AnticipateInterpolator|AnticipateOvershootInterpolator|"
    r"CycleInterpolator|LinearInterpolator)\s*\("
)
# 图片硬替换
CROSSFADE_OFF_RE = re.compile(r"crossfade\s*\(\s*false\s*\)")

SCAN_SUFFIXES = (".kt",)

IGNORED_DIRS = {"build", ".gradle", ".git", ".workbuddy", "decompiled", "tools", "_pocketdiary", "_backdrop"}


@dataclass
class Violation:
    path: Path
    line: int
    rule: str
    text: str

    def render(self, root: Path) -> str:
        try:
            rel = self.path.relative_to(root)
        except ValueError:
            rel = self.path
        return f"{rel}:{self.line}  [{self.rule}]  {self.text.strip()}"


def is_exempt(rel_posix: str) -> bool:
    return any(marker in rel_posix for marker in EXEMPT_SUBSTRINGS)


def scan_file(path: Path, rel_posix: str) -> list[Violation]:
    out: list[Violation] = []
    try:
        lines = path.read_text(encoding="utf-8").splitlines()
    except (OSError, UnicodeDecodeError):
        return out

    exempt = is_exempt(rel_posix)
    for idx, line in enumerate(lines, start=1):
        stripped = line.strip()
        if stripped.startswith("//") or stripped.startswith("*"):
            continue
        # 跳过注释尾部（简单处理：行内 // 之后不参与判定）
        code = line.split("//", 1)[0]

        for m in RAW_DURATION_RE.finditer(code):
            if int(m.group(1)) == 0:
                continue  # 0 表示无动画，不视为违规
            out.append(Violation(path, idx, "裸写时长→用 @integer/motion_*", line))

        for m in TWEEN_RE.finditer(code):
            if exempt:
                continue
            out.append(Violation(path, idx, "Compose tween 裸写时长→用 motion token", line))

        if not exempt and SPRING_RE.search(code):
            out.append(Violation(path, idx, "spring() 仅限液态玻璃豁免区", line))

        if LEGACY_EASING_RE.search(code):
            out.append(Violation(path, idx, "非 M3 缓动→用 Motion.* / @interpolator/m3_*", line))

        if CROSSFADE_OFF_RE.search(code):
            out.append(Violation(path, idx, "crossfade(false)→硬替换，改 true", line))

    return out


def main() -> int:
    parser = argparse.ArgumentParser(description="动效 token / 缓动守卫")
    parser.add_argument("--root", default=None, help="仓库根目录（默认按脚本位置推断）")
    parser.add_argument("-v", "--verbose", action="store_true", help="列出扫描范围与豁免文件")
    args = parser.parse_args()

    root = Path(args.root).resolve() if args.root else Path(__file__).resolve().parent.parent
    java_root = root / "app" / "src" / "main" / "java"
    if not java_root.is_dir():
        print(f"[motion] 找不到源码目录：{java_root}", file=sys.stderr)
        return 2

    violations: list[Violation] = []
    scanned = 0
    exempted = 0
    for path in sorted(java_root.rglob("*")):
        if path.suffix not in SCAN_SUFFIXES or not path.is_file():
            continue
        if any(part in IGNORED_DIRS for part in path.parts):
            continue
        rel = path.relative_to(java_root).as_posix()
        scanned += 1
        if is_exempt(rel):
            exempted += 1
            if args.verbose:
                print(f"[motion] 豁免：{rel}")
        violations.extend(scan_file(path, rel))

    if violations:
        print(f"[motion] 发现 {len(violations)} 处违规（扫描 {scanned} 个 Kotlin 文件，豁免 {exempted} 个）：")
        for v in violations:
            print("  " + v.render(root))
        print("\n口径见 AGENTS.md 第 5 节「动效统一 Material Design 3 Motion」：")
        print("  时长 → Motion.duration(context, R.integer.motion_*)")
        print("  缓动 → Motion.emphasizedDecelerate / emphasizedAccelerate / standard")
        return 1

    print(f"[motion] 通过：扫描 {scanned} 个 Kotlin 文件，豁免 {exempted} 个，0 处违规。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
