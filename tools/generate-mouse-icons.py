#!/usr/bin/env python3
"""生成 LitheTouch 悬浮球「鼠标」图案皮肤：深灰圆底 + 浅灰外环 + 白色倾斜鼠标轮廓。

参考图：深灰近黑圆形，外圈一圈浅灰环，中间是一个倾斜约 40° 的白色胶囊形
（鼠标俯视轮廓），胶囊靠上一侧有一条短白线（滚轮 / 分键线）。

悬浮球图案与配色正交：图案由 FloatingBallIcon 决定，颜色沿用 IconTone 的
11 种主题色——环取主题色、圆底取主题色压暗、鼠标轮廓保持白色。选「石墨」
时即为参考图的深灰观感。托盘图标不受影响，仍是手写笔图案。

用法：python tools/generate-mouse-icons.py
输出：src/HandwritingIme.App/Assets/icons/tone-{tone}-floating-mouse.png（128px）
"""

from __future__ import annotations

import math
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "src" / "HandwritingIme.App" / "Assets" / "icons"

# 与 generate-app-icons.py 的 TONES 保持一致。
TONES = {
    "default": (0, 49, 83),     # 默认 普鲁士蓝 #003153
    "blue": (45, 127, 249),
    "green": (0, 168, 112),
    "purple": (142, 92, 247),
    "orange": (245, 166, 35),
    "red": (229, 69, 69),
    "cyan": (0, 160, 176),
    "indigo": (68, 87, 201),
    "pine": (46, 125, 91),
    "rose": (216, 27, 96),
    "amber": (183, 121, 31),
    "slate": (91, 101, 115),
    "inkblack": (47, 53, 60),
}

BASE = 2048         # 超采样底图：8x 绘制再缩到 256，桌面 56px 显示时缩小更充分
OUT_SIZE = 256      # 提高输出分辨率：56px 悬浮球缩放因子从 2.3x 降到 4.6x，边缘更平滑
WHITE = (255, 255, 255, 255)
# 原绘制参数以 512 为基准，底图放大后同比换算，保证图形比例不变。
S = BASE / 512.0
def px(v: int) -> int:
    return round(v * S)


def _scale(c: tuple[int, int, int], k: float) -> tuple[int, int, int]:
    return tuple(min(255, max(0, round(v * k))) for v in c)  # type: ignore[return-value]


def _mix(c: tuple[int, int, int], other: tuple[int, int, int], t: float) -> tuple[int, int, int]:
    return tuple(round(a + (b - a) * t) for a, b in zip(c, other))  # type: ignore[return-value]


def _gloss_color(base: tuple[int, int, int], t: float) -> tuple[int, int, int]:
    """沿对角线的光泽渐变：t=0 起点、t=1 终点。

    整条曲线用连续函数生成（高斯高光 + 正弦压暗），没有任何分段跳变，
    因此缩放后不会出现色带断层。三段观感：
      - 起点一条柔和的高光带（向白混合）
      - 中段轻微压暗显出厚度
      - 终点很弱的反光
    """
    # 起点高光：中心在 t=-0.05，向外高斯衰减，到中段基本归零。
    top = 0.34 * math.exp(-((t + 0.05) / 0.26) ** 2)
    # 终点反光：中心在 t=1.05，很弱。
    bottom = 0.10 * math.exp(-((t - 1.05) / 0.30) ** 2)
    # 中段厚度：正弦在中点最强、两端为 0，平滑无断点。
    mid = 0.10 * math.sin(math.pi * t) ** 2
    # 先做连续压暗，再叠加连续高光。
    shaded = _scale(base, 1.0 - mid)
    return _mix(shaded, (255, 255, 255), min(0.55, top + bottom))


GLOSS_LUT_SIZE = 1024


def _diag_t(nx: float, ny: float) -> float:
    """鼠标光泽方向：左上(0,0)亮 -> 右下(1,1)暗，t=(nx + ny)/2。"""
    return (nx + ny) / 2.0


