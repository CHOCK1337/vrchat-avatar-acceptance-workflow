#!/usr/bin/env python3
"""Generate cohesive light studio brand assets (.ico + Inno Setup BMPs) for Avatar Workbench."""
from __future__ import annotations

from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ASSETS_DIR = Path(__file__).resolve().parent / "assets"

# Authentic palette from editions/codex/unity/AvatarWorkbench/Editor/WorkbenchStyles.uss
PANEL = (255, 255, 255)
VIOLET = (99, 82, 206)
INK = (35, 32, 56)


def load_font(size: int, bold: bool = False) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    candidates = (
        [r"C:\Windows\Fonts\msyhbd.ttc", r"C:\Windows\Fonts\segoeuib.ttf", r"C:\Windows\Fonts\arialbd.ttf"]
        if bold
        else [r"C:\Windows\Fonts\msyh.ttc", r"C:\Windows\Fonts\segoeui.ttf", r"C:\Windows\Fonts\arial.ttf"]
    )
    for path in candidates:
        if Path(path).is_file():
            try:
                return ImageFont.truetype(path, size)
            except OSError:
                continue
    return ImageFont.load_default()


def draw_brand_mark(size: int = 512) -> Image.Image:
    """Match the 24-unit Avatar Workbench mark in desktop/qt_app/icons.py."""
    result = Image.new("RGBA", (size, size))
    d = ImageDraw.Draw(result)
    u = size / 24
    d.rounded_rectangle((.5*u, .5*u, 23.5*u, 23.5*u), 6.4*u, fill=VIOLET)
    points = [(4,16.7), (10.2,5.7), (13.5,5.7), (20.1,16.7), (16.4,16.7), (11.9,9.1), (7.5,16.7)]
    d.polygon([(x*u, y*u) for x, y in points], fill="white")
    d.ellipse((10.2*u, 13.6*u, 13.8*u, 17.2*u), fill="#d5cfff")
    return result


def generate_ico(out_path: Path) -> None:
    master = draw_brand_mark(512)
    sizes = [(16, 16), (32, 32), (48, 48), (64, 64), (256, 256)]
    master.save(out_path, format="ICO", sizes=sizes)


def generate_wizard_banner(out_path: Path) -> None:
    """164x314 24-bit BMP matching Inno Setup modern wizard side panel."""
    img = Image.new("RGBA", (656, 1256), "#eeecf8")
    draw = ImageDraw.Draw(img)
    draw.ellipse((-104, 670, 832, 1606), fill="#e4e0f4")
    draw.ellipse((8, 790, 720, 1502), fill="#dcd6ef")
    for y in (930, 977):
        draw.arc((-600, y-280, 1460, y+420), 183, 355, fill="white", width=4)
    for x, y, s in [(124, 860, 35), (501, 637, 18), (453, 1012, 45)]:
        draw.polygon([(x, y-s), (x+s*.3, y-s*.3), (x+s, y), (x+s*.3, y+s*.3),
                      (x, y+s), (x-s*.3, y+s*.3), (x-s, y), (x-s*.3, y-s*.3)], fill=VIOLET)
    img.alpha_composite(draw_brand_mark(192), (54, 94))
    draw.text((64, 344), "Avatar", font=load_font(80, True), fill=INK)
    draw.text((64, 438), "Workbench", font=load_font(80, True), fill=INK)
    img.convert("RGB").resize((164, 314), Image.Resampling.LANCZOS).save(out_path, format="BMP")


def generate_wizard_small(out_path: Path) -> None:
    """55x58 24-bit BMP matching Inno Setup top-right wizard header badge."""
    w, h = 55, 58
    sw, sh = w * 4, h * 4
    img = Image.new("RGBA", (sw, sh), (*PANEL, 255))
    mark = draw_brand_mark(min(sw, sh) - 20)
    img.alpha_composite(mark, ((sw - mark.width) // 2, (sh - mark.height) // 2))
    final = img.convert("RGB").resize((w, h), Image.Resampling.LANCZOS)
    final.save(out_path, format="BMP")


def main() -> int:
    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    ico = ASSETS_DIR / "avatar_workbench.ico"
    banner = ASSETS_DIR / "wizard_banner.bmp"
    small = ASSETS_DIR / "wizard_small.bmp"
    generate_ico(ico)
    generate_wizard_banner(banner)
    generate_wizard_small(small)
    for path in (ico, banner, small):
        print(f"Generated {path} ({path.stat().st_size:,} bytes)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
