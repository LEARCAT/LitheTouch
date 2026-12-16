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

import math
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
SRC = Path(r"C:\Users\learc\Downloads\LitheTouch.webp")
OUT = ROOT / "src" / "HandwritingIme.App" / "Assets" / "icons"

# 轻格分窗 LitheZones 的 11 种主题强调色（https://gitee.com/learcat/lithezones，share/panel.py ACCENTS）
TONES = {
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

BASE_SIZE = 1024     # 超采样底图：源 webp 放大到 1024 再缩到各尺寸，减少笔形斜边锯齿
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


def _gloss(base: tuple[int, int, int], t: float) -> tuple[int, int, int]:
    """沿对角线方向的光泽渐变（t=0 起点提亮、t=1 终点压暗），参考桌面图标深色玻璃质感。

    起点高光、中段本色、终点压暗，全程连续无跳变；笔身白色不参与，只对底色生效。
    """
    top = 0.30 * math.exp(-((t - 0.06) / 0.26) ** 2)   # 起点高光
    bottom = 0.24 * math.exp(-((t - 1.04) / 0.34) ** 2)  # 终点压暗（取负）
    shaded = tuple(min(255, max(0, round(v * (1.0 - bottom)))) for v in base)
    return tuple(round(s + (255 - s) * top) for s in shaded)  # type: ignore[return-value]


# 对角线方向：t=0 高光端、t=1 压暗端（基于归一化坐标 nx/ny，均 0..1）
#   tr2bl（笔形，当前）：右上(1,0)亮 -> 左下(0,1)暗，t=(1-nx + ny)/2
#   bl2tr（旧）：左下(0,1)亮 -> 右上(1,0)暗，t=(nx + 1-ny)/2
#   br2tl（旧）：右下(1,1)亮 -> 左上(0,0)暗，t=(1-nx + 1-ny)/2
GLOSS_LUT_SIZE = 1024


def _diag_t(nx: float, ny: float, direction: str) -> float:
    if direction == "tr2bl":
        return ((1.0 - nx) + ny) / 2.0
    if direction == "br2tl":
        return ((1.0 - nx) + (1.0 - ny)) / 2.0
    return (nx + (1.0 - ny)) / 2.0  # bl2tr


def _tinted_base(
    color: tuple[int, int, int], glossy: bool = False, gloss_dir: str = "bl2tr",
    invert: bool = False, border: bool = False,
) -> Image.Image:
    """把 webp 的深色底换成主题色、白色笔身保持白色，圆角外透明（BASE_SIZE 高分辨率底图）。

    glossy=True 时给底色叠加连续对角光泽（起点亮/终点暗）。
    invert=True 时为反色模式：浅色底 + 深色笔（托盘专用），在浅色任务栏上更清爽。
    border=True 时在圆角方块边缘加一圈深色描边，避免浅底融入浅色托盘背景。
    """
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

    # 反色模式：浅色底 + 深色笔。底色取主题色的极浅版（接近白但带一丝色相），
    # 笔色取主题色的深色版（保证在浅底上有对比）。非反色时沿用原逻辑。
    if invert:
        light_base = tuple(round(v + (255 - v) * 0.90) for v in (r, g, b))  # 极浅底
        pen_dark = tuple(round(v * 0.22) for v in (r, g, b))               # 深色笔
        pen_color = pen_dark
    else:
        light_base = (r, g, b)
        pen_color = WHITE

    # 预计算对角光泽查表：避免每个像素算两次 exp（512×512 像素 × 多主题）。
    gloss_lut = (
        [_gloss(light_base, i / (GLOSS_LUT_SIZE - 1)) for i in range(GLOSS_LUT_SIZE)]
        if glossy and not invert else None
    )
    width = max(1, source.width - 1)
    height = max(1, source.height - 1)
    for y in range(source.height):
        ny = y / height
        for x in range(source.width):
            if outside.getpixel((x, y)) == 128:
                continue
            if gloss_lut is not None:
                nx = x / width
                d = _diag_t(nx, ny, gloss_dir)
                br, bg, bb = gloss_lut[min(GLOSS_LUT_SIZE - 1, int(d * (GLOSS_LUT_SIZE - 1)))]
            else:
                br, bg, bb = light_base
            pr, pg, pb = pixels[x, y]
            lum = 0.299 * pr + 0.587 * pg + 0.114 * pb
            # 源图：底 ~39、笔 ~254；按亮度在"底色"与"笔色"之间插值。
            t = min(1.0, max(0.0, (lum - 45.0) / 205.0))
            dst[x, y] = (
                round(br + (pen_color[0] - br) * t),
                round(bg + (pen_color[1] - bg) * t),
                round(bb + (pen_color[2] - bb) * t),
                255,
            )

    # 反色模式：浅灰底改为透明（只留深色笔 + 深色边框）。
    # 把补间插值里"底色端"的 alpha 置 0：笔身保持不透明，非笔区域透明。
    if invert:
        inv = out.load()
        for y in range(source.height):
            for x in range(source.width):
                if outside.getpixel((x, y)) == 128:
                    continue
                pr, pg, pb = pixels[x, y]
                lum = 0.299 * pr + 0.587 * pg + 0.114 * pb
                t = min(1.0, max(0.0, (lum - 45.0) / 205.0))
                r0, g0, b0, a0 = inv[x, y]
                inv[x, y] = (r0, g0, b0, round(255 * t))

    # 反色 + 边框：在圆角方块轮廓内缘画一圈深色描边，浅色任务栏上也有清晰边界。
    if invert and border:
        border_color = (*pen_dark, 255)
        edge = Image.new("RGBA", source.size, (0, 0, 0, 0))
        ed = ImageDraw.Draw(edge)
        bw = max(2, round(BASE_SIZE * 0.02))  # ~20px @1024（缩到 32px 托盘≈0.6px）
        inset = bw // 2
        # 圆角外角落被 mask 标为 128；描边沿圆角矩形内缘，半径约 15% 边长。
        radius = round(BASE_SIZE * 0.15)
        ed.rounded_rectangle(
            (inset, inset, BASE_SIZE - 1 - inset, BASE_SIZE - 1 - inset),
            radius=radius, outline=border_color, width=bw,
        )
        # 只保留方块内部（圆角外透明区不吃描边）。
        edge_px = edge.load()
        for y in range(source.height):
            for x in range(source.width):
                if outside.getpixel((x, y)) == 128:
                    edge_px[x, y] = (0, 0, 0, 0)
        out = Image.alpha_composite(out, edge)

    return out


def _scaled(base: Image.Image, size: int) -> Image.Image:
    if size == BASE_SIZE:
        return base
    return base.resize((size, size), Image.Resampling.LANCZOS)


def floating(tone: str, color: tuple[int, int, int]) -> None:
    """悬浮球 PNG：圆形/圆角方形两个文件名均输出同一份图形。11 色均保留对角光泽。"""
    _floating(tone, color, glossy=True)


def floating_glossy(tone: str, color: tuple[int, int, int]) -> None:
    """带安装图标同款光泽（右上亮 -> 左下暗）的悬浮球，供「墨黑」档使用。"""
    _floating(tone, color, glossy=True)


def _floating(tone: str, color: tuple[int, int, int], glossy: bool) -> None:
    base = _tinted_base(color, glossy=glossy, gloss_dir="tr2bl")
    image = _scaled(base, 128)
    image.save(OUT / f"tone-{tone}-floating.png")
    image.save(OUT / f"tone-{tone}-floating-square.png")


def tray(tone: str, color: tuple[int, int, int]) -> None:
    """托盘 ICO：与悬浮球完全同款（同色/同光泽），只是输出多尺寸 ICO。"""
    _tray(tone, color)


def tray_glossy(tone: str, color: tuple[int, int, int]) -> None:
    """墨黑档托盘 ICO：与墨黑悬浮球同款，跟随悬浮球样式。"""
    _tray(tone, color)


def _tray(tone: str, color: tuple[int, int, int]) -> None:
    # 与 _floating 用同一套底图（同色 + 同一方向光泽），仅输出为多尺寸 ICO。
    base = _tinted_base(color, glossy=True, gloss_dir="tr2bl")
    frames = [_scaled(base, size) for size in SIZES]
    frames[-1].save(
        OUT / f"tone-{tone}-tray.ico",
        format="ICO",
        sizes=[(s, s) for s in SIZES],
        append_images=frames[:-1],
    )


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)

    # 原有 11 种配色保留对角光泽，色值不变（石墨仍是 91,101,115，不再压成近黑）。
    for tone, color in TONES.items():
        floating(tone, color)
        tray(tone, color)
        print(f"generated tone-{tone}: floating PNG + tray ICO from {SRC.name}")

    # 新增「墨黑」档：与安装图标完全同款——近黑深石墨 + 右上亮左下暗光泽。
    # 文件名用 tone-inkblack，单独走 glossy 路径；其余 11 色仍为纯色。
    inkblack = tuple(round(v * 0.52) for v in TONES["slate"])  # (47,53,60) 近黑深灰
    floating_glossy("inkblack", inkblack)
    tray_glossy("inkblack", inkblack)

    # exe 桌面主图标：笔形光泽沿对角线「右上亮 -> 左下暗」（参考多文图标：高光在右上），
    # 底色用石墨色压暗到近黑，白色笔身保持不变。
    base = _tinted_base(inkblack, glossy=True, gloss_dir="tr2bl")
    frames = [_scaled(base, size) for size in SIZES]
    for target in (OUT.parent / "app.ico", OUT / "app.ico"):
        frames[-1].save(
            target,
            format="ICO",
            sizes=[(s, s) for s in SIZES],
            append_images=frames[:-1],
        )
    print("generated app.ico (deep slate + continuous gloss from webp)")


if __name__ == "__main__":
    main()
