# Builds feature images for the README from raw screenshots (SRC) into docs/v16/<lang>/.
import os, sys
from PIL import Image, ImageDraw, ImageFont
SRC = r"C:\PulseSite\site\v8\shots"
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
FONT = r"C:\Windows\Fonts\segoeuib.ttf"
NAMES = {"en": ["Arcade","Sakura","Volcano","Orbit"], "ru": ["Аркада","Сакура","Вулкан","Орбита"]}
def save(im, path, w):
    im = im.convert("RGB")
    if im.width > w: im = im.resize((w, round(im.height*w/im.width)), Image.LANCZOS)
    im.save(path, "JPEG", quality=85, optimize=True, progressive=True)
for lang in ("en","ru"):
    s = lambda n: Image.open(os.path.join(SRC, lang, n+"-dark.png"))
    o = lambda n: os.path.join(OUT, lang, n+".jpg")
    save(s("capsule-main"), o("capsule"), 1100)
    save(s("phone"), o("phone"), 1100)
    save(s("overlay"), o("overlay"), 1200)
    save(s("lighting"), o("lighting"), 1200)
    save(s("overview"), o("overview"), 1500)
    r = s("sessions-report"); w,h = r.size
    save(r.crop((0, round(h*0.155), w, round(h*0.76))), o("report"), 1200)
    cw = 700; f = ImageFont.truetype(FONT, 30); tiles = []
    for key, name in zip(["arcade","sakura","volcano","orbit"], NAMES[lang]):
        im = s("overview-"+key).convert("RGB"); im = im.resize((cw, round(im.height*cw/im.width)), Image.LANCZOS)
        d = ImageDraw.Draw(im); tw = d.textlength(name, font=f)
        d.rounded_rectangle((14,14,14+tw+32,14+52), 12, fill=(21,20,19,255), outline=(232,102,74))
        d.text((30,20), name, font=f, fill=(242,238,229)); tiles.append(im)
    g = 10; th = tiles[0].height
    canvas = Image.new("RGB", (cw*2+g, th*2+g), (21,20,19))
    for i,t in enumerate(tiles): canvas.paste(t, ((i%2)*(cw+g), (i//2)*(th+g)))
    save(canvas, o("styles"), 1400)
