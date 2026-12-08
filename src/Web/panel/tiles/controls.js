/* Пульс ПК — плитки управления: кнопка, папка, громкость, микрофон, вывод звука (макет «Стойки»: плитки.html). ES2019, без библиотек.
 *
 * Кнопка (button): значок программы /ic/<id> (404 — повтор через 5, 15, 60 с, потом раз в 60 с; отказ не запоминается),
 *   подпись, нажатие → cmd press {tile, page}; пока нет ack — огонёк охрой и «ждём ПК». Сон, выключение и эфир OBS —
 *   только удержанием 1 с (ободок заполняется), отпущено раньше — ничего не уходит; удержание и есть подтверждение
 *   (press confirm:true). Ответ с value.confirm (ПК просит подтвердить) — лист снизу «Отмена / Выполнить».
 * Папка (folder): значки до 4 кнопок своей страницы и их число; нажатие открывает эту страницу.
 * Громкость (vol): цель opt.target — 'system' (канал out) или программа по имени (канал app:…). 1×1 — провести вверх-вниз,
 *   касание — без звука; 1×2 — вертикальный фейдер; 2×1 и 3×1 — горизонтальный (3×1 — с кнопкой «без звука»); касание дорожки —
 *   туда. Пока палец на ползунке, значение у страницы: Link.set не чаще раза в 50 мс и обязательно последнее на отпускании
 *   и при перестройке (поворот); patch audio этого канала не двигает ползунок, пока палец на нём и 400 мс после.
 *   setack не ждётся (может не прийти: канал двигал другой телефон). Касание шапки плитки (подпись) — экран «Громкость»;
 *   долгое нажатие (0,6 с) на любой плитке — правка страницы (edit.js).
 * Программа открыта, но звука нет (канал silent:true, уровень 0): плитка громкости серая, «не звучит», ползунок и «без звука»
 * не работают; та же программа со звуком (тот же app:-канал без silent) — снова живая. У микрофона users — кто сейчас пишет
 * с него (экран «Громкость» — «сейчас слушает: Discord», широкая плитка — «слушает: Discord» вместо имени устройства),
 * пустой список — без подписи.
 * Микрофон (mic): круглая кнопка → audio.mute {ch: opt.ch || 'mic', on}; уровень из level:<ch> (подписка — только пока
 *   плитка на видимой странице, это решает grid.js); подсказка idle — «Слушать уровень» (audio.listen).
 * Вывод (output): 1×1 — нажатие переключает на следующее устройство, 2×1 — устройства рядом (audio.output {id}).
 * Права: плитке нужно PanelRights.NeedFor (копия ниже) из state.rights / patch rights; нет права — плитка приглушена
 *   с замком и ничего не шлёт. Только показ (гость, управление выключено) — нажатие открывает «Запросить управление».
 *
 * API — window.Controls: ICON_RETRY (паузы повтора значка, мс), needFor(tile), allowed(tile), rights(), audio(),
 *   t(key), missing() (ключи строк, которых нет в одном из языков). Для экрана «Громкость» (screens/volume.js) — Controls.kit.
 */
