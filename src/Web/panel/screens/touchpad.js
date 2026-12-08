/* Пульс ПК — экран «Тачпад и клавиатура» во весь телефон (макет «Стойки»: экраны.html). ES2019, без библиотек.
 * Вертикально: тачпад с полосой прокрутки справа, кнопки «Левая / колесо·средняя / Правая», клавиатура (Esc Tab Ctrl Alt Win
 * и стрелки, цифры или F1–F12, буквы RU/EN, Shift, Bksp, пробел, Ввод), внизу «Назад» и «Скрыть клавиатуру».
 * Горизонтально: большой тачпад, справа «Левая / Правая», модификаторы и стрелки; «Клавиатура» открывает полную поверх тачпада.
 * Жесты: один палец — мышь (с ускорением), касание — щелчок, два касания подряд — двойной (так считает Windows), долгое
 * касание — зажать левую и тащить; два пальца — прокрутка, касание двумя — правая кнопка; три — Alt+Tab.
 * Ctrl, Alt, Win, Shift — залипают (кирпичные): следующая клавиша уходит вместе с ними, второе касание отпускает (Win без
 * клавиши — нажать Win). Буквы без модификаторов уходят текстом (tx), с модификаторами — клавишей на том же месте (Ctrl+С = Ctrl+C).
 * Связь: при открытии cmd input.start (отказ — причина на экране), сообщения Link.input не чаще кадра (смещения складываются,
 * не больше ±200 за сообщение), пока что-то зажато — hb раз в 300 мс (ПК отпускает сам через 1 с тишины);
 * закрытие, скрытие страницы, обрыв — всё отпускается и input.stop. Patch «input» {on:false, reason} — ПК закончил сеанс.
 * Подписка, пока открыт, — пустая (Grid.screen([])): показатели не нужны.
 *
 * Автоповтор Bksp и стрелок (0,42 с, потом раз в 70 мс) кончается отпусканием пальца где угодно, скрытием страницы и закрытием.
 *
 * API — window.TouchpadScreen: open(), close(), isOpen(), t(key), missing(); для тестов — state() {on, reason, held, kb, fn, en, mods, repeat}.
 */
