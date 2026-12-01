// Тесты плиток показателей и страницы гостя (задача 4 плана 2). Гоняются в браузере против --panel-probe-server.
// Итог: заголовок «OK n» или «FAIL k из n», подробности — в <pre id="out"> и в window.TEST.
(function () {
  'use strict';
  var KEY = 'pulsepc.token', PAGE_KEY = 'pulsepc.page';
  var base = location.pathname.replace(/p\/test\/[^/]*$/, '');          // /<ключ>/
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var T = window.TEST = { results: [], done: false, log: [] };
  var frame = null, w = null, subs = [], keepFilm = false;
  var TYPES = ['fps', 'gpu', 'cpu', 'ram', 'net', 'disk', 'clock'];
  var NOMINAL = { rec: true, game: 'Counter-Strike 2', nofps: false, sec: 2520, fps: 238, low: 164, cpu: 41, cpuT: 81, gpu: 72, gpuT: 64, vram: 6.1, ramF: 17.8, ramT: 32, ping: 18, diskF: 412.3, diskT: 931.5 };
  var WORST = { rec: true, game: 'Counter-Strike Global Offensive Ultra Edition', nofps: false, sec: 99999, fps: 1234, low: 1234, cpu: 100, cpuT: 105, gpu: 100, gpuT: 105, vram: 24, ramF: 0.1, ramT: 128, ping: 999, diskF: 1234.5, diskT: 9999.9 };
  var NULLS = { rec: false, game: '', nofps: true, sec: null, fps: null, low: null, cpu: null, cpuT: null, gpu: null, gpuT: null, vram: null, ramF: null, ramT: null, ping: null, diskF: null, diskT: null };

  function log(s) { T.log.push(s); out.textContent += s + '\n'; }
  function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
  async function until(fn, ms, what) {
    var t0 = Date.now();
    while (Date.now() - t0 < ms) {
      try { var v = fn(); if (v) return v; } catch (e) { /* ещё не готово */ }
      await sleep(25);
    }
    throw new Error('не дождался за ' + ms + ' мс: ' + what);
  }
  function check(what, ok, detail) { if (!ok) throw new Error(what + (detail !== undefined ? ' — ' + detail : '')); }
  function $(sel, root) { return (root || w.document).querySelector(sel); }
  function $$(sel, root) { return Array.prototype.slice.call((root || w.document).querySelectorAll(sel)); }
  function size(wd, ht) { frame.style.width = wd + 'px'; frame.style.height = ht + 'px'; }
  function hookSend() {
    var proto = w.WebSocket.prototype, send = proto.send;
    proto.send = function (s) { try { var m = JSON.parse(s); if (m.t === 'sub') subs.push(m.topics.slice()); } catch (e) { } return send.apply(this, arguments); };
  }
  function load() {
    return new Promise(function (res) {
      if (frame) frame.remove();
      frame = document.createElement('iframe');
      frame.className = 'phone';
      frame.onload = function () { w = frame.contentWindow; subs = []; hookSend(); res(w); };
      frame.src = base;
      box.appendChild(frame);
      size(390, 844);
    });
  }
  function lastSub() { return subs.length ? subs[subs.length - 1] : []; }
  function fits(el, what) {
    check(what + ': нет переполнения по ширине', el.scrollWidth <= el.clientWidth + 1, el.scrollWidth + ' > ' + el.clientWidth);
    check(what + ': нет переполнения по высоте', el.scrollHeight <= el.clientHeight + 1, el.scrollHeight + ' > ' + el.clientHeight);
  }
  // Обрезки нет: ни одна подпись, строка и число не шире своего места (многоточие прячет переполнение, scrollWidth его видит).
  // Название игры произвольной длины в подписи обрезается намеренно — для предельных данных подписи не проверяются.
  function noclip(el, what, labs) {
    $$('.s, div.n' + (labs ? ', .lab' : ''), el).forEach(function (x) {
      check(what + ': «' + x.textContent + '» (' + x.className + ') не обрезано', x.scrollWidth <= x.clientWidth, x.scrollWidth + ' > ' + x.clientWidth);
    });
  }
  function expectedCount() { return TYPES.reduce(function (n, t) { return n + w.Tiles.SIZES[t].length; }, 0); }

  // Каталог: каждая плитка во всех размерах на клетках сетки текущего поворота, поверх страницы — своя плёнка.
  function cell() {
    var l = w.Grid.orient() === 'l', cols = l ? 6 : 3, rack = $('#rack');
    return { cw: (rack.clientWidth - (cols - 1) * 6) / cols, rh: w.Grid.rowHeight(), land: l };
  }
  function catalog(data, fn) {
    var c = cell(), doc = w.document, film = doc.createElement('div'), n = 0, made = [];
    film.id = 'film';
    film.style.cssText = 'position:fixed;left:0;top:0;right:0;bottom:0;background:#000;z-index:99;overflow:auto;display:flex;flex-wrap:wrap;gap:6px;align-content:flex-start;padding:8px';
    doc.body.appendChild(film);
    try {
      TYPES.forEach(function (type) {
        w.Tiles.SIZES[type].forEach(function (sz) {
          var tile = { id: type + sz.join('x'), type: type, x: 0, y: 0, w: sz[0], h: sz[1], opt: {} };
          var el = doc.createElement('div'), def = w.Tiles.get(type);
          check('вид ' + type + ' зарегистрирован', !!def);
          el.className = 'm ' + w.Tiles.group(tile);
          el.setAttribute('data-type', type);
          el.style.width = (sz[0] * c.cw + (sz[0] - 1) * 6) + 'px';
          el.style.height = (sz[1] * c.rh + (sz[1] - 1) * 6) + 'px';
          el.style.flex = 'none';
          film.appendChild(el);
          var ctx = { tile: tile, orient: c.land ? 'l' : 'p', topic: 'pc', t: w.Tiles.t, visible: function () { return true; } };
          def.mount(el, tile, ctx);
          made.push({ el: el, def: def });
          def.update(el, data, ctx);
          fn(el, def, type + ' ' + sz.join('×') + (c.land ? ' гориз.' : ' верт.'), ctx);
          n++;
        });
      });
    } finally {
      if (!keepFilm) { made.forEach(function (m) { if (m.def.unmount) m.def.unmount(m.el, {}); }); film.remove(); }
    }
    return n;
  }

  var tests = [];
  function test(name, fn) { tests.push({ name: name, fn: fn }); }

  test('гость: своя страница показателей — fps 3×2, gpu, cpu, ram, сеть, часы; сервер раскладку не шлёт, подписка pc', async function () {
    try { localStorage.removeItem(KEY); localStorage.removeItem(PAGE_KEY); } catch (e) { }
    await load();
    await until(function () { return w.Link.state && w.Link.state.guest === true && w.Link.status === 'online' && $$('#rack .m').length === 6; }, 5000, 'плитки гостя');
    var types = $$('#rack .m').map(function (e) { return e.getAttribute('data-type'); });
    check('состав', types.join() === 'fps,gpu,cpu,ram,net,clock', types.join());
    check('Grid.layout пуст', w.Grid.layout === null);
    check('переключателя нет', $('#pages').hidden);
    check('подписка только pc', JSON.stringify(w.Grid.topics()) === '["pc"]', JSON.stringify(w.Grid.topics()));
    var fps = $('#rack .m[data-type="fps"]').getBoundingClientRect(), pg = $('.pg').getBoundingClientRect();
    check('fps 3×2 — во всю ширину, два ряда', Math.abs(fps.width - pg.width) < 1 && Math.abs(fps.height - (2 * w.Grid.rowHeight() + 6)) < 1, fps.width + '×' + fps.height);
    var sheet = w.document.getElementById('sheet-guest');
    check('лист «попросить управление» поверх', !sheet.hidden);
    var sTop = sheet.getBoundingClientRect().top;
    ['fps', 'gpu', 'cpu', 'ram'].forEach(function (t) {
      var r = $('#rack .m[data-type="' + t + '"]').getBoundingClientRect();
      check('плитка ' + t + ' видна над листом', r.bottom <= sTop + 1, r.bottom + ' / ' + sTop);
    });
    check('в гостевой странице нет кнопок, полей и органов управления', $$('button, input, select, textarea, a, .ctl, .rb, .fd', $('#rack')).length === 0);
    check('подписка по-прежнему только pc', JSON.stringify(w.Grid.topics()) === '["pc"]', JSON.stringify(w.Grid.topics()));
    $$('#rack .m').forEach(function (e) { fits(e, 'гость ' + e.getAttribute('data-type')); noclip(e, 'гость ' + e.getAttribute('data-type'), true); });
    check('нет данных — «—», а не ошибки', !/NaN|undefined|null/.test($('#rack').textContent), $('#rack').textContent);
  });

  test('каталог, вертикально 390×844: каждая плитка во всех размерах без переполнения (обычные, предельные и пустые данные)', async function () {
    var total = 0;
    [NOMINAL, WORST, NULLS].forEach(function (d) {
      total += catalog(d, function (el, def, what) {
        fits(el, what);
        $$('.win', el).forEach(function (x) { fits(x, what + ' окошко'); });
        noclip(el, what, d !== WORST);
      });
    });
    check('размеров в каталоге', total === 3 * expectedCount(), total);
  });

  // Пустое число: строки — «—»; большое число — тусклая строка обычного размера (класс none), а не «—» шрифтом цифр (белая полоса).
  var EMPTY_WORDS = ['—', 'нет игры', 'нет данных'];
  function quiet(el, what) {
    var ns = $$('div.n, .val2', el);
    check(what + ': числа есть', ns.length > 0);
    ns.forEach(function (n) {
      if (n.classList.contains('val2')) { check(what + ': «—»', n.textContent === '—', n.textContent); return; }
      var fs = parseFloat(w.getComputedStyle(n).fontSize);
      check(what + ': пустое большое число — тихая строка', n.classList.contains('none') && EMPTY_WORDS.indexOf(n.textContent) >= 0 && fs <= 16, n.className + ' «' + n.textContent + '» ' + fs);
    });
  }
  test('нет данных (null) — тихие строки вместо чисел, без ошибок; update(null) и update({}) тоже', async function () {
    catalog(NULLS, function (el, def, what, ctx) {
      var type = el.getAttribute('data-type');
      if (type === 'clock') return;
      quiet(el, what);
      check(what + ': без NaN/null/undefined', !/NaN|undefined|null/.test(el.textContent), el.textContent);
      if (type === 'fps') {
        check(what + ': FPS без игры — «нет игры», без «худший 1 %»', $('div.n.none', el).textContent === 'нет игры' && el.innerText.indexOf('1 %') < 0, el.innerText);
        def.update(el, Object.assign({}, NULLS, { game: 'Deadlock' }), ctx);
        check(what + ': игра есть, кадров нет — «нет данных»', $('div.n.none', el).textContent === 'нет данных', el.innerText);
      }
      def.update(el, null, ctx); def.update(el, {}, ctx); def.update(el, { fps: 'x', gpu: NaN, ping: Infinity }, ctx);
      quiet(el, what + ' после мусора');
      if (type === 'fps') {
        def.update(el, NOMINAL, ctx);
        check(what + ': кадры вернулись — большое число и «худший 1 %»', !$('div.n.none', el) && el.innerText.indexOf('238') >= 0 && el.innerText.indexOf('164') >= 0, el.innerText);
      }
    });
  });

  test('значения: числа, единицы, охра от 80 °C, «потерь нет»', async function () {
    catalog(NOMINAL, function (el, def, what) {
      var tx = el.textContent, type = el.getAttribute('data-type'), one = el.classList.contains('k-one');
      if (type === 'fps') check(what + ': fps и худший 1 %', tx.indexOf('238') >= 0 && tx.indexOf('164') >= 0, tx);
      if (type === 'gpu') check(what + ': 72 %', tx.indexOf('72%') >= 0, tx);
      if (type === 'cpu') {
        check(what + ': 41 %', tx.indexOf('41%') >= 0, tx);
        if (one) {
          check(what + ': 81 °C охрой', $('.s.hot', el) !== null && /81 °C/.test($('.s.hot', el).textContent), tx);
          check(what + ': шкала охрой', $('.tbar b.hot', el) !== null);
        }
      }
      if (type === 'gpu' && one) check(what + ': 64 °C не охрой', $('.s.hot', el) === null && $('.tbar b.hot', el) === null);
      if (type === 'ram') check(what + ': занято 14,2', tx.indexOf('14,2') >= 0, tx);
      if (type === 'net') check(what + ': 18 мс, про потери ничего не выдумано', tx.indexOf('18') >= 0 && tx.indexOf('потерь') < 0, tx);
      if (type === 'disk') check(what + ': свободно 412' + (one ? '' : ', всего 932'), tx.indexOf('412') >= 0 && (one || tx.indexOf('932') >= 0), tx);
      if (type === 'clock') check(what + ': время ЧЧ:ММ', /\d\d:\d\d/.test(tx), tx);
    });
  });

  test('график хранит 120 точек; пустые показания места не съедают', async function () {
    var seen = 0;
    catalog(NOMINAL, function (el, def, what, ctx) {
      var type = el.getAttribute('data-type');
      if (['fps', 'gpu', 'cpu', 'ram', 'net'].indexOf(type) < 0) return;
      for (var i = 0; i < 130; i++) def.update(el, i % 10 === 5 ? NULLS : Object.assign({}, NOMINAL, { fps: i, gpu: i % 100, cpu: i % 100, ramF: 10, ping: i }), ctx);
      var h = w.MetricTiles.history(el);
      check(what + ': история 120', h.length === 120, h.length);
      check(what + ': последняя точка свежая, пропуск на месте', h[119] !== null && h[115] === null, JSON.stringify(h.slice(112)));
      var line = $('.spark .l', el);
      if (line) check(what + ': линия на графике, пропуски без точек', line.getAttribute('points').split(' ').length === 108, line.getAttribute('points').split(' ').length);
      var bs = $$('.bars i', el);
      if (bs.length) check(what + ': полоски ' + bs.length, bs.length === (el.classList.contains('k-xl') ? 56 : 34) && bs[bs.length - 1].className === 'n');
      seen++;
    });
    check('плитки с графиком обойдены', seen >= 10, seen);
  });

  test('история переживает перестройку плитки и повтор кеша не добавляет точку', async function () {
    var def = w.Tiles.get('gpu'), doc = w.document, tile = { id: 'keep1', type: 'gpu', x: 0, y: 0, w: 2, h: 1, opt: {} }, ctx = { tile: tile, t: w.Tiles.t };
    function mount() { var e = doc.createElement('div'); e.className = 'm sys'; doc.body.appendChild(e); def.mount(e, tile, ctx); return e; }
    var el = mount(), last = null;
    for (var i = 0; i < 5; i++) { last = Object.assign({}, NOMINAL, { gpu: 10 + i }); def.update(el, last, ctx); }
    check('5 точек', w.MetricTiles.history(el).length === 5, w.MetricTiles.history(el).length);
    def.unmount(el, ctx); el.parentNode.removeChild(el);
    el = mount();                                   // перестройка: новая плитка того же вида и id
    check('история на месте после перестройки', w.MetricTiles.history(el).length === 5, w.MetricTiles.history(el).length);
    def.update(el, last, ctx);                      // повтор кеша темы тем же объектом
    check('повтор кеша точку не добавил', w.MetricTiles.history(el).length === 5, w.MetricTiles.history(el).length);
    def.update(el, Object.assign({}, NOMINAL, { gpu: 99 }), ctx);
    var h = w.MetricTiles.history(el);
    check('новое показание — шестая точка', h.length === 6 && h[5] === 99, JSON.stringify(h));
    def.unmount(el, ctx); el.parentNode.removeChild(el);
  });

  test('горизонтально 844×390: каталог без переполнения, гость тоже', async function () {
    size(844, 390);
    await until(function () { return w.Grid.orient() === 'l' && $$('#rack .m').length === 6; }, 3000, 'горизонтально');
    await sleep(150);
    var total = 0;
    [NOMINAL, WORST, NULLS].forEach(function (d) {
      total += catalog(d, function (el, def, what) {
        fits(el, what);
        $$('.win', el).forEach(function (x) { fits(x, what + ' окошко'); });
        noclip(el, what, d !== WORST);
      });
    });
    check('размеров в каталоге', total === 3 * expectedCount(), total);
    $$('#rack .m').forEach(function (e) { fits(e, 'гость гориз. ' + e.getAttribute('data-type')); });
    size(390, 844);
  });

  test('строки ru и en полные; английский не ломает размеры', async function () {
    check('ключи ru = en', w.MetricTiles.missing().length === 0, w.MetricTiles.missing().join(', '));
    var lang = w.App.lang;
    try {
      w.App.lang = 'en';
      catalog(WORST, function (el, def, what) { fits(el, 'en ' + what); });
    } finally { w.App.lang = lang; }
  });

  async function run() {
    var fails = 0;
    try { await fetch(base + 'p/test/do/reset', { cache: 'no-store' }); } catch (e) { /* пробы нет */ }
    for (var i = 0; i < tests.length; i++) {
      var t = tests[i], t0 = Date.now();
      try { await t.fn(); T.results.push({ name: t.name, ok: true }); log('OK   ' + t.name + ' (' + (Date.now() - t0) + ' мс)'); }
      catch (e) { fails++; T.results.push({ name: t.name, ok: false, error: String(e.message || e) }); log('FAIL ' + t.name + ' — ' + (e.message || e)); }
    }
    T.done = true;
    sum.textContent = fails ? 'FAIL ' + fails + ' из ' + tests.length : 'OK ' + tests.length;
    sum.className = fails ? 'bad' : 'ok';
    document.title = sum.textContent;
    try { if (frame) size(390, 844); } catch (e) { }
  }
  // Снимки (не тесты): ?shot=guest — страница гостя, ?shot=catalog — каталог показателей во всех размерах (вертикально).
  async function shot(kind) {
    try { localStorage.removeItem(KEY); localStorage.removeItem(PAGE_KEY); } catch (e) { }
    box.style.float = 'none';
    box.style.margin = '0';
    await load();
    await until(function () { return w.Link.state && w.Link.state.guest === true && $$('#rack .m').length === 6; }, 5000, 'плитки гостя');
    if (kind === 'catalog') {
      keepFilm = true;
      catalog(NOMINAL, function (el, def, what, ctx) {
        // живая история: 120 показаний с волной и провалами
        for (var i = 0; i < 120; i++) {
          var wv = Math.sin(i / 9) * 0.5 + Math.sin(i / 3.1) * 0.25;
          def.update(el, Object.assign({}, NOMINAL, { fps: Math.round((i % 37 === 20 ? 90 : 230) + wv * 30), gpu: 72 + wv * 18, cpu: 41 + wv * 20, ramF: 17.8 - wv * 2, ping: Math.round(18 + wv * 10 + (i % 29 === 7 ? 25 : 0)) }), ctx);
        }
      });
      var film = $('#film');
      film.style.position = 'absolute';
      film.style.bottom = 'auto';
      film.style.minHeight = '100%';
      frame.style.height = '2100px';
    }
    sum.textContent = 'снимок ' + kind;
    T.done = true;
  }
  var sm = /[?&]shot=(\w+)/.exec(location.search);
  if (sm) shot(sm[1]); else run();
})();
