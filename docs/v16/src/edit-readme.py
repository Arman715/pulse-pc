# One-off: rewrites README hero, "What's new in 1.6" block and 1.6 images (kept for reference).
import re
REL = "https://github.com/Arman715/pulse-pc/releases/latest"

def img(l, n, alt):
    return f'<img src="docs/v16/{l}/{n}.jpg" alt="{alt}" width="100%">'

def tile(l, n, alt, title, text):
    return f'<td width="50%" valign="top">{img(l, n, alt)}<br><b>{title}</b><br>{text}</td>'

def ttile(title, text):
    return f'<td width="50%" valign="top"><b>{title}</b><br>{text}</td>'

EN = dict(
    hero_alt="Pulse PC 1.6 — your gaming PC: measure, understand, fix",
    boosty='<a href="https://boosty.to/pulsepc.official">❤&nbsp;Support on Boosty</a>',
    h="What's new in 1.6",
    lead="The biggest update so far. Real screenshots, dark theme.",
    tiles=[
        ('capsule', 'Capsule', 'Capsule', 'A strip at the top edge of the screen: notifications, music, Steam downloads and long tasks. It hides in games and in full-screen windows. Six tabs: real Wi‑Fi and Bluetooth switches, per-app volume, recent games, monitor brightness and HDR, system charts and "Silence".'),
        ('phone', 'Phone, rebuilt', 'Phone panel', 'A tile panel in portrait and landscape, over encrypted Wi‑Fi or a USB cable: touchpad and keyboard, task manager, files, shared clipboard, OBS. Layout and permissions are separate for each phone. <b>Android app 1.3.2</b> connects by itself and has a "Turn on the computer" button.'),
    ],
    styles=('styles', 'Four looks', 'Four looks: Arcade, Sakura, Volcano, Orbit', 'Each has its own window and its own picture of your computer on <b>Overview</b>.'),
    tiles2=[
        ('lighting', 'Lighting', 'Lighting', 'Effects and color for MSI boards, HyperX mice, Corsair VOID headsets, Logitech and other brands — with scenarios and a way back to the previous lighting.'),
        ('overlay', 'Customizable overlay', 'Overlay settings', 'Order and set of readings, position, size, your own colors. In games with an anti-cheat it explains why there is no FPS.'),
    ],
    text=[
        ('Keys that do nothing in a game', 'Mark keys next to the game ones on a keyboard diagram. One shared set and your own for each game; <i>Restore previous</i> with one button.'),
        ('Drivers', 'What is newer in the official Microsoft, NVIDIA, Intel and AMD catalogs. Links only — the app downloads and installs nothing.'),
        ('Scenarios, disk check, cleaning', "At game start: turn off extra screens, raise the monitor refresh rate, keep the screen on. <b>Disk check</b> and cleaning of other drives: Steam shader cache, temporary files, the drive's recycle bin, <i>What takes up space</i>."),
        ('Lighter in idle, kinder to a laptop battery', "In idle the app uses half the processor and memory, and the window opens a third faster. On battery it doesn't raise the power plan, keep the screen on or wake a discrete graphics card."),
    ],
    more=f'Also in 1.6: the CPU temperature from MSI Afterburner or HWiNFO; an honest 1% low with frame generation; a choice of what the advice aims at — more FPS, balance or picture quality — for each game; <i>Skip the start</i> in the report; app modules you can switch off; time spent in programs; a dead-pixel check. The full list is in the <a href="{REL}">release notes</a>.',
    d15="Added in 1.5",
    d15text="""Cautious mode for games with a strict anti-cheat (VALORANT, Call of Duty, Genshin Impact and others) — frame and game-server recording is off there;
all your games found by themselves — from stores, from folders and by behavior; memory and XMP/EXPO checks with a risk warning, blue screens in plain words,
WHEA errors and game crashes; Wi‑Fi and ping under load; a **Laptop** section; **Why is it slow right now**; **PC health**; **Installed programs**;
optional automatic updates and a portable version; every problem from the Windows logs comes with **Details and what to do**.""",
    report_alt="A full session report with the frame time chart",
    ov_text='<b>Overlay.</b> A small panel on top of the game: FPS, 1% low, graphics card, CPU, VRAM, ping, time and device battery. In 1.6 you choose the readings, their order, position, size and colors. It\'s a separate window, so nothing is injected into the game. Visible in "Borderless" and "Fullscreen windowed" modes; <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>O</kbd> hides it.',
    phone_old="a panel on your phone over the home network",
    phone_new="a tile panel on your phone (Android and iPhone)",
    overview_alt="Overview tab",
)
RU = dict(
    hero_alt="Пульс ПК 1.6 — ваш игровой ПК: измерить, понять, исправить",
    boosty='<a href="https://boosty.to/pulsepc.official">❤&nbsp;Поддержать на Boosty</a>',
    h="Что нового в 1.6",
    lead="Самое большое обновление программы. Настоящие снимки, тёмная тема.",
    tiles=[
        ('capsule', 'Капсула', 'Капсула', 'Полоса у верхнего края экрана: уведомления, музыка, загрузки Steam и долгие дела. В игре и в полноэкранных окнах прячется. Шесть вкладок: настоящие выключатели Wi‑Fi и Bluetooth, громкость каждой программы, недавние игры, яркость и HDR мониторов, графики системы и «Тишина».'),
        ('phone', '«Телефон» с нуля', 'Панель «Телефон»', 'Панель из плиток вертикально и горизонтально — по Wi‑Fi с шифрованием или по кабелю USB: тачпад и клавиатура, диспетчер задач, файлы, общий буфер, OBS. Раскладка и права — свои у каждого телефона. <b>Приложение для Android 1.3.2</b> подключается само, есть кнопка «Включить компьютер».'),
    ],
    styles=('styles', 'Четыре стиля оформления', 'Четыре стиля: Аркада, Сакура, Вулкан, Орбита', 'У каждого свой вид окна и свой рисунок компьютера на «Обзоре».'),
    tiles2=[
        ('lighting', 'Подсветка', 'Подсветка', 'Эффекты и цвет платы MSI, мышей HyperX, гарнитур Corsair VOID, устройств Logitech и других марок — со сценариями и возвратом прежней подсветки.'),
        ('overlay', 'Оверлей настраивается', 'Настройки оверлея', 'Порядок и набор показателей, место, размер, свои цвета. В играх с античитом объясняет, почему нет FPS.'),
    ],
    text=[
        ('Клавиши, которые не срабатывают в игре', 'Отметьте на схеме клавиатуры соседние с игровыми. Общий набор и свой для каждой игры; «Вернуть как было» — одной кнопкой.'),
        ('Драйверы', 'Что новее в официальных каталогах Microsoft, NVIDIA, Intel и AMD. Только ссылки — программа ничего не скачивает и не ставит.'),
        ('Сценарии, проверка дисков, очистка', 'При запуске игры: погасить лишние экраны, поднять частоту монитора, не гасить экран. <b>«Проверка дисков»</b> и очистка других дисков: кэш шейдеров Steam, временные файлы, корзина диска, «Что занимает место».'),
        ('Легче в простое, бережнее к батарее', 'В покое программа берёт вдвое меньше процессора и памяти, а окно открывается на треть быстрее. На ноутбуке от батареи не повышает питание, не держит экран и не будит отдельную видеокарту.'),
    ],
    more=f'Ещё в 1.6: температура процессора из MSI Afterburner или HWiNFO; честный «худший 1 %» с генерацией кадров; выбор, к чему вести рекомендации — больше FPS, баланс или качество картинки — для каждой игры; «Не учитывать начало» в отчёте; «Модули программы», которые можно выключить; «Время в программах»; проверка битых пикселей. Полный список — в <a href="{REL}">заметках к выпуску</a>.',
    d15="Появилось в 1.5",
    d15text="""Осторожный режим для игр со строгим античитом (VALORANT, Call of Duty, Genshin Impact и другие) — запись кадров и сервера игры там выключена;
все игры находятся сами — из магазинов, из папок и по поведению; проверка памяти и XMP/EXPO с предупреждением о рисках, синие экраны простыми словами,
ошибки WHEA и вылеты игр; Wi‑Fi и пинг под нагрузкой; раздел **«Ноутбук»**; **«Почему тормозит прямо сейчас»**; **«Здоровье ПК»**; **«Установленные программы»**;
обновление без нажатия (по желанию) и переносная версия; у каждой проблемы из журналов Windows — **«Подробнее и что делать»**.""",
    report_alt="Отчёт о сессии целиком с графиком времени кадра",
    ov_text='<b>Оверлей.</b> Небольшая табличка поверх игры: FPS, худший 1 %, видеокарта, процессор, видеопамять, пинг, время и заряд устройств. В 1.6 показатели, их порядок, место, размер и цвета выбираете вы. Это отдельное окно — в игру ничего не встраивается. Виден в режимах «Без рамки» и «Полноэкранный в окне»; <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>O</kbd> прячет его.',
    phone_old="панель на телефоне в домашней сети",
    phone_new="панель из плиток на телефоне (Android и iPhone)",
    overview_alt="Вкладка «Обзор»",
)

