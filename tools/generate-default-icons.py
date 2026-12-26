#!/usr/bin/env python3
"""生成 LitheTouch「默认」图标：悬浮球 PNG、托盘多尺寸 ICO 与软件主图标 app.ico。

源图为 tools/default-source.png（用户提供的 LitheTouch_logo.png）：
普鲁士蓝圆角方底 #003153 + 白色手写笔触，四角透明。
按 IconTone 的 13 种主题色替换底色、白色笔触保持白色，生成不同配色版本；
app.ico 保留源图原色，用作软件 / 安装包主图标。
生成前自动裁掉源图四周的透明留白并等比铺满画布，让桌面、托盘与悬浮球图标显示更饱满。

用法：python tools/generate-default-icons.py
输出：src/HandwritingIme.App/Assets/icons/tone-*-floating-default.png
      src/HandwritingIme.App/Assets/icons/tone-*-default-tray.ico
      src/HandwritingIme.App/Assets/app.ico（及 Assets/icons/app.ico）
"""

from __future__ import annotations

from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
SRC = Path(__file__).resolve().parent / "default-source.png"
OUT = ROOT / "src" / "HandwritingIme.App" / "Assets" / "icons"
ASSETS = OUT.parent

# 与 generate-app-icons.py / IconThemeService.FileName 保持一致。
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
    "inkblack": (47, 53, 60),   # 墨黑 #2F353C
}

BASE_SIZE = 1024
FLOATING_SIZE = 256
ICO_SIZES = [16, 24, 32, 48, 64, 256]
SOURCE_BG = (0, 49, 83)  # 普鲁士蓝 #003153
BG_LUM = 0.299 * SOURCE_BG[0] + 0.587 * SOURCE_BG[1] + 0.114 * SOURCE_BG[2]


def _load_source() -> Image.Image:
    if not SRC.exists():
        raise FileNotFoundError(f"缺少默认图标源文件：{SRC}")
    image = Image.open(SRC).convert("RGBA")
    if image.size != (BASE_SIZE, BASE_SIZE):
        image = image.resize((BASE_SIZE, BASE_SIZE), Image.Resampling.LANCZOS)
    # 去掉源图四周透明留白并等比铺满画布，避免桌面 / 托盘 / 悬浮球图标显得偏小。
    # 阈值 8 忽略极低 alpha 噪点，裁切后再放大，不损失任何可见图形；圆角形状保持不变。
    alpha = image.getchannel("A").point(lambda v: 255 if v >= 8 else 0)
    bbox = alpha.getbbox()
    if bbox is not None and bbox != (0, 0, image.width, image.height):
        image = image.crop(bbox).resize(image.size, Image.Resampling.LANCZOS)
    return image


def _tinted_base(source: Image.Image, color: tuple[int, int, int]) -> Image.Image:
    """替换底色、保留白色笔触与 alpha 抗锯齿边缘。"""
    r, g, b = color
    luminance = r * 0.299 + g * 0.587 + b * 0.114
    if luminance > 165:
        factor = 150 / luminance
        r, g, b = round(r * factor), round(g * factor), round(b * factor)

    src = source.load()
    out = Image.new("RGBA", source.size, (0, 0, 0, 0))
    dst = out.load()
    denom = 255.0 - BG_LUM
    for y in range(source.height):
        for x in range(source.width):
            pr, pg, pb, pa = src[x, y]
            if pa == 0:
                continue
            lum = 0.299 * pr + 0.587 * pg + 0.114 * pb
            t = min(1.0, max(0.0, (lum - BG_LUM) / denom))
            dst[x, y] = (
                round(r + (255 - r) * t),
                round(g + (255 - g) * t),
                round(b + (255 - b) * t),
                pa,
            )
    return out


def _scaled(base: Image.Image, size: int) -> Image.Image:
    if size == base.width:
        return base
    return base.resize((size, size), Image.Resampling.LANCZOS)


def _save_ico(base: Image.Image, target: Path) -> None:
    frames = [_scaled(base, size) for size in ICO_SIZES]
    frames[-1].save(
        target,
        format="ICO",
        sizes=[(size, size) for size in ICO_SIZES],
        append_images=frames[:-1],
    )


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    source = _load_source()

    for tone, color in TONES.items():
        base = _tinted_base(source, color)
        _scaled(base, FLOATING_SIZE).save(OUT / f"tone-{tone}-floating-default.png")
        _save_ico(base, OUT / f"tone-{tone}-default-tray.ico")
        print(f"generated tone-{tone}: floating-default PNG + default-tray ICO")

    # 软件 / 安装包主图标保留源图原色（普鲁士蓝 #003153），不随主题配色变化。
    app = _tinted_base(source, SOURCE_BG)
    for target in (ASSETS / "app.ico", OUT / "app.ico"):
        _save_ico(app, target)
        print(f"generated {target.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
