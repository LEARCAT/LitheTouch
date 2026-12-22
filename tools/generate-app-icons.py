#!/usr/bin/env python3
"""生成 LitheTouch 悬浮球 PNG 与托盘 ICO：图形取自 LitheTouch.webp（白色手写笔剪影）。

原实现按主题色程序化绘制键盘键帽；现改为以用户提供的 webp 为唯一图形来源：
保留其圆角方底 + 白色手写笔造型，把深色底替换为轻格分窗 11 种主题强调色，
笔身保持白色。图形自带透明四角，无投影、无外发光。

托盘 ICO 单独输出多尺寸帧（16/24/32/48/64/256），避免 256px 缩到 16px 后糊成一团。

用法：python tools/generate-app-icons.py
输出目录：src/HandwritingIme.App/Assets/icons
"""

from __future__ import annotations

from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
SRC = Path(r"C:\Users\learc\Downloads\LitheTouch.webp")
OUT = ROOT / "src" / "HandwritingIme.App" / "Assets" / "icons"

# 轻格分窗 LitheZones 的 11 种主题强调色（https://gitee.com/learcat/lithezones，share/panel.py ACCENTS）
TONES = {
    "default": (0, 49, 83),     # 默认 普鲁士蓝 #003153
    "blue": (45, 127, 249),     # 蔚蓝 #2D7FF9
    "green": (0, 168, 112),     # 青绿 #00A870
    "purple": (142, 92, 247),   # 紫罗兰 #8E5CF7
    "orange": (245, 166, 35),   # 暖橙 #F5A623
    "red": (229, 69, 69),       # 朱红 #E54545
    "cyan": (0, 160, 176),      # 青蓝 #00A0B0
    "indigo": (68, 87, 201),    # 靛青 #4457C9
    "pine": (46, 125, 91),      # 松绿 #2E7D5B
    "rose": (216, 27, 96),      # 玫红 #D81B60
    "amber": (183, 121, 31),    # 琥珀 #B7791F
    "slate": (91, 101, 115),    # 石墨 #5B6573
}

BASE_SIZE = 512
SIZES = [16, 24, 32, 48, 64, 256]
WHITE = (255, 255, 255)


def _load_source() -> Image.Image:
    """读取 webp 并归一到 BASE_SIZE，保证各尺寸帧来自同一份抗锯齿底图。"""
    if not SRC.exists():
        raise FileNotFoundError(f"缺少图标源文件：{SRC}")
    image = Image.open(SRC).convert("RGB")
    if image.width != BASE_SIZE or image.height != BASE_SIZE:
        image = image.resize((BASE_SIZE, BASE_SIZE), Image.Resampling.LANCZOS)
    return image


_SOURCE: Image.Image | None = None
_OUTSIDE: Image.Image | None = None


def _outside_mask(source: Image.Image) -> Image.Image:
    """标记圆角外的白色角落：从四角对亮色区域做连通填充，笔身因被深色底包围不会被误判。"""
    gray = source.convert("L")
    mask = gray.point(lambda v: 255 if v > 185 else 0)
    corners = [(0, 0), (BASE_SIZE - 1, 0), (0, BASE_SIZE - 1), (BASE_SIZE - 1, BASE_SIZE - 1)]
    for xy in corners:
        if mask.getpixel(xy) == 255:
            ImageDraw.floodfill(mask, xy, 128, thresh=12)
    return mask


def _tinted_base(color: tuple[int, int, int]) -> Image.Image:
    """把 webp 的深色底换成主题色、白色笔身保持白色，圆角外透明（BASE_SIZE 高分辨率底图）。"""
    global _SOURCE, _OUTSIDE
    if _SOURCE is None:
        _SOURCE = _load_source()
        _OUTSIDE = _outside_mask(_SOURCE)
    source = _SOURCE
    outside = _OUTSIDE
    assert outside is not None

    pixels = source.load()
    out = Image.new("RGBA", source.size, (0, 0, 0, 0))
    dst = out.load()

    # 亮色（琥珀等）压暗一档，保证白色笔身始终有足够对比。
    r, g, b = color
    luminance = r * 0.299 + g * 0.587 + b * 0.114
    if luminance > 165:
        factor = 150 / luminance
        r, g, b = round(r * factor), round(g * factor), round(b * factor)

    for y in range(source.height):
        for x in range(source.width):
            if outside.getpixel((x, y)) == 128:
                continue
            pr, pg, pb = pixels[x, y]
            lum = 0.299 * pr + 0.587 * pg + 0.114 * pb
            # 深色底 ~39，笔身 ~255；中间值是抗锯齿边缘，按亮度在主题色与白色间插值。
            t = min(1.0, max(0.0, (lum - 45.0) / 205.0))
            dst[x, y] = (
                round(r + (WHITE[0] - r) * t),
                round(g + (WHITE[1] - g) * t),
                round(b + (WHITE[2] - b) * t),
                255,
            )

    return out


def _scaled(base: Image.Image, size: int) -> Image.Image:
    if size == BASE_SIZE:
        return base
    return base.resize((size, size), Image.Resampling.LANCZOS)


def floating(tone: str, color: tuple[int, int, int]) -> None:
    """悬浮球 PNG：圆形/圆角方形两个文件名均输出同一份图形，设置里已不再提供形状选择。"""
    image = _scaled(_tinted_base(color), 128)
    image.save(OUT / f"tone-{tone}-floating.png")
    image.save(OUT / f"tone-{tone}-floating-square.png")


def tray(tone: str, color: tuple[int, int, int]) -> None:
    base = _tinted_base(color)
    frames = [_scaled(base, size) for size in SIZES]
    frames[-1].save(
        OUT / f"tone-{tone}-tray.ico",
        format="ICO",
        sizes=[(s, s) for s in SIZES],
        append_images=frames[:-1],
    )


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    for tone, color in TONES.items():
        floating(tone, color)
        tray(tone, color)
        print(f"generated tone-{tone}: floating PNG + tray ICO from {SRC.name}")

    # exe 文件图标使用石墨色 slate 同一套图形（Assets/ 与 Assets/icons/ 各留一份，兼容旧路径）。
    base = _tinted_base(TONES["slate"])
    frames = [_scaled(base, size) for size in SIZES]
    for target in (OUT.parent / "app.ico", OUT / "app.ico"):
        frames[-1].save(
            target,
            format="ICO",
            sizes=[(s, s) for s in SIZES],
            append_images=frames[:-1],
        )
    print("generated app.ico (shadow-free fallback from webp)")


if __name__ == "__main__":
    main()
