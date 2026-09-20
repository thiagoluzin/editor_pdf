# Gera o icone do aplicativo (pagina + caneta sobre gradiente) como .ico
# multi-resolucao (16..256) e .png 512. Rodar a partir da raiz do repo:
#   python tools/make-icon.py
# O resultado vai para src/PDFStudio.App/appicon.ico|png (ApplicationIcon do
# csproj e SetupIconFile do instalador). Dependencia: Pillow (pip install pillow).

from PIL import Image, ImageDraw
import math

S = 512
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(4))


# Fundo: quadrado arredondado com gradiente vertical indigo -> violeta.
top, bot = (30, 58, 138, 255), (79, 70, 229, 255)
grad = Image.new("RGBA", (S, S))
gd = ImageDraw.Draw(grad)
for y in range(S):
    gd.line([(0, y), (S, y)], fill=lerp(top, bot, y / S))
mask = Image.new("L", (S, S), 0)
md = ImageDraw.Draw(mask)
md.rounded_rectangle([16, 16, S - 16, S - 16], radius=112, fill=255)
img.paste(grad, (0, 0), mask)

# Pagina branca com canto dobrado.
px0, py0, px1, py1 = 120, 96, 360, 428
fold = 56
d.polygon([(px0, py0), (px1 - fold, py0), (px1, py0 + fold), (px1, py1),
           (px0, py1)], fill=(255, 255, 255, 255))
d.polygon([(px1 - fold, py0), (px1 - fold, py0 + fold), (px1, py0 + fold)],
          fill=(203, 213, 225, 255))

# Linhas de texto da pagina (a ultima, curta, e a que esta sendo editada).
lx0, lx1 = px0 + 34, px1 - 34
for i, y in enumerate(range(180, 400, 52)):
    w = lx1 if i < 3 else lx1 - 90
    d.rounded_rectangle([lx0, y, w, y + 22], radius=11, fill=(148, 163, 184, 255))

# Caneta de edicao diagonal sobre a pagina (corpo ambar, ponta escura).
pen = Image.new("RGBA", (S, S), (0, 0, 0, 0))
pd = ImageDraw.Draw(pen)
ang = math.radians(35)
cx, cy = 356, 356
L, W = 190, 54
dx, dy = math.cos(ang), math.sin(ang)
nx, ny = -dy, dx


def p(a, b):
    return (cx + dx * a + nx * b, cy + dy * a + ny * b)


body = [p(-L / 2, -W / 2), p(L / 2 - 44, -W / 2), p(L / 2 - 44, W / 2), p(-L / 2, W / 2)]
tip = [p(L / 2 - 44, -W / 2), p(L / 2 + 10, -6), p(L / 2 - 44, W / 2)]
pd.polygon(body, fill=(251, 191, 36, 255))
pd.polygon(tip, fill=(120, 53, 15, 255))
img = Image.alpha_composite(img, pen)

img.save("src/PDFStudio.App/appicon.png")
sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
img.save("src/PDFStudio.App/appicon.ico", sizes=sizes)
print("gerado: src/PDFStudio.App/appicon.ico + appicon.png")
