#!/usr/bin/env python3
"""死代码守卫：未引用的资源 / 字符串 / 函数，一律报错。

用法：
    python tools/check_dead_code.py            # 全量检查，有命中时退出码 1
    python tools/check_dead_code.py --root .   # 指定仓库根（默认按脚本位置推断）

只依赖 Python 标准库。

为什么需要它：2026-10-31 做了一次全量审计，手工脚本查出 10 条废弃文案 + 1 个死函数 +
2 处恒真/恒假分支 —— 这些都不是编译器能全抓到的（Kotlin 不会对 public 函数、资源引用告警）。
把审计口径固化成脚本，以后每次改动都能复查。

检查项：
  1. **未引用资源**：res 下的 drawable/layout/menu/xml/anim/mipmap 文件，按三种方式匹配引用
     —— `R.<type>.<name>`、`@<type>/<name>`、以及 ViewBinding 生成的 `<Name>Binding`；
  2. **未引用字符串**：values/strings.xml 里的每一条（同时统计 engine 模块，引擎层的错误文案
     在那里被引用，只看 app 会误报一大片）；
  3. **只声明未调用的函数**：全仓库出现次数为 1 的 `fun`（已排除 `import` 行，
     否则「只有 import 在用」会被当成有引用）。

不做的事：不代替 Android Lint（它还会查 unused id、unused attr 等），这里只覆盖
2026-10-31 审计里真正出过问题、且误报率可控的三类。
"""

from __future__ import annotations

import argparse
import os
import re
import sys

# ViewBinding 会把 activity_main 变成 ActivityMainBinding
def camel(name: str) -> str:
    return "".join(w.capitalize() for w in name.split("_"))


RES_TYPES = ("drawable", "layout", "menu", "xml", "anim", "mipmap")


def collect(root: str) -> tuple[str, dict[str, str]]:
    """返回（去掉 import 行的全仓库文本, 每个 kt 文件去掉 import 后的文本）"""
    blobs: dict[str, str] = {}
    for base in ("app/src", "engine/src"):
        base_dir = os.path.join(root, base)
        for dirpath, _, files in os.walk(base_dir):
            for f in files:
                if not f.endswith((".kt", ".java", ".xml")):
                    continue
                path = os.path.join(dirpath, f)
                try:
                    text = open(path, encoding="utf-8", errors="ignore").read()
                except OSError:
                    continue
                blobs[path] = text
    joined = "\n".join(blobs.values())
    no_import = "\n".join(
        "\n".join(l for l in t.split("\n") if not l.strip().startswith("import "))
        for t in blobs.values()
    )
    return joined, no_import, blobs


def check_resources(root: str, blob: str) -> list[str]:
    problems = []
    for src in ("main", "im", "lite"):
        res_root = os.path.join(root, "app/src", src, "res")
        if not os.path.isdir(res_root):
            continue
        for entry in sorted(os.listdir(res_root)):
            kind = entry.split("-")[0]
            if kind not in RES_TYPES:
                continue
            folder = os.path.join(res_root, entry)
            if not os.path.isdir(folder):
                continue
            for f in sorted(os.listdir(folder)):
                name = os.path.splitext(f)[0]
                hits = [f"R.{kind}.{name}", f"@{kind}/{name}"]
                if kind == "layout":
                    hits.append(f"{camel(name)}Binding")
                if not any(h in blob for h in hits):
                    problems.append(f"未引用资源  res/{entry}/{f}")
    return problems


def check_strings(root: str, blob: str) -> list[str]:
    problems = []
    path = os.path.join(root, "app/src/main/res/values/strings.xml")
    if not os.path.isfile(path):
        return problems
    text = open(path, encoding="utf-8").read()
    for name in re.findall(r'<string name="([^"]+)"', text):
        if f"@string/{name}" not in blob and f"R.string.{name}" not in blob:
            problems.append(f"未引用文案  strings.xml: {name}")
    return problems


FUN_DECL = re.compile(
    r"^(?:@\w+\s*)?(?:internal |private |public )?(?:inline |suspend |operator )*fun\s+"
    r"(?:<[^>]+>\s*)?(?:[A-Za-z_][\w.<>?, ]*\.)?([A-Za-z_]\w*)\s*\(",
    re.M,
)


def check_functions(no_import: str) -> list[str]:
    problems = []
    for name in sorted(set(FUN_DECL.findall(no_import))):
        if len(name) <= 4:
            # 太短的名字（如 dp / id）在字符串里会撞，误报率不可控
            continue
        if len(re.findall(r"\b" + re.escape(name) + r"\b", no_import)) <= 1:
            problems.append(f"只声明未调用  fun {name}()")
    return problems


def main() -> int:
    parser = argparse.ArgumentParser(add_help=True)
    parser.add_argument("--root", default=os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    args = parser.parse_args()
    root = os.path.abspath(args.root)

    blob, no_import, blobs = collect(root)
    problems = []
    problems += check_resources(root, blob)
    problems += check_strings(root, blob)
    problems += check_functions(no_import)

    if problems:
        print(f"[dead-code] 发现 {len(problems)} 处疑似死代码（扫描 {len(blobs)} 个文件）：")
        for p in problems:
            print("  " + p)
        print("\n口径：资源/文案删掉同时改引用；函数确实没用就删除，别留 '以后可能用得上'。")
        return 1

    print(f"[dead-code] 通过：扫描 {len(blobs)} 个文件，0 处未引用资源/文案/函数。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
