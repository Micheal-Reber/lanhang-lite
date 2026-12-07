#!/usr/bin/env python3
"""未使用 import 守卫。

用法：
    python tools/check_unused_imports.py            # 有命中时退出码 1
    python tools/check_unused_imports.py --root .

只依赖 Python 标准库。

背景：Kotlin 编译器**不会**对未使用的 import 告警（IDE 才提示），
2026-10-31 审计时靠脚本才翻出 GradesFragment 里那个 `import ...ui.showEmpty`
—— 它对应的函数已经没人调用了，import 却一直留着，读代码时会误以为还在用。

判定方式：取 import 的最后一段（简单名），在**去掉 import 行后的正文**里找这个词。
误报的两类已排除：
  1. `import ... as 别名`（按别名引用，脚本按原名找不到）；
  2. 委托属性必需的 `getValue/setValue`（`by mutableStateOf(...)` 靠它们，
     代码里不会出现这两个名字）。
"""

from __future__ import annotations

import argparse
import os
import re
import sys

# 名字不出现在正文、但确实必需的 import
ALLOWLIST = {"getValue", "setValue"}


def scan(root: str) -> tuple[int, list[str]]:
    scanned = 0
    problems: list[str] = []
    for base in ("app/src", "engine/src"):
        for dirpath, _, files in os.walk(os.path.join(root, base)):
            for f in files:
                if not f.endswith(".kt"):
                    continue
                path = os.path.join(dirpath, f)
                text = open(path, encoding="utf-8", errors="ignore").read()
                lines = text.split("\n")
                body = "\n".join(l for l in lines if not l.strip().startswith("import "))
                scanned += 1
                for line in lines:
                    if not line.startswith("import "):
                        continue
                    imp = line[len("import "):].strip()
                    if imp.endswith("*") or " as " in imp:
                        continue
                    name = imp.split(".")[-1]
                    if name in ALLOWLIST:
                        continue
                    if not re.search(r"\b" + re.escape(name) + r"\b", body):
                        rel = os.path.relpath(path, root).replace("\\", "/")
                        problems.append(f"{rel}: unused import {imp}")
    return scanned, problems


def main() -> int:
    parser = argparse.ArgumentParser(add_help=True)
    parser.add_argument("--root", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    args = parser.parse_args()
    root = os.path.abspath(args.root)

    scanned, problems = scan(root)
    if problems:
        print(f"[imports] 发现 {len(problems)} 个未使用的 import（扫描 {scanned} 个 Kotlin 文件）：")
        for p in problems:
            print("  " + p)
        return 1

    print(f"[imports] 通过：扫描 {scanned} 个 Kotlin 文件，0 个未使用 import。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
