"""產生功能區圖示：python3 tools/icons.py (需要 Pillow)。

仿 AutoCAD 內建圖示：灰色細線、淺灰填色、藍色重點。深色、淺色介面各一套。
每種解析度分別繪製，直線都對齊像素，因此不會模糊。座標以 32 × 32 為準。
"""
import math, sys
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
SS = 8  # 斜線、弧線的反鋸齒倍率
THEMES = {
    "dark":  dict(line="#D3D7DC", mid="#969EA8", fill="#66707C", soft="#4A545F", blue="#58B4F2", tint="#2F6386", green="#7CC36A", paper="#59636F", on="#FFFFFF"),
    "light": dict(line="#4B5058", mid="#8A919A", fill="#C3C9D0", soft="#DEE2E6", blue="#1A7FC4", tint="#B5D9F1", green="#3E9A3A", paper="#FFFFFF", on="#FFFFFF"),
}

class Icon:
    def __init__(self, n, theme):
        self.n, self.k, self.t = n, n / 32, THEMES[theme]
        self.small = n < 24
        self.w = max(1, round(self.k * 1.0))          # 細線寬 (像素)
        self.im = Image.new("RGBA", (n * SS, n * SS), (0, 0, 0, 0))
        self.d = ImageDraw.Draw(self.im)
    def c(self, name): return self.t[name]
    def px(self, v): return round(v * self.k)          # 對齊像素
    def rect(self, x0, y0, x1, y1, fill=None, line=None, w=1):
        a, b, c, d = (self.px(v) * SS for v in (x0, y0, x1, y1)); lw = self.w * w * SS
        if fill: self.d.rectangle([a, b, c - 1, d - 1], fill=self.c(fill))
        if line:
            for r in ([a, b, c, b + lw], [a, d - lw, c, d], [a, b, a + lw, d], [c - lw, b, c, d]):
                self.d.rectangle([r[0], r[1], r[2] - 1, r[3] - 1], fill=self.c(line))
    def h(self, x0, x1, y, color, w=1, dash=None): self._axis(x0, x1, y, color, w, dash, True)
    def v(self, y0, y1, x, color, w=1, dash=None): self._axis(y0, y1, x, color, w, dash, False)
    def _axis(self, p, q, at, color, w, dash, horizontal):
        at = self.px(at) * SS; lw = self.w * w * SS; spans = []
        if dash:
            i, p = 0, float(p)
            while p < q:
                e = min(q, p + dash[i % len(dash)])
                if i % 2 == 0: spans.append((p, e))
                p, i = e, i + 1
        else: spans = [(p, q)]
        for a, b in spans:
            a, b = self.px(a) * SS, max(self.px(b), self.px(a) + 1) * SS
            r = [a, at, b - 1, at + lw - 1] if horizontal else [at, a, at + lw - 1, b - 1]
            self.d.rectangle(r, fill=self.c(color))
    def poly(self, pts, fill, line=None):
        p = [(x * self.k * SS, y * self.k * SS) for x, y in pts]
        self.d.polygon(p, fill=self.c(fill))
        if line: self.d.line(p + p[:2], fill=self.c(line), width=self.w * SS, joint="curve")
    def path(self, pts, color, w):
        self.d.line([(x * self.k * SS, y * self.k * SS) for x, y in pts], fill=self.c(color), width=round(w * self.k * SS), joint="curve")
    def arc(self, x, y, r, a0, a1, color, w=None):
        lw = round(w * self.k * SS) if w else self.w * SS
        b = [(x - r) * self.k * SS, (y - r) * self.k * SS, (x + r) * self.k * SS, (y + r) * self.k * SS]
        self.d.arc(b, a0, a1, fill=self.c(color), width=lw)
    def disc(self, x, y, r, color):
        self.d.ellipse([(x - r) * self.k * SS, (y - r) * self.k * SS, (x + r) * self.k * SS, (y + r) * self.k * SS], fill=self.c(color) if color else (0, 0, 0, 0))
    def erase(self, x0, y0, x1, y1): self.d.rectangle([self.px(x0) * SS, self.px(y0) * SS, self.px(x1) * SS - 1, self.px(y1) * SS - 1], fill=(0, 0, 0, 0))
    def grip(self, x, y, r=1.5):
        s = max(3, round(2 * r * self.k)); a, b = self.px(x) - s // 2, self.px(y) - s // 2
        self.d.rectangle([a * SS, b * SS, (a + s) * SS - 1, (b + s) * SS - 1], fill=self.c("blue"))
    def out(self): return self.im.resize((self.n, self.n), Image.BOX)

