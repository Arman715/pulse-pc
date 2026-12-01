/* Пульс ПК — плитки OBS (макет «Стойки»: плитки.html, раздел OBS; страницы.html, «Стрим»). ES2019, без библиотек.
 *
 * Темы (ПК готовит их и держит соединение с OBS, только пока плитки видны): 'obs' — подключение, эфир, запись, сцены;
 * 'obs:stats' — время эфира и записи, битрейт, потери (раз в 2 с, пока что-то идёт); 'obs:audio' — входы со звуком;
 * 'obs:meters' — уровни входов; 'obs:shot' — картинка текущей сцены (≤1 к/с, только у сцен 2×2).
 * Эфир (obs.live): тёмный кирпич, пока не идёт; яркий кирпич и огонёк — идёт, таймер тикает на телефоне от последнего
 *   значения ПК. Начать и остановить — только удержанием 1 с (ободок), отпущено раньше — ничего не уходит: obs.stream {on}.
 *   2×1 — ещё битрейт и потери кадров.
 * Запись (obs.rec): касание — obs.record {on}; идёт — таймер.
 * Сцены (obs.scenes): 3×1 — в ряд до 4, 2×2 — сеткой до 6; залитая — в эфире, в рамке — следующая (студийный режим):
 *   касание — obs.scene {name} (в студийном режиме первое касание делает сцену следующей, второе — отправляет в эфир).
 * Звук OBS (obs.audio): 3×2 — до 4 входов, 2×2 — 3; ползунок — канал obs:<ключ> (как громкость: set не чаще 50 мс,
 *   последнее — всегда), «без звука» — obs.mute {k, on}; под ползунком — уровень входа.
 * OBS не настроен или не отвечает — плитки приглушены, вместо подписи — причина. Права: PanelRight.Obs (Controls.allowed).
 *
 * API — window.ObsTiles: t(key), missing(), state() — последнее 'obs' (для тестов), clock(ms) — «1:24:37».
 */
