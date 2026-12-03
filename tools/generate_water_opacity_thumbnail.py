"""Generate Steam Workshop thumbnail for Water Opacity (960x540)."""
from __future__ import annotations

import os

import numpy as np
from PIL import Image, ImageDraw, ImageEnhance, ImageFont

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
OUT = os.path.join(ROOT, "WaterOpacityControl", "thumbnail.png")
BASE = os.path.join(ROOT, "tools", "workshop_mod_blueprint_base.png")
FONT_BOLD = r"C:\Windows\Fonts\arialbd.ttf"
FONT_REG = r"C:\Windows\Fonts\arial.ttf"
W, H = 960, 540


def outlined_text(
    draw: ImageDraw.ImageDraw,
    xy: tuple[int, int],
    text: str,
    font: ImageFont.FreeTypeFont,
    fill: tuple[int, int, int],
    outline: tuple[int, int, int] = (8, 28, 42),
    width: int = 2,
) -> None:
    x, y = xy
    for dx in range(-width, width + 1):
        for dy in range(-width, width + 1):
            if dx * dx + dy * dy <= width * width + 1:
                draw.text((x + dx, y + dy), text, font=font, fill=outline)
    draw.text((x, y), text, font=font, fill=fill)


def main() -> None:
    base = Image.open(BASE).convert("RGB")
    hsv = np.array(base.convert("HSV"), dtype=np.float32)
    hh, ss, vv = hsv[..., 0], hsv[..., 1], hsv[..., 2]
    # Blueprint blue sits near hue 160; water teal is near 130.
    target = 130.0
    hh = hh * 0.25 + target * 0.75
    ss = np.clip(ss * 0.7 + 50, 0, 255)
    vv = np.clip(vv * 0.78, 0, 255)
    canvas = Image.fromarray(
        np.stack([hh, ss, vv], axis=-1).astype(np.uint8), mode="HSV"
    ).convert("RGBA")
    canvas = ImageEnhance.Contrast(canvas).enhance(1.05)

    wash = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    wdraw = ImageDraw.Draw(wash)
    for y in range(H):
        t = y / (H - 1)
        wdraw.line([(0, y), (W, y)], fill=(12, 70, 96, int(40 + 70 * t)))
    canvas = Image.alpha_composite(canvas, wash)

    draw = ImageDraw.Draw(canvas)
    # Slider graphic on the right.
    track = (560, 250, 880, 278)
    draw.rounded_rectangle(track, radius=14, fill=(16, 48, 64, 220), outline=(186, 230, 240, 255), width=2)
    fill_end = 560 + int((880 - 560) * 0.85)
    draw.rounded_rectangle((560, 250, fill_end, 278), radius=14, fill=(64, 176, 196, 230))
    knob_x = fill_end
    draw.ellipse((knob_x - 16, 240, knob_x + 16, 288), fill=(236, 248, 250, 255), outline=(12, 48, 64, 255), width=2)
    percent_font = ImageFont.truetype(FONT_BOLD, 54)
    outlined_text(draw, (620, 150), "85%", percent_font, (232, 248, 252))

    title_font = ImageFont.truetype(FONT_BOLD, 40)
    sub_font = ImageFont.truetype(FONT_BOLD, 26)
    body_font = ImageFont.truetype(FONT_REG, 20)
    outlined_text(draw, (48, 48), "EROMRAB'S WATER OPACITY", title_font, (232, 248, 252))
    outlined_text(draw, (48, 96), "HUD slider · 0.1.0", sub_font, (140, 210, 220))
    draw.line([(48, 142), (500, 142)], fill=(160, 220, 230), width=2)
    lines = (
        "Adjust opaque-water visibility",
        "Upper-right control, next to Layers",
        "See-through build mode stays vanilla",
        "Required by Tidetails",
    )
    y = 158
    for line in lines:
        outlined_text(draw, (48, y), f"• {line}", body_font, (245, 250, 252))
        y += 30

    canvas.convert("RGB").save(OUT, format="PNG", optimize=True)
    print("Wrote", OUT)


if __name__ == "__main__":
    main()
