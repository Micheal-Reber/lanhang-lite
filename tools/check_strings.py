#!/usr/bin/env python3
"""资源文案守卫：多语言键集、格式占位符、复数形态与引用完整性。

用法：
    python tools/check_strings.py            # 全量检查，有错误时退出码 1
    python tools/check_strings.py -v         # 额外列出「未使用」的资源键
    python tools/check_strings.py --root .   # 指定仓库根（默认按脚本位置推断）

只依赖 Python 标准库，不引入任何第三方包，也不占用 Gradle 构建时间。

检查项：
  1. 默认语言与各翻译目录的 <string> 键集双向一致（翻译缺失会在运行时静默回退，
     表现为中英混杂，不会被任何构建步骤发现）；
  2. 同名条目的格式化占位符数量与类型一致（翻译丢失 %1$s 会抛 IllegalFormatException）；
  3. <plurals> 的 quantity 集合：翻译侧不得引入默认语言没有的 quantity（aapt 会直接失败）；
  4. <string-array> 的条目数量与逐条占位符一致；
  5. translatable="false" 的条目在两侧都存在且取值相同；
  6. Kotlin / 布局 / 清单中引用的 @string/x 与 R.string.x 都能解析到已定义键；
  7. 译文与默认语言一字不差（漏译）给出警告。
"""

from __future__ import annotations

import argparse
import re
import sys
import xml.etree.ElementTree as ET
from dataclasses import dataclass, field
from pathlib import Path

# %1$s / %2$d / %s / %d / %% ...
FORMAT_RE = re.compile(r"%(?:(\d+)\$)?([sdfxXoegc%])")
CJK_RE = re.compile(r"[\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff]")

# 引用扫描必须覆盖 string / plurals / array 三种：all_names() 把 plurals、array 也算进
# 「已定义」，只认 R.string / @string 会把 R.array.schedule_day_names 一律误报成未使用
# （2026-10-26 清理无用资源时踩到：周名数组差点被当成死资源删掉）。
REF_JAVA_RE = re.compile(r"R\.(?:string|plurals|array)\.([A-Za-z_]\w*)")
REF_XML_RE = re.compile(r"@(?:string|plurals|array)/([A-Za-z_]\w*)")

SCAN_SUFFIXES = (".kt", ".java", ".xml")

IGNORED_DIRS = {"build", ".gradle", ".git", ".workbuddy", "decompiled", "tools"}

# 语言名条目在两种语言下取值本就相同，不属于漏译
INTENTIONALLY_IDENTICAL = {"settings_language_zh", "settings_language_en"}


@dataclass
class Entry:
    """一条可翻译资源。format_key 用于跨语言比对占位符。"""

    name: str
    text: str
    translatable: bool = True
    quantities: dict[str, str] = field(default_factory=dict)
    items: list[str] = field(default_factory=list)
    kind: str = "string"


@dataclass
class Resources:
    path: Path
    strings: dict[str, Entry] = field(default_factory=dict)
    plurals: dict[str, Entry] = field(default_factory=dict)
    arrays: dict[str, Entry] = field(default_factory=dict)

    def all_names(self) -> set[str]:
        return set(self.strings) | set(self.plurals) | set(self.arrays)


def format_signature(text: str) -> list[str]:
    """把占位符序列归一成可比较的签名。

    有位置参数（%1$s）时按位置排序；纯顺序参数（%s）时保留出现顺序。
    混用两种写法的字符串在 Android 本身就是错误的，这里按出现顺序处理并靠
    签名差异把它暴露出来。
    """
    tokens = [(int(pos) if pos else None, conv) for pos, conv in FORMAT_RE.findall(text) if conv != "%"]
    if any(pos is not None for pos, _ in tokens):
        if any(pos is None for pos, _ in tokens):
            return ["MIXED"] + [f"{pos}:{conv}" for pos, conv in tokens]
        return [f"{pos}:{conv}" for pos, conv in sorted(tokens, key=lambda t: t[0])]
    return [conv for _, conv in tokens]


