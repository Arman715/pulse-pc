// Тест скорости страницы панели (доводка). Гоняется в браузере против --panel-probe-server; итог — «OK n» / «FAIL k из n».
// Числа (window.TEST.perf): время обработчика pointermove (мс), сколько записей в DOM делает одно движение пальца (до кадра)
// и один кадр, время перестройки сетки и обработки patch pc (с пересчётом раскладки), долгие задачи во время переноса.
(function () {
  'use strict';
  var KEY = 'pulsepc.token', PAGE_KEY = 'pulsepc.page';
  var base = location.pathname.replace(/p\/test\/[^/]*$/, '');
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var T = window.TEST = { results: [], done: false, log: [], perf: {} };
  var frame = null, w = null, sent = [], sock = null;

  function log(s) { T.log.push(s); out.textContent += s + '\n'; }
  function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
  async function until(fn, ms, what) {
    var t0 = Date.now();
    while (Date.now() - t0 < ms) {
      try { var v = fn(); if (v) return v; } catch (e) { /* ещё не готово */ }
      await sleep(20);
    }
    throw new Error('не дождался за ' + ms + ' мс: ' + what);
  }
  function check(what, ok, detail) { if (!ok) throw new Error(what + (detail !== undefined ? ' — ' + detail : '')); }
  function ctl(a) { return fetch(base + 'p/test/do/' + a, { cache: 'no-store' }).then(function (r) { if (!r.ok) throw new Error('do/' + a + ' → ' + r.status); return r.json(); }); }
  function $(sel, root) { return (root || w.document).querySelector(sel); }
  function $$(sel, root) { return Array.prototype.slice.call((root || w.document).querySelectorAll(sel)); }
  function size(wd, ht) { frame.style.width = wd + 'px'; frame.style.height = ht + 'px'; }
  function hook() {
    var proto = w.WebSocket.prototype, send = proto.send;
    proto.send = function (s) { sock = this; try { sent.push(JSON.parse(s)); } catch (e) { } return send.apply(this, arguments); };
  }
  function load() {
    return new Promise(function (res) {
      if (frame) frame.remove();
      frame = document.createElement('iframe');
      frame.className = 'phone';
      frame.onload = function () { w = frame.contentWindow; sent = []; hook(); res(w); };
      frame.src = base;
      box.appendChild(frame);
      size(390, 844);
    });
  }
  function cmds(op) { return sent.filter(function (m) { return m.t === 'cmd' && (!op || m.op === op); }); }
  function pe(el, type, x, y) {
    el.dispatchEvent(new w.PointerEvent(type, { pointerId: 9, pointerType: 'touch', isPrimary: true, bubbles: true, cancelable: true,
      clientX: x, clientY: y, button: 0, buttons: type === 'pointerup' || type === 'pointercancel' ? 0 : 1 }));
  }
  function mid(el) { var r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }
  function nextFrame() { return new Promise(function (r) { w.requestAnimationFrame(function () { r(); }); }); }
  function med(a) { var b = a.slice().sort(function (x, y) { return x - y; }); return b.length ? b[Math.floor(b.length / 2)] : 0; }
  function r2(v) { return Math.round(v * 100) / 100; }
  var paired = function () { return w.Link && w.Link.state && w.Link.state.guest === false && w.Link.status === 'online'; };
  var built = function () { return paired() && w.Grid && w.Grid.layout && $$('.pg').length === w.Grid.layout.pages.length; };
  async function open(page) {
    w.Grid.go(page);
    await until(function () { return w.Grid.page() === page; }, 3000, 'страница ' + page);
    await sleep(350);
  }
  // Записи в DOM (атрибуты, в том числе style и class) за время fn — синхронно, до кадра.
  function writes(fn) {
    var mo = new w.MutationObserver(function () { }), n;
    mo.observe(w.document.body, { attributes: true, subtree: true, childList: true, characterData: true });
    fn();
    n = mo.takeRecords().length;
    mo.disconnect();
    return n;
  }
  async function writesFrame() {
    var n = 0, mo = new w.MutationObserver(function (l) { n += l.length; });
    mo.observe(w.document.body, { attributes: true, subtree: true, attributeFilter: ['style', 'class'] });
    await nextFrame();
    n += mo.takeRecords().length;
    mo.disconnect();
    return n;
  }
  function longTasks() {
    var list = [], po = null;
    try {
      po = new w.PerformanceObserver(function (l) { l.getEntries().forEach(function (e) { list.push(Math.round(e.duration)); }); });
      po.observe({ entryTypes: ['longtask'] });
    } catch (e) { po = null; }
    return { list: list, stop: function () { if (po) { po.takeRecords().forEach(function (e) { list.push(Math.round(e.duration)); }); po.disconnect(); } return list; } };
  }

  var tests = [];
  function test(name, fn) { tests.push({ name: name, fn: fn }); }

  test('вход «Пробы» с правом «Кнопки»', async function () {
    var d = await ctl('demo');
    check('do/demo', d.ok, JSON.stringify(d.errors));
    await ctl('rights-3');
    localStorage.setItem(KEY, (await ctl('token')).token);
    localStorage.setItem(PAGE_KEY, 'demo');
    await load();
    await until(built, 6000, 'сетка построена');
    await open('demo');
  });

  test('свайп страниц: обработчик движения ничего не пишет в DOM, кадр — только сдвиг страниц', async function () {
    var rack = $('#rack'), c = mid(rack), times = [], sync = 0;
    pe($('.pg.on .m'), 'pointerdown', c.x, c.y);
    for (var i = 1; i <= 40; i++) {
      var t0 = w.performance.now();
      sync += writes(function () { pe(w, 'pointermove', c.x - i * 4, c.y + 1); });
      times.push(w.performance.now() - t0);
      if (i === 20) T.perf.swipeFrameWrites = await writesFrame();
    }
    pe(w, 'pointercancel', c.x - 160, c.y + 1);
    T.perf.swipeMoveMs = r2(med(times));
    T.perf.swipeMoveMaxMs = r2(Math.max.apply(null, times));
    T.perf.swipeWritesPerMove = r2(sync / 40);
    await sleep(400);
    check('страница та же (отменено)', w.Grid.page() === 'demo', w.Grid.page());
    check('движение пальца не пишет в DOM (пишет кадр)', sync / 40 <= 0.1, sync + ' записей на 40 движений');
    check('кадр двигает не больше трёх страниц', T.perf.swipeFrameWrites <= 3, T.perf.swipeFrameWrites);
  });

  test('перестройка сетки и patch pc: время с пересчётом раскладки', async function () {
    var tt = [];
    for (var i = 0; i < 5; i++) {
      var l = JSON.parse(JSON.stringify(w.Grid.layout));
      l.perf = i;
      var t0 = w.performance.now();
      w.Grid.apply(l);
      w.document.body.offsetHeight;
      tt.push(w.performance.now() - t0);
      await sleep(50);
    }
    T.perf.rebuildMs = r2(med(tt));
    await open('game');
    await until(function () { return sock; }, 2000, 'сокет');
    var pt = [];
    for (var k = 0; k < 30; k++) {
      var data = { rec: true, game: 'Deadlock', sec: 100 + k, fps: 140 + k % 9, low: 90, cpu: 40 + k % 7, cpuT: 70, gpu: 80 + k % 5, gpuT: 66, vram: 5.4, ramF: 3.1, ramT: 15.8, ping: 14 + k % 3 };
      var t1 = w.performance.now();
      sock.onmessage({ data: JSON.stringify({ t: 'patch', topic: 'pc', data: data }) });
      w.document.body.offsetHeight;
      pt.push(w.performance.now() - t1);
    }
    T.perf.pcPatchMs = r2(med(pt));
    await open('demo');
  });

  // Перенос пальцем: долгое нажатие поднимает плитку, 60 движений — без записей в DOM в обработчике, кадр — копия и рамка,
  // отпускание на свободной клетке — одна команда layout.op; на занятой — ни одной, «Здесь нет места».
  test('перенос плитки на телефоне: копия едет за пальцем раз в кадр, отпускание — одна команда layout.op', async function () {
    await open('demo2');
    var lay = w.Grid.layout, page = lay.pages.filter(function (p) { return p.id === 'demo2'; })[0], list = page.portrait;
    var one = list.filter(function (t) { return t.w === 1 && t.h === 1; })[0];
    check('на странице есть плитка 1×1', !!one);
    var spot = null;
    for (var y = 0; y < 6 && !spot; y++) for (var x = 0; x < 3 && !spot; x++) {
      if (!list.some(function (t) { return x < t.x + t.w && t.x < x + 1 && y < t.y + t.h && t.y < y + 1; })) spot = { x: x, y: y };
    }
    check('есть свободная клетка', !!spot);
    var el = $('.pg.on .m[data-id="' + one.id + '"]'), from = mid(el);
    pe(el, 'pointerdown', from.x, from.y);
    await sleep(750);
    await until(function () { return w.Edit.active() && w.Edit.dragging(); }, 2000, 'плитка поднята долгим нажатием');
    check('копия над сеткой и рамка места', !!$('#app > .m.held') && !!$('.pg.on .slot-ghost'));
    // клетка цели — по сетке страницы
    var pg = $('.pg.on'), pr = pg.getBoundingClientRect(), cols = lay.cols, rh = w.Grid.rowHeight(), cw = (pr.width - (cols - 1) * 6) / cols;
    var to = { x: pr.left + spot.x * (cw + 6) + cw / 2, y: pr.top - pg.scrollTop + spot.y * (rh + 6) + rh / 2 };
    sent = [];
    var lt = longTasks(), times = [], sync = 0, frames = [];
    for (var i = 1; i <= 60; i++) {
      var px = from.x + (to.x - from.x) * i / 60, py = from.y + (to.y - from.y) * i / 60, t0 = w.performance.now();
      sync += writes(function () { pe(w, 'pointermove', px, py); });
      times.push(w.performance.now() - t0);
      if (i % 15 === 0) frames.push(await writesFrame());
    }
    await nextFrame();
    T.perf.dragMoveMs = r2(med(times));
    T.perf.dragMoveMaxMs = r2(Math.max.apply(null, times));
    T.perf.dragWritesPerMove = r2(sync / 60);
    T.perf.dragFrameWrites = Math.max.apply(null, frames);
    var held = $('#app > .m.held'), gh = $('.pg.on .slot-ghost');
    check('движение пальца не пишет в DOM (пишет кадр)', sync === 0, sync + ' записей на 60 движений');
    check('кадр пишет только копию и рамку', T.perf.dragFrameWrites <= 3, T.perf.dragFrameWrites);
    check('рамка на свободной клетке, не красная', !gh.classList.contains('bad') && /translate3d/.test(gh.style.transform));
    var hr = held.getBoundingClientRect();
    check('копия под пальцем', Math.abs(hr.left + hr.width / 2 - to.x) < 8 && Math.abs(hr.top + hr.height / 2 - to.y) < 8, Math.round(hr.left + hr.width / 2) + ',' + Math.round(hr.top + hr.height / 2) + ' / ' + Math.round(to.x) + ',' + Math.round(to.y));
    check('пока тянут — ни одной команды', cmds('layout.op').length === 0, JSON.stringify(cmds()));
    var rev = lay.rev;
    pe(w, 'pointerup', to.x, to.y);
    T.perf.dragLongTasks = lt.stop();
    await until(function () { return w.Grid.layout.rev > rev; }, 3000, 'новая раскладка');
    var ops = cmds('layout.op');
    check('одна команда layout.op', ops.length === 1, JSON.stringify(ops));
    check('tile.move на клетку', ops[0].args.op.op === 'tile.move' && ops[0].args.op.tile.id === one.id && ops[0].args.op.tile.x === spot.x && ops[0].args.op.tile.y === spot.y, JSON.stringify(ops[0].args));
    var moved = w.Grid.layout.pages.filter(function (p) { return p.id === 'demo2'; })[0].portrait.filter(function (t) { return t.id === one.id; })[0];
    check('плитка на новом месте', moved.x === spot.x && moved.y === spot.y, JSON.stringify(moved));
    await until(function () { return !$('#app > .m.held') && !$('.pg.on .slot-ghost'); }, 1500, 'копия и рамка убраны');
    check('долгих задач нет', !T.perf.dragLongTasks.length || Math.max.apply(null, T.perf.dragLongTasks) < 50, JSON.stringify(T.perf.dragLongTasks));

    // На занятую клетку: копия возвращается, команды нет, «Здесь нет места».
    var other = w.Grid.layout.pages.filter(function (p) { return p.id === 'demo2'; })[0].portrait.filter(function (t) { return t.id !== one.id; })[0];
    var el2 = $('.pg.on .m[data-id="' + one.id + '"]'), c2 = mid(el2), dst = mid($('.pg.on .m[data-id="' + other.id + '"]'));
    sent = [];
    w.Edit.begin(one.id);
    pe(el2, 'pointerdown', c2.x, c2.y);
    for (var j = 1; j <= 10; j++) pe(w, 'pointermove', c2.x + (dst.x - c2.x) * j / 10, c2.y + (dst.y - c2.y) * j / 10);
    await nextFrame();
    check('рамка красная над занятой клеткой', $('.pg.on .slot-ghost') && $('.pg.on .slot-ghost').classList.contains('bad'));
    pe(w, 'pointerup', dst.x, dst.y);
    await sleep(400);
    check('на занятую — ни одной команды', cmds('layout.op').length === 0, JSON.stringify(cmds()));
    check('«Здесь нет места»', !$('#ed-msg').hidden && /нет места/.test($('#ed-msg').textContent), $('#ed-msg').textContent);
    check('копия ушла', !$('#app > .m.held'));
    // назад, как было
    await w.Link.cmd('layout.op', { rev: w.Grid.layout.rev, op: { op: 'tile.move', page: 'demo2', orient: 'p', tile: { id: one.id, x: one.x, y: one.y, w: 1, h: 1 } } });
    w.Edit.end();
  });

  async function run() {
    var fails = 0;
    try { await ctl('reset'); } catch (e) { /* пробы нет */ }
    for (var i = 0; i < tests.length; i++) {
      var t = tests[i], t0 = Date.now();
      try { await t.fn(); T.results.push({ name: t.name, ok: true }); log('OK   ' + t.name + ' (' + (Date.now() - t0) + ' мс)'); }
      catch (e) { fails++; T.results.push({ name: t.name, ok: false, error: String(e.message || e) }); log('FAIL ' + t.name + ' — ' + (e.message || e)); }
    }
    log('числа: ' + JSON.stringify(T.perf));
    T.done = true;
    sum.textContent = fails ? 'FAIL ' + fails + ' из ' + tests.length : 'OK ' + tests.length;
    sum.className = fails ? 'bad' : 'ok';
    document.title = sum.textContent;
  }
  run();
})();