(function () {
  'use strict';
  var S = {
    ru: {
      start: 'Начать эфир', live: 'В эфире', hold: 'держать 1 с', holding: 'держите…',
      rec: 'Запись', recOff: 'выключена', recPaused: 'пауза', scenes: 'Сцены OBS', next: 'рамка: следующая', audio: 'Звук в OBS',
      kbps: '{0} кбит/с', drop: 'потерь {0}', noObs: 'OBS не настроен', offline: 'OBS не отвечает', waiting: 'ждём OBS…',
      noScenes: 'нет сцен', noInputs: 'в OBS нет звука', mute: 'Без звука', obs: 'OBS', done: 'готово',
    },
    en: {
      start: 'Go live', live: 'Live', hold: 'hold 1 s', holding: 'keep holding…',
      rec: 'Recording', recOff: 'off', recPaused: 'paused', scenes: 'OBS scenes', next: 'frame: next', audio: 'OBS audio',
      kbps: '{0} kbps', drop: '{0} dropped', noObs: 'OBS not set up', offline: 'OBS not responding', waiting: 'OBS: waiting…',
      noScenes: 'no scenes', noInputs: 'no audio in OBS', mute: 'Mute', obs: 'OBS', done: 'done',
    },
  };
  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k, a) { var v = S[lang()][k]; if (v === undefined) v = S.ru[k]; if (v === undefined) return k; return a === undefined ? v : v.replace('{0}', a); }

  var K = Controls.kit, h = K.h, icon = K.icon;
  var NS = 'http://www.w3.org/2000/svg', HOLD_MS = 1000, OWN_MS = 400;
  var st = null, stats = null, audio = null, meters = {}, shot = null, base = { live: null, rec: null };
  var live = [];                 // смонтированные плитки: { el, tile, kind, render() }
  var ticker = 0;

  function num(n) { n = Math.round(+n || 0); return lang() === 'en' ? n.toLocaleString('en-US') : String(n).replace(/\B(?=(\d{3})+(?!\d))/g, ' '); }
  function clock(ms) {
    var s = Math.max(0, Math.floor((+ms || 0) / 1000)), hh = Math.floor(s / 3600), mm = Math.floor(s / 60) % 60, ss = s % 60;
    return hh + ':' + (mm < 10 ? '0' : '') + mm + ':' + (ss < 10 ? '0' : '') + ss;
  }
  // Время эфира и записи тикает на телефоне: от последнего значения ПК и момента, когда оно пришло.
  function since(b) { return b ? b.ms + (b.run ? Date.now() - b.at : 0) : 0; }
  function setBase(kind, on, ms, paused) { base[kind] = on ? { ms: +ms || 0, at: Date.now(), run: !paused } : null; }
  function ready() { return !!(st && st.on); }
  function problem() { return !st ? t('waiting') : !st.conf ? t('noObs') : !st.on ? t('offline') : ''; }
  function can(tile) { return !K.readOnly() && Controls.allowed(tile); }
  function buzz() { try { if (navigator.vibrate) navigator.vibrate(12); } catch (e) { /* нет вибрации */ } }

  function renderAll(kind) { live.forEach(function (m) { if (!kind || m.kind === kind) { try { m.render(); } catch (e) { setTimeout(function () { throw e; }); } } }); syncTicker(); }
  function syncTicker() {
    var need = live.some(function (m) { return (m.kind === 'live' && base.live) || (m.kind === 'rec' && base.rec && base.rec.run); });
    if (need && !ticker) ticker = setInterval(function () { live.forEach(function (m) { if (m.tick) m.tick(); }); }, 1000);
    else if (!need && ticker) { clearInterval(ticker); ticker = 0; }
  }

  function add(m) { live.push(m); m.el._obs = m; m.render(); syncTicker(); }
  function drop(el) {
    var m = el._obs;
    if (!m) return;
    (m.stops || []).forEach(function (f) { try { f(); } catch (e) { /* уже снято */ } });
    live = live.filter(function (x) { return x !== m; });
    el._obs = null;
    syncTicker();
  }
  function lockBadge(m) {
    var ok = Controls.allowed(m.tile);
    m.el.classList.toggle('nr', !ok);
    if (!ok && !m.lock) { m.lock = h('span', 'lockbadge'); m.lock.appendChild(icon('i-lock')); m.el.appendChild(m.lock); }
    if (m.lock) m.lock.hidden = ok;
  }
  function flash(m, text, cls, ms) {
    clearTimeout(m.flashT);
    m.note = text ? { text: text, cls: cls || '' } : null;
    m.render();
    if (text && ms) m.flashT = setTimeout(function () { m.note = null; m.render(); }, ms);
  }
  function cmd(m, op, args, ok) {
    m.busy = true;
    m.el.classList.add('wait');
    return Link.cmd(op, args).then(function (v) {
      m.busy = false; m.el.classList.remove('wait');
      flash(m, ok || (v && v.text) || t('done'), '', 1800);
      return v;
    }, function (e) {
      m.busy = false; m.el.classList.remove('wait');
      flash(m, (e && e.message) || '', 'bad', 4000);
    });
  }

  // ───── удержание 1 с с ободком (как у кнопки сна и выключения) ─────
  function holdable(m, fire) {
    var el = m.el, hold = null;
    function start(e) {
      if (e.button > 0 || hold || m.busy) return;
      if (!can(m.tile)) { if (K.readOnly()) K.gate(m.tile, false); return; }
      if (!ready()) return;
      var w = el.clientWidth, hh = el.clientHeight, svg = document.createElementNS(NS, 'svg'), rect = document.createElementNS(NS, 'rect');
      svg.setAttribute('class', 'hring'); svg.setAttribute('aria-hidden', 'true');
      rect.setAttribute('x', '1.5'); rect.setAttribute('y', '1.5');
      rect.setAttribute('width', String(Math.max(1, w - 3))); rect.setAttribute('height', String(Math.max(1, hh - 3)));
      rect.setAttribute('rx', '9'); rect.setAttribute('pathLength', '100');
      svg.appendChild(rect); el.appendChild(svg);
      svg.getBoundingClientRect();
      el.classList.add('holding', 'pressed');
      hold = { id: e.pointerId, x: e.clientX, y: e.clientY, touch: e.pointerType === 'touch', svg: svg, timer: setTimeout(done, HOLD_MS) };
      flash(m, t('holding'), 'bone');
      window.addEventListener('pointermove', move); window.addEventListener('pointerup', up); window.addEventListener('pointercancel', up);
      document.addEventListener('visibilitychange', hidden); window.addEventListener('pagehide', cancel); el.addEventListener('pointerleave', leave);
    }
    function move(e) { if (hold && e.pointerId === hold.id && Math.abs(e.clientX - hold.x) + Math.abs(e.clientY - hold.y) > 10) cancel(); }
    function up(e) { if (hold && e.pointerId === hold.id) cancel(); }
    function leave(e) { if (hold && e.pointerId === hold.id && !hold.touch) cancel(); }
    function hidden() { if (document.visibilityState !== 'visible') cancel(); }
    function cancel() {
      if (!hold) return;
      clearTimeout(hold.timer);
      if (hold.svg.parentNode) hold.svg.parentNode.removeChild(hold.svg);
      hold = null;
      el.classList.remove('holding', 'pressed');
      window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', up); window.removeEventListener('pointercancel', up);
      document.removeEventListener('visibilitychange', hidden); window.removeEventListener('pagehide', cancel); el.removeEventListener('pointerleave', leave);
      if (!m.busy) flash(m, '');
    }
    function done() { hold.timer = 0; cancel(); if (document.visibilityState === 'visible' && can(m.tile) && ready()) { buzz(); fire(); } }
    el.addEventListener('pointerdown', start);
    m.stops.push(cancel);
  }

  // ───── эфир и запись ─────
  function mountOut(el, tile, kind) {
    var wide = tile.w >= 2 && kind === 'live';
    var m = { el: el, tile: tile, kind: kind, stops: [], note: null };
    el.setAttribute('role', 'button');
    el.tabIndex = 0;
    var led = h('span', 'led'), rb = h('span', 'rb' + (wide ? '' : ' sm')), ic = icon(kind === 'live' ? 'i-live' : 'i-rec');
    rb.appendChild(ic);
    el.appendChild(led);
    el.appendChild(rb);
    var col, timer, sub, lab, hint;
    if (wide) {
      el.classList.add('obs-w');
      col = h('div', 'obs-col');
      var win = h('div', 'win obs-win');
      timer = h('div', 'n obs-t2');
      sub = h('div', 's');
      win.appendChild(timer); win.appendChild(sub);
      lab = h('div', 'lab');
      hint = h('div', 'hint');
      col.appendChild(win); col.appendChild(lab); col.appendChild(hint);
      el.appendChild(col);
    } else {
      el.classList.add('ctr', 'obs-1');
      timer = h('span', 'n obs-t1');
      lab = h('span', 'lab');
      hint = h('span', 'hint');
      el.appendChild(timer); el.appendChild(lab); el.appendChild(hint);
    }
    function on() { return !!(st && st.on && (kind === 'live' ? st.live : st.rec)); }
    m.tick = function () { if (on()) timer.textContent = clock(since(base[kind])); };
    m.render = function () {
      var o = on(), p = problem();
      el.classList.toggle('live', o); el.classList.toggle('obs', !o);
      el.classList.toggle('nobs', !!p);
      led.className = 'led' + (o ? ' on' : '');
      rb.className = 'rb' + (wide ? '' : ' sm') + (o ? ' hot' : ' off');
      timer.hidden = !o;
      if (o) m.tick();
      if (kind === 'live') {
        lab.textContent = o ? t('live') : t('start');
        if (wide) {
          var s = stats && stats.live ? stats : null;
          sub.textContent = s && s.kbps > 0 ? t('kbps', num(s.kbps)) : '';
          lab.textContent = o ? t('live') + (s ? ', ' + t('drop', num(s.drop)) : '') : t('start');
          col.querySelector('.obs-win').hidden = !o;
        }
        hint.textContent = m.note ? m.note.text : p || (o ? '' : t('hold'));
      } else {
        lab.textContent = t('rec');
        hint.textContent = m.note ? m.note.text : p || (o ? (st.recPaused ? t('recPaused') : '') : t('recOff'));
      }
      hint.className = 'hint' + (m.note && m.note.cls ? ' ' + m.note.cls : '');
      hint.hidden = !hint.textContent;
      lockBadge(m);
    };
    if (kind === 'live') holdable(m, function () { cmd(m, 'obs.stream', { on: !on() }); });
    else el.addEventListener('click', function () {
      if (!K.gate(tile) || !ready() || m.busy) return;
      buzz();
      cmd(m, 'obs.record', { on: !on() });
    });
    add(m);
  }

  // ───── сцены ─────
  function mountScenes(el, tile) {
    var grid = tile.w === 2 && tile.h === 2;
    var m = { el: el, tile: tile, kind: 'scenes', stops: [], note: null, key: '' };
    var bg = null;
    if (grid) { bg = document.createElement('img'); bg.className = 'shotbg'; bg.alt = ''; bg.hidden = true; el.appendChild(bg); }
    var segs = h('div', 'segs' + (grid ? ' g2' : '')), row = h('div', 'row j'), lab = h('span', 'lab', Tiles.label(tile)), nx = h('span', 'lab amber', t('next'));
    segs.setAttribute('role', 'group');
    row.appendChild(lab); row.appendChild(nx);
    el.appendChild(segs); el.appendChild(row);
    function list() {
      var all = (st && st.scenes) || [], max = grid ? 6 : 4;
      if (all.length <= max) return all.slice();
      var l = all.slice(0, max);
      if (st.scene && l.indexOf(st.scene) < 0) l[max - 1] = st.scene;
      return l;
    }
    m.render = function () {
      var p = problem(), l = ready() ? list() : [];
      el.classList.toggle('nobs', !!p);
      var key = l.join('\n');
      if (key !== m.key) {
        m.key = key;
        segs.textContent = '';
        l.forEach(function (name) {
          var b = h('button', 'seg');
          b.type = 'button';
          b.appendChild(h('span', '', name));
          b.setAttribute('data-scene', name);
          b.addEventListener('click', function (e) {
            e.stopPropagation();
            if (!K.gate(tile) || !ready() || m.busy) return;
            if (!st.studio && st.scene === name) return;
            buzz();
            cmd(m, 'obs.scene', { name: name }, '');
          });
          segs.appendChild(b);
        });
        if (!l.length) segs.appendChild(h('div', 'seg', p || t('noScenes')));
      }
      Array.prototype.forEach.call(segs.querySelectorAll('button.seg'), function (b) {
        var n = b.getAttribute('data-scene');
        b.className = 'seg' + (st && n === st.scene ? ' on' : st && st.studio && n === st.pre ? ' pre' : '');
        b.setAttribute('aria-pressed', st && n === st.scene ? 'true' : 'false');
      });
      nx.hidden = !(st && st.studio);
      lab.textContent = m.note && m.note.cls === 'bad' ? m.note.text : Tiles.label(tile);
      lab.className = 'lab' + (m.note && m.note.cls === 'bad' ? ' bad' : '');
      if (bg) {
        var ok = !!(shot && shot.img && ready());
        if (ok && bg.getAttribute('src') !== shot.img) bg.src = shot.img;
        bg.hidden = !ok;
      }
      lockBadge(m);
    };
    add(m);
  }

  // ───── звук источников ─────
  function mountAudio(el, tile) {
    var n = tile.w >= 3 ? 4 : 3;
    var m = { el: el, tile: tile, kind: 'audio', stops: [], note: null, key: '', rows: {} };
    var lst = h('div', 'lst obs-a' + (tile.w >= 3 ? '' : ' nar')), lab = h('div', 'lab', t('audio'));
    el.appendChild(lst); el.appendChild(lab);
    el.setAttribute('data-noswipe', '');
    function build(items) {
      m.rows = {};
      lst.textContent = '';
      items.forEach(function (it) {
        var li = h('div', 'li'), nm = h('span', 'nm', it.name), fd = h('div', 'fd sm'), slot = h('div', 'slot'), b = h('b'), cap = h('i', 'cap');
        var mt = h('button', 'mute'), lv = h('i', 'lvl');
        mt.type = 'button';
        mt.setAttribute('aria-label', t('mute') + ': ' + it.name);
        mt.appendChild(icon('i-spk'));
        slot.appendChild(b); fd.appendChild(slot); fd.appendChild(cap); fd.appendChild(lv);
        li.appendChild(nm); li.appendChild(fd); li.appendChild(mt);
        lst.appendChild(li);
        var row = { k: it.k, li: li, b: b, cap: cap, mt: mt, lv: lv, v: it.v, mute: it.mute, until: 0 };
        row.show = function (v) { b.style.width = Math.round(v * 100) + '%'; cap.style.left = Math.round(v * 100) + '%'; };
        row.sl = K.slider({
          surface: fd, track: fd, axis: 'x',
          range: function () { return fd.clientWidth; },
          ch: function () { return ready() ? 'obs:' + row.k : null; },
          get: function () { return row.v; },
          show: function (v) { row.v = v; row.until = Date.now() + OWN_MS; row.show(v); },
          can: function () { return can(tile) && ready(); },
        });
        m.stops.push(row.sl.stop);
        mt.addEventListener('click', function (e) {
          e.stopPropagation();
          if (!K.gate(tile) || !ready()) return;
          var on = !row.mute;
          row.mute = on; paint(row);
          Link.cmd('obs.mute', { k: row.k, on: on }).then(null, function (x) { row.mute = !on; paint(row); flash(m, (x && x.message) || '', 'bad', 3000); });
        });
        m.rows[it.k] = row;
      });
      if (!items.length) lst.appendChild(h('div', 'li dim', problem() || t('noInputs')));
    }
    function paint(row) {
      row.li.classList.toggle('muted', !!row.mute);
      row.mt.classList.toggle('on', !!row.mute);
      K.setIcon(row.mt.firstChild, row.mute ? 'i-mute' : 'i-spk');
    }
    m.render = function () {
      var items = ready() && audio && audio.list ? audio.list.slice(0, n) : [];
      el.classList.toggle('nobs', !!problem());
      var key = items.map(function (x) { return x.k + '\u0001' + x.name; }).join('\n') + '|' + (items.length ? '' : problem());
      if (key !== m.key) { m.key = key; m.stops.forEach(function (f) { try { f(); } catch (e) { /* снято */ } }); m.stops = []; build(items); }
      items.forEach(function (it) {
        var row = m.rows[it.k];
        if (!row) return;
        if (!row.sl.busy() && Date.now() > row.until) { row.v = +it.v || 0; row.show(row.v); }
        row.mute = !!it.mute; paint(row);
      });
      lab.textContent = m.note && m.note.cls === 'bad' ? m.note.text : t('audio');
      m.meters();
      lockBadge(m);
    };
    m.meters = function () {
      Object.keys(m.rows).forEach(function (k) {
        var row = m.rows[k], v = row.mute ? 0 : +meters[k] || 0;
        row.lv.style.width = Math.round(Math.max(0, Math.min(1, v)) * 100) + '%';
      });
    };
    add(m);
  }

  function unmount(el) { drop(el); }

  // Плитка 1×1 и 2×1 эфира — группа «live», пока идёт (цвет меняет update), иначе «obs».
  function reg(type, mount, topics) {
    Tiles.register(type, {
      group: function () { return 'obs'; },
      topics: topics,
      mount: mount,
      update: function () { },
      unmount: unmount,
    });
  }
  reg('obs.live', function (el, tile) { mountOut(el, tile, 'live'); }, function () { return ['obs', 'obs:stats']; });
  reg('obs.rec', function (el, tile) { mountOut(el, tile, 'rec'); }, function () { return ['obs', 'obs:stats']; });
  reg('obs.scenes', mountScenes, function (tile) { return tile && tile.w === 2 && tile.h === 2 ? ['obs', 'obs:shot'] : ['obs']; });
  reg('obs.audio', mountAudio, function () { return ['obs', 'obs:audio', 'obs:meters']; });

  // Данные тем — здесь (общий кеш для всех плиток OBS), а не в update каждой плитки.
  Link.on('state', function () { renderAll(); });
  Link.on('patch', function (topic, data) {
    if (topic === 'rights') { renderAll(); return; }
    if (topic === 'obs' && data && typeof data === 'object') {
      st = data;
      setBase('live', st.on && st.live, st.liveMs, false);
      setBase('rec', st.on && st.rec, st.recMs, st.recPaused);
      renderAll();
    } else if (topic === 'obs:stats' && data && typeof data === 'object') {
      stats = data;
      if (st && st.on) { setBase('live', data.live, data.liveMs, false); setBase('rec', data.rec, data.recMs, data.recPaused); }
      renderAll('live'); renderAll('rec');
    } else if (topic === 'obs:audio' && data && typeof data === 'object') { audio = data; renderAll('audio'); }
    else if (topic === 'obs:meters' && data && typeof data === 'object') { meters = data; live.forEach(function (m) { if (m.meters) m.meters(); }); }
    else if (topic === 'obs:shot' && data && typeof data === 'object') { shot = data; renderAll('scenes'); }
  });

  window.ObsTiles = {
    t: t, clock: clock, state: function () { return st; },
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
    },
  };
})();