def parse_resources(path: Path) -> Resources:
    res = Resources(path)
    root = ET.parse(path).getroot()
    for node in root:
        if not isinstance(node.tag, str):
            continue
        name = node.get("name")
        if not name:
            continue
        translatable = node.get("translatable", "true") != "false"
        if node.tag == "string":
            res.strings[name] = Entry(name, node.text or "", translatable)
        elif node.tag == "plurals":
            entry = Entry(name, "", translatable, kind="plurals")
            for item in node:
                if isinstance(item.tag, str) and item.tag == "item":
                    entry.quantities[item.get("quantity", "")] = item.text or ""
            res.plurals[name] = entry
        elif node.tag == "string-array":
            entry = Entry(name, "", translatable, kind="string-array")
            entry.items = [(item.text or "") for item in node if isinstance(item.tag, str)]
            res.arrays[name] = entry
    return res


class Report:
    def __init__(self) -> None:
        self.errors: list[str] = []
        self.warnings: list[str] = []
        self.checks = 0

    def error(self, message: str) -> None:
        self.errors.append(message)

    def warn(self, message: str) -> None:
        self.warnings.append(message)


def load_variants(res_dir: Path) -> tuple[Resources, list[Resources]]:
    default_path = res_dir / "values" / "strings.xml"
    if not default_path.is_file():
        raise SystemExit(f"找不到默认语言资源：{default_path}")
    default = parse_resources(default_path)
    others = []
    for child in sorted(res_dir.iterdir()):
        if child.is_dir() and child.name.startswith("values-") and (child / "strings.xml").is_file():
            others.append(parse_resources(child / "strings.xml"))
    return default, others


def compare_strings(default: Resources, other: Resources, report: Report) -> None:
    label = other.path.parent.name
    missing = sorted(set(default.strings) - set(other.strings))
    extra = sorted(set(other.strings) - set(default.strings))
    for name in missing:
        if default.strings[name].translatable:
            report.error(f"[{label}] 缺少字符串 `{name}`（运行时会静默回退默认语言）")
    for name in extra:
        report.error(f"[{label}] 存在默认语言没有的字符串 `{name}`")

    for name in sorted(set(default.strings) & set(other.strings)):
        base, trans = default.strings[name], other.strings[name]
        report.checks += 1
        if not base.translatable:
            if base.text != trans.text:
                report.error(f"[{label}] `{name}` 标记为不可翻译，但两处取值不同")
            continue
        base_sig = format_signature(base.text)
        trans_sig = format_signature(trans.text)
        if base_sig != trans_sig:
            report.error(
                f"[{label}] `{name}` 占位符不一致：默认 {base_sig or '无'} vs 翻译 {trans_sig or '无'}"
            )
        if not base.text.strip() or not trans.text.strip():
            continue
        if name in INTENTIONALLY_IDENTICAL:
            continue
        # 默认语言是中文时，「英文里出现汉字」不足以判定漏译（语言名、符号等），
        # 有效判据是「与默认语言一字不差」。
        if trans.text == base.text and CJK_RE.search(base.text):
            report.warn(f"[{label}] `{name}` 译文与默认语言完全相同，疑似漏译：{trans.text.strip()[:40]}")
        elif CJK_RE.search(trans.text) and not CJK_RE.search(base.text):
            report.warn(f"[{label}] `{name}` 译文仍含中日韩字符：{trans.text.strip()[:40]}")


def compare_plurals(default: Resources, other: Resources, report: Report) -> None:
    label = other.path.parent.name
    for name in sorted(set(default.plurals) - set(other.plurals)):
        if default.plurals[name].translatable:
            report.error(f"[{label}] 缺少复数 `{name}`")
    for name in sorted(set(other.plurals) - set(default.plurals)):
        report.error(f"[{label}] 存在默认语言没有的复数 `{name}`")

    for name in sorted(set(default.plurals) & set(other.plurals)):
        base, trans = default.plurals[name], other.plurals[name]
        report.checks += 1
        unknown = sorted(set(trans.quantities) - set(base.quantities))
        if unknown:
            report.error(
                f"[{label}] 复数 `{name}` 引入了默认语言没有的 quantity {unknown}（aapt 会直接报错）"
            )
        for quantity, text in sorted(trans.quantities.items()):
            base_text = base.quantities.get(quantity)
            if base_text is None:
                continue
            if format_signature(base_text) != format_signature(text):
                report.error(f"[{label}] 复数 `{name}`[{quantity}] 占位符不一致")


