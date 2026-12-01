#!/usr/bin/env python3
"""生成 Windows 应用图标 icon.ico（窗口标题栏、任务栏、托盘共用）。

设计：Fluent 风格的圆角方块，蓝 → 靛蓝渐变，顶部一层很淡的高光，中间一个白色粗对勾。
图形刻意只有一个元素：16px（托盘、标题栏）下只剩一个能看清的形状，多画东西只会糊成一团。
16 / 20 / 24 px 单独用更粗的笔画、更小的圆角和更少的留白，而不是从大图直接缩小。

每个尺寸先在 8 倍分辨率下绘制，再用 LANCZOS 缩小（相当于 8×8 超采样抗锯齿）。

需要 Pillow：
    python3 tools/gen-icon.py [输出路径，默认 src/PersonalWorkbench.App/Assets/icon.ico]
"""

import sys
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw

SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
SUPERSAMPLE = 8

TOP = (0x2B, 0x8C, 0xF0)  # 明亮的蓝
BOTTOM = (0x4F, 0x46, 0xE5)  # 靛蓝，和 macOS / 网页版主色一致
BORDER = (0x3A, 0x34, 0xB8)  # 比底色深一点的描边，浅色任务栏上不会“化开”


def _gradient(size: int) -> Image.Image:
    """自上而下的线性渐变。"""
    column = Image.new("RGBA", (1, size))
    for y in range(size):
        t = y / max(size - 1, 1)
        column.putpixel((0, y), tuple(round(a + (b - a) * t) for a, b in zip(TOP, BOTTOM)) + (255,))
    return column.resize((size, size))


def _render(px: int) -> Image.Image:
    small = px <= 24
    s = px * SUPERSAMPLE
    # 小尺寸几乎铺满（留 1px 给描边）；大尺寸按 Windows 图标网格留出约 6% 的边
    inset = s * (0.02 if small else 0.06)
    radius = s * (0.20 if small else 0.22)
    box = (inset, inset, s - inset, s - inset)

    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle(box, radius=radius, fill=255)

    image = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    image.paste(_gradient(s), (0, 0), mask)

    draw = ImageDraw.Draw(image)
    # 顶部高光：叠一层渐隐的白，Fluent 图标常见的立体感，小尺寸不加（只会让颜色发灰）
    if not small:
        highlight = Image.new("RGBA", (s, s), (0, 0, 0, 0))
        hmask = Image.new("L", (s, s), 0)
        ImageDraw.Draw(hmask).rounded_rectangle(box, radius=radius, fill=255)
        # 从顶部 10% 白渐隐到中部 0，不留硬边
        fade = Image.new("L", (1, s))
        for y in range(s):
            fade.putpixel((0, y), max(0, round(26 * (1 - y / (s * 0.6)))))
        hmask = ImageChops.multiply(hmask, fade.resize((s, s)))
        highlight.paste((255, 255, 255, 255), (0, 0), hmask)
        image = Image.alpha_composite(image, highlight)
        draw = ImageDraw.Draw(image)

    border = max(SUPERSAMPLE, round(s * 0.012))
    draw.rounded_rectangle(box, radius=radius, outline=BORDER + (255,), width=border)

    # 对勾：短边 → 拐点 → 长边，圆头圆角
    stroke = s * (0.15 if small else 0.11)
    points = [(0.28, 0.52), (0.44, 0.67), (0.73, 0.36)] if small else [(0.30, 0.52), (0.44, 0.66), (0.71, 0.37)]
    pts = [(x * s, y * s) for x, y in points]
    # 先画一道很淡的投影，大尺寸下对勾“浮”在底板上
    if not small:
        offset = s * 0.012
        shadow = Image.new("RGBA", (s, s), (0, 0, 0, 0))
        sd = ImageDraw.Draw(shadow)
        sd.line([(x, y + offset) for x, y in pts], fill=(20, 16, 90, 70), width=round(stroke), joint="curve")
        for x, y in pts[:: len(pts) - 1]:
            r = stroke / 2
            sd.ellipse((x - r, y + offset - r, x + r, y + offset + r), fill=(20, 16, 90, 70))
        image = Image.alpha_composite(image, shadow)
        draw = ImageDraw.Draw(image)

    draw.line(pts, fill=(255, 255, 255, 255), width=round(stroke), joint="curve")
    for x, y in (pts[0], pts[-1]):
        r = stroke / 2
        draw.ellipse((x - r, y - r, x + r, y + r), fill=(255, 255, 255, 255))

    return image.resize((px, px), Image.LANCZOS)


def main() -> None:
    root = Path(__file__).resolve().parent.parent
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else root / "src/PersonalWorkbench.App/Assets/icon.ico"
    frames = [_render(px) for px in SIZES]
    # 最大的一帧作为主图，其余尺寸单独渲染后附加（不让 Pillow 从 256 缩小）
    frames[-1].save(out, format="ICO", sizes=[(px, px) for px in SIZES], append_images=frames[:-1])
    print(f"wrote {out} ({', '.join(str(px) for px in SIZES)})")


if __name__ == "__main__":
    main()