(function () {
  'use strict';
  var S = {
    ru: {
      waiting: 'ждём ПК…', starting: 'запускаю…', holdHint: 'держать 1 с', holding: 'держите…', done: 'готово',
      step1: 'шаг', step2: 'шага', step5: 'шагов', timerIn: 'выкл. через {0}', hours: '{0} ч', mins: '{0} мин', inObs: 'в OBS',
      noRightSound: 'Звук выключен для этого телефона. Включить можно на ПК.', noRight: 'нет права — включить на ПК',
      system: 'Система', mic: 'Микрофон', micOff: 'Выключен', listen: 'Слушать уровень', listenShort: 'Слушать',
      output: 'Вывод звука', orOther: 'или {0}', next: 'дальше: {0}', switching: 'переключаю…', notPlaying: 'не звучит',
      volume: 'Громкость', back: 'Назад', main: 'основной', comms: 'для связи', micOpen: 'открыт', micMuted: 'заглушён',
      cancel: 'Отмена', yes: 'Выполнить', mute: 'Без звука', sure: 'Выполнить на компьютере?', users: 'сейчас слушает: {0}', usersShort: 'слушает: {0}',
      ok: 'Понятно', add: 'Добавить', addHint: 'выбрать программу', setOnPc: 'настроить на ПК',
      setOnPcLong: 'Сочетание клавиш задаётся на ПК: «Система» → «Телефон» → «Раскладка».',
      chainEmpty: 'пока пустая', chainEmptyLong: 'Шаги цепочки пока не задать. Ненужную плитку можно убрать: удержите её и нажмите корзину.',
    },
    en: {
      waiting: 'waiting for PC…', starting: 'starting…', holdHint: 'hold 1 s', holding: 'keep holding…', done: 'done',
      step1: 'step', step2: 'steps', step5: 'steps', timerIn: 'off in {0}', hours: '{0} h', mins: '{0} min', inObs: 'in OBS',
      noRightSound: 'Sound is off for this phone. You can turn it on on the PC.', noRight: 'no permission — allow on the PC',
      system: 'System', mic: 'Microphone', micOff: 'Muted', listen: 'Show level', listenShort: 'Listen',
      output: 'Sound output', orOther: 'or {0}', next: 'next: {0}', switching: 'switching…', notPlaying: 'not playing',
      volume: 'Volume', back: 'Back', main: 'main', comms: 'for calls', micOpen: 'on', micMuted: 'muted',
      cancel: 'Cancel', yes: 'Do it', mute: 'Mute', sure: 'Run it on the PC?', users: 'listening now: {0}', usersShort: 'in use: {0}',
      ok: 'Got it', add: 'Add', addHint: 'pick a program', setOnPc: 'set up on the PC',
      setOnPcLong: 'The key combination is set on the PC: «System» → «Phone» → «Layout».',
      chainEmpty: 'empty for now', chainEmptyLong: 'Chain steps cannot be set yet. To remove the tile, hold it and tap the bin.',
    },
  };
  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k, a) { var v = S[lang()][k]; if (v === undefined) v = S.ru[k]; if (v === undefined) return k; return a === undefined ? v : v.replace('{0}', a); }

  var NS = 'http://www.w3.org/2000/svg';
  var base = location.pathname.replace(/[^/]*$/, '');                // /<ключ>/
  var R = { Buttons: 1, Sound: 2, Media: 4, Obs: 8, Input: 16, Tasks: 32, Files: 64, Clipboard: 128 };
  var SILENT = 0.05;                                   // тише — ни одного столбика
  var SEND_MS = 50, OWN_MS = 400, HOLD_MS = 1000, LONG_MS = 600, MOVE = 6;
  var rights = 0, audio = null, live = [], audioFns = [];
  var Controls = { ICON_RETRY: [5000, 15000, 60000] };

  // ───── мелочи DOM ─────
  function h(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = text; return e; }
  function icon(id, cls) {
    var s = document.createElementNS(NS, 'svg'), u = document.createElementNS(NS, 'use');
    if (cls) s.setAttribute('class', cls);
    s.setAttribute('aria-hidden', 'true');
    u.setAttribute('href', '#' + id);
    s.appendChild(u);
    return s;
  }
  function setIcon(svg, id) { var u = svg.firstChild; if (u && u.getAttribute('href') !== '#' + id) u.setAttribute('href', '#' + id); }
  function clamp(v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
  function pct(v) { return Math.round(clamp(v) * 100); }
  function buzz() { try { if (navigator.vibrate) navigator.vibrate(12); } catch (e) { /* нет вибрации */ } }
  function plural(n) {
    if (lang() === 'en') return n + ' ' + (n === 1 ? t('step1') : t('step2'));
    var m10 = n % 10, m100 = n % 100;
    return n + ' ' + (m10 === 1 && m100 !== 11 ? t('step1') : m10 >= 2 && m10 <= 4 && (m100 < 12 || m100 > 14) ? t('step2') : t('step5'));
  }
  function minutes(m) {
    m = Math.max(0, m | 0);
    var hh = Math.floor(m / 60), mm = m % 60;
    return hh && mm ? t('hours', hh) + ' ' + t('mins', mm) : hh ? t('hours', hh) : t('mins', mm);
  }

  // Значок программы с ПК: /<ключ>/ic/<вид>:<номер>. 404 (ПК занят или значка ещё нет) — повтор позже; пока нет — нейтральная плашка.
  function iconPath(id) {
    var i = String(id).indexOf(':');
    var enc = function (s) { return encodeURIComponent(s).replace(/[!'()*~]/g, function (c) { return '%' + c.charCodeAt(0).toString(16).toUpperCase(); }); };
    return i < 0 ? enc(id) : id.slice(0, i) + ':' + enc(id.slice(i + 1));
  }
  function appIcon(id, cls) {
    var box = h('span', (cls || 'ap') + ' none'), img = document.createElement('img'), n = 0, timer = 0, dead = false;
    img.alt = '';
    img.hidden = true;
    img.draggable = false;
    function url() { return base + 'ic/' + iconPath(id) + (n ? '?r=' + n : ''); }
    img.onload = function () { if (dead) return; img.hidden = false; box.classList.remove('none'); };
    img.onerror = function () {
      if (dead) return;
      img.hidden = true;
      box.classList.add('none');
      var d = Controls.ICON_RETRY, ms = d[Math.min(n, d.length - 1)] || 60000;
      n++;
      timer = setTimeout(function () { timer = 0; if (!dead) img.src = url(); }, ms);
    };
    img.src = url();
    box.appendChild(img);
    box.stop = function () { dead = true; clearTimeout(timer); };
    box.iconId = id;
    return box;
  }

  // ───── права (копия PanelRights.NeedFor) ─────
  function needDo(d, depth) {
    var k = d && d.kind;
    if (k === 'sound') return R.Sound;
    if (k === 'obs') return R.Obs;
    if (k === 'macro') {
      var need = 0;
      if (depth < 4) (d.steps || []).forEach(function (s) { need |= needDo(s, depth + 1); });
      else need = R.Buttons;
      return need || R.Buttons;
    }
    return R.Buttons;
  }
  function needFor(tile) {
    var ty = (tile && tile.type) || '';
    if (ty.indexOf('obs.') === 0) return R.Obs;
    switch (ty) {
      case 'button': return needDo(tile.do, 0);
      case 'folder': return R.Buttons;
      case 'vol': case 'mic': case 'output': return R.Sound;
      case 'now': return R.Media;
      case 'touchpad': return R.Input;
      case 'tasks': return R.Tasks;
      case 'files': return R.Files | R.Clipboard;
      default: return 0;
    }
  }
  function allowed(tile) { var n = needFor(tile); return (rights & n) === n; }
  function readOnly() { return !!(window.App && App.readOnly && App.readOnly()); }
  // Можно ли нажать: только показ — лист «Запросить управление»; нет права — ничего.
  function gate(tile, quiet) {
    if (readOnly()) { if (!quiet && window.App && App.askControl) App.askControl(); return false; }
    return allowed(tile);
  }

  // ───── общая запись плитки ─────
  function rec(el, tile, ctx) {
    var r = { el: el, tile: tile, ctx: ctx, stops: [], lock: null, onLock: null };
    el._pc = r;
    live.push(r);
    return r;
  }
  function applyLock(r) {
    var ok = allowed(r.tile);
    r.el.classList.toggle('nr', !ok);
    if (!ok && !r.lock) { r.lock = h('span', 'lockbadge'); r.lock.appendChild(icon('i-lock')); r.el.appendChild(r.lock); }
    if (r.lock) r.lock.hidden = ok;
    if (r.onLock) r.onLock(ok);
  }
  function drop(el) {
    var r = el._pc;
    if (!r) return;
    r.stops.forEach(function (f) { try { f(); } catch (e) { /* уже снято */ } });
    r.stops = [];
    var i = live.indexOf(r);
    if (i >= 0) live.splice(i, 1);
    el._pc = null;
  }
  // Строка состояния на время (ответ ПК, ошибка): вместо обычной подсказки.
  function flash(r, text, cls, ms) {
    if (!r.status) return;
    clearTimeout(r.flashT);
    r.status.textContent = text || '';
    r.status.className = 'hint st' + (cls ? ' ' + cls : '');
    r.status.hidden = !text;
    if (r.sub) r.sub.hidden = !!text;
    if (text && ms) r.flashT = setTimeout(function () { flash(r, ''); }, ms);
  }

  // ───── лист подтверждения (по макету «подтверждение» экраны.html) ─────
  var sheet = null;
  function closeAsk() { if (sheet) { sheet.scrim.hidden = sheet.el.hidden = true; sheet.yes = null; } }
  function ask(question, label, yes) {
    if (!sheet) {
      var scrim = h('div', 'scrim'), sh = h('div', 'sheet'), grab = h('button', 'grab');
      scrim.id = 'scrim-confirm'; sh.id = 'sheet-confirm';
      grab.type = 'button';
      var q = h('p', 'ttl'), sub = h('p', 'sub mt4'), row = h('div', 'row2c');
      q.id = 'confirm-text';
      var no = h('button', 'btn ghost'), go = h('button', 'btn red');
      no.type = go.type = 'button';
      no.id = 'confirm-cancel'; go.id = 'confirm-go';
      row.appendChild(no); row.appendChild(go);
      sh.appendChild(grab); sh.appendChild(q); sh.appendChild(sub); sh.appendChild(row);
      document.body.appendChild(scrim); document.body.appendChild(sh);
      sheet = { scrim: scrim, el: sh, q: q, sub: sub, no: no, go: go, yes: null };
      var close = closeAsk;
      scrim.addEventListener('click', close);
      grab.addEventListener('click', close);
      no.addEventListener('click', close);
      go.addEventListener('click', function () { var f = sheet.yes; close(); if (f) f(); });
    }
    sheet.q.textContent = question || t('sure');
    sheet.sub.textContent = label || '';
    sheet.sub.hidden = !label;
    sheet.no.textContent = t('cancel');
    sheet.go.textContent = t('yes');
    sheet.go.hidden = false;
    sheet.yes = yes;
    sheet.scrim.hidden = sheet.el.hidden = false;
  }
  // Тот же лист, но только с пояснением и «Понятно» (ничего не выполняет): где настроить OBS, клавиши.
  function info(text, sub) {
    ask(text, sub, null);
    sheet.go.hidden = true;
    sheet.no.textContent = t('ok');
  }

  // ───── кнопка ─────
  var SYM = {
    keys: 'i-kbd', kbd: 'i-kbd', globe: 'i-globe', url: 'i-globe', lock: 'i-lock', timer: 'i-timer', moon: 'i-moon', sleep: 'i-moon',
    power: 'i-power', off: 'i-power', broom: 'i-mark', pulse: 'i-mark', rec: 'i-rec', live: 'i-live', replay: 'i-replay', clip: 'i-replay',
    shot: 'i-shot', folder: 'i-folder', chain: 'i-chain', macro: 'i-chain', mic: 'i-mic', spk: 'i-spk', sound: 'i-spk', gear: 'i-gear',
    monitor: 'i-monitor', pad: 'i-pad', files: 'i-files',
  };
  function symFor(name, d) {
    if (name && SYM[name]) return SYM[name];
    d = d || {};
    switch (d.kind) {
      case 'pc': return d.name === 'sleep' ? 'i-moon' : d.name === 'off' ? 'i-power' : d.name === 'lock' ? 'i-lock' : d.name === 'timer' ? 'i-timer' : 'i-monitor';
      case 'url': return 'i-globe';
      case 'keys': return 'i-kbd';
      case 'macro': return 'i-chain';
      case 'obs': return d.name === 'clip' ? 'i-replay' : d.name === 'record' ? 'i-rec' : d.name === 'scene' ? 'i-scenes' : 'i-live';
      case 'sound': return 'i-spk';
      case 'folder': return 'i-folder';
      default: return 'i-mark';
    }
  }
  function isHold(d) { return !!d && ((d.kind === 'pc' && (d.name === 'sleep' || d.name === 'off')) || (d.kind === 'obs' && d.name === 'stream')); }
  var KEYN = { win: 'Win', ctrl: 'Ctrl', shift: 'Shift', alt: 'Alt', enter: 'Enter', esc: 'Esc', space: 'Space', tab: 'Tab', del: 'Del', bksp: 'Bksp' };
  function keyName(k) { k = String(k || ''); return KEYN[k] || (k.length === 1 ? k.toUpperCase() : k.charAt(0).toUpperCase() + k.slice(1)); }
  function host(u) { try { return new URL(u).hostname.replace(/^www\./, ''); } catch (e) { return ''; } }
  function subline(d) {
    d = d || {};
    if (d.kind === 'keys' && d.keys && d.keys.length) {
      var kc = h('div', 'kc');
      d.keys.forEach(function (k) { kc.appendChild(h('span', '', keyName(k))); });
      return kc;
    }
    var text = '';
    if (isHold(d)) text = t('holdHint');
    else if (d.kind === 'url') text = host(d.url);
    else if (d.kind === 'macro') text = plural((d.steps || []).length);
    else if (d.kind === 'pc' && d.name === 'timer') text = t('timerIn', minutes(d.minutes || 0));
    else if (d.kind === 'obs' && d.name === 'clip') text = t('inObs');
    return text ? h('div', 'hint', text) : null;
  }

  // Длинная подпись кнопки — шрифт помельче, потом (у кнопки 1×1) две строки, у широкой — ещё мельче и многоточие.
  // Меряется после вставки в сетку.
  // Шрифт Geologica догружается, когда текст уже на экране, — тогда все подписи меряются заново.
  var fitting = [];
  function fitName(nm, two) {
    var it = { nm: nm, seen: false, fit: fit };
    function fit() {
      if (!nm.isConnected) return;
      it.seen = true;
      nm.className = 'nm';
      var mm = nm.closest && nm.closest('.m');
      if (mm && mm.classList.contains('two')) mm.classList.remove('two');
      if (nm.scrollWidth <= nm.clientWidth) return;
      nm.className = 'nm sm';
      if (nm.scrollWidth <= nm.clientWidth) return;
      two = two && /\s/.test(nm.textContent.trim());        // одно длинное слово не рвём — мельче, потом многоточие
      nm.className = two ? 'nm sm two' : 'nm xs';
      if (!two && nm.scrollWidth > nm.clientWidth) nm.className = 'nm xxs';   // узкая клетка (горизонтально, 667 px) и одно длинное слово
      var m = nm.closest && nm.closest('.m');
      if (m) m.classList.toggle('two', two);
    }
    fitting = fitting.filter(function (x) { return !x.seen || x.nm.isConnected; });     // снятые плитки — прочь
    fitting.push(it);
    requestAnimationFrame(fit);
  }
  try {
    if (document.fonts && document.fonts.addEventListener)
      document.fonts.addEventListener('loadingdone', function () { fitting.forEach(function (x) { x.fit(); }); });
  } catch (e) { /* без FontFaceSet */ }

  // Пустая кнопка: действия нет (новая «Кнопка» из списка, «Клавиши» или «Цепочка» без настройки) и это не старая
  // «живая» кнопка со значением (opt.live). Вместо немой плашки — «Добавить» (1.6.1).
  function isEmpty(tile) {
    var d = tile.do || {}, o = tile.opt || {};
    return tile.type === 'button' && (!d.kind || d.kind === 'none') && !o.live;
  }
  function mountEmpty(el, tile, ctx) {
    var r = rec(el, tile, ctx), o = tile.opt || {}, wide = tile.w >= 2;
    // клавиши на телефоне не задать — только на ПК; шаги цепочки пока не задать нигде (ни здесь, ни в редакторе ПК)
    var chain = o.icon === 'chain', onPc = o.icon === 'keys' || chain;
    el.classList.add('key', 'empty');
    if (wide) el.classList.add('wide-key');
    el.setAttribute('role', 'button');
    el.tabIndex = 0;
    el.appendChild(icon(onPc ? symFor(o.icon) : 'i-plus', 'ic'));
    var tx = h('div', wide ? 'tx' : 'bx');
    var nmEl = h('div', 'nm', onPc ? Tiles.label(tile) : t('add'));
    tx.appendChild(nmEl);
    fitName(nmEl, !wide);
    tx.appendChild(h('div', 'hint', chain ? t('chainEmpty') : onPc ? t('setOnPc') : t('addHint')));
    el.appendChild(tx);
    el.addEventListener('click', function () {
      if (onPc) { info(t(chain ? 'chainEmptyLong' : 'setOnPcLong'), Tiles.label(tile)); return; }
      if (window.Edit && Edit.pick) Edit.pick(tile.id);
    });
    el.addEventListener('keydown', function (e) { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); el.click(); } });
    applyLock(r);
  }

  function mountButton(el, tile, ctx) {
    if (isEmpty(tile)) { mountEmpty(el, tile, ctx); return; }
    var r = rec(el, tile, ctx), d = tile.do || {}, o = tile.opt || {}, wide = tile.w >= 2;
    el.classList.add('key');
    if (wide) el.classList.add('wide-key');
    el.setAttribute('role', 'button');
    el.tabIndex = 0;
    el.appendChild(h('span', 'led'));
    var ic = d.kind === 'app' && d.app ? appIcon(d.app, 'ap') : icon(symFor(o.icon, d), 'ic');
    if (ic.stop) r.stops.push(ic.stop);
    el.appendChild(ic);
    var tx = h('div', wide ? 'tx' : 'bx');
    var nmEl = h('div', 'nm', Tiles.label(tile));
    tx.appendChild(nmEl);
    fitName(nmEl, !wide);
    r.sub = subline(d);
    if (r.sub) tx.appendChild(r.sub);
    r.status = h('div', 'hint st');
    r.status.hidden = true;
    tx.appendChild(r.status);
    el.appendChild(tx);
    r.stops.push(function () { clearTimeout(r.flashT); });

    function press(confirm) {
      if (r.busy || !el._pc) return;
      r.busy = true;
      el.classList.add('wait');
      flash(r, d.kind === 'app' ? t('starting') : t('waiting'), 'amber');
      buzz();
      Link.cmd('press', { tile: tile.id, page: (ctx.page && ctx.page.id) || '', confirm: !!confirm }).then(function (v) {
        r.busy = false;
        el.classList.remove('wait');
        if (v && v.confirm && !confirm) { flash(r, ''); ask(v.text, Tiles.label(tile), function () { press(true); }); return; }
        var txt = v && v.text && v.text !== 'ok' ? v.text : t('done');
        flash(r, txt, '', 2500);
      }, function (e) {
        r.busy = false;
        el.classList.remove('wait');
        flash(r, (e && e.message) || '', 'bad', 4000);
      });
    }

    // нажата: светлеет и проседает
    function down(e) {
      if (e.button > 0) return;
      if (!gate(tile, true)) return;
      el.classList.add('pressed');
      if (isHold(d)) startHold(e);
    }
    function up() { el.classList.remove('pressed'); }
    el.addEventListener('pointerdown', down);
    el.addEventListener('pointerup', up);
    el.addEventListener('pointercancel', up);
    el.addEventListener('pointerleave', up);

    // удержание 1 с с ободком
    var hold = null;
    function startHold(e) {
      cancelHold();
      var w = el.clientWidth, hh = el.clientHeight, svg = document.createElementNS(NS, 'svg'), rect = document.createElementNS(NS, 'rect');
      svg.setAttribute('class', 'hring');
      svg.setAttribute('aria-hidden', 'true');
      rect.setAttribute('x', '1.5'); rect.setAttribute('y', '1.5');
      rect.setAttribute('width', String(Math.max(1, w - 3))); rect.setAttribute('height', String(Math.max(1, hh - 3)));
      rect.setAttribute('rx', '9'); rect.setAttribute('pathLength', '100');
      svg.appendChild(rect);
      el.appendChild(svg);
      svg.getBoundingClientRect();                       // начальное положение ободка до перехода
      el.classList.add('holding');
      flash(r, t('holding'), 'bone');
      hold = { id: e.pointerId, touch: e.pointerType === 'touch', x: e.clientX, y: e.clientY, svg: svg, timer: setTimeout(fire, HOLD_MS) };
      window.addEventListener('pointermove', holdMove);
      window.addEventListener('pointerup', holdUp);
      window.addEventListener('pointercancel', holdUp);
      // экран погас или открыто другое приложение — удержание прерывается (сон/выключение не сработают после возврата)
      document.addEventListener('visibilitychange', holdHidden);
      window.addEventListener('pagehide', holdGone);
      el.addEventListener('pointerleave', holdLeave);
    }
    function holdMove(e) { if (hold && e.pointerId === hold.id && Math.abs(e.clientX - hold.x) + Math.abs(e.clientY - hold.y) > 10) { cancelHold(); up(); } }
    function holdUp(e) { if (hold && e.pointerId === hold.id) cancelHold(); }
    function holdHidden() { if (document.visibilityState !== 'visible') holdGone(); }
    function holdGone() { cancelHold(); up(); }
    // мышь или перо ушли с плитки — отмена (палец на телефоне при этом не «уходит», для него — порог движения)
    function holdLeave(e) { if (hold && e.pointerId === hold.id && !hold.touch) holdGone(); }
    function cancelHold() {
      if (!hold) return;
      clearTimeout(hold.timer);
      if (hold.svg.parentNode) hold.svg.parentNode.removeChild(hold.svg);
      hold = null;
      el.classList.remove('holding');
      window.removeEventListener('pointermove', holdMove);
      window.removeEventListener('pointerup', holdUp);
      window.removeEventListener('pointercancel', holdUp);
      document.removeEventListener('visibilitychange', holdHidden);
      window.removeEventListener('pagehide', holdGone);
      el.removeEventListener('pointerleave', holdLeave);
      if (!r.busy) flash(r, '');
    }
    function fire() {
      hold.timer = 0;
      cancelHold();
      up();
      if (document.visibilityState === 'visible' && gate(tile, true)) press(true);
    }
    r.stops.push(cancelHold);

    el.addEventListener('click', function () {
      if (isHold(d)) return;                           // только удержанием
      if (!gate(tile)) return;
      press(false);
    });
    el.addEventListener('keydown', function (e) { if ((e.key === 'Enter' || e.key === ' ') && !isHold(d)) { e.preventDefault(); el.click(); } });
    applyLock(r);
  }

  // ───── папка ─────
  function mountFolder(el, tile, ctx) {
    var r = rec(el, tile, ctx), page = (tile.do && tile.do.page) || '';
    el.setAttribute('role', 'button');
    el.tabIndex = 0;
    var lay = window.Grid && Grid.layout, pg = null;
    if (lay && lay.pages) pg = lay.pages.filter(function (p) { return p.id === page; })[0] || null;
    var inner = pg ? (pg.portrait || []) : [];
    var fg = h('div', 'win fgrid');
    inner.filter(function (x) { return x.type === 'button'; }).slice(0, 4).forEach(function (x) {
      var d = x.do || {};
      var ic = d.kind === 'app' && d.app ? appIcon(d.app, 'ap') : icon(symFor((x.opt || {}).icon, d), 'ic');
      if (ic.stop) r.stops.push(ic.stop);
      fg.appendChild(ic);
    });
    el.appendChild(fg);
    var row = h('div', 'row j');
    row.appendChild(h('span', 'nm', Tiles.label(tile)));
    row.appendChild(h('span', 'hint', String(inner.length)));
    el.appendChild(row);
    el.addEventListener('click', function () { if (gate(tile) && page && window.Grid) Grid.go(page); });
    applyLock(r);
  }

  // ───── звук: общий кеш, каналы, ползунок ─────
  // Значение канала у страницы, пока палец на ползунке и OWN_MS после: patch audio его не двигает.
  var own = {}, ownTimer = {};
  function owned(ch) { var o = own[ch]; return !!o && (o.until === Infinity || Date.now() < o.until); }
  function release(ch) {
    var o = own[ch];
    if (!o) return;
    o.until = Date.now() + OWN_MS;
    clearTimeout(ownTimer[ch]);
    ownTimer[ch] = setTimeout(function () { if (!owned(ch)) { delete own[ch]; tellAudio(); } }, OWN_MS + 10);
  }
  function channel(ch) {
    var list = (audio && audio.channels) || [];
    for (var i = 0; i < list.length; i++) if (list[i].ch === ch) return list[i];
    return null;
  }
  function level(ch) { if (owned(ch)) return own[ch].v; var c = channel(ch); return c ? +c.level || 0 : 0; }
  // Программа открыта, но звука нет (silent): строка есть, двигать нечего.
  function silent(ch) { var c = channel(ch); return !!(c && c.silent); }
  // Кто пишет с микрофона: «сейчас слушает: Discord, OBS»; никого — пусто.
  function usersText(c, short) { var u = c && Array.isArray(c.users) ? c.users.filter(Boolean) : []; return u.length ? t(short ? 'usersShort' : 'users', u.join(', ')) : ''; }
  function tellAudio() { audioFns.slice().forEach(function (f) { try { f(audio); } catch (e) { setTimeout(function () { throw e; }); } }); }
  function onAudio(fn) { audioFns.push(fn); return function () { var i = audioFns.indexOf(fn); if (i >= 0) audioFns.splice(i, 1); }; }
  // Канал плитки громкости: system → out; программа — по названию или имени процесса (без регистра).
  function volCh(tile) {
    var tg = String((tile.opt && tile.opt.target) || 'system').trim().toLowerCase();
    if (tg === 'system' || tg === 'out') return 'out';
    var list = (audio && audio.channels) || [];
    for (var i = 0; i < list.length; i++) {
      var c = list[i];
      if (c.ch.indexOf('app:') === 0 && (String(c.name).toLowerCase() === tg || String(c.iconId).toLowerCase() === 'p:' + tg)) return c.ch;
    }
    return null;
  }
  function isHead(n) { return /науш|гарнит|head|buds|airpods|earph|hyperx/i.test(n || ''); }
  function devIcon(n) { return isHead(n) ? 'i-head' : /монитор|monitor|hdmi|display|телевиз|\btv\b/i.test(n || '') ? 'i-monitor' : 'i-spk'; }
  // Устройства вывода — по названию: ПК ставит основное первым, а кнопки не должны прыгать при переключении.
  function sortOuts(list) { return (list || []).slice().sort(function (a, b) { return String(a.name).localeCompare(String(b.name)) || (a.id < b.id ? -1 : 1); }); }
  function short(n) { n = String(n || ''); var s = n.replace(/\s*\([^)]*\)\s*$/, '').trim(); return s || n; }

  /* Ползунок: o = { surface, track (дорожка .fd/.vfd или null), axis 'x'|'y', range() px полного хода, ch() канал или null,
   *   get() → 0…1, show(v) — нарисовать, can() — можно трогать, tap() — касание без движения }.
   * Движение относительное (шапка идёт за пальцем от точки касания); касание дорожки (не шапки) — значение под пальцем. */
  var activeEnds = [];
  function slider(o) {
    var drag = null, sentAt = 0, sentV = NaN, timer = 0, longT = 0, swallow = false;
    function send(force) {
      var ch = drag && drag.ch;
      if (!ch) return;
      var now = Date.now();
      clearTimeout(timer); timer = 0;
      if (force || now - sentAt >= SEND_MS) {
        sentAt = now; sentV = drag.v;
        Link.set(ch, Math.round(drag.v * 1000) / 1000);
      } else {
        timer = setTimeout(function () { timer = 0; send(true); }, SEND_MS - (now - sentAt));
      }
    }
    function setV(v) {
      drag.v = clamp(v);
      own[drag.ch] = { until: Infinity, v: drag.v };
      o.show(drag.v);
      send(false);
    }
    function onDown(e) {
      if (e.button > 0 || drag) return;
      if (!o.can()) return;
      var ch = o.ch();
      if (!ch) return;
      drag = { id: e.pointerId, x: e.clientX, y: e.clientY, v0: o.get(), v: o.get(), ch: ch, moved: false, long: false };
      try { o.surface.setPointerCapture(e.pointerId); } catch (x) { /* синтетическое касание */ }
      activeEnds.push(stopNow);
      if (o.long) longT = setTimeout(function () {
        longT = 0;
        if (!drag || drag.moved) return;
        drag.long = true;
        swallow = true;
        setTimeout(function () { swallow = false; }, 400);
        var f = o.long;
        end(false);
        f();
      }, LONG_MS);
      window.addEventListener('pointermove', onMove);
      window.addEventListener('pointerup', onUp);
      window.addEventListener('pointercancel', onUp);
    }
    function onMove(e) {
      if (!drag || e.pointerId !== drag.id) return;
      var dx = e.clientX - drag.x, dy = e.clientY - drag.y;
      if (!drag.moved && Math.abs(dx) < MOVE && Math.abs(dy) < MOVE) return;
      if (!drag.moved) { drag.moved = true; clearTimeout(longT); longT = 0; if (o.surface.classList) o.surface.classList.add('drag'); }
      var r = drag.r || (drag.r = Math.max(20, o.range()));      // размер дорожки — один раз за перетаскивание: чтение размеров
                                                                  // после записи положения заставляло пересчитывать раскладку на каждом движении
      setV(drag.v0 + (o.axis === 'x' ? dx : -dy) / r);
    }
    function onUp(e) { if (drag && e.pointerId === drag.id) end(true); }
    // Конец перетаскивания: последнее значение — обязательно (и при перестройке плитки).
    function end(byFinger) {
      if (!drag) return;
      clearTimeout(longT); longT = 0;
      window.removeEventListener('pointermove', onMove);
      window.removeEventListener('pointerup', onUp);
      window.removeEventListener('pointercancel', onUp);
      var ai = activeEnds.indexOf(stopNow); if (ai >= 0) activeEnds.splice(ai, 1);
      if (o.surface.classList) o.surface.classList.remove('drag');
      if (drag.moved) { send(true); swallow = true; setTimeout(function () { swallow = false; }, 400); }
      else clearTimeout(timer);
      var ch = drag.ch;
      if (own[ch]) release(ch);
      drag = null;
      return byFinger;
    }
    // Страница скрылась или палец потерян (pointerup не пришёл): последнее значение уходит, ползунок свободен.
    function stopNow() { if (drag && drag.moved) { clearTimeout(timer); timer = 0; send(true); } clearTimeout(timer); timer = 0; end(false); }
    function onClick(e) {
      if (swallow) { swallow = false; e.stopPropagation(); return; }
      if (!o.can()) { if (readOnly()) gate({}, false); return; }
      var tr = o.track;
      if (tr && e.target && tr.contains(e.target) && !(e.target.closest && e.target.closest('.cap')) && (e.clientX || e.clientY)) {
        var ch = o.ch();
        if (!ch) return;
        var b = tr.getBoundingClientRect(), v = o.axis === 'x' ? (e.clientX - b.left) / b.width : (b.bottom - e.clientY) / b.height;
        drag = { id: -1, v0: 0, v: 0, ch: ch, moved: true };
        setV(v);
        drag.moved = false;
        send(true);
        release(ch);
        drag = null;
        return;
      }
      if (o.tap) o.tap();
    }
    o.surface.addEventListener('pointerdown', onDown);
    o.surface.addEventListener('click', onClick);
    return {
      busy: function () { return !!drag; },
      stop: stopNow,                             // плитка уходит (поворот, перестройка): последнее значение не теряется
    };
  }

  // Без звука / со звуком: audio.mute {ch, on}. Ответ — сразу в кеш, чтобы вид не ждал patch.
  function mute(ch, on, r) {
    if (r) r.el.classList.add('wait');
    return Link.cmd('audio.mute', { ch: ch, on: !!on }).then(function () {
      if (r) r.el.classList.remove('wait');
      var c = channel(ch === 'mic' ? micCh('mic') : ch);
      if (c) { c.muted = !!on; tellAudio(); }
    }, function (e) {
      if (r) { r.el.classList.remove('wait'); flash(r, (e && e.message) || '', 'bad', 3000); }
    });
  }

  // ───── громкость ─────
  function mountVol(el, tile, ctx) {
    var r = rec(el, tile, ctx), w = tile.w || 1, hgt = tile.h || 1;
    var kind = w === 1 && hgt === 1 ? 'k11' : w === 1 ? 'k12' : w >= 3 ? 'k31' : 'k21';
    el.classList.add('vol', kind);
    el.setAttribute('data-noswipe', '');
    var label = Tiles.label(tile), ch = null, ico = null, icoId = '';
    var hd = h('div', 'hd'), lab = h('span', 'lab', label), num, bar, slot, fill, cap, track, mbtn = null, nr = null, mbody = null;
    var icoBox = h('span', 'hic');
    hd.appendChild(icoBox); hd.appendChild(lab);
    if (kind === 'k11') {
      var win = h('div', 'win hz gap8');
      num = h('div', 'n f40', '—');
      var bw = h('div', 'vbar'), bi = h('i'); bar = h('b'); bi.appendChild(bar); bw.appendChild(bi);
      win.appendChild(num); win.appendChild(bw); win.appendChild(h('span', 'qt', t('notPlaying')));
      el.appendChild(win); el.appendChild(hd);
    } else if (kind === 'k12') {
      el.classList.add('ctrx');
      num = h('span', 'val', '—');
      track = h('div', 'vfd'); slot = h('div', 'slot'); fill = h('b'); cap = h('i', 'cap');
      slot.appendChild(fill); track.appendChild(slot); track.appendChild(cap);
      track.appendChild(h('span', 'qt', t('notPlaying')));
      el.appendChild(num); el.appendChild(track); el.appendChild(hd);
    } else {
      el.classList.add('sb');
      num = h('span', 'val', '—');
      hd.appendChild(num);
      mbody = h('div', 'row mid gap12');
      if (kind === 'k31') { mbtn = h('button', 'mute'); mbtn.type = 'button'; mbtn.setAttribute('aria-label', t('mute')); mbtn.appendChild(icon('i-spk')); mbody.appendChild(mbtn); }
      track = h('div', 'fd'); slot = h('div', 'slot'); fill = h('b'); cap = h('i', 'cap');
      slot.appendChild(fill); track.appendChild(slot); track.appendChild(cap);
      mbody.appendChild(track);
      mbody.appendChild(h('span', 'qt', t('notPlaying')));
      el.appendChild(hd); el.appendChild(mbody);
      nr = h('div', 's wrap bone', t('noRightSound'));
      nr.hidden = true;
      el.appendChild(nr);
    }

    function setIco(c) {
      var id = ch === 'out' || !c ? '' : c.iconId || '';
      if (ico && id === icoId) return;
      if (ico && ico.stop) ico.stop();
      icoBox.textContent = '';
      icoId = id;
      ico = id ? appIcon(id, 'ap') : icon('i-spk', 'sp');
      icoBox.appendChild(ico);
    }
    r.stops.push(function () { if (ico && ico.stop) ico.stop(); });
    function show(v) {
      var c = ch ? channel(ch) : null, p = pct(v), muted = !!(c && c.muted), sil = !!(c && c.silent);
      el.classList.toggle('muted', muted);
      el.classList.toggle('gone', !c);
      el.classList.toggle('silent', sil);
      el.setAttribute('data-v', c && !sil ? String(p) : '');
      num.textContent = c && !sil ? String(p) : '—';
      if (mbtn) mbtn.disabled = sil;
      if (kind === 'k11') bar.style.height = (c ? p : 0) + '%';
      else if (kind === 'k12') { fill.style.height = p + '%'; cap.style.bottom = p + '%'; }
      else { fill.style.width = p + '%'; cap.style.left = p + '%'; }
      if (mbtn) { mbtn.classList.toggle('on', muted); setIcon(mbtn.firstChild, muted ? 'i-mute' : 'i-spk'); }
      if (ico && !ico.stop) setIcon(ico, muted ? 'i-mute' : 'i-spk');
    }
    function render() {
      ch = volCh(tile);
      var c = ch ? channel(ch) : null;
      setIco(c);
      lab.textContent = ch === 'out' ? t('system') : c ? c.name : label;
      show(level(ch));
    }
    var sl = slider({
      surface: kind === 'k11' ? el : track, track: kind === 'k11' ? null : track, axis: kind === 'k21' || kind === 'k31' ? 'x' : 'y',
      range: function () { return kind === 'k11' ? el.clientHeight : kind === 'k12' ? track.clientHeight : track.clientWidth; },
      ch: function () { return ch && channel(ch) ? ch : null; },
      get: function () { return level(ch); },
      show: show,
      can: function () { return !readOnly() && allowed(tile) && !silent(ch); },
      tap: kind === 'k11' ? function () { var c = channel(ch); if (c && !c.silent && gate(tile)) mute(ch, !c.muted, r); } : null,
    });
    r.stops.push(sl.stop);
    // экран «Громкость» — касание шапки плитки (подпись, значок); долгое нажатие на любой плитке — правка (edit.js)
    hd.classList.add('opens');
    hd.addEventListener('pointerdown', function (e) { e.stopPropagation(); });
    hd.addEventListener('click', function (e) {
      e.stopPropagation();
      if (!gate(tile) || !allowed(tile)) return;
      if (window.VolumeScreen) VolumeScreen.open();
    });
    if (mbtn) mbtn.addEventListener('click', function (e) { e.stopPropagation(); var c = channel(ch); if (c && !c.silent && gate(tile)) mute(ch, !c.muted, r); });
    r.onLock = function (ok) { if (nr) { nr.hidden = ok; mbody.hidden = !ok; } };
    r.render = render;
    r.stops.push(onAudio(render));
    applyLock(r);
    render();
  }

  // ───── микрофон ─────
  // Канал микрофона: 'mic' — «для связи», если он отдельный, иначе основной (как AudioWorker.Mute).
  function micCh(ch) {
    if (ch && ch !== 'mic') return ch;
    return channel('mic:comms') ? 'mic:comms' : 'mic:console';
  }
  function bars(cls, n) { var b = h('div', cls), list = []; for (var i = 0; i < n; i++) { var x = h('i'); b.appendChild(x); list.push(x); } b._i = list; return b; }
  function lit(b, v) { var n = b._i.length, a = v < SILENT ? 0 : Math.max(1, Math.round(clamp(v) * n)); for (var i = 0; i < n; i++) b._i[i].classList.toggle('a', i < a); }

  function mountMic(el, tile, ctx) {
    var r = rec(el, tile, ctx), wide = (tile.w || 1) >= 2, mch = (tile.opt && tile.opt.ch) || 'mic', lvl = { v: 0, idle: false, listen: false };
    var led = h('span', 'led'), rb = h('span', 'rb'), ic = icon('i-mic'), lab = h('span', 'lab', t('mic')), meter, nm = null;
    var lsn = h('button', 'lsn', wide ? t('listen') : t('listenShort'));
    lsn.type = 'button';
    lsn.hidden = true;
    rb.appendChild(ic);
    el.setAttribute('role', 'button');
    el.tabIndex = 0;
    if (wide) {
      el.classList.add('mic', 'k21');
      meter = bars('hvu', 16);
      var col = h('div', 'col');
      nm = h('span', 'nm', t('mic'));
      col.appendChild(nm); col.appendChild(meter); col.appendChild(lab); col.appendChild(lsn);
      el.appendChild(led); el.appendChild(rb); el.appendChild(col);
    } else {
      el.classList.add('mic', 'ctr');
      meter = bars('vu', 10);
      el.appendChild(meter); el.appendChild(led); el.appendChild(rb); el.appendChild(lab); el.appendChild(lsn);
    }
    function render() {
      var c = channel(micCh(mch)), off = !!(c && c.muted);
      el.classList.toggle('off', off);
      rb.classList.toggle('off', off);
      setIcon(ic, off ? 'i-micoff' : 'i-mic');
      led.classList.toggle('on', !off && !!c);
      if (wide) lab.textContent = off ? t('micOff') : (usersText(c, true) || (c ? short(c.device) : ''));
      else lab.textContent = off ? t('micOff') : t('mic');
      var hint = !off && lvl.idle && !lvl.listen;
      lsn.hidden = !hint;
      lab.hidden = hint;
      lit(meter, off ? 0 : lvl.v);
    }
    el.addEventListener('click', function () {
      if (!gate(tile)) return;
      var c = channel(micCh(mch));
      mute(mch, !(c && c.muted), r);
    });
    lsn.addEventListener('click', function (e) {
      e.stopPropagation();
      if (!gate(tile)) return;
      Link.cmd('audio.listen', { on: true }).then(function () { lvl.listen = true; render(); }, function (x) { lab.hidden = false; lsn.hidden = true; lab.textContent = (x && x.message) || ''; });
    });
    r.level = function (d) { if (d && typeof d === 'object') { lvl.v = +d.v || 0; lvl.idle = !!d.idle; lvl.listen = !!d.listen; render(); } };
    r.render = render;
    r.stops.push(onAudio(render));
    applyLock(r);
    render();
  }

  // ───── вывод звука ─────
  function mountOutput(el, tile, ctx) {
    var r = rec(el, tile, ctx), wide = (tile.w || 1) >= 2, pend = null;
    var ic = null, nm = null, segs = null, sigKey = '';
    el.setAttribute('role', 'button');
    el.tabIndex = 0;
    if (wide) {
      segs = h('div', 'segs');
      el.appendChild(segs);
      el.appendChild(h('div', 'lab', t('output')));
    } else {
      el.classList.add('key');
      el.appendChild(h('span', 'led'));
      ic = icon('i-spk', 'ic');
      el.appendChild(ic);
      var bx = h('div', 'bx');
      nm = h('div', 'nm', '—');
      r.sub = h('div', 'hint', '');
      r.status = h('div', 'hint st'); r.status.hidden = true;
      bx.appendChild(nm); bx.appendChild(r.sub); bx.appendChild(r.status);
      el.appendChild(bx);
    }
    function outs() { return sortOuts(audio && audio.outputs); }
    function go(id) {
      if (!id || !gate(tile)) return;
      if (audio && id === audio.outputId) return;
      pend = id;
      el.classList.add('wait');
      flash(r, t('switching'), 'amber');
      render();
      Link.cmd('audio.output', { id: id }).then(function () {
        pend = null; el.classList.remove('wait'); flash(r, '');
        if (audio) { audio.outputId = id; tellAudio(); } else render();
      }, function (e) { pend = null; el.classList.remove('wait'); flash(r, (e && e.message) || '', 'bad', 3000); render(); });
    }
    function render() {
      var list = outs(), cur = audio ? audio.outputId : '';
      if (wide) {
        var key = list.map(function (o) { return o.id + '=' + o.name; }).join('|');
        if (key !== sigKey) {
          sigKey = key;
          segs.textContent = '';
          list.slice(0, 3).forEach(function (o) {
            var s = h('button', 'seg col');
            s.type = 'button';
            s.setAttribute('data-id', o.id);
            s.appendChild(icon(devIcon(o.name)));
            s.appendChild(h('span', '', short(o.name)));
            s.addEventListener('click', function (e) { e.stopPropagation(); go(o.id); });
            segs.appendChild(s);
          });
        }
        Array.prototype.forEach.call(segs.children, function (s) {
          var id = s.getAttribute('data-id');
          s.classList.toggle('on', id === cur);
          s.classList.toggle('pre', id === pend);
        });
        return;
      }
      var k = -1;
      for (var i = 0; i < list.length; i++) if (list[i].id === cur) k = i;
      var c = k >= 0 ? list[k] : null, nx = list.length > 1 ? list[(k + 1) % list.length] : null;
      nm.textContent = c ? short(c.name) : '—';
      setIcon(ic, devIcon(c ? c.name : ''));
      r.sub.textContent = nx ? (list.length === 2 ? t('orOther', short(nx.name).toLowerCase()) : t('next', short(nx.name))) : '';
      r.next = nx ? nx.id : null;
    }
    if (!wide) el.addEventListener('click', function () { go(r.next); });
    r.render = render;
    r.stops.push(onAudio(render));
    r.stops.push(function () { clearTimeout(r.flashT); });
    applyLock(r);
    render();
  }

  // ───── регистрация ─────
  function update(el, data, ctx) {
    var r = el._pc;
    if (!r) return;
    if (ctx.topic === 'audio') return;                  // общий кеш (Link.on ниже) уже разослал
    if (ctx.topic && ctx.topic.indexOf('level:') === 0 && r.level) r.level(data);
  }
  function unmount(el) { drop(el); }
  Tiles.register('button', { mount: mountButton, update: update, unmount: unmount });
  Tiles.register('folder', { mount: mountFolder, update: update, unmount: unmount });
  Tiles.register('vol', { mount: mountVol, update: update, unmount: unmount });
  Tiles.register('mic', { mount: mountMic, update: update, unmount: unmount });
  Tiles.register('output', { mount: mountOutput, update: update, unmount: unmount });

  // Права и звук — сами (до grid.js: state приходит сюда раньше, чем строятся плитки).
  Link.on('state', function (st) {
    rights = st && !st.guest ? (st.rights | 0) : 0;
    live.forEach(applyLock);
  });
  Link.on('patch', function (topic, data) {
    if (topic === 'rights') { rights = data | 0; live.forEach(applyLock); }
    else if (topic === 'audio' && data && typeof data === 'object') { audio = data; tellAudio(); }
  });

  Controls.needFor = needFor;
  Controls.allowed = allowed;
  Controls.isHold = isHold;               // кнопка с удержанием 1 с (сон, выключение, эфир): долгое нажатие на ней — не правка (edit.js)
  Controls.rights = function () { return rights; };
  Controls.abortDrags = function () { var l = activeEnds.slice(); l.forEach(function (f) { f(); }); return l.length; };   // страница скрылась: все перетаскивания — отпущены
  Controls.closeAsk = closeAsk;
  Controls.info = info;
  Controls.isEmpty = isEmpty;
  Controls.audio = function () { return audio; };
  Controls.t = t;
  Controls.missing = function () {
    var a = Object.keys(S.ru), b = Object.keys(S.en);
    return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
  };
  // Для экрана «Громкость»: те же ползунки, кеш и команды.
  Controls.kit = {
    h: h, icon: icon, setIcon: setIcon, appIcon: appIcon, slider: slider, channel: channel, level: level, onAudio: onAudio,
    mute: mute, bars: bars, sortOuts: sortOuts, lit: lit, devIcon: devIcon, short: short, pct: pct, gate: gate, readOnly: readOnly, flash: flash, usersText: usersText,
    soundTile: { type: 'vol' },
  };
  window.Controls = Controls;
})();
