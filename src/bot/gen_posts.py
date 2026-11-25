import io, os, re, json, sys
root = sys.argv[1]
md = io.open(root + '/promo/telegram/КАНАЛ.md', encoding='utf-8').read()
blocks = re.findall(r"^### Пост (\d+) · ([^\n]+)\n```\n(.*?)```", md, re.S | re.M)
assert len(blocks) == 22, len(blocks)
def html(t):
    t = t.rstrip('\n').replace('&', '&amp;').replace('<', '&lt;').replace('>', '&gt;')
    return re.sub(r'\*\*(.+?)\*\*', r'<b>\1</b>', t)
plan = {
 1: ('photo', 'zakrep.png',  '2026-11-22T21:00:00Z'),
 2: ('photo', 'novoe-1.5.png','2026-11-22T21:00:00Z'),
 3: ('video', 'obzor-1.5.mp4','2026-11-22T21:00:00Z'),
 10: ('video', 'plany.mp4',   '2026-11-23T14:00:00Z'),
 11: ('photo', 'data-28.jpg',  '2026-11-24T12:00:00Z'),  # анонс даты: выходит сразу после вставки worker.js
 12: ('photo', 'stili.jpg',    '2026-11-25T16:00:00Z'),  # 25.11 19:00 МСК
 16: ('photo', 'perenos.jpg',     '2026-11-26T10:00:00Z'),  # 26.11 13:00 МСК — перенос без даты
 13: ('text',  None,              '2026-11-26T16:00:00Z'),  # 26.11 19:00 МСК — по вашим просьбам
 14: ('photo', 'razdely-16.jpg',  '2026-11-27T10:00:00Z'),  # 27.11 13:00 МСК — новый вид разделов
 15: ('photo', 'podsvetka-16.jpg','2026-11-27T16:00:00Z'),  # 27.11 19:00 МСК — подсветка
 17: ('photo', 'otchet-16.jpg',   '2026-11-28T10:00:00Z'),  # 28.11 13:00 МСК — отчёт после игры
 18: ('photo', 'overlay-16.jpg',  '2026-11-28T16:00:00Z'),  # 28.11 19:00 МСК — оверлей
 19: ('photo', 'zaryad-16.jpg',   '2026-11-29T10:00:00Z'),  # 29.11 13:00 МСК — заряд
 20: ('photo', 'drajvery.jpg',    '2026-11-29T16:00:00Z'),  # 29.11 19:00 МСК — драйверы
 21: ('photo', 'detali.jpg', '2026-11-30T10:00:00Z'),  # 30.11, 13:00 МСК
 22: ('text', None, '2026-11-30T16:00:00Z'),  # 30.11, 19:00 МСК
 23: ('photo', 'temperatura.jpg', '2026-12-01T10:00:00Z'),  # 01.12, 13:00 МСК
 24: ('text', None, '2026-12-01T16:00:00Z'),  # 01.12, 19:00 МСК
 25: ('photo', 'elektrichestvo.jpg', '2026-12-02T10:00:00Z'),  # 02.12, 13:00 МСК
 26: ('text', None, '2026-12-02T16:00:00Z'),  # 02.12, 19:00 МСК
 27: ('text', None, '2026-12-03T10:00:00Z'),  # 03.12, 13:00 МСК
 28: ('text', None, '2026-12-03T16:00:00Z'),  # 03.12, 19:00 МСК
}
out = []
# бот публикует строго по порядку и ждёт первый пост из будущего — поэтому список идёт по времени
blocks = sorted(blocks, key=lambda b: plan[int(b[0])][2])
for n, title, body in blocks:
    kind, media, at = plan[int(n)]
    item = {'id': 'p' + n, 'at': at, 'kind': kind, 'title': title.strip()}
    if media: item['media'] = media
    item['text'] = html(body)
    out.append('  ' + json.dumps(item, ensure_ascii=False) + ',')
js = ('// ─── ПОСТЫ КАНАЛА: генерируются из promo/telegram/КАНАЛ.md (gen_posts.py), руками не править ───\n'
      '// Время — UTC (16:00 UTC = 19:00 по Москве). Уже вышедший пост повторно не публикуется (ключ post:<id> в KV).\n'
      'const POSTS = [\n' + '\n'.join(out) + '\n];\n// ─── /ПОСТЫ ───\n')
for name in ('worker.js', 'worker-сейчас.js'):  # «сейчас» — вставляется до выхода 1.6, worker.js — после
    p = root + '/bot/' + name
    if not os.path.exists(p): continue  # «сейчас» есть только на рабочем компьютере
    s = io.open(p, encoding='utf-8').read()
    if '// ─── ПОСТЫ КАНАЛА' in s:
        s = re.sub(r"// ─── ПОСТЫ КАНАЛА.*?// ─── /ПОСТЫ ───\n", lambda m: js, s, flags=re.S)
    else:
        anchor = '// ─────────────────────────────── вход ───────────────────────────────'
        assert s.count(anchor) == 1
        s = s.replace(anchor, js + '\n' + anchor)
    io.open(p, 'w', encoding='utf-8').write(s)
for line in out: print(len(json.loads(line.strip().rstrip(','))['text']), line[:90])