def _mouse_base(color: tuple[int, int, int], vivid: bool = False) -> Image.Image:
    """完整 512 底图：外环 + 圆底 + 白色倾斜鼠标轮廓。

    vivid=False（鼠标·深灰）：圆底压暗到近黑，切换配色时变化很微弱。
    vivid=True （鼠标·彩底）：圆底用鲜明的主题色深色版，切换配色一眼可辨。
    """
    image = Image.new("RGBA", (BASE, BASE), (0, 0, 0, 0))

    pad = px(12)
    box = (pad, pad, BASE - pad, BASE - pad)

    # 外环：主题色与浅灰混合，保证在深色底上有清晰边界。
    # 同样用 2x mask 抗锯齿，避免 128px 下圆边出现阶梯。
    ring = _mix(color, (205, 210, 218), 0.45)
    ring_mask = Image.new("L", (BASE * 2, BASE * 2), 0)
    ImageDraw.Draw(ring_mask).ellipse(
        tuple(int(v * 2) for v in box), fill=255)
    ring_mask = ring_mask.resize((BASE, BASE), Image.Resampling.LANCZOS)
    ring_layer = Image.new("RGBA", (BASE, BASE), (*ring, 255))
    ring_layer.putalpha(ring_mask)
    image = Image.alpha_composite(image, ring_layer)

    # 内圆：深灰版压暗到近黑；彩底版保留主题色。两者都在底色上叠加
    # 垂直光泽渐变（顶部高光、中段加深、底部反光），整体比上一版更深。
    inner_pad = px(34)
    inner = (inner_pad, inner_pad, BASE - inner_pad, BASE - inner_pad)
    dark_mix = 0.46 if vivid else 0.84
    base = _mix(color, (16, 17, 20), dark_mix)

    # 预计算对角光泽查表，再按 (x,y) 逐像素取色，用圆形蒙版裁掉四角。
    # 方向为右下亮 -> 左上暗（_diag_t），全程连续无断层。
    lut = [_gloss_color(base, i / (GLOSS_LUT_SIZE - 1)) for i in range(GLOSS_LUT_SIZE)]
    disk = Image.new("RGBA", (BASE, BASE), (0, 0, 0, 0))
    dp = disk.load()
    denom = max(1, BASE - 1)
    for y in range(BASE):
        ny = y / denom
        for x in range(BASE):
            t = _diag_t(x / denom, ny)
            r, g, b = lut[min(GLOSS_LUT_SIZE - 1, int(t * (GLOSS_LUT_SIZE - 1)))]
            dp[x, y] = (r, g, b, 255)
    # 圆边抗锯齿：在 2 倍于底图的临时画布上画 mask 再缩回，得到 0..255 的平滑边缘，
    # 而不是硬边 0/255 的台阶。缩到 128px 后边缘才有足够的中间 alpha 过渡。
    mask_scale = 2
    mask = Image.new("L", (BASE * mask_scale, BASE * mask_scale), 0)
    ImageDraw.Draw(mask).ellipse(
        tuple(int(v * mask_scale) for v in inner), fill=255)
    mask = mask.resize((BASE, BASE), Image.Resampling.LANCZOS)
    disk.putalpha(mask)
    image = Image.alpha_composite(image, disk)

    # 鼠标俯视轮廓：先画正立的圆角胶囊，再整体旋转 -38°。
    glyph = Image.new("RGBA", (BASE, BASE), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glyph)
    cx = cy = BASE // 2
    half_w, half_h = px(84), px(138)   # 胶囊半宽 / 半高
    r = px(84)                          # 圆角半径（= 半宽 → 两端半圆）
    # 轮廓线宽保持原始 24（512 基准），超采样 + LANCZOS 已足够平滑，不再额外加粗。
    gd.rounded_rectangle(
        (cx - half_w, cy - half_h, cx + half_w, cy + half_h),
        radius=r, outline=WHITE, width=px(24),
    )
    # 分键线：胶囊内侧一条短竖线，与胶囊长轴同向（旋转后随胶囊一起倾斜）。
    gd.rounded_rectangle(
        (cx - px(11), cy - px(96), cx + px(11), cy - px(26)),
        radius=px(11), fill=WHITE,
    )

    # 镜像翻转：正角度 = 逆时针，胶囊倾斜方向由 / 变为 \，短线仍在中轴偏上。
    glyph = glyph.rotate(38, resample=Image.Resampling.BICUBIC, center=(cx, cy))
    image = Image.alpha_composite(image, glyph)
    return image


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    for tone, color in TONES.items():
        # 鼠标·深灰：圆底近黑（现有样式）。
        art = _mouse_base(color, vivid=False).resize((OUT_SIZE, OUT_SIZE), Image.Resampling.LANCZOS)
        target = OUT / f"tone-{tone}-floating-mouse.png"
        art.save(target)
        print(f"generated {target.name}")

        # 鼠标·彩底：圆底鲜明跟随主题色（新增样式）。
        art = _mouse_base(color, vivid=True).resize((OUT_SIZE, OUT_SIZE), Image.Resampling.LANCZOS)
        target = OUT / f"tone-{tone}-floating-mouse-vivid.png"
        art.save(target)
        print(f"generated {target.name}")


if __name__ == "__main__":
    main()
