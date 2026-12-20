#!/usr/bin/env python3
"""Generate cohesive dark-studio brand assets (.ico + Inno Setup BMPs) for Avatar Workbench."""
from __future__ import annotations

from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ASSETS_DIR = Path(__file__).resolve().parent / "assets"

# Authentic palette from editions/codex/unity/AvatarWorkbench/Editor/WorkbenchStyles.uss
CANVAS = (21, 24, 29)        # #15181d
PANEL = (29, 33, 40)         # #1d2128
RAISED = (38, 43, 51)        # #262b33
BORDER = (52, 59, 69)        # #343b45
PEACH = (236, 148, 111)      # #ec946f
PEACH_LIGHT = (243, 164, 129)# #f3a481
PEACH_DARK = (176, 94, 62)
INK = (36, 23, 15)           # #24170f
MINT = (127, 214, 164)       # #7fd6a4
TEXT = (236, 239, 244)
MUTED = (154, 165, 180)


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
    """Render stylized geometric Avatar Workbench studio emblem on transparent canvas."""
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)

    pad = int(size * 0.06)
    rad = int(size * 0.22)
    # Outer rounded studio tile
    draw.rounded_rectangle([pad, pad, size - pad, size - pad], radius=rad, fill=(*PANEL, 255), outline=(*BORDER, 255), width=max(2, size // 42))

    # Subtle warm glow inside top-left
    glow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    gdraw = ImageDraw.Draw(glow)
    gdraw.ellipse([int(size * 0.12), int(size * 0.08), int(size * 0.88), int(size * 0.84)], fill=(*PEACH, 48))
    glow = glow.filter(ImageFilter.GaussianBlur(size * 0.09))
    img = Image.alpha_composite(img, glow)
    draw = ImageDraw.Draw(img)

    # Stylized isometric 3D diamond / avatar silhouette bust inside ring
    cx, cy = size * 0.5, size * 0.5
    outer_r = size * 0.30
    draw.ellipse([cx - outer_r, cy - outer_r, cx + outer_r, cy + outer_r], outline=(*PEACH, 190), width=max(2, size // 28))

    # Head sphere / polygon facet
    head_r = size * 0.115
    hy = size * 0.355
    draw.ellipse([cx - head_r, hy - head_r, cx + head_r, hy + head_r], fill=(*PEACH_LIGHT, 255))
    # Subtle highlight facet on head
    draw.ellipse(
        [cx - head_r * 0.52, hy - head_r * 0.62, cx + head_r * 0.18, hy + head_r * 0.08],
        fill=(255, 224, 206, 170),
    )

    # Layered shoulder / outfit rig cape polygon
    shoulders = [
        (cx - size * 0.23, size * 0.72),
        (cx - size * 0.16, size * 0.52),
        (cx - size * 0.05, size * 0.49),
        (cx, size * 0.55),
        (cx + size * 0.05, size * 0.49),
        (cx + size * 0.16, size * 0.52),
        (cx + size * 0.23, size * 0.72),
        (cx, size * 0.79),
    ]
    draw.polygon(shoulders, fill=(*PEACH, 255))
    # Right facet shade for 3D depth
    right_facet = [
        (cx, size * 0.55),
        (cx + size * 0.05, size * 0.49),
        (cx + size * 0.16, size * 0.52),
        (cx + size * 0.23, size * 0.72),
        (cx, size * 0.79),
    ]
    draw.polygon(right_facet, fill=(*PEACH_DARK, 185))

    # Corner status dot (mint verified check glow)
    dx, dy = size * 0.77, size * 0.23
    dr = size * 0.068
    draw.ellipse([dx - dr * 1.45, dy - dr * 1.45, dx + dr * 1.45, dy + dr * 1.45], fill=(*PANEL, 255))
    draw.ellipse([dx - dr, dy - dr, dx + dr, dy + dr], fill=(*MINT, 255))
    return img


def generate_ico(out_path: Path) -> None:
    master = draw_brand_mark(512)
    sizes = [(16, 16), (32, 32), (48, 48), (64, 64), (256, 256)]
    master.save(out_path, format="ICO", sizes=sizes)


def generate_wizard_banner(out_path: Path) -> None:
    """164x314 24-bit BMP matching Inno Setup modern wizard side panel."""
    w, h = 164, 314
    # Render at 2x for crisp anti-aliasing
    sw, sh = w * 2, h * 2
    img = Image.new("RGBA", (sw, sh), (*CANVAS, 255))
    draw = ImageDraw.Draw(img)

    # Vertical studio gradient
    for y in range(sh):
        t = y / float(sh - 1)
        r = int(PANEL[0] * (1 - t) + CANVAS[0] * t)
        g = int(PANEL[1] * (1 - t) + CANVAS[1] * t)
        b = int(PANEL[2] * (1 - t) + CANVAS[2] * t)
        draw.line([(0, y), (sw, y)], fill=(r, g, b, 255))

    # Subtle perspective drafting grid
    grid_color = (42, 49, 60, 140)
    for gx in range(0, sw, 32):
        draw.line([(gx, 0), (gx, sh)], fill=grid_color, width=1)
    for gy in range(0, sh, 32):
        draw.line([(0, gy), (sw, gy)], fill=grid_color, width=1)

    # Warm ambient halo behind emblem
    halo = Image.new("RGBA", (sw, sh), (0, 0, 0, 0))
    hdraw = ImageDraw.Draw(halo)
    hdraw.ellipse([-40, 20, sw + 40, 320], fill=(*PEACH, 45))
    halo = halo.filter(ImageFilter.GaussianBlur(42))
    img = Image.alpha_composite(img, halo)
    draw = ImageDraw.Draw(img)

    # Right edge subtle peach accent bar
    draw.rectangle([sw - 4, 0, sw, sh], fill=(*PEACH, 200))

    # Emblem
    mark = draw_brand_mark(220)
    img.alpha_composite(mark, ((sw - 220) // 2, 76))

    # Typography
    f_title = load_font(34, bold=True)
    f_sub = load_font(20, bold=False)
    f_tag = load_font(18, bold=False)
    draw = ImageDraw.Draw(img)

    for text, y, font, color in [
        ("Avatar", 328, f_title, TEXT),
        ("Workbench", 370, f_title, PEACH_LIGHT),
        ("VRChat 改模工作台", 426, f_sub, TEXT),
        ("桌面客户端 · 完整版", 464, f_tag, MUTED),
    ]:
        bbox = draw.textbbox((0, 0), text, font=font)
        tw = bbox[2] - bbox[0]
        draw.text(((sw - tw) // 2, y), text, font=font, fill=color)

    # Edition indicator pills at bottom
    pills = [("Codex", PEACH), ("DSH", (130, 178, 240)), ("Antigravity", MINT)]
    py = 540
    for label, dot_col in pills:
        px = 52
        draw.rounded_rectangle([px, py, sw - px, py + 24], radius=12, fill=(*RAISED, 235), outline=(*BORDER, 255), width=1)
        draw.ellipse([px + 12, py + 8, px + 20, py + 16], fill=(*dot_col, 255))
        draw.text((px + 28, py + 2), label, font=load_font(15, bold=False), fill=TEXT)
        py += 30

    final = img.convert("RGB").resize((w, h), Image.Resampling.LANCZOS)
    final.save(out_path, format="BMP")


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