def section(l, C):
    r = ['<br>', '', f'## {C["h"]}', '', C['lead'], '', img(l, 'overview', C['overview_alt']), '', '<table>']
    r.append('<tr>' + ''.join(tile(l, *x) for x in C['tiles']) + '</tr>')
    s = C['styles']
    r.append(f'<tr><td colspan="2" valign="top">{img(l, s[0], s[2])}<br><b>{s[1]}</b><br>{s[3]}</td></tr>')
    r.append('<tr>' + ''.join(tile(l, *x) for x in C['tiles2']) + '</tr>')
    for i in (0, 2):
        r.append('<tr>' + ''.join(ttile(*C['text'][j]) for j in (i, i + 1)) + '</tr>')
    r += ['</table>', '', C['more'], '', f'<details>\n<summary><b>{C["d15"]}</b></summary>\n<br>\n\n{C["d15text"]}\n</details>', '']
    return '\n'.join(r)

for fn, l, C in (('README.md', 'en', EN), ('README.ru.md', 'ru', RU)):
    s = open(fn, encoding='utf-8').read()
    i = s.index('<p align="center">\n<picture>'); j = s.index('</p>', i) + 4
    s = s[:i] + f'<p align="center">\n  <img src="docs/v16/{l}/hero.jpg" alt="{C["hero_alt"]}" width="100%">\n</p>' + s[j:]
    s = s.replace('<p align="center">\n  <a href="https://github.com/Arman715/pulse-pc/releases/latest"><img',
                  '<!-- TODO 1.6.0: заменить хеш и версию в бейдже VirusTotal после сборки выпуска -->\n<p align="center">\n  <a href="https://github.com/Arman715/pulse-pc/releases/latest"><img', 1)
    k = s.index('https://www.tiktok.com/@pulse.pc6">TikTok</a>'); k = s.index('</a>', k) + 4
    s = s[:k] + '\n  &nbsp;&nbsp;·&nbsp;&nbsp;\n  ' + C['boosty'] + s[k:]
    a = s.index('<br>\n\n<picture>'); b = s.index('## ', a)
    s = s[:a] + section(l, C) + '\n' + s[b:]
    s = re.sub(r'<picture>\n  <source media="\(prefers-color-scheme: dark\)" srcset="docs/v15/%s/dark/report.png">\n.*?</picture>' % l,
               lambda m: f'<img src="docs/v16/{l}/report.jpg" alt="{C["report_alt"]}" width="100%">', s, flags=re.S)
    s = re.sub(r'<picture>\n  <source media="\(prefers-color-scheme: dark\)" srcset="docs/v15/%s/dark/overlay.png">\n.*?</picture>' % l,
               lambda m: f'<img src="docs/v16/{l}/overlay.jpg" alt="Overlay">', s, flags=re.S)
    s = re.sub(r'<td valign="top"><b>(Overlay|Оверлей)\.</b>.*?</td>', lambda m: '<td valign="top">' + C['ov_text'] + '</td>', s, count=1, flags=re.S)
    s = s.replace(C['phone_old'], C['phone_new'])
    open(fn, 'w', encoding='utf-8', newline='\n').write(s)
