"""產生功能區圖示：python3 tools/icons.py (需要 Pillow)。每個圖示輸出 1、1.5、2、3 倍解析度。"""
from pathlib import Path
from PIL import Image, ImageDraw

OUT = Path(__file__).parent.parent / "src/DrawingClip/Icons"
S = 1536; U = S / 32
BLUE, ORANGE, GREEN, RED, GREY, WHITE = (58,150,240,255), (245,148,30,255), (52,178,98,255), (228,62,54,255), (150,160,172,255), (255,255,255,255)

class Icon:
    def __init__(self):
        self.im = Image.new("RGBA", (S, S), (0, 0, 0, 0)); self.d = ImageDraw.Draw(self.im)
    def line(self, c, pts, w):
        p = [(x*U, y*U) for x, y in pts]; r = w*U/2
        self.d.line(p, fill=c, width=round(w*U), joint="curve")
        for x, y in p: self.d.ellipse([x-r, y-r, x+r, y+r], fill=c)
    def box(self, c, x0, y0, x1, y1, r=0, outline=None, w=0):
        self.d.rounded_rectangle([x0*U, y0*U, x1*U, y1*U], r*U, fill=c, outline=outline, width=round(w*U))
    def dot(self, c, x, y, r): self.d.ellipse([(x-r)*U, (y-r)*U, (x+r)*U, (y+r)*U], fill=c)
    def poly(self, c, pts): self.d.polygon([(x*U, y*U) for x, y in pts], fill=c)
    def cut(self, x, y, r): self.dot((0, 0, 0, 0), x, y, r)

def plan(i, c, w):  # 平面圖：外牆、隔間
    i.line(c, [(4, 4), (28, 4), (28, 28), (4, 28), (4, 4)], w)
    i.line(c, [(16, 4), (16, 28)], w); i.line(c, [(4, 19), (16, 19)], w)

def clip(i):  # 框內鮮明、框外淡化
    plan(i, GREY[:3] + (120,), 1.8)
    band = Icon(); plan(band, BLUE, 2.6)
    crop = (0, round(10*U), S, round(22*U)); i.d.rectangle(crop, fill=(0, 0, 0, 0))
    i.im.paste(band.im.crop(crop), crop[:2])
    i.box(None, 1.2, 9, 30.8, 23, 1, ORANGE, 2.4)

def edit(i):  # 框、控制點、向外拉的箭頭
    i.box(None, 4, 4, 22, 22, 0.5, ORANGE, 2.4)
    for x, y in ((5, 5), (21, 5), (5, 21)): i.box(BLUE, x-3, y-3, x+3, y+3, 0.8)
    i.line(BLUE, [(14, 14), (26, 26)], 3)
    i.poly(BLUE, [(30.5, 30.5), (30.5, 19.5), (19.5, 30.5)])

def off(i):  # 完整平面圖加還原箭頭
    plan(i, BLUE, 2.4)
    i.cut(21, 21, 11.4)
    i.d.arc([14*U, 14*U, 28*U, 28*U], 200, 110, fill=ORANGE, width=round(3*U))
    i.poly(ORANGE, [(11.2, 21.6), (20.2, 19.6), (13.2, 12.6)])

def add(i):
    i.box(None, 2.5, 2.5, 24, 24, 0.5, ORANGE, 2.4); i.line(BLUE, [(8, 9), (18, 9)], 2.4); i.line(BLUE, [(8, 15), (14, 15)], 2.4)
    i.cut(22.5, 22.5, 9.8); i.dot(GREEN, 22.5, 22.5, 8.4)
    i.line(WHITE, [(22.5, 18), (22.5, 27)], 2.4); i.line(WHITE, [(18, 22.5), (27, 22.5)], 2.4)

def flip(i):  # 沿中間的剖切線翻到另一側
    i.box(None, 3, 2.5, 29, 12, 0.5, GREY[:3] + (150,), 2.2)
    i.line(ORANGE, [(1.5, 16), (30.5, 16)], 2.2)
    i.box(BLUE[:3] + (70,), 3, 20, 29, 29.5, 0.5, BLUE, 2.4)
    i.line(GREEN, [(16, 6), (16, 20)], 3.2); i.poly(GREEN, [(9.5, 18.5), (22.5, 18.5), (16, 27)])

def update(i):  # 下載
    i.line(BLUE, [(16, 3.5), (16, 15)], 4); i.poly(BLUE, [(7.5, 13), (24.5, 13), (16, 22.5)])
    i.line(ORANGE, [(4, 20), (4, 28), (28, 28), (28, 20)], 3)

def test(i):
    i.dot(GREEN, 16, 16, 14); i.line(WHITE, [(9.5, 16.5), (14.2, 21.2), (22.8, 11.4)], 3.4)

if __name__ == "__main__":
    for old in OUT.glob("*.png"): old.unlink()
    for draw in (clip, edit, flip, add, off, test, update):
        i = Icon(); draw(i)
        for size in (16, 32):
            for k in (1, 1.5, 2, 3):
                n = int(size*k)
                i.im.resize((n, n), Image.LANCZOS).save(OUT / f"{draw.__name__}{size}_{n}.png", dpi=(96*k, 96*k))
    i = Icon(); clip(i)
    i.im.resize((256, 256), Image.LANCZOS).save(OUT.parent.parent / "DrawingClip.Installer/app.ico", sizes=[(16,16),(32,32),(48,48),(256,256)])
