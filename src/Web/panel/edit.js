/* Пульс ПК — мелкая правка раскладки на телефоне (макет «Стойки», подключение.html, «Мелкая правка»). ES2019, без библиотек.
 * Долгое нажатие (0,6 с без движения) на любой плитке (кроме кнопок с удержанием 1 с — сон, выключение, эфир: там удержание
 * и есть нажатие, их выбирают касанием, когда правка уже включена) включает правку страницы: у плиток рамки, выбранная — сплошная,
 * сверху «Правка: <страница> · Готово», снизу «Программа · Размер · Переставить · Убрать» (у громкости ещё «Громкость»).
 * Касание плитки выбирает её. Размер — из допустимых (Tiles.SIZES = PanelLayouts.Sizes). «Переставить» — стрелки (шаг в клетку)
 * или пальцем: выбранную плитку тянут сразу, любую — после удержания 0,25 с (и прямо из долгого нажатия, не отпуская палец).
 * Поднятая плитка — копия над сеткой (.held), её двигает только transform раз в кадр (requestAnimationFrame); клетка под ней
 * считается арифметикой по размерам, снятым один раз при подъёме; место показывает рамка (.slot-ghost). Отпустили — одна
 * команда tile.move (или ничего, если клетка та же или занята: тогда копия возвращается и «Здесь нет места»).
 * «Убрать» — второе касание подтверждает. «Программа» (кнопка-программа) — выбор программы (screens/apps.js).
 * Плитка «программа не найдена» (tile.missing, серая): касание открывает выбор программы, выбор — tile.update.
 * Каждая правка — одна команда layout.op {rev, op}: rev — последний известный; правки идут по одной, следующая — когда пришла
 * новая раскладка. Успех — раскладка приходит patch'ем. «stale» — берём раскладку, что принёс отказ (Grid.apply), пишем
 * «Раскладка обновилась», правку молча не повторяем, очередь сбрасываем. «Слишком часто» (10 правок/с) и прочие отказы — текстом.
 * Плитки страницы одни на оба поворота (PanelLayouts.Sync): «Убрать», «Программа» и «Размер» в любом повороте меняют плитку в обоих;
 * перенос в горизонтальном виде ставит её там на это место навсегда (lPinned), прочие места горизонтальной собирает компьютер.
 * Править можно, если управление включено на ПК (не только показ) и у телефона есть право «Кнопки».
 *
 * API — window.Edit: begin(tileId), end(), active(), selected(), pick(tileId) (выбор программы для плитки),
 *   op(build) (build() → op или null; в очередь), t(key), missing() (ключи строк, которых нет в одном из языков).
 */