def compare_arrays(default: Resources, other: Resources, report: Report) -> None:
    label = other.path.parent.name
    for name in sorted(set(default.arrays) - set(other.arrays)):
        if default.arrays[name].translatable:
            report.error(f"[{label}] 缺少数组 `{name}`")
    for name in sorted(set(other.arrays) - set(default.arrays)):
        report.error(f"[{label}] 存在默认语言没有的数组 `{name}`")

    for name in sorted(set(default.arrays) & set(other.arrays)):
        base, trans = default.arrays[name], other.arrays[name]
        report.checks += 1
        if len(base.items) != len(trans.items):
            report.error(
                f"[{label}] 数组 `{name}` 条目数不一致：{len(base.items)} vs {len(trans.items)}"
            )
            continue
        for index, (base_item, trans_item) in enumerate(zip(base.items, trans.items)):
            if format_signature(base_item) != format_signature(trans_item):
                report.error(f"[{label}] 数组 `{name}`[{index}] 占位符不一致")
            if trans_item == base_item and CJK_RE.search(base_item):
                report.warn(f"[{label}] 数组 `{name}`[{index}] 疑似漏译：{trans_item.strip()[:40]}")


def iter_source_files(root: Path):
    app = root / "app" / "src"
    if not app.is_dir():
        return
    for path in app.rglob("*"):
        if path.suffix not in SCAN_SUFFIXES or not path.is_file():
            continue
        if any(part in IGNORED_DIRS for part in path.parts):
            continue
        # 资源目录本身由 parse_resources 处理，避免 @string/x 自引用被当外部引用
        if path.suffix == ".xml" and "res" in path.parts and "values" in str(path.parent):
            continue
        yield path


def check_references(root: Path, default: Resources, report: Report, verbose: bool) -> None:
    defined = default.all_names()
    referenced: set[str] = set()
    for path in iter_source_files(root):
        try:
            content = path.read_text(encoding="utf-8", errors="replace")
        except OSError:
            continue
        for name in REF_JAVA_RE.findall(content) + REF_XML_RE.findall(content):
            referenced.add(name)
            report.checks += 1
            if name not in defined:
                report.error(f"{path.relative_to(root)} 引用了未定义的资源 `{name}`")

    if verbose:
        for name in sorted(defined - referenced):
            report.warn(f"资源 `{name}` 已定义但代码与布局中均未引用")


def main() -> int:
    parser = argparse.ArgumentParser(description="多语言资源与引用一致性检查")
    parser.add_argument("--root", default=str(Path(__file__).resolve().parent.parent))
    parser.add_argument("-v", "--verbose", action="store_true", help="额外列出未使用的资源键")
    args = parser.parse_args()

    root = Path(args.root).resolve()
    res_dir = root / "app" / "src" / "main" / "res"
    default, others = load_variants(res_dir)

    report = Report()
    for other in others:
        compare_strings(default, other, report)
        compare_plurals(default, other, report)
        compare_arrays(default, other, report)
    check_references(root, default, report, args.verbose)

    languages = ", ".join(sorted(p.path.parent.name for p in others)) or "（无翻译目录）"
    print(f"默认语言条目：{len(default.strings)} 字符串 / {len(default.plurals)} 复数 / {len(default.arrays)} 数组")
    print(f"对比目录：{languages}")
    print(f"已检查断言：{report.checks}")

    for message in report.warnings:
        print(f"WARN  {message}")
    for message in report.errors:
        print(f"ERROR {message}")

    if report.errors:
        print(f"\n失败：{len(report.errors)} 个错误，{len(report.warnings)} 个警告")
        return 1
    print(f"\n通过：0 个错误，{len(report.warnings)} 个警告")
    return 0


if __name__ == "__main__":
    sys.exit(main())
