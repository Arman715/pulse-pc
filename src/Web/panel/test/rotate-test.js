// Тест поворота (доводка). Гоняется в браузере против --panel-probe-server; итог — «OK n» / «FAIL k из n», window.TEST.
// Как на iPhone: MediaQueryList.matches во фрейме подменён и всегда отвечает «вертикально» (Safari обновляет его только
// при пересчёте стилей, change приходит не всегда) — страница должна узнать поворот по размерам окна.
(function () {
  'use strict';
  var KEY = 'pulsepc.token', PAGE_KEY = 'pulsepc.page';
  var base = location.pathname.replace(/p\/test\/[^/]*$/, '');
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var T = window.TEST = { results: [], done: false, log: [], perf: {} };
  var frame = null, w = null, restore = null;
  var PAIRS = [[390, 844], [375, 667], [430, 932]];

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
  function load() {
    return new Promise(function (res) {
      if (frame) frame.remove();
      frame = document.createElement('iframe');
      frame.className = 'phone';
      frame.onload = function () { w = frame.contentWindow; res(w); };
      frame.src = base;
      box.appendChild(frame);
      size(390, 844);
    });
  }
  var paired = function () { return w.Link && w.Link.state && w.Link.state.guest === false && w.Link.status === 'online'; };
  var built = function () { return paired() && w.Grid && w.Grid.layout && $$('.pg').length === w.Grid.layout.pages.length; };
  // Safari: matches «залипает» на прежнем значении — здесь навсегда «вертикально».
  function staleMatches() {
    var proto = w.MediaQueryList.prototype, d = Object.getOwnPropertyDescriptor(proto, 'matches');
    Object.defineProperty(proto, 'matches', { configurable: true, get: function () { return /orientation/.test(this.media) ? false : d.get.call(this); } });
    return function () { Object.defineProperty(proto, 'matches', d); };
  }
  function values() { return $$('.pg.on .m.vol').map(function (e) { return e.getAttribute('data-id') + '=' + e.getAttribute('data-v'); }).join(','); }
  function tx(el) { var m = w.getComputedStyle(el).transform; if (!m || m === 'none') return 0; return +m.replace(/^matrix(3d)?\(|\)$/g, '').split(',')[m.indexOf('3d') >= 0 ? 12 : 4]; }
  // Сетка видимой страницы совпадает с раскладкой поворота: столбцы, клетки, ряды.
  function geometry(o) {
    var lay = w.Grid.layout, page = lay.pages.filter(function (p) { return p.id === w.Grid.page(); })[0];
    var list = o === 'l' ? page.landscape : page.portrait, cols = lay.cols * (o === 'l' ? 2 : 1), pg = $('.pg.on'), pr = pg.getBoundingClientRect();
    var colW = (pr.width - (cols - 1) * 6) / cols, rh = w.Grid.rowHeight();
    check(o + ': столбцов ' + cols, w.getComputedStyle(pg).gridTemplateColumns.split(' ').length === cols, w.getComputedStyle(pg).gridTemplateColumns);
    var ip = page.portrait.map(function (t) { return t.id; }).sort().join(), il = page.landscape.map(function (t) { return t.id; }).sort().join();
    check(o + ': в обоих поворотах те же плитки', ip === il && pg.querySelectorAll('.m').length === list.length, ip + ' / ' + il);
    list.forEach(function (t) {
      var el = $('.m[data-id="' + t.id + '"]', pg), r = el.getBoundingClientRect();
      var want = { l: pr.left + t.x * (colW + 6), t: pr.top + t.y * (rh + 6) - pg.scrollTop, w: t.w * colW + (t.w - 1) * 6, h: t.h * rh + (t.h - 1) * 6 };
      check(o + ': ' + t.id + ' на клетке ' + t.x + ',' + t.y + ' ' + t.w + '×' + t.h,
        Math.abs(r.left - want.l) < 1.5 && Math.abs(r.top - want.t) < 1.5 && Math.abs(r.width - want.w) < 1.5 && Math.abs(r.height - want.h) < 1.5,
        [r.left, r.top, r.width, r.height].map(Math.round) + ' / ' + [want.l, want.t, want.w, want.h].map(Math.round));
    });
  }
  // Сразу после поворота: текущая страница на месте, прочие скрыты и стоят у краёв (никто не летит через экран).
  function noFlight(what) {
    var cur = $('.pg.on'), W = $('#rack').clientWidth;
    check(what + ': текущая страница на месте', Math.abs(tx(cur)) < 1, tx(cur));
    $$('.pg').forEach(function (pg) {
      if (pg === cur) return;
      check(what + ': ' + pg.getAttribute('data-page') + ' скрыта', w.getComputedStyle(pg).visibility === 'hidden');
      check(what + ': ' + pg.getAttribute('data-page') + ' у края, без полёта', Math.abs(Math.abs(tx(pg)) - W) < 1, tx(pg) + ' / ' + W);
    });
  }
  async function rotate(wd, ht, how) {
    var want = wd > ht ? 'l' : 'p', t0 = performance.now();
    size(wd, ht);
    if (how) w.dispatchEvent(new w.Event(how));
    var ms = performance.now() - t0;
    if (how) check(how + ' ' + wd + '×' + ht + ': поворот сразу, в том же событии', w.Grid.orient() === want, w.Grid.orient());
    else await until(function () { return w.Grid.orient() === want; }, 3000, 'поворот ' + wd + '×' + ht + ' сам (resize)');
    return ms;
  }

  var tests = [];
  function test(name, fn) { tests.push({ name: name, fn: fn }); }

  test('вход «Пробы»: страница «Тест» с ползунками', async function () {
    var d = await ctl('demo');
    check('do/demo', d.ok, JSON.stringify(d.errors));
    await ctl('rights-3');
    localStorage.setItem(KEY, (await ctl('token')).token);
    localStorage.setItem(PAGE_KEY, 'demo');
    await load();
    await until(built, 6000, 'сетка построена');
    w.Grid.go('demo');
    await until(function () { return w.Grid.page() === 'demo' && /=\d/.test(values()); }, 4000, 'ползунки с уровнями');
    restore = staleMatches();
    check('matches подменён (как в Safari)', w.matchMedia('(orientation: landscape)').matches === false);
  });

  PAIRS.forEach(function (p) {
    test('поворот ' + p[0] + '×' + p[1] + ' ↔ ' + p[1] + '×' + p[0] + ': раскладка сразу, соединение и ползунки те же, без полёта страниц', async function () {
      await rotate(p[0], p[1], 'resize');
      await sleep(350);
      var opens = w.Link.stats.opens, page = w.Grid.page(), vals = values(), builds = w.Grid.builds;
      var ms = await rotate(p[1], p[0], 'orientationchange');
      T.perf['rotate ' + p[1] + '×' + p[0]] = Math.round(ms * 10) / 10;
      noFlight('горизонтально');
      check('верхней строки нет (css)', w.getComputedStyle($('#top')).display === 'none');
      check('одна перестройка', w.Grid.builds === builds + 1, w.Grid.builds - builds);
      geometry('l');
      check('та же страница', w.Grid.page() === page, w.Grid.page());
      check('то же соединение', w.Link.stats.opens === opens, w.Link.stats.opens + ' / ' + opens);
      check('ползунки те же', values() === vals, values() + ' / ' + vals);
      ms = await rotate(p[0], p[1], 'resize');
      T.perf['rotate ' + p[0] + '×' + p[1]] = Math.round(ms * 10) / 10;
      noFlight('вертикально');
      geometry('p');
      check('ползунки те же после возврата', values() === vals, values() + ' / ' + vals);
      check('соединение то же после возврата', w.Link.stats.opens === opens);
    });
  });

  test('без событий страницы: поворот по resize самого браузера (и orientationchange до смены размера ничего не ломает)', async function () {
    w.dispatchEvent(new w.Event('orientationchange'));               // iPhone: событие пришло, размер ещё прежний
    check('размер прежний — поворот прежний', w.Grid.orient() === 'p');
    await rotate(844, 390, null);
    await sleep(200);
    geometry('l');
    await rotate(390, 844, null);
    await sleep(200);
    geometry('p');
  });

  test('высота меняется без поворота (панель Safari): ряды пересчитаны, без перестройки', async function () {
    size(390, 844);
    await until(function () { return w.Grid.orient() === 'p'; }, 2000, 'вертикально');
    await sleep(200);
    var builds = w.Grid.builds, rh = w.Grid.rowHeight();
    size(390, 700);
    await until(function () { return w.Grid.rowHeight() < rh - 1; }, 3000, 'ряд ниже');
    check('без перестройки', w.Grid.builds === builds, w.Grid.builds - builds);
    geometry('p');
    size(390, 844);
    await until(function () { return Math.abs(w.Grid.rowHeight() - rh) < 0.5; }, 3000, 'ряд как был');
  });

  async function run() {
    var fails = 0;
    try { await ctl('reset'); } catch (e) { /* пробы нет */ }
    for (var i = 0; i < tests.length; i++) {
      var t = tests[i], t0 = Date.now();
      try { await t.fn(); T.results.push({ name: t.name, ok: true }); log('OK   ' + t.name + ' (' + (Date.now() - t0) + ' мс)'); }
      catch (e) { fails++; T.results.push({ name: t.name, ok: false, error: String(e.message || e) }); log('FAIL ' + t.name + ' — ' + (e.message || e)); }
    }
    if (restore) try { restore(); } catch (e) { }
    log('время поворота, мс: ' + JSON.stringify(T.perf));
    T.done = true;
    sum.textContent = fails ? 'FAIL ' + fails + ' из ' + tests.length : 'OK ' + tests.length;
    sum.className = fails ? 'bad' : 'ok';
    document.title = sum.textContent;
    try { if (frame) size(390, 844); } catch (e) { }
  }
  run();
})();
