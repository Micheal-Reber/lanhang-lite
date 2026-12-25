#!/usr/bin/env python
"""把一张方形 PNG 生成 Windows 应用需要的图标。

用法：python tools/make-icon.py <源图.png>

产出（写入 src/Lanhang.Desktop/Assets/）：
- app.ico   多尺寸 16/20/24/32/40/48/64/128/256
- app-32/64/256.png  标题栏、登录页用的位图（XAML 的 Image 不认 ico）

两个细节：
1. **小尺寸单独裁切**。源图的标志四周留白很多，直接缩到 16px 会糊成一团。
   所以 16/20/24 三档从「主体外框再留 12% 边」的紧凑画布渲染，大尺寸保持原构图。
   外框靠「与角落底色差异 > 40」的像素求，因为源图通常没有 alpha。
2. **ICO 容器手写**。Pillow 的 `sizes=` 只会对同一张图反复缩放，
   拿不到「每档不同裁切」的效果，所以自己拼 ICONDIR + 每档 PNG 数据（Win10/11 认）。
"""
import io
import os
import struct
import sys

from PIL import Image, ImageChops

SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
COMPACT_MAX = 24  # 小于等于这个尺寸用紧凑裁切


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2

    src_path = sys.argv[1]
    out_dir = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                           "src", "Lanhang.Desktop", "Assets")
    os.makedirs(out_dir, exist_ok=True)

    im = Image.open(src_path).convert("RGB")
    w, h = im.size
    bg = im.getpixel((3, 3))

    # 主体外框：与底色差异明显的像素范围
    diff = ImageChops.difference(im, Image.new("RGB", im.size, bg))
    mask = diff.convert("L").point(lambda v: 255 if v > 40 else 0)
    bbox = mask.getbbox()
    if bbox is None:
        raise SystemExit("找不到主体：整张图颜色都和底色一致？")

    bx0, by0, bx1, by1 = bbox
    cx, cy = (bx0 + bx1) / 2, (by0 + by1) / 2
    side = int(max(bx1 - bx0, by1 - by0) * 1.12)

    # 用底色补边，而不是越界裁（PIL 越界会填黑，边缘会出现黑条）
    compact = Image.new("RGB", (side, side), bg)
    compact.paste(im, (side // 2 - int(cx), side // 2 - int(cy)))

    def render(size: int) -> Image.Image:
        base = compact if size <= COMPACT_MAX else im
        return base.resize((size, size), Image.LANCZOS).convert("RGBA")

    blobs = []
    for size in SIZES:
        buf = io.BytesIO()
        render(size).save(buf, format="PNG", optimize=True)
        blobs.append(buf.getvalue())

    header = struct.pack("<HHH", 0, 1, len(SIZES))
    offset = 6 + 16 * len(SIZES)
    entries = b""
    for size, blob in zip(SIZES, blobs):
        dim = 0 if size >= 256 else size
        entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)

    ico_path = os.path.join(out_dir, "app.ico")
    with open(ico_path, "wb") as f:
        f.write(header + entries + b"".join(blobs))

    for size in (32, 64, 256):
        im.resize((size, size), Image.LANCZOS).save(
            os.path.join(out_dir, f"app-{size}.png"), format="PNG", optimize=True)

    print(f"源图 {w}x{h}，主体外框 {bbox}，紧凑画布 {side}x{side}")
    print(f"写出 {ico_path}（{len(SIZES)} 档，{os.path.getsize(ico_path) // 1024} KB）")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