(function () {
  'use strict';
  var S = {
    ru: {
      title: 'Правка: {0}', done: 'Готово', prog: 'Программа', size: 'Размер', move: 'Переставить', del: 'Убрать', delSure: 'Точно убрать?',
      vol: 'Громкость', back: 'Назад', left: 'Влево', up: 'Вверх', down: 'Вниз', right: 'Вправо', hint: 'Нажмите плитку, чтобы выбрать её',
      stale: 'Раскладка обновилась', often: 'Слишком часто', notFound: 'программа не найдена', noPlace: 'Здесь нет места',
      noRight: 'Править можно, когда разрешены кнопки', page: 'Страница',
    },
    en: {
      title: 'Editing: {0}', done: 'Done', prog: 'Program', size: 'Size', move: 'Move', del: 'Remove', delSure: 'Remove for sure?',
      vol: 'Volume', back: 'Back', left: 'Left', up: 'Up', down: 'Down', right: 'Right', hint: 'Tap a tile to select it',
      stale: 'The layout was updated', often: 'Too often', notFound: 'program not found', noPlace: 'No room there',
      noRight: 'Editing needs the buttons permission', page: 'Page',
    },
  };
  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k, a) { var v = S[lang()][k]; if (v === undefined) v = S.ru[k]; if (v === undefined) return k; return a === undefined ? v : v.replace('{0}', a); }

  var NS = 'http://www.w3.org/2000/svg';
  var LONG_MS = 600, HOLD_MS = 250, MOVE = 10, EDGE = 44, MSG_MS = 3500, ARM_MS = 3000, WAIT_MS = 600, ROWS = { p: 6, l: 12 }, BUTTONS = 1, GAP = 6;
  var rack = App.rack, app = document.getElementById('app');
  var editing = false, sel = '', mode = 'main', pageId = '', armT = 0, msgT = 0, ownRev = 0, busy = false, queue = [], ui = null;

  function h(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = text; return e; }
  function icon(id, cls) {
    var s = document.createElementNS(NS, 'svg'), u = document.createElementNS(NS, 'use');
    if (cls) s.setAttribute('class', cls);
    s.setAttribute('aria-hidden', 'true');
    u.setAttribute('href', '#' + id);
    s.appendChild(u);
    return s;
  }
  function buzz() { try { if (navigator.vibrate) navigator.vibrate(12); } catch (e) { /* нет вибрации */ } }
  function btn(id, ico, cls) {
    var b = h('button', cls || ''), s = h('span');
    b.type = 'button'; b.id = id;
    if (ico) b.appendChild(icon(ico));
    b.appendChild(s);
    b._s = s;
    return b;
  }

  // ───── раскладка ─────
  function lay() { return window.Grid ? Grid.layout : null; }
  function page() {
    var l = lay(), id = Grid.page();
    return l && id ? l.pages.filter(function (p) { return p.id === id; })[0] || null : null;
  }
  function orient() { return Grid.orient(); }
  function tilesOf(pg) { return pg ? (orient() === 'l' ? pg.landscape : pg.portrait) || [] : []; }
  function tileOf(id) { return tilesOf(page()).filter(function (x) { return x.id === id; })[0] || null; }
  function cols() { var l = lay(); return Math.max(1, (l && l.cols) || 3) * (orient() === 'l' ? 2 : 1); }
  function curRev() { var l = lay(); return l ? l.rev || 0 : 0; }
  function can() { return !!lay() && !App.readOnly() && !!window.Controls && (Controls.rights() & BUTTONS) === BUTTONS; }
  function sizesOf(tile) {
    var d = Tiles.get(tile.type);
    return (d && d.sizes) || Tiles.SIZES[tile.type] || [];
  }
  function el(id) { var l = rack.querySelectorAll('.m'); for (var i = 0; i < l.length; i++) if (l[i].getAttribute('data-id') === id) return l[i]; return null; }

  // ───── сообщения ─────
  function msg(text, bad) {
    if (!ui) return;
    clearTimeout(msgT);
    ui.msg.textContent = text || '';
    ui.msg.hidden = !text;
    ui.msg.classList.toggle('bad', !!bad);
    if (text) msgT = setTimeout(function () { ui.msg.hidden = true; }, MSG_MS);
  }

  // Плитка без права «Кнопки»: касание не молчит — плитка вздрагивает, подпись на миг говорит причину (экрана правки ещё нет).
  var nopeT = 0;
  function nope(id) {
    var m = el(id);
    if (!m) return;
    var hint = m.querySelector('.hint');
    m.classList.remove('nope');
    void m.offsetWidth;
    m.classList.add('nope');
    if (hint) { if (!hint._was) hint._was = hint.textContent; hint.textContent = t('noRight'); }
    clearTimeout(nopeT);
    nopeT = setTimeout(function () {
      m.classList.remove('nope');
      if (hint && hint._was) { hint.textContent = hint._was; hint._was = ''; }
    }, MSG_MS);
  }

  // ───── очередь правок: layout.op по одной ─────
  function waitLayout(rev) {
    return new Promise(function (res) {
      var t0 = Date.now();
      (function poll() {
        var l = lay();
        if (!l || (l.rev || 0) >= rev || Date.now() - t0 > WAIT_MS) res(); else setTimeout(poll, 15);
      })();
    });
  }
  function fault(e) {
    queue = [];
    var m = (e && e.message) || '';
    if (m === 'stale') {
      var l = e.value && e.value.layout;
      ownRev = 0;
      if (l) Grid.apply(l);
      msg(t('stale'), false);
      return;
    }
    if (/слишком часто|too often|too many/i.test(m)) { msg(t('often'), true); return; }
    var te = e && e.value && e.value.tileErrors, first = te ? Object.keys(te).map(function (k) { return te[k]; })[0] : '';
    msg(first || m, true);
  }
  function pump() {
    if (busy) return;
    var build = queue.shift();
    if (!build) return;
    var op = null;
    try { op = build(); } catch (e) { op = null; }
    if (!op) { pump(); return; }
    busy = true;
    Link.cmd('layout.op', { rev: curRev(), op: op }).then(function (v) {
      ownRev = (v && v.rev) || 0;                      // следующая правка — когда раскладка этой правки уже пришла
      return waitLayout(ownRev);
    }, fault).then(function () { busy = false; pump(); });
  }
  function enqueue(build) { queue.push(build); pump(); }

  function moveOp(id, x, y, w, h2) { return { op: 'tile.move', page: Grid.page(), orient: orient(), tile: { id: id, x: x, y: y, w: w, h: h2 } }; }
  // Горизонтально плитку, не переставленную вручную (lPinned), на том же месте ставит программа: важен только размер.
  function fits(tile, x, y, w, hh) {
    if (orient() === 'l' && tile && !tile.lPinned && x === tile.x && y === tile.y) return w <= cols();
    return x >= 0 && y >= 0 && x + w <= cols() && y + hh <= ROWS[orient()];
  }
  function shift(dx, dy) {
    var id = sel;
    enqueue(function () {
      var tl = tileOf(id);
      if (!tl) return null;
      if (!fits(tl, tl.x + dx, tl.y + dy, tl.w, tl.h)) { msg(t('noPlace'), true); return null; }
      return moveOp(id, tl.x + dx, tl.y + dy, tl.w, tl.h);
    });
  }
  function resize(w, hh) {
    var id = sel;
    enqueue(function () {
      var tl = tileOf(id);
      if (!tl || (tl.w === w && tl.h === hh)) return null;
      if (!fits(tl, tl.x, tl.y, w, hh)) { msg(t('noPlace'), true); return null; }
      return moveOp(id, tl.x, tl.y, w, hh);
    });
  }
  function remove() {
    var id = sel;
    enqueue(function () { return tileOf(id) ? { op: 'tile.remove', page: Grid.page(), orient: orient(), tile: { id: id } } : null; });
  }
  // Программа выбрана: плитка становится кнопкой-программой; подпись — имя программы.
  function setApp(id, item) {
    enqueue(function () {
      var tl = tileOf(id);
      if (!tl) return null;
      var opt = {};
      Object.keys(tl.opt || {}).forEach(function (k) { opt[k] = tl.opt[k]; });
      opt.label = item.name;
      return { op: 'tile.update', page: Grid.page(), orient: orient(), tile: { id: id, type: 'button', x: tl.x, y: tl.y, w: tl.w, h: tl.h, do: { kind: 'app', app: item.id }, opt: opt } };
    });
  }
  function pick(id) {
    var tl = tileOf(id);
    if (!tl) return;
    if (App.readOnly()) { if (App.askControl) App.askControl(); return; }
    if (!can()) { nope(id); return; }
    AppPicker.open({ current: tl.do && tl.do.kind === 'app' && !tl.missing ? tl.do.app : '', onPick: function (item) { setApp(id, item); } });
  }

  // ───── режим правки ─────
  function build() {
    var top = h('div', 'edtop'), ttl = h('h2'), done = h('button', 'done');
    top.id = 'ed-top'; ttl.id = 'ed-title'; done.type = 'button'; done.id = 'ed-done';
    top.appendChild(ttl); top.appendChild(done);
    var bar = h('div', 'edbar'), sub = h('div', 'edsub'), acts = h('div', 'actbar'), msgEl = h('p', 'edmsg');
    bar.id = 'ed-bar'; sub.id = 'ed-sub'; msgEl.id = 'ed-msg'; msgEl.hidden = true;
    msgEl.setAttribute('role', 'status');
    var b = {
      prog: btn('ed-prog', 'i-search'), size: btn('ed-size', 'i-size'), move: btn('ed-move', 'i-move'),
      vol: btn('ed-vol', 'i-spk'), del: btn('ed-del', 'i-trash', 'del'),
    };
    ['prog', 'size', 'move', 'vol', 'del'].forEach(function (k) { acts.appendChild(b[k]); });
    var hint = h('p', 'edhint');
    hint.id = 'ed-hint';
    bar.appendChild(msgEl); bar.appendChild(sub); bar.appendChild(hint); bar.appendChild(acts);
    top.hidden = true; bar.hidden = true;
    document.body.appendChild(top); document.body.appendChild(bar);
    ui = { top: top, ttl: ttl, done: done, bar: bar, sub: sub, acts: acts, msg: msgEl, hint: hint, b: b };

    done.addEventListener('click', end);
    b.prog.addEventListener('click', function () { if (sel) pick(sel); });
    b.size.addEventListener('click', function () { mode = mode === 'size' ? 'main' : 'size'; refresh(); });
    b.move.addEventListener('click', function () { mode = mode === 'move' ? 'main' : 'move'; refresh(); });
    b.vol.addEventListener('click', function () { end(); if (window.VolumeScreen) VolumeScreen.open(); });
    b.del.addEventListener('click', function () {
      if (!sel) return;
      if (!armT) {
        armT = setTimeout(function () { armT = 0; refresh(); }, ARM_MS);
        refresh();
        return;
      }
      clearTimeout(armT); armT = 0;
      remove();
      refresh();
    });
    document.addEventListener('keydown', function (e) { if (editing && e.key === 'Escape' && !AppPicker.isOpen()) end(); });
  }

  function subRow() {
    var s = ui.sub;
    s.textContent = '';
    s.hidden = mode === 'main' || !sel;
    var tl = sel ? tileOf(sel) : null;
    if (s.hidden || !tl) { s.hidden = true; return; }
    if (mode === 'size') {
      sizesOf(tl).forEach(function (z) {
        var c = h('button', 'chip' + (z[0] === tl.w && z[1] === tl.h ? ' on' : ''), z[0] + '×' + z[1]);
        c.type = 'button';
        c.setAttribute('data-size', z[0] + 'x' + z[1]);
        if (!fits(tl, tl.x, tl.y, z[0], z[1])) c.disabled = true;
        c.addEventListener('click', function () { resize(z[0], z[1]); });
        s.appendChild(c);
      });
    } else {
      [['left', 'ed-l', -1, 0], ['up', 'ed-u', 0, -1], ['down', 'ed-d', 0, 1], ['right', 'ed-r', 1, 0]].forEach(function (a) {
        var c = h('button', 'chip arr ' + a[0]);
        c.type = 'button'; c.id = a[1];
        c.setAttribute('aria-label', t(a[0]));
        c.appendChild(icon('i-arrow'));
        c.addEventListener('click', function () { shift(a[2], a[3]); });
        s.appendChild(c);
      });
    }
    var back = h('button', 'chip back', t('back'));
    back.type = 'button'; back.id = 'ed-back';
    back.addEventListener('click', function () { mode = 'main'; refresh(); });
    s.appendChild(back);
  }

  // Рамки и выбор — на плитках; подписи и показ кнопок — по выбранной плитке.
  function refresh() {
    if (!editing || !ui) return;
    var pg = page();
    if (!pg || pg.id !== pageId) { end(); return; }
    var tl = sel ? tileOf(sel) : null;
    if (!tl) { sel = ''; mode = 'main'; }
    var all = rack.querySelectorAll('.m');
    for (var i = 0; i < all.length; i++) all[i].classList.toggle('sel', !!sel && all[i].getAttribute('data-id') === sel);
    ui.ttl.textContent = t('title', pg.title || t('page'));
    ui.done.textContent = t('done');
    var b = ui.b;
    b.prog._s.textContent = t('prog'); b.size._s.textContent = t('size'); b.move._s.textContent = t('move'); b.vol._s.textContent = t('vol');
    b.del._s.textContent = armT ? t('delSure') : t('del');
    b.del.classList.toggle('arm', !!armT);
    var isBtn = !!tl && tl.type === 'button' && (!tl.do || tl.do.kind === 'app' || !!tl.missing);
    b.prog.hidden = !isBtn;
    b.size.hidden = !tl || sizesOf(tl).length < 2;
    b.vol.hidden = !tl || tl.type !== 'vol';
    b.move.hidden = !tl; b.del.hidden = !tl;
    b.size.classList.toggle('on', mode === 'size'); b.move.classList.toggle('on', mode === 'move');
    ui.hint.textContent = t('hint');
    ui.hint.hidden = !!tl;
    ui.acts.hidden = !tl;
    subRow();
    under();
  }

  // Вертикально панель действий — сразу под сеткой (как в макете), но не ниже края экрана; горизонтально — внизу (css).
  function under() {
    if (!editing || !ui) return;
    var on = orient() === 'p';
    ui.bar.classList.toggle('under', on);
    if (!on) return;
    var rh = parseFloat(rack.style.getPropertyValue('--rh')) || Grid.rowHeight() || 0, top = rack.getBoundingClientRect().top;
    var y = top + ROWS.p * rh + (ROWS.p - 1) * GAP + 8;
    ui.bar.style.setProperty('--edy', Math.max(0, Math.round(Math.min(y, window.innerHeight - ui.bar.offsetHeight - 12))) + 'px');
  }

  function begin(id) {
    if (!can()) return false;
    if (!ui) build();
    var tl = tileOf(id);
    if (!tl) return false;
    if (!editing) {
      editing = true; mode = 'main'; pageId = Grid.page();
      app.classList.add('ed');
      ui.top.hidden = false; ui.bar.hidden = false;
      Grid.refit();
      buzz();
    }
    if (sel !== id) { sel = id; mode = 'main'; if (armT) { clearTimeout(armT); armT = 0; } }
    refresh();
    return true;
  }
  function end() {
    if (!editing) return;
    dgAbort();
    editing = false; sel = ''; mode = 'main';
    clearTimeout(armT); armT = 0;
    queue = [];
    app.classList.remove('ed');
    ui.top.hidden = true; ui.bar.hidden = true; ui.msg.hidden = true;
    var all = rack.querySelectorAll('.m.sel');
    for (var i = 0; i < all.length; i++) all[i].classList.remove('sel');
    Grid.refit();
  }

  // ───── жесты на сетке ─────
  var lp = null;
  function lpClear() {
    if (!lp) return;
    clearTimeout(lp.timer);
    lp = null;
    window.removeEventListener('pointermove', lpMove);
    window.removeEventListener('pointerup', lpEnd);
    window.removeEventListener('pointercancel', lpEnd);
  }
  function lpMove(e) {
    if (!lp || e.pointerId !== lp.id) return;
    lp.cx = e.clientX; lp.cy = e.clientY;
    if (Math.abs(e.clientX - lp.x) + Math.abs(e.clientY - lp.y) > MOVE) lpClear();
  }
  function lpEnd(e) { if (lp && e.pointerId === lp.id) lpClear(); }
  function lpFire() {
    var d = lp, id = d.tile, target = d.el;
    lpClear();
    if (!begin(id)) return;
    // плитка, на которой лежит палец (удержание кнопки, ползунок), отпускается как отменённое касание
    try { target.dispatchEvent(new PointerEvent('pointercancel', { pointerId: d.id, pointerType: d.type, bubbles: true })); } catch (e) { /* без PointerEvent */ }
    // палец ещё на плитке: она поднимается, и её можно сразу тащить
    dgStart({ pointerId: d.id, clientX: d.cx, clientY: d.cy, target: target, button: 0 }, true, d.rect);
  }
  rack.addEventListener('pointerdown', function (e) {
    if (editing) { e.stopPropagation(); dgStart(e); return; }
    if (e.button > 0 || !can()) return;
    var m = e.target && e.target.closest ? e.target.closest('.m') : null;
    if (!m || !rack.contains(m)) return;
    var tl = tileOf(m.getAttribute('data-id'));
    if (tl && tl.type === 'button' && window.Controls && Controls.isHold && Controls.isHold(tl.do)) return;   // сон, выключение, эфир: удержание 1 с — это нажатие
    if (tl && tl.type === 'obs.live') return;          // плитка «Эфир» (tiles/obs.js): начать и остановить — тоже удержанием 1 с
    lpClear();
    lp = { id: e.pointerId, type: e.pointerType || 'touch', x: e.clientX, y: e.clientY, cx: e.clientX, cy: e.clientY, rect: m.getBoundingClientRect(), tile: m.getAttribute('data-id'), el: m, timer: setTimeout(lpFire, LONG_MS) };
    window.addEventListener('pointermove', lpMove);
    window.addEventListener('pointerup', lpEnd);
    window.addEventListener('pointercancel', lpEnd);
  }, true);
  rack.addEventListener('click', function (e) {
    var m = e.target && e.target.closest ? e.target.closest('.m') : null;
    if (editing) {
      e.stopPropagation(); e.preventDefault();
      if (swallowOn) { swallowOn = false; return; }
      if (m && rack.contains(m)) begin(m.getAttribute('data-id'));
      return;
    }
    if (m && m.classList.contains('dead')) { e.stopPropagation(); e.preventDefault(); pick(m.getAttribute('data-id')); }
  }, true);
  rack.addEventListener('contextmenu', function (e) { e.preventDefault(); });

  // ───── перетаскивание пальцем ─────
  var dg = null, heldGone = null;
  function clampN(v, a, b) { return v < a ? a : v > b ? b : v; }
  // Клетка свободна: внутри сетки и не налезает на другие плитки (как проверяет ПК — PanelLayouts, «налезает на соседнюю»).
  function free(id, x, y, w, hh) {
    if (!fits(null, x, y, w, hh)) return false;
    return !tilesOf(page()).some(function (o) { return o.id !== id && x < o.x + o.w && o.x < x + w && y < o.y + o.h && o.y < y + hh; });
  }
  function dgStart(e, now, rect) {
    if (dg || e.button > 0 || !can()) return;
    var m = e.target && e.target.closest ? e.target.closest('.m') : null;
    if (!m || !rack.contains(m) || m.classList.contains('held')) return;
    var id = m.getAttribute('data-id'), tl = tileOf(id);
    if (!tl) return;
    dg = { pid: e.pointerId, id: id, el: m, x0: e.clientX, y0: e.clientY, cx: e.clientX, cy: e.clientY, sel: sel === id, lifted: false, raf: 0, tx: tl.x, ty: tl.y, ok: true, timer: 0,
      rect: rect || m.getBoundingClientRect() };
    window.addEventListener('pointermove', dgMove);
    window.addEventListener('pointerup', dgUp);
    window.addEventListener('pointercancel', dgCancel);
    if (now) lift();
    else dg.timer = setTimeout(function () { if (dg && !dg.lifted) { dg.sel = true; lift(); } }, HOLD_MS);
  }
  // Подъём: размеры сетки снимаются один раз (дальше — только арифметика), копия плитки встаёт над ней.
  function lift() {
    var d = dg, tl = tileOf(d.id), pg = rack.querySelector('.pg.on');
    if (!tl || !pg) { dgAbort(); return; }
    clearTimeout(d.timer); d.timer = 0;
    if (sel !== d.id) begin(d.id);
    var pr = pg.getBoundingClientRect(), c = cols(), rh = Grid.rowHeight() || parseFloat(rack.style.getPropertyValue('--rh')) || 0;
    d.g = { left: pr.left, top: pr.top, bottom: pr.bottom, scroll: pg.scrollTop, max: pg.scrollHeight - pg.clientHeight, cw: (pg.clientWidth - (c - 1) * GAP) / c, rh: rh, pg: pg };
    d.w = tl.w; d.h = tl.h;
    d.r0 = cellRect(tl.x, tl.y);
    // Копия встаёт под палец той же точкой, за которую взяли (долгое нажатие включает правку — сетка под пальцем сдвигается).
    var fx = clampN((d.x0 - d.rect.left) / (d.rect.width || 1), 0, 1), fy = clampN((d.y0 - d.rect.top) / (d.rect.height || 1), 0, 1);
    d.h0 = { left: d.x0 - fx * d.r0.width, top: d.y0 - fy * d.r0.height };
    var held = d.el.cloneNode(true);
    held.classList.remove('sel', 'pressed', 'holding', 'lift');
    held.classList.add('held');
    held.removeAttribute('data-id');
    held.setAttribute('aria-hidden', 'true');
    held.style.width = d.r0.width + 'px';
    held.style.height = d.r0.height + 'px';
    held.style.transform = 'translate3d(' + d.h0.left + 'px,' + d.h0.top + 'px,0) scale(1.04)';
    app.appendChild(held);
    var gh = document.createElement('div');
    gh.className = 'slot-ghost';
    gh.style.width = d.r0.width + 'px';
    gh.style.height = d.r0.height + 'px';
    gh.style.transform = 'translate3d(' + tl.x * (d.g.cw + GAP) + 'px,' + tl.y * (d.g.rh + GAP) + 'px,0)';
    pg.appendChild(gh);
    d.held = held; d.ghost = gh; d.lifted = true;
    d.el.classList.add('lift');
    app.classList.add('dragging');
    buzz();
  }
  // Место клетки на экране (в координатах окна) — по размерам, снятым при подъёме.
  function cellRect(x, y, d) {
    d = d || dg;
    var g = d.g, w = d.w * g.cw + (d.w - 1) * GAP, hh = d.h * g.rh + (d.h - 1) * GAP;
    var l = g.left + x * (g.cw + GAP), t2 = g.top - g.scroll + y * (g.rh + GAP);
    return { left: l, top: t2, width: w, height: hh, right: l + w, bottom: t2 + hh };
  }
  function dgMove(e) {
    if (!dg || e.pointerId !== dg.pid) return;
    dg.cx = e.clientX; dg.cy = e.clientY;
    if (!dg.lifted) {
      if (Math.abs(dg.cx - dg.x0) + Math.abs(dg.cy - dg.y0) <= MOVE) return;
      if (!dg.sel) { dgAbort(); return; }              // невыбранная плитка без удержания: это прокрутка, не перенос
      lift();
      if (!dg) return;
    }
    if (!dg.raf) dg.raf = requestAnimationFrame(frame);
  }
  // Один кадр: копия — за пальцем, рамка — на клетке под ней; у края страницы (горизонтально рядов больше, чем видно) — прокрутка.
  function frame() {
    var d = dg;
    if (!d || !d.lifted) return;
    d.raf = 0;
    var g = d.g, dx = d.cx - d.x0, dy = d.cy - d.y0, sc = 0;
    if (g.max > 0) {
      if (d.cy > g.bottom - EDGE && g.scroll < g.max) sc = Math.min(8, g.max - g.scroll);
      else if (d.cy < g.top + EDGE && g.scroll > 0) sc = -Math.min(8, g.scroll);
      if (sc) { g.scroll += sc; g.pg.scrollTop = g.scroll; d.r0.top -= sc; }
    }
    var left = d.h0.left + dx, top = d.h0.top + dy;
    d.held.style.transform = 'translate3d(' + left + 'px,' + top + 'px,0) scale(1.04)';
    var x = clampN(Math.round((left - g.left) / (g.cw + GAP)), 0, Math.max(0, cols() - d.w));
    var y = clampN(Math.round((top - g.top + g.scroll) / (g.rh + GAP)), 0, Math.max(0, ROWS[orient()] - d.h));
    if (x !== d.tx || y !== d.ty || !d.seen) {
      d.seen = true;
      d.tx = x; d.ty = y; d.ok = free(d.id, x, y, d.w, d.h);
      d.ghost.style.transform = 'translate3d(' + x * (g.cw + GAP) + 'px,' + y * (g.rh + GAP) + 'px,0)';
      if (d.ghost.classList.contains('bad') === d.ok) d.ghost.classList.toggle('bad', !d.ok);
    }
    if (sc) d.raf = requestAnimationFrame(frame);       // палец стоит у края — листаем дальше
  }
  function unlisten() {
    window.removeEventListener('pointermove', dgMove);
    window.removeEventListener('pointerup', dgUp);
    window.removeEventListener('pointercancel', dgCancel);
  }
  function dgUp(e) { dgEnd(e, false); }
  function dgCancel(e) { dgEnd(e, true); }
  // Отпустили: одна команда tile.move, если клетка другая и свободна; копия «садится» на место и уходит с новой раскладкой.
  function dgEnd(e, cancel) {
    if (!dg || e.pointerId !== dg.pid) return;
    var d = dg;
    clearTimeout(d.timer);
    if (d.raf) { cancelAnimationFrame(d.raf); d.raf = 0; }
    if (d.lifted && !cancel) frame();                     // последнее положение пальца — даже если кадр не успел
    if (d.raf) { cancelAnimationFrame(d.raf); d.raf = 0; }
    dg = null;
    unlisten();
    if (!d.lifted) return;
    if (Math.abs(d.cx - d.x0) + Math.abs(d.cy - d.y0) > MOVE) swallowClick();
    var tl = tileOf(d.id), moved = !!tl && (d.tx !== tl.x || d.ty !== tl.y), go = !cancel && moved && d.ok;
    if (!cancel && moved && !d.ok) msg(t('noPlace'), true);
    var dest = go ? cellRect(d.tx, d.ty, d) : cellRect(tl ? tl.x : 0, tl ? tl.y : 0, d);
    land(d, dest, go);
    if (go) {
      var id = d.id, x = d.tx, y = d.ty, w = d.w, hh = d.h;
      Grid.flipHint(id, dest);
      enqueue(function () { var o = tileOf(id); return o && (o.x !== x || o.y !== y) ? moveOp(id, x, y, w, hh) : null; });
    }
  }
  // Копия садится на клетку (переход 220 мс), потом убирается: при успехе — когда пришла новая раскладка, иначе — сразу.
  function land(d, dest, wait) {
    var held = d.held, el = d.el;
    if (d.ghost && d.ghost.parentNode) d.ghost.parentNode.removeChild(d.ghost);
    app.classList.remove('dragging');
    held.classList.add('drop');
    held.style.transform = 'translate3d(' + dest.left + 'px,' + dest.top + 'px,0)';
    var done = false;
    function gone() {
      if (done) return;
      done = true;
      if (heldGone === gone) heldGone = null;
      if (held.parentNode) held.parentNode.removeChild(held);
      if (el.isConnected) el.classList.remove('lift');
    }
    if (heldGone) heldGone();
    if (wait) { heldGone = gone; setTimeout(gone, 1200); }
    else setTimeout(gone, 230);
  }
  function dgAbort() {
    if (!dg) return;
    var d = dg;
    clearTimeout(d.timer);
    if (d.raf) cancelAnimationFrame(d.raf);
    dg = null;
    unlisten();
    if (d.lifted) land(d, d.r0, false);
  }
  // нажатие, которым закончился перенос, — не выбор другой плитки
  var swallowT = 0, swallowOn = false;
  function swallowClick() { swallowOn = true; clearTimeout(swallowT); swallowT = setTimeout(function () { swallowOn = false; }, 350); }
  // Палец на поднятой плитке: страница не прокручивается (на iPhone прокрутку отменяет только touchmove с preventDefault).
  rack.addEventListener('touchmove', function (e) { if (dg && (dg.lifted || dg.sel)) e.preventDefault(); }, { passive: false });

  // плитка «программа не найдена»
  Tiles.register('~missing', {
    mount: function (el, tile) {
      el.classList.add('nf');
      el.setAttribute('role', 'button');
      el.tabIndex = 0;
      el.appendChild(icon('i-warn', 'wi'));
      el.appendChild(h('div', 'nm', Tiles.label(tile)));
      el.appendChild(h('div', 'hint', t('notFound')));
      el.addEventListener('keydown', function (e) { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); pick(tile.id); } });
    },
    update: function () { },
  });

  Grid.onChange(function () { if (heldGone) heldGone(); if (editing) refresh(); });
  if (Grid.onRotate) Grid.onRotate(function () { dgAbort(); });
  window.addEventListener('resize', function () { under(); });
  Link.on('state', function () { ownRev = 0; queue = []; });

  window.Edit = {
    begin: begin, end: end, active: function () { return editing; }, selected: function () { return sel; }, pick: pick,
    dragging: function () { return !!dg && dg.lifted; },
    op: enqueue, t: t,
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
    },
  };
})();