(function () {
  'use strict';
  var S = {
    ru: {
      title: 'Тачпад', back: 'Назад', hideKb: 'Скрыть клавиатуру', showKb: 'Клавиатура', left: 'Левая', right: 'Правая',
      wheel: 'колесо', middle: 'средняя', space: 'пробел', enter: 'Ввод', hint: 'Один палец — мышь, два — прокрутка.\nКасание — щелчок, два касания — двойной.',
      hintL: 'Один палец — мышь, два — прокрутка, три — переключить окно.', cable: 'по кабелю', tls: 'с шифрованием', wifi: 'нужен кабель',
      starting: 'Подключаю тачпад…', retry: 'Ещё раз', lost: 'Нет связи с компьютером — нажатое отпущено.', fkeys: 'F1–F12', digits: '1–0',
    },
    en: {
      title: 'Touchpad', back: 'Back', hideKb: 'Hide keyboard', showKb: 'Keyboard', left: 'Left', right: 'Right',
      wheel: 'wheel', middle: 'middle', space: 'space', enter: 'Enter', hint: 'One finger — mouse, two — scroll.\nTap — click, two taps — double click.',
      hintL: 'One finger — mouse, two — scroll, three — switch window.', cable: 'by cable', tls: 'encrypted', wifi: 'cable needed',
      starting: 'Connecting the touchpad…', retry: 'Try again', lost: 'No connection to the PC — everything is released.', fkeys: 'F1–F12', digits: '1–0',
    },
  };
  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k) { var v = S[lang()][k]; return v === undefined ? (S.ru[k] === undefined ? k : S.ru[k]) : v; }

  var K = Controls.kit, h = K.h, icon = K.icon;
  var PAD = { type: 'touchpad' };
  var SENS = 1.5, TAP_MS = 220, TAP_MOVE = 9, LONG_MS = 450, HB_MS = 300, WHEEL_K = 4, MAX = 200;
  var RU = ['йцукенгшщзх', 'фывапролджэ', 'ячсмитьбю'], EN = ['qwertyuiop', 'asdfghjkl', 'zxcvbnm'];
  var PHYS = { й: 'q', ц: 'w', у: 'e', к: 'r', е: 't', н: 'y', г: 'u', ш: 'i', щ: 'o', з: 'p', ф: 'a', ы: 's', в: 'd', а: 'f', п: 'g', р: 'h',
    о: 'j', л: 'k', д: 'l', я: 'z', ч: 'x', с: 'c', м: 'v', и: 'b', т: 'n', ь: 'm' };

  var scr = null, opened = false, pushed = false, on = false, reason = '', kb = true, kbLand = false, fn = false, en = false, shift = false;
  var mods = { ctrl: false, alt: false, win: false }, winUsed = false;
  var held = {}, hbTimer = 0, acc = { x: 0, y: 0, w: 0, hw: 0 }, raf = 0;
  var el = {};

  function can() { return !K.readOnly() && Controls.allowed(PAD); }
  function send(m) { return on && Link.input(m); }
  function anyHeld() { return Object.keys(held).length > 0; }
  function syncHb() {
    if (anyHeld() && !hbTimer) hbTimer = setInterval(function () { if (anyHeld()) send({ hb: 1 }); }, HB_MS);
    else if (!anyHeld() && hbTimer) { clearInterval(hbTimer); hbTimer = 0; }
  }
  function press(b, down) {
    if (down) { if (held[b]) return; held[b] = 1; } else { if (!held[b]) return; delete held[b]; }
    send({ b: b, d: down ? 1 : 0 });
    syncHb();
    if (el.btns) Array.prototype.forEach.call(el.btns, function (x) { x.classList.toggle('on', !!held[x.getAttribute('data-b')]); });
  }
  function releaseAll() {
    Object.keys(held).forEach(function (b) { if (on) Link.input({ b: b, d: 0 }); });
    held = {};
    syncHb();
    if (el.btns) Array.prototype.forEach.call(el.btns, function (x) { x.classList.remove('on'); });
  }

  // ───── движение: не чаще кадра, смещения складываются, больше ±200 — остаток в следующий кадр ─────
  function flush() {
    raf = 0;
    var m = {}, more = false;
    var x = Math.trunc(acc.x), y = Math.trunc(acc.y);
    if (x || y) {
      var cx = Math.max(-MAX, Math.min(MAX, x)), cy = Math.max(-MAX, Math.min(MAX, y));
      m.m = [cx, cy]; acc.x -= cx; acc.y -= cy;
      more = Math.abs(acc.x) >= 1 || Math.abs(acc.y) >= 1;
    }
    var w = Math.trunc(acc.w / 40) * 40, hw = Math.trunc(acc.hw / 40) * 40;
    if (w) { m.w = Math.max(-1200, Math.min(1200, w)); acc.w -= m.w; }
    if (hw) { m.hw = Math.max(-1200, Math.min(1200, hw)); acc.hw -= m.hw; }
    if (m.m || m.w || m.hw) send(m);
    if (more) schedule();
  }
  function schedule() { if (!raf) raf = (window.requestAnimationFrame || function (f) { return setTimeout(f, 16); })(flush); }
  function move(dx, dy, dt) {
    var v = Math.sqrt(dx * dx + dy * dy) / Math.max(1, dt);          // px/мс
    var k = SENS * (v > 1.2 ? 1.9 : v > 0.5 ? 1.35 : 1);            // ускорение, как у тачпада ноутбука
    acc.x += dx * k; acc.y += dy * k;
    schedule();
  }
  function wheel(dy, dx) { acc.w += -dy * WHEEL_K; acc.hw += dx * WHEEL_K; schedule(); }

  // ───── жесты поверхности ─────
  function surface(surf) {
    var pts = {}, n = 0, start = 0, moved = false, maxN = 0, longT = 0, dragging = false, last = null;
    function center() {
      var sx = 0, sy = 0, c = 0;
      Object.keys(pts).forEach(function (id) { sx += pts[id].x; sy += pts[id].y; c++; });
      return c ? { x: sx / c, y: sy / c, t: Date.now() } : null;
    }
    surf.addEventListener('pointerdown', function (e) {
      if (!on) return;
      e.preventDefault();
      try { surf.setPointerCapture(e.pointerId); } catch (x) { /* старый браузер */ }
      pts[e.pointerId] = { x: e.clientX, y: e.clientY, x0: e.clientX, y0: e.clientY };
      n++;
      if (n === 1) { start = Date.now(); moved = false; maxN = 1; }
      maxN = Math.max(maxN, n);
      last = center();
      clearTimeout(longT);
      if (n === 1) longT = setTimeout(function () {
        if (!moved && n === 1) { dragging = true; press('l', true); try { if (navigator.vibrate) navigator.vibrate(15); } catch (x) { /* нет */ } surf.classList.add('drag'); }
      }, LONG_MS);
    });
    surf.addEventListener('pointermove', function (e) {
      var p = pts[e.pointerId];
      if (!p || !on) return;
      p.x = e.clientX; p.y = e.clientY;
      if (Math.abs(p.x - p.x0) > TAP_MOVE || Math.abs(p.y - p.y0) > TAP_MOVE) { if (!moved) clearTimeout(longT); moved = true; }
      var c = center();
      if (!c || !last) { last = c; return; }
      var dx = c.x - last.x, dy = c.y - last.y, dt = c.t - last.t;
      last = c;
      if (n === 1) move(dx, dy, dt);
      else if (n === 2) wheel(dy, dx);
    });
    function up(e) {
      if (!pts[e.pointerId]) return;
      delete pts[e.pointerId];
      n = Math.max(0, n - 1);
      last = center();
      if (n > 0) return;
      clearTimeout(longT);
      if (dragging) { dragging = false; press('l', false); surf.classList.remove('drag'); return; }
      if (moved || Date.now() - start > TAP_MS * (maxN > 1 ? 1.4 : 1)) return;
      if (maxN === 1) send({ c: 'l' });
      else if (maxN === 2) send({ c: 'r' });
      else if (maxN >= 3) send({ k: 'tab', mods: ['alt'] });
    }
    surf.addEventListener('pointerup', up);
    surf.addEventListener('pointercancel', up);
  }

  // Полоса справа и середина «колесо / средняя»: вертикально — прокрутка; касание середины — средняя кнопка.
  function strip(node, clickMiddle) {
    var y = null, y0 = 0, moved = false;
    node.addEventListener('pointerdown', function (e) {
      if (!on) return;
      e.preventDefault();
      try { node.setPointerCapture(e.pointerId); } catch (x) { /* нет */ }
      y = y0 = e.clientY; moved = false;
    });
    node.addEventListener('pointermove', function (e) {
      if (y === null) return;
      if (Math.abs(e.clientY - y0) > 6) moved = true;
      wheel((e.clientY - y) * 1.4, 0);
      y = e.clientY;
    });
    function end() { if (y !== null && !moved && clickMiddle) send({ c: 'm' }); y = null; }
    node.addEventListener('pointerup', end);
    node.addEventListener('pointercancel', function () { y = null; });
  }

  // Кнопка мыши: нажата, пока палец на ней (можно тащить вторым пальцем по тачпаду).
  function mouseBtn(cls, b, label) {
    var x = h('button', cls, label);
    x.type = 'button';
    x.setAttribute('data-b', b);
    x.addEventListener('pointerdown', function (e) { if (!on) return; e.preventDefault(); try { x.setPointerCapture(e.pointerId); } catch (y) { /* нет */ } press(b, true); });
    x.addEventListener('pointerup', function () { press(b, false); });
    x.addEventListener('pointercancel', function () { press(b, false); });
    x.addEventListener('contextmenu', function (e) { e.preventDefault(); });
    return x;
  }

  // ───── клавиатура ─────
  function modList(extra) {
    var l = [];
    if (mods.ctrl) l.push('ctrl');
    if (mods.alt) l.push('alt');
    if (mods.win) l.push('win');
    if (extra && shift) l.push('shift');
    return l;
  }
  function anyMod() { return mods.ctrl || mods.alt || mods.win; }
  // Клавиатура перестраивается, только если что-то было зажато: иначе каждая клавиша пересоздавала бы ряды под пальцем.
  function unlatch() {
    if (!mods.ctrl && !mods.alt && !mods.win && !shift) return;
    mods.ctrl = mods.alt = mods.win = false; shift = false; renderKeys();
  }
  function key(name) {
    var l = modList(true);
    var m = { k: name };
    if (l.length) m.mods = l;
    send(m);
    if (mods.win) winUsed = true;
    unlatch();
  }
  function letter(ch) {
    if (anyMod()) {
      var p = PHYS[ch] || (/^[a-z0-9]$/.test(ch) ? ch : null);
      if (p) { key(p); return; }
    }
    send({ tx: shift ? ch.toUpperCase() : ch });
    if (shift) { shift = false; renderKeys(); }
  }
  function toggleMod(name) {
    if (name === 'win' && mods.win && !winUsed) { mods.win = false; send({ k: 'win' }); renderKeys(); return; }
    mods[name] = !mods[name];
    if (name === 'win') winUsed = false;
    renderKeys();
  }
  // Автоповтор (Bksp, стрелки): один на экран. Останавливается отпусканием пальца где угодно (pointerup/cancel и touchend
  // на окне — клавиша могла быть перестроена под пальцем и своё «отпускание» не получить), уходом пальца с клавиши,
  // скрытием страницы, потерей фокуса, закрытием экрана и обрывом сеанса. Раньше Bksp после перестройки ряда повторялся
  // без конца (жалоба 1.6.0: «стереть» залипает).
  var rep = null, REP_WAIT = 420, REP_MS = 70;
  function repStop() {
    if (!rep) return;
    clearTimeout(rep.t); clearInterval(rep.i);
    rep = null;
  }
  function repStart(e, fnc) {
    repStop();
    var r = { id: e.pointerId, i: 0, t: 0 };
    r.t = setTimeout(function () {
      if (rep !== r) return;
      // скрытие страницы останавливает повтор событием visibilitychange (ниже и close)
      r.i = setInterval(function () { if (rep === r && on && opened) fnc(); else repStop(); }, REP_MS);
    }, REP_WAIT);
    rep = r;
  }
  function repEnd(e) { if (rep && (!e || e.pointerId === undefined || rep.id === undefined || e.pointerId === rep.id)) repStop(); }
  window.addEventListener('pointerup', repEnd, true);
  window.addEventListener('pointercancel', repEnd, true);
  window.addEventListener('touchend', function () { repStop(); }, true);
  window.addEventListener('touchcancel', function () { repStop(); }, true);
  window.addEventListener('blur', function () { repStop(); });
  window.addEventListener('pagehide', function () { repStop(); });
  document.addEventListener('visibilitychange', function () { if (document.visibilityState !== 'visible') repStop(); });
  function k(cls, label, fnc, sym, repeat) {
    var x = h('button', 'k' + (cls ? ' ' + cls : ''), sym ? null : label);
    x.type = 'button';
    if (sym) { x.appendChild(icon(sym)); x.setAttribute('aria-label', label); }
    x.addEventListener('pointerdown', function (e) {
      e.preventDefault();
      if (!on) return;
      fnc();
      if (repeat) repStart(e, fnc);
    });
    // палец (мышь) ушёл с клавиши — повтор кончился; клавиша, пересозданная под пальцем, — не своя: её уход не считается
    x.addEventListener('pointerleave', function (e) { if (rep && rep.id === e.pointerId) repStop(); });
    x.addEventListener('contextmenu', function (e) { e.preventDefault(); });
    return x;
  }
  function row(cls) { return h('div', 'kr' + (cls ? ' ' + cls : '')); }
  function modKey(name, label) { var x = k('mod', label, function () { toggleMod(name); }); x.setAttribute('data-mod', name); return x; }
  function arrows(r) {
    r.appendChild(k('ar', '←', function () { key('left'); }, 'i-left', true));
    r.appendChild(k('ar', '↑', function () { key('up'); }, 'i-up', true));
    r.appendChild(k('ar', '↓', function () { key('down'); }, 'i-down', true));
    r.appendChild(k('ar', '→', function () { key('right'); }, 'i-right', true));
  }

  function buildKb() {
    var box = h('div', 'kb full-kb');
    var r0 = row();
    r0.appendChild(k('mod', 'Esc', function () { key('esc'); }));
    r0.appendChild(k('mod', 'Tab', function () { key('tab'); }));
    r0.appendChild(modKey('ctrl', 'Ctrl'));
    r0.appendChild(modKey('alt', 'Alt'));
    r0.appendChild(modKey('win', 'Win'));
    arrows(r0);
    box.appendChild(r0);
    el.digits = row('dig');
    box.appendChild(el.digits);
    el.rows = [row(), row(), row()];
    el.rows.forEach(function (r) { box.appendChild(r); });
    var r5 = row();
    el.fnBtn = k('mod w15', t('fkeys'), function () { fn = !fn; renderKeys(); });
    el.enBtn = k('mod', 'EN', function () { en = !en; renderKeys(); });
    el.spBtn = k('sp', t('space'), function () { if (anyMod()) key('space'); else send({ tx: ' ' }); });
    el.dotBtn = k('', '.', function () { letter('.'); });
    el.entBtn = k('w2', t('enter'), function () { key('enter'); }, 'i-enter');
    [el.fnBtn, el.enBtn, el.spBtn, el.dotBtn, el.entBtn].forEach(function (x) { r5.appendChild(x); });
    box.appendChild(r5);
    return box;
  }
  function renderKeys() {
    if (!scr) return;
    var d = el.digits;
    d.textContent = '';
    if (fn) for (var i = 1; i <= 12; i++) (function (n) { d.appendChild(k('dig', 'F' + n, function () { key('f' + n); })); })(i);
    else '1234567890'.split('').forEach(function (c) { d.appendChild(k('dig', c, function () { letter(c); })); });
    var L = en ? EN : RU;
    el.rows.forEach(function (r, i) {
      r.textContent = '';
      if (i === 2) r.appendChild(k('w2' + (shift ? ' hold' : ''), 'Shift', function () { shift = !shift; renderKeys(); }, 'i-shift'));
      L[i].split('').forEach(function (c) { r.appendChild(k('', shift ? c.toUpperCase() : c, function () { letter(c); })); });
      if (i === 2) r.appendChild(k('w2', 'Bksp', function () { key('bksp'); }, 'i-bksp', true));
    });
    el.fnBtn.textContent = fn ? t('digits') : t('fkeys');
    el.enBtn.textContent = en ? 'RU' : 'EN';
    el.spBtn.textContent = t('space');
    Array.prototype.forEach.call(scr.querySelectorAll('[data-mod]'), function (x) { x.classList.toggle('hold', !!mods[x.getAttribute('data-mod')]); });
    Array.prototype.forEach.call(scr.querySelectorAll('.kshift'), function (x) { x.classList.toggle('hold', shift); });
  }

  // ───── экран ─────
  function build() {
    scr = h('section', 'vscr tpad');
    scr.id = 'scr-pad';
    scr.hidden = true;
    var hdr = h('div', 'hdr'), back = h('button', 'back');
    back.type = 'button';
    back.id = 'pad-back';
    back.appendChild(icon('i-back'));
    el.h2 = h('h2', '', t('title'));
    el.via = h('span', 'r');
    el.viaIc = icon('i-lock');
    el.viaTx = h('span', '');
    el.via.appendChild(el.viaIc); el.via.appendChild(el.viaTx);
    hdr.appendChild(back); hdr.appendChild(el.h2); hdr.appendChild(el.via);
    var body = h('div', 'tpb');
    var pad = h('div', 'padw');
    el.surf = h('div', 'surf');
    el.surf.id = 'pad-surf';
    el.surf.setAttribute('data-noswipe', '');
    el.hint = h('div', 'phint', t('hint'));
    el.surf.appendChild(el.hint);
    el.scroll = h('div', 'scroll');
    el.scroll.appendChild(icon('i-up'));
    for (var i = 0; i < 9; i++) el.scroll.appendChild(h('i'));
    el.scroll.appendChild(icon('i-down'));
    pad.appendChild(el.surf); pad.appendChild(el.scroll);
    el.msg = h('div', 'pmsg');
    el.msg.id = 'pad-msg';
    el.msgTx = h('p', 'sub');
    el.retry = h('button', 'btn sm retry', t('retry'));
    el.retry.type = 'button';
    el.retry.id = 'pad-retry';
    el.msg.appendChild(el.msgTx); el.msg.appendChild(el.retry);
    el.msg.hidden = true;
    pad.appendChild(el.msg);
    body.appendChild(pad);

    var side = h('div', 'pside');
    var clk = h('div', 'clk2');
    var mid = h('button', 'mid');
    mid.type = 'button';
    mid.id = 'pad-mid';
    mid.appendChild(h('span', '', t('wheel')));
    mid.appendChild(h('b', '', t('middle')));
    var lb = mouseBtn('mbl', 'l', t('left')), rb = mouseBtn('mbr', 'r', t('right'));
    lb.id = 'pad-left'; rb.id = 'pad-right';
    clk.appendChild(lb); clk.appendChild(mid); clk.appendChild(rb);
    el.btns = [lb, rb];
    el.mid = mid;
    side.appendChild(clk);
    // Горизонтально — модификаторы и стрелки под большим пальцем.
    var mini = h('div', 'kb mini');
    var m1 = row(), m2 = row(), m3 = row(), m4 = row();
    m1.appendChild(k('mod', 'Esc', function () { key('esc'); })); m1.appendChild(k('mod', 'Tab', function () { key('tab'); })); m1.appendChild(k('mod', 'Del', function () { key('del'); }));
    m2.appendChild(modKey('ctrl', 'Ctrl')); m2.appendChild(modKey('alt', 'Alt')); m2.appendChild(modKey('win', 'Win'));
    var sh = k('kshift', 'Shift', function () { shift = !shift; renderKeys(); }, 'i-shift');
    m3.appendChild(sh); m3.appendChild(k('ar', '↑', function () { key('up'); }, 'i-up', true)); m3.appendChild(k('mod', t('enter'), function () { key('enter'); }));
    m4.appendChild(k('ar', '←', function () { key('left'); }, 'i-left', true)); m4.appendChild(k('ar', '↓', function () { key('down'); }, 'i-down', true)); m4.appendChild(k('ar', '→', function () { key('right'); }, 'i-right', true));
    [m1, m2, m3, m4].forEach(function (r) { mini.appendChild(r); });
    side.appendChild(mini);
    el.kb = buildKb();
    body.appendChild(side);
    body.appendChild(el.kb);
    var bar = h('div', 'botbar');
    var bb = h('button', 'bk');
    bb.type = 'button';
    bb.id = 'pad-back2';
    bb.appendChild(icon('i-back'));
    el.bbTx = h('span', 'bt', t('back'));
    bb.appendChild(el.bbTx);
    el.kbBtn = h('button', 'on');
    el.kbBtn.type = 'button';
    el.kbBtn.id = 'pad-kb';
    el.kbBtn.appendChild(icon('i-kbd'));
    el.kbTx = h('span', '', t('hideKb'));
    el.kbBtn.appendChild(el.kbTx);
    bar.appendChild(bb); bar.appendChild(el.kbBtn);
    side.appendChild(bar);
    scr.appendChild(hdr); scr.appendChild(body);
    document.body.appendChild(scr);

    surface(el.surf);
    strip(el.scroll, false);
    strip(mid, true);
    back.addEventListener('click', function () { close(); });
    bb.addEventListener('click', function () { close(); });
    el.kbBtn.addEventListener('click', function () {
      if (landscape()) kbLand = !kbLand; else kb = !kb;
      layout();
    });
    el.retry.addEventListener('click', start);
    window.addEventListener('popstate', function () { if (opened) { pushed = false; close(true); } });
    // поворот — тот же, что у сетки (grid.js: по размерам окна; на iPhone change у matchMedia приходит не всегда)
    var f = function () { if (opened) { releaseAll(); layout(); } };
    if (window.Grid && Grid.onRotate) Grid.onRotate(f);
    else { var mq = window.matchMedia ? window.matchMedia('(orientation: landscape)') : null; if (mq) { if (mq.addEventListener) mq.addEventListener('change', f); else if (mq.addListener) mq.addListener(f); } }
    renderKeys();
  }
  function landscape() { return window.Grid && Grid.orient ? Grid.orient() === 'l' : window.innerWidth > window.innerHeight; }

  function layout() {
    var land = landscape(), showKb = land ? kbLand : kb;
    scr.classList.toggle('land', land);
    scr.classList.toggle('kb-on', showKb);
    el.kb.hidden = !showKb;
    el.kbTx.textContent = showKb ? t('hideKb') : t('showKb');
    el.kbBtn.classList.toggle('on', showKb);
    el.hint.textContent = land ? t('hintL') : t('hint');
  }

  function via() {
    var st = Link.state || {}, v = st.via || 'wifi', secure = !!st.secure;
    el.viaTx.textContent = secure ? (v === 'tls' ? t('tls') : t('cable')) : t('wifi');
    el.via.classList.toggle('bad', !secure);
  }

  function show(text) {
    el.msg.hidden = !text;
    el.msgTx.textContent = text || '';
    el.surf.classList.toggle('off', !on);
  }

  function start() {
    if (!opened) return;
    show(t('starting'));
    el.retry.hidden = true;
    Link.cmd('input.start', {}).then(function () {
      if (!opened) { Link.cmd('input.stop', {}).catch(function () { /* закрыто */ }); return; }
      on = true; reason = '';
      show('');
    }, function (e) {
      on = false;
      reason = (e && e.message) || '';
      show(reason);
      el.retry.hidden = false;
    });
  }

  function open() {
    if (!can()) { K.gate(PAD); return; }
    if (!scr) build();
    el.h2.textContent = t('title');
    if (opened) return;
    opened = true;
    on = false;
    scr.hidden = false;
    document.body.classList.add('pad-open');
    if (window.Grid && Grid.screen) Grid.screen([]);
    via();
    layout();
    renderKeys();
    start();
    try { history.pushState({ pulsePad: 1 }, ''); pushed = true; } catch (e) { pushed = false; }
  }

  function close(fromHistory) {
    if (!opened) return;
    repStop();
    releaseAll();
    unlatch();
    if (on) Link.cmd('input.stop', {}).catch(function () { /* связи нет — ПК отпустит сам */ });
    on = false;
    opened = false;
    cancelAnimationFrame && raf && cancelAnimationFrame(raf);
    raf = 0; acc = { x: 0, y: 0, w: 0, hw: 0 };
    scr.hidden = true;
    document.body.classList.remove('pad-open');
    if (window.Grid && Grid.screen) Grid.screen(null);
    if (!fromHistory && pushed) { pushed = false; try { history.back(); } catch (e) { /* без истории */ } }
  }

  // ПК закончил сеанс (Стоп, право сняли, игра с античитом) или связь вернулась (новое соединение — новый сеанс).
  Link.on('patch', function (topic, data) {
    if (topic === 'input' && opened && data && data.on === false) {
      held = {}; syncHb();
      on = false; reason = String(data.reason || '');
      show(reason);
      el.retry.hidden = false;
    }
    // Сеанс идёт, но часть ввода ПК не пропустил (окно администратора, окно Пульс ПК): заметка на 5 с.
    if (topic === 'input' && opened && data && data.on === true && data.note) {
      note = String(data.note);
      show(note); el.retry.hidden = true;
      clearTimeout(noteT);
      noteT = setTimeout(function () { note = ''; if (on) show(''); }, 5000);
    }
    if (topic === 'rights' && opened && !can()) close();
  });
  var note = '', noteT = 0;
  Link.on('state', function () { if (opened) { held = {}; syncHb(); on = false; via(); if (can()) start(); else close(); } });
  Link.on('status', function (s) { if (opened && s !== 'online') { held = {}; syncHb(); on = false; show(t('lost')); el.retry.hidden = true; } });
  document.addEventListener('visibilitychange', function () { if (document.visibilityState === 'hidden') close(); });

  // Плитка «Тачпад»: значок и подпись, касание — этот экран.
  Tiles.register('touchpad', {
    mount: function (tileEl, tile) {
      tileEl.setAttribute('role', 'button');
      tileEl.classList.add('entry');
      tileEl.appendChild(icon('i-pad', 'ic'));
      tileEl.appendChild(h('span', 'nm', Tiles.label(tile)));
      tileEl.addEventListener('click', function () { if (K.gate(tile)) open(); });
      tileEl._applyLock = function () { tileEl.classList.toggle('nr', !Controls.allowed(tile)); };
      tileEl._applyLock();
    },
    update: function () { },
  });
  Link.on('patch', function (topic) { if (topic === 'rights') Array.prototype.forEach.call(document.querySelectorAll('.m[data-type="touchpad"]'), function (x) { if (x._applyLock) x._applyLock(); }); });

  window.TouchpadScreen = {
    open: open, close: function () { close(false); }, isOpen: function () { return opened; }, t: t,
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (x) { return b.indexOf(x) < 0; }).concat(b.filter(function (x) { return a.indexOf(x) < 0; }));
    },
    state: function () { return { on: on, reason: reason, note: note, held: Object.keys(held), kb: kb, kbLand: kbLand, fn: fn, en: en, shift: shift, mods: modList(false), repeat: !!rep }; },
  };
})();
