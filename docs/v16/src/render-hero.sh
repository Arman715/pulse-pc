#!/bin/sh
# Re-render hero images: run from docs/v16/src (needs Edge + python Pillow)
D=$(pwd)
for l in en ru; do
 "/c/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=2 --screenshot="$(cygpath -w $D/hero-$l.png)" --window-size=1280,560 "file:///$(cygpath -m $D)/hero-$l.html"
 python -c "from PIL import Image;im=Image.open('hero-$l.png').convert('RGB');im=im.resize((1600,700),Image.LANCZOS);im.save('../$l/hero.jpg',quality=85,optimize=True,progressive=True)"
 rm -f hero-$l.png
done