def plan(i, x0=3, y0=3, x1=29, y1=29, wall="line", fill="fill", door=True):
    """雙線牆的平面圖，含隔間、門。"""
    t = 3
    mx, my = (x0 + x1) // 2 + 1, (y0 + y1) // 2 + 2
    if i.small:
        i.rect(x0, y0, x1, y1, None, wall); i.v(y0, y1, mx, wall); i.h(x0, mx, my, wall); return
    i.rect(x0, y0, x1, y1, fill, wall); i.erase(x0 + t, y0 + t, x1 - t, y1 - t)
    i.rect(mx - 1, y0 + t - 1, mx + 2, y1 - t + 1, fill, wall)
    i.rect(x0 + t - 1, my - 1, mx, my + 2, fill, wall)
    if door:  # 右側房間的門與開門弧線
        i.erase(mx - 1, y0 + 6, mx + 2, y0 + 12); i.h(mx - 1, mx + 2, y0 + 6, wall); i.h(mx - 1, mx + 2, y0 + 11, wall)
        i.h(mx + 2, mx + 7, y0 + 11, wall); i.arc(mx + 2, y0 + 11.5, 5, 270, 360, "mid")

def frame(i, x0, y0, x1, y1, grips=True):
    i.rect(x0, y0, x1, y1, None, "blue")
    if grips and not i.small:
        for x in (x0 + 1, x1 - 1):
            for y in (y0 + 1, y1 - 1): i.grip(x, y, 1.5)

def clip(i):  # 只有框內保留完整圖形，框外剩虛線
    y0, y1 = 10, 22
    plan(i, 4, 2, 28, 30, door=False)
    i.erase(0, 0, 32, y0); i.erase(0, y1, 32, 32)
    for a, b in ((2, y0), (y1, 30)):
        for x in (4, 17, 27): i.v(a, b, x, "mid", dash=(2, 1.5))
    i.h(4, 28, 2, "mid", dash=(2, 1.5)); i.h(4, 28, 29, "mid", dash=(2, 1.5))
    frame(i, 1, y0 - 1, 31, y1 + 1)

def cursor(i, x, y, s=1.0):
    p = [(0, 0), (0, 13), (3.1, 10.2), (5.2, 15), (7.6, 14), (5.5, 9.3), (9.6, 9.3)]
    i.poly([(x + a * s, y + b * s) for a, b in p], "paper" if i.t is THEMES["light"] else "on", "line" if i.t is THEMES["light"] else "soft")

def edit(i):
    if not i.small: i.rect(7, 8, 19, 18, "soft")
    i.rect(3, 4, 23, 22, None, "blue")
    for x, y in ((4, 5), (13, 5), (22, 5), (4, 13), (4, 21), (13, 21)): i.grip(x, y, 1.5)
    if not i.small:
        i.rect(7, 8, 19, 18, None, "line"); i.v(8, 18, 12, "line"); i.h(12, 19, 12, "line")
    cursor(i, 19, 14, 1.12)

def flip(i):  # 如內建的鏡射：虛線為翻轉軸
    i.rect(5, 3, 27, 12, "soft", "mid")
    if not i.small:
        i.v(3, 12, 12, "mid"); i.h(12, 27, 7, "mid")
    i.h(1, 31, 15, "line", dash=(6, 1.5, 2, 1.5))
    i.rect(5, 19, 27, 29, "tint", "blue")
    if not i.small:
        i.v(20, 28, 12, "line"); i.h(12, 26, 24, "line")
        for x in (6, 26):
            for y in (20, 28): i.grip(x, y, 1.5)
    i.path([(20, 6), (20, 19)], "line", 2.2); i.poly([(15.6, 17), (24.4, 17), (20, 23)], "line")

