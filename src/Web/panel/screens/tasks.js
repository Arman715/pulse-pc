/* Пульс ПК — экран «Диспетчер задач» и плитка «Диспетчер» (макет «Стойки»: экраны.html, плитки.html). ES2019, без библиотек.
 * Экран: «Процессор / Память» (порядок), итог (процессор всего, память из N), строки — программа (процессы одного имени),
 * значок из списка программ, подсказка (сколько процессов, память), число и «Закрыть»; Пульс ПК — с замком; внизу — «системные
 * процессы скрыты». Данные — тема «tasks» (раз в 2 с, ПК считает её только пока экран или плитка видны).
 * «Закрыть» — tasks.close (WM_CLOSE окнам, как крестик). Окон нет или программа не закрылась за 3 с — лист «Завершить …?»
 * (Отмена — рамкой, «Завершить» — красный справа), дальше tasks.kill {confirm:true}; проводник — второй вопрос (explorer:true).
 * Плитка 2×2 — 4 самые тяжёлые, 3×2 — 5; касание — экран.
 *
 * API — window.TasksScreen: open(), close(), isOpen(), t(key), missing(); для тестов — data() (последние данные), sheet() (текст листа).
 */
(function () {
  'use strict';
  var S = {
    ru: {
      title: 'Диспетчер задач', every: 'обновляется\nраз в 2 с', cpu: 'Процессор', mem: 'Память', cpuAll: 'процессор всего', memOf: 'память из {0}',
      close: 'Закрыть', cannot: 'закрыть нельзя', hidden: 'Системные процессы скрыты и закрываться не будут.', procs: '{0} проц.', game: 'игра',
      closing: 'закрываю…', killQ: 'Завершить {0}?', killText: 'Закроются все окна {0}. Что не сохранено, пропадёт.', noWin: 'У {0} нет окна, которое можно закрыть. Завершить?',
      stuck: '{0} не закрылась. Завершить?', kill: 'Завершить', cancel: 'Отмена', killed: 'завершена', wait: 'Жду данные с ПК…', insecure: 'Диспетчер задач — только по кабелю или в приложении с шифрованием.', gb: 'ГБ', mb: 'МБ', cpuShort: 'процессор',
    },
    en: {
      title: 'Task manager', every: 'updates\nevery 2 s', cpu: 'CPU', mem: 'Memory', cpuAll: 'CPU total', memOf: 'memory of {0}',
      close: 'Close', cannot: 'can’t be closed', hidden: 'System processes are hidden and won’t be closed.', procs: '{0} proc.', game: 'game',
      closing: 'closing…', killQ: 'End {0}?', killText: 'All {0} windows will close. Anything unsaved will be lost.', noWin: '{0} has no window to close. End it?',
      stuck: '{0} did not close. End it?', kill: 'End', cancel: 'Cancel', killed: 'ended', wait: 'Waiting for the PC…', insecure: 'The task manager works only by cable or in the app with encryption.', gb: 'GB', mb: 'MB', cpuShort: 'CPU',
    },
  };
  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k, a) { var v = S[lang()][k]; if (v === undefined) v = S.ru[k]; if (v === undefined) return k; return a === undefined ? v : v.replace('{0}', a); }

  var K = Controls.kit, h = K.h, icon = K.icon;
  var TILE = { type: 'tasks' };
  var scr = null, body = null, list = null, opened = false, pushed = false, sort = 'cpu', data = null, rows = {}, el = {}, sh = null, closingIds = {};

  function can() { return !K.readOnly() && Controls.allowed(TILE); }
  function num(v, d) { var s = (+v).toFixed(d); return lang() === 'en' ? s : s.replace('.', ','); }
  function gb(b) { var g = b / 1073741824; return g >= 1 ? num(g, g >= 10 ? 0 : 1) + ' ' + t('gb') : Math.round(b / 1048576) + ' ' + t('mb'); }
  function pct(v) { return v >= 10 ? Math.round(v) : v >= 1 ? num(v, 0) : num(v, 1); }
  function ico(r, cls) {
    if (r.lock) return icon('i-mark', cls);
    return r.icon ? K.appIcon(r.icon, cls || 'ap') : icon('i-tasks', cls);
  }

  // ───── лист «Завершить» (по макету: значок, вопрос, подробность, текст, Отмена / Завершить) ─────
  function ask(r, question, yes) {
    if (!sh) {
      var scrim = h('div', 'scrim'), s = h('div', 'sheet'), grab = h('button', 'grab');
      scrim.id = 'scrim-kill'; s.id = 'sheet-kill';
      grab.type = 'button';
      var top = h('div', 'tconf'), tx = h('div', ''), q = h('p', 'ttl'), sub = h('div', 'sub mt4'), text = h('p', 'ctext'), row = h('div', 'row2c');
      q.id = 'kill-q';
      var no = h('button', 'btn ghost'), go = h('button', 'btn red');
      no.type = go.type = 'button';
      no.id = 'kill-cancel'; go.id = 'kill-go';
      go.appendChild(icon('i-x'));
      go.appendChild(h('span', ''));
      tx.appendChild(q); tx.appendChild(sub);
      top.appendChild(h('span', 'ic0')); top.appendChild(tx);
      row.appendChild(no); row.appendChild(go);
      s.appendChild(grab); s.appendChild(top); s.appendChild(text); s.appendChild(row);
      document.body.appendChild(scrim); document.body.appendChild(s);
      sh = { scrim: scrim, el: s, top: top, q: q, sub: sub, text: text, no: no, go: go, yes: null };
      [scrim, grab, no].forEach(function (x) { x.addEventListener('click', closeAsk); });
      go.addEventListener('click', function () { var f = sh.yes; closeAsk(); if (f) f(); });
    }
    var old = sh.top.firstChild, nic = ico(r);
    if (old.stop) old.stop();
    sh.top.replaceChild(nic, old);
    sh.q.textContent = question;
    sh.sub.textContent = hint(r);
    sh.text.textContent = t('killText', r.name);
    sh.no.textContent = t('cancel');
    sh.go.lastChild.textContent = t('kill');
    sh.yes = yes;
    sh.scrim.hidden = sh.el.hidden = false;
  }
  function closeAsk() { if (sh) { sh.scrim.hidden = sh.el.hidden = true; sh.yes = null; } }

  function kill(r, explorer) {
    Link.cmd('tasks.kill', { id: r.id, confirm: true, explorer: !!explorer }).then(function (v) {
      if (v && v.confirm && v.explorer && !explorer) { ask(r, v.text || t('killQ', r.name), function () { kill(r, true); }); return; }
      flash(r.id, t('killed'));
    }, function (e) { flash(r.id, (e && e.message) || '', true); });
  }
  function closeRow(r) {
    if (r.lock) return;
    closingIds[r.id] = Date.now();
    flash(r.id, t('closing'));
    Link.cmd('tasks.close', { id: r.id }).then(function (v) {
      if (!v || !v.windows) { delete closingIds[r.id]; ask(r, t('noWin', r.name), function () { kill(r); }); return; }
      setTimeout(function () {
        if (!closingIds[r.id]) return;
        delete closingIds[r.id];
        var still = data && (data.list || []).filter(function (x) { return x.id === r.id; })[0];
        if (still && opened) ask(still, t('stuck', still.name), function () { kill(still); });
      }, 3000);
    }, function (e) { delete closingIds[r.id]; flash(r.id, (e && e.message) || '', true); });
  }

  // ───── строки ─────
  function hint(r) {
    var parts = [];
    if (r.game) parts.push(t('game'));
    if (r.n > 1) parts.push(t('procs', r.n));
    parts.push(gb(r.mem));
    return r.lock ? t('cannot') : parts.join(', ');
  }
  function flash(id, text, bad) {
    var x = rows[id];
    if (!x) return;
    clearTimeout(x.ft);
    x.flash = text;
    x.hint.textContent = text || hint(x.r);
    x.hint.classList.toggle('bad', !!bad);
    if (text) x.ft = setTimeout(function () { x.flash = ''; x.hint.classList.remove('bad'); x.hint.textContent = hint(x.r); }, 4000);
  }
  function makeRow(r) {
    var e = h('div', 'trow' + (r.lock ? ' lock' : ''));
    e.setAttribute('data-id', r.id);
    var ic = ico(r), tx = h('div', 'tx'), nm = h('div', 'nm', r.name), hn = h('div', 'hint'), v = h('span', 'v');
    tx.appendChild(nm); tx.appendChild(hn);
    e.appendChild(ic); e.appendChild(tx); e.appendChild(v);
    var btn;
    if (r.lock) { btn = h('span', 'lockbadge'); btn.appendChild(icon('i-lock')); }
    else {
      btn = h('button', 'pill', t('close'));
      btn.type = 'button';
      btn.addEventListener('click', function () { if (K.gate(TILE)) closeRow(x.r); });
    }
    e.appendChild(btn);
    var x = { el: e, r: r, nm: nm, hint: hn, v: v, ic: ic, flash: '' };
    return x;
  }
  function render() {
    if (!scr || !opened) return;
    el.cpuT.textContent = t('cpu'); el.memT.textContent = t('mem');
    el.cpuT.classList.toggle('on', sort === 'cpu'); el.memT.classList.toggle('on', sort === 'mem');
    // Опасное право: по Wi-Fi без шифрования ПК тему не даёт — сказать почему, а не ждать.
    var secure = !!(Link.state && Link.state.secure);
    el.wait.textContent = secure ? t('wait') : t('insecure');
    el.wait.classList.toggle('bad', !secure);
    if (!data || !secure) { el.wait.hidden = false; if (!secure) { list.textContent = ''; rows = {}; } return; }
    el.wait.hidden = true;
    el.cpuN.firstChild.textContent = pct(data.cpu || 0);
    var used = (data.used || 0) / 1073741824, total = (data.total || 0) / 1073741824;
    el.memN.firstChild.textContent = num(used, 1);
    el.memS.textContent = t('memOf', Math.round(total));
    var l = (data.list || []).slice();
    l.sort(function (a, b) { return sort === 'cpu' ? (b.cpu - a.cpu) || (b.mem - a.mem) : (b.mem - a.mem) || (b.cpu - a.cpu); });
    // Пульс ПК — внизу списка, с замком (по макету).
    l.sort(function (a, b) { return (a.lock ? 1 : 0) - (b.lock ? 1 : 0); });
    var keep = {};
    l.forEach(function (r) {
      var x = rows[r.id] || makeRow(r);
      x.r = r;
      keep[r.id] = x;
      x.nm.textContent = r.name;
      if (!x.flash) x.hint.textContent = hint(r);
      x.v.textContent = '';
      if (sort === 'cpu') { x.v.appendChild(document.createTextNode(String(pct(r.cpu)))); x.v.appendChild(h('small', '', '%')); }
      else { var g = r.mem / 1073741824; x.v.appendChild(document.createTextNode(g >= 1 ? num(g, 1) : String(Math.round(r.mem / 1048576)))); x.v.appendChild(h('small', '', g >= 1 ? t('gb') : t('mb'))); }
      list.appendChild(x.el);
    });
    Object.keys(rows).forEach(function (id) { if (!keep[id]) { if (rows[id].ic.stop) rows[id].ic.stop(); rows[id].el.remove(); } });
    rows = keep;
    list.appendChild(el.note);
  }

  function build() {
    scr = h('section', 'vscr tasks');
    scr.id = 'scr-tasks';
    scr.hidden = true;
    var hdr = h('div', 'hdr'), back = h('button', 'back');
    back.type = 'button';
    back.id = 'tasks-back';
    back.appendChild(icon('i-back'));
    el.h2 = h('h2', '', t('title'));
    el.every = h('span', 'r', t('every'));
    hdr.appendChild(back); hdr.appendChild(el.h2); hdr.appendChild(el.every);
    body = h('div', 'body');
    var tabs = h('div', 'ttabs');
    el.cpuT = h('button', 'on', t('cpu')); el.memT = h('button', '', t('mem'));
    el.cpuT.type = el.memT.type = 'button';
    el.cpuT.id = 'tasks-cpu'; el.memT.id = 'tasks-mem';
    el.cpuT.addEventListener('click', function () { sort = 'cpu'; render(); });
    el.memT.addEventListener('click', function () { sort = 'mem'; render(); });
    tabs.appendChild(el.cpuT); tabs.appendChild(el.memT);
    var sum = h('div', 'tsum'), a = h('div', ''), b = h('div', 'r');
    el.cpuN = h('div', 'n'); el.cpuN.appendChild(document.createTextNode('—')); el.cpuN.appendChild(h('small', '', '%'));
    el.cpuS = h('div', 's', t('cpuAll'));
    el.memN = h('div', 'n'); el.memN.appendChild(document.createTextNode('—')); el.memN.appendChild(h('small', '', t('gb')));
    el.memS = h('div', 's', '');
    a.appendChild(el.cpuN); a.appendChild(el.cpuS); b.appendChild(el.memN); b.appendChild(el.memS);
    sum.appendChild(a); sum.appendChild(b);
    list = h('div', 'flist tlist');
    el.wait = h('p', 'fempty', t('wait'));
    el.note = h('div', 's dim tnote', t('hidden'));
    body.appendChild(tabs); body.appendChild(sum); body.appendChild(el.wait); body.appendChild(list);
    scr.appendChild(hdr); scr.appendChild(body);
    document.body.appendChild(scr);
    back.addEventListener('click', function () { close(); });
    window.addEventListener('popstate', function () { if (opened) { pushed = false; close(true); } });
  }

  function open() {
    if (!can()) { K.gate(TILE); return; }
    if (!scr) build();
    el.h2.textContent = t('title'); el.every.textContent = t('every'); el.cpuS.textContent = t('cpuAll'); el.note.textContent = t('hidden'); el.wait.textContent = t('wait');
    if (opened) return;
    opened = true;
    scr.hidden = false;
    document.body.classList.add('tasks-open');
    if (window.Grid && Grid.screen) Grid.screen(['tasks']);
    render();
    try { history.pushState({ pulseTasks: 1 }, ''); pushed = true; } catch (e) { pushed = false; }
  }
  function close(fromHistory) {
    if (!opened) return;
    opened = false;
    closeAsk();
    scr.hidden = true;
    document.body.classList.remove('tasks-open');
    if (window.Grid && Grid.screen) Grid.screen(null);
    if (!fromHistory && pushed) { pushed = false; try { history.back(); } catch (e) { /* без истории */ } }
  }

  Link.on('patch', function (topic, d) {
    if (topic === 'tasks' && d && typeof d === 'object') { data = d; render(); tiles(); }
    if (topic === 'rights' && opened && !can()) close();
  });
  Link.on('state', function (st) { if (opened && (st.guest || !can())) close(); });
  document.addEventListener('visibilitychange', function () { if (document.visibilityState === 'hidden') close(); });

  // ───── плитка ─────
  var mountedTiles = [];
  function tiles() {
    mountedTiles.forEach(function (m) {
      var l = ((data && data.list) || []).filter(function (r) { return !r.lock; }).slice(0, m.n);
      var key = l.map(function (r) { return r.id + ':' + pct(r.cpu); }).join('|');
      if (key === m.key) return;
      m.key = key;
      m.lst.textContent = '';
      l.forEach(function (r) {
        var li = h('div', 'li'), ic = ico(r);
        li.appendChild(ic); li.appendChild(h('span', 'nm', r.name)); li.appendChild(h('span', 'v', pct(r.cpu) + ' %'));
        m.lst.appendChild(li);
      });
    });
  }
  Tiles.register('tasks', {
    topics: function () { return ['tasks']; },
    mount: function (tileEl, tile) {
      tileEl.setAttribute('role', 'button');
      tileEl.classList.add('entry', 'tasks-t');
      var head = h('div', 'row j');
      head.appendChild(h('span', 'lab', Tiles.label(tile)));
      head.appendChild(h('span', 'lab dim', t('cpuShort')));
      var lst = h('div', 'lst');
      tileEl.appendChild(head); tileEl.appendChild(lst);
      var m = { el: tileEl, lst: lst, n: (tile.w || 2) >= 3 ? 5 : 4, key: '' };
      mountedTiles.push(m);
      tileEl.addEventListener('click', function () { if (K.gate(tile)) open(); });
      tileEl.classList.toggle('nr', !Controls.allowed(tile));
      tiles();
    },
    update: function () { },
    unmount: function (tileEl) { mountedTiles = mountedTiles.filter(function (x) { return x.el !== tileEl; }); },
  });
  Link.on('patch', function (topic) { if (topic === 'rights') Array.prototype.forEach.call(document.querySelectorAll('.m[data-type="tasks"]'), function (x) { x.classList.toggle('nr', !Controls.allowed(TILE)); }); });

  window.TasksScreen = {
    open: open, close: function () { close(false); }, isOpen: function () { return opened; }, t: t,
    data: function () { return data; },
    sheet: function () { return sh && !sh.el.hidden ? sh.q.textContent : null; },
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (x) { return b.indexOf(x) < 0; }).concat(b.filter(function (x) { return a.indexOf(x) < 0; }));
    },
  };
})();
