# Gera o icone do aplicativo personalizavel (pagina + selo + caneta) como .ico
# multi-resolucao (16..256) e .png 512. Rodar a partir da pasta PDFStudioLocal:
#   python tools/make-icon.py [--theme acrobat|indigo|emerald|obsidian|gold] [--badge PDF] [--output-dir src/PDFStudio.App]
# O resultado vai por padrao para src/PDFStudio.App/appicon.ico|png (ApplicationIcon do
# csproj e SetupIconFile do instalador). Dependencia: Pillow (pip install pillow).

import argparse
import math
import os
from PIL import Image, ImageDraw, ImageFont

THEMES = {
    "acrobat": ((225, 37, 27, 255), (158, 20, 14, 255), "PDF"),
    "indigo": ((79, 70, 229, 255), (49, 46, 129, 255), "PRO"),
    "emerald": ((11, 135, 91, 255), (6, 78, 59, 255), "DOC"),
    "obsidian": ((30, 31, 34, 255), (20, 115, 230, 255), "PDF"),
    "gold": ((217, 119, 6, 255), (146, 64, 14, 255), "VIP"),
}


def parse_hex_color(value):
    raw = value.strip().lstrip("#")
    if len(raw) == 6:
        r, g, b = int(raw[0:2], 16), int(raw[2:4], 16), int(raw[4:6], 16)
        return (r, g, b, 255)
    raise ValueError(f"Cor hex invalida: {value}")


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(4))


def build_icon(theme_name: str, badge: str | None, primary_hex: str | None, accent_hex: str | None, output_dir: str):
    S = 512
    top, bot, default_badge = THEMES.get(theme_name.lower(), THEMES["indigo"])
    if primary_hex:
        top = parse_hex_color(primary_hex)
    if accent_hex:
        bot = parse_hex_color(accent_hex)
    badge_text = (badge or default_badge).strip().upper()[:4] or "PDF"

    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    grad = Image.new("RGBA", (S, S))
    gd = ImageDraw.Draw(grad)
    for y in range(S):
        gd.line([(0, y), (S, y)], fill=lerp(top, bot, y / S))
    mask = Image.new("L", (S, S), 0)
    md = ImageDraw.Draw(mask)
    md.rounded_rectangle([16, 16, S - 16, S - 16], radius=112, fill=255)
    img.paste(grad, (0, 0), mask)

    px0, py0, px1, py1 = 116, 86, 372, 434
    fold = 56
    d.polygon([(px0, py0), (px1 - fold, py0), (px1, py0 + fold), (px1, py1), (px0, py1)], fill=(250, 247, 240, 255))
    d.polygon([(px1 - fold, py0), (px1 - fold, py0 + fold), (px1, py0 + fold)], fill=(214, 210, 200, 255))

    lx0, lx1 = px0 + 34, px1 - 34
    for i, y in enumerate(range(158, 300, 48)):
        w = lx1 if i < 2 else lx1 - 76
        d.rounded_rectangle([lx0, y, w, y + 20], radius=10, fill=(148, 163, 184, 255))

    # Selo inferior personalizavel
    d.rounded_rectangle([74, 302, 438, 420], radius=30, fill=bot, outline=(255, 255, 255, 190), width=6)
    try:
        font = ImageFont.truetype("segoeuib.ttf", 78 if len(badge_text) <= 3 else 64)
    except OSError:
        font = ImageFont.load_default()
    d.text((256, 361), badge_text, fill=(255, 255, 255, 255), font=font, anchor="mm")

    # Caneta de edicao diagonal sobre a pagina
    pen = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    pd = ImageDraw.Draw(pen)
    ang = math.radians(38)
    cx, cy = 374, 224
    L, W = 175, 48
    dx, dy = math.cos(ang), math.sin(ang)
    nx, ny = -dy, dx

    def p(a, b):
        return (cx + dx * a + nx * b, cy + dy * a + ny * b)

    body = [p(-L / 2, -W / 2), p(L / 2 - 40, -W / 2), p(L / 2 - 40, W / 2), p(-L / 2, W / 2)]
    tip = [p(L / 2 - 40, -W / 2), p(L / 2 + 12, -4), p(L / 2 - 40, W / 2)]
    pd.polygon(body, fill=(30, 36, 46, 255))
    pd.polygon(tip, fill=(245, 184, 46, 255))
    img = Image.alpha_composite(img, pen)

    os.makedirs(output_dir, exist_ok=True)
    png_path = os.path.join(output_dir, "appicon.png")
    ico_path = os.path.join(output_dir, "appicon.ico")
    img.save(png_path)
    sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
    img.save(ico_path, sizes=sizes)
    print(f"gerado: {ico_path} + {png_path} (tema={theme_name}, selo={badge_text})")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Gerador de icone personalizavel para PDFStudioLocal")
    parser.add_argument("--theme", default="acrobat", choices=list(THEMES.keys()), help="Preset visual")
    parser.add_argument("--badge", default=None, help="Texto curto do selo (ate 4 letras)")
    parser.add_argument("--primary", default=None, help="Cor primaria hex (#RRGGBB)")
    parser.add_argument("--accent", default=None, help="Cor de destaque hex (#RRGGBB)")
    parser.add_argument("--output-dir", default="src/PDFStudio.App", help="Pasta de saida")
    args = parser.parse_args()
    build_icon(args.theme, args.badge, args.primary, args.accent, args.output_dir)