def badge(i, x, y, r):
    i.disc(x, y, r + 1.4, None); i.disc(x, y, r, "green")

def add(i):
    i.rect(3, 3, 25, 23, None, "blue")
    if not i.small:
        for x, y in ((4, 4), (24, 4), (4, 22)): i.grip(x, y, 1.5)
    i.rect(7, 8, 14, 18, "fill", "line")
    if not i.small:
        i.h(17, 22, 9, "line"); i.h(17, 22, 12, "mid"); i.path([(7, 18), (14, 8)], "line", 0.9)
    badge(i, 23, 22.5, 7)
    s = max(2, round(2 * i.k)); c = [i.px(23), i.px(22.5)]; l = round(4 * i.k)
    for w, h in ((l, s / 2), (s / 2, l)):
        i.d.rectangle([(c[0] - w) * SS, (c[1] - h) * SS, (c[0] + w) * SS - 1, (c[1] + h) * SS - 1], fill=i.c("on"))

def off(i):  # 完整平面圖加還原箭頭
    plan(i, 2, 2, 26, 26, door=False)
    i.disc(21.5, 21.5, 10.4, None)
    i.arc(22, 22.5, 7, 215, 480, "blue", 2.6)
    i.poly([(11.2, 21.6), (13.2, 12.6), (20.6, 18.4)], "blue")

def toggle(i):  # 燈泡，同內建的隱藏、隔離物件
    if not i.small:
        plan(i, 2, 2, 24, 24, wall="mid", fill="soft", door=False)
        i.disc(21, 17, 9.6, None); i.erase(15, 22, 27, 32)
    x, y, r = (21, 17, 8) if not i.small else (16, 12, 10)
    i.disc(x, y, r, "line"); i.disc(x, y, r - max(1.1, 1 / i.k), "tint" if i.t is THEMES["light"] else "blue")
    b = y + r - 1
    i.rect(x - 4, b, x + 4, b + 4, "fill", "line"); i.rect(x - 2, b + 4, x + 2, b + 6, "line")

def test(i):  # 檢查表
    i.rect(5, 4, 25, 30, "paper", "line")
    i.rect(10, 2, 20, 7, "fill", "line")
    for n, y in enumerate((11, 16, 21)):
        if i.small and n == 2: continue
        i.rect(8, y, 11, y + 3, None, "mid"); i.h(13, 22 if n < 2 else 17, y + 1, "mid")
    badge(i, 23.5, 23.5, 7)
    i.path([(19.9, 23.7), (22.6, 26.4), (27.2, 20.8)], "on", 2)

def update(i):  # 下載到電腦
    i.rect(2, 11, 30, 25, "soft", "line")
    i.rect(12, 25, 20, 28, "fill", "line"); i.h(8, 24, 28, "line", 1 if i.small else 2)
    i.erase(10, 9, 22, 12)
    w = 2.5
    i.poly([(16 - w, 2), (16 + w, 2), (16 + w, 12), (22, 12), (16, 21), (10, 12), (16 - w, 12)], "blue")

ICONS = (clip, edit, flip, add, toggle, off, test, update)

def draw(fn, n, theme):
    i = Icon(n, theme); fn(i); return i.out()

if __name__ == "__main__":
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / "src/DrawingClip/Icons"
    out.mkdir(exist_ok=True)
    for old in out.glob("*.png"): old.unlink()
    for fn in ICONS:
        for theme in THEMES:
            for size in (16, 32):
                for k in (1, 1.5, 2, 3):
                    n = int(size * k)
                    draw(fn, n, theme).save(out / f"{fn.__name__}_{theme}{size}_{n}.png", dpi=(96 * k, 96 * k))
    # 安裝程式圖示
    sizes = [draw(clip, n, "light") for n in (256, 48, 32, 16)]
    sizes[0].save(ROOT / "src/DrawingClip.Installer/app.ico", sizes=[x.size for x in sizes], append_images=sizes[1:])
