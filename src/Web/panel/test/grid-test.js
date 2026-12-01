// Тесты сетки, страниц и поворота страницы панели (задача 3 плана 2). Гоняются в браузере против --panel-probe-server.
// Итог: заголовок «OK n» или «FAIL k из n», подробности — в <pre id="out"> и в window.TEST.
(function () {
  'use strict';
  var KEY = 'pulsepc.token', PAGE_KEY = 'pulsepc.page';
  var base = location.pathname.replace(/p\/test\/[^/]*$/, '');          // /<ключ>/
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var T = window.TEST = { results: [], done: false, log: [] };
  var frame = null, w = null, subs = [];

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
  function ctl(a) { return fetch(base + 'p/test/do/' + a, { cache: 'no-store' }).then(function (r) { if (!r.ok) throw new Error('do/' + a + ' → ' + r.status); return r.json(); }); }
  function $(sel) { return w.document.querySelector(sel); }
  function $$(sel) { return Array.prototype.slice.call(w.document.querySelectorAll(sel)); }
  function size(wd, ht) { frame.style.width = wd + 'px'; frame.style.height = ht + 'px'; }
  // Каждое отправленное сообщение sub — в subs (метод прототипа: подхватывает и уже открытый сокет).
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
  var paired = function () { return w.Link && w.Link.state && w.Link.state.guest === false && w.Link.status === 'online'; };
  var built = function () { return paired() && w.Grid && w.Grid.layout && $$('.pg').length === w.Grid.layout.pages.length; };
  function lastSub() { return subs.length ? subs[subs.length - 1] : []; }
  function levels(t) { return t.filter(function (x) { return x.indexOf('level:') === 0; }); }

  // Плитки страницы стоят на своих клетках сетки (x, y, w, h), не накладываются и не выходят за страницу.
  function geometry(pageId, orient) {
    var lay = w.Grid.layout, page = lay.pages.filter(function (p) { return p.id === pageId; })[0];
    var list = orient === 'l' ? page.landscape : page.portrait;
    var cols = orient === 'l' ? lay.cols * 2 : lay.cols, gap = 6;
    var pg = $('.pg[data-page="' + pageId + '"]');
    check('страница ' + pageId + ' построена', !!pg);
    var pr = pg.getBoundingClientRect();
    var els = $$('.pg[data-page="' + pageId + '"] > .m');
    check(pageId + '/' + orient + ': плиток столько же, сколько в раскладке', els.length === list.length, els.length + ' / ' + list.length);
    var ip = page.portrait.map(function (t) { return t.id + ':' + t.type + ':' + t.w + 'x' + t.h; }).sort().join(), il = page.landscape.map(function (t) { return t.id + ':' + t.type + ':' + t.w + 'x' + t.h; }).sort().join();
    check(pageId + ': в обоих поворотах те же плитки того же размера', ip === il, ip + ' / ' + il);
    var colW = (pr.width - (cols - 1) * gap) / cols, rh = w.Grid.rowHeight();
    var rects = els.map(function (e) {
      var r = e.getBoundingClientRect(), t = list.filter(function (x) { return x.id === e.getAttribute('data-id'); })[0];
      check('плитка ' + e.getAttribute('data-id') + ' из раскладки', !!t);
      var ex = { l: pr.left + t.x * (colW + gap), t: pr.top + t.y * (rh + gap), w: t.w * colW + (t.w - 1) * gap, h: t.h * rh + (t.h - 1) * gap };
      var d = Math.max(Math.abs(r.left - ex.l), Math.abs(r.top - ex.t), Math.abs(r.width - ex.w), Math.abs(r.height - ex.h));
      check(pageId + '/' + orient + ': ' + t.id + ' на клетке ' + t.x + ',' + t.y + ' ' + t.w + '×' + t.h, d < 1.5,
        'смещение ' + d.toFixed(1) + ' px, ' + JSON.stringify([r.left - pr.left, r.top - pr.top, r.width, r.height]));
      check(pageId + '/' + orient + ': ' + t.id + ' внутри страницы', r.left >= pr.left - 0.5 && r.right <= pr.right + 0.5 && r.top >= pr.top - 0.5 && r.bottom <= pr.bottom + 0.5);
      return { id: t.id, r: r };
    });
    for (var i = 0; i < rects.length; i++)
      for (var j = i + 1; j < rects.length; j++) {
        var a = rects[i].r, b = rects[j].r;
        var ox = Math.min(a.right, b.right) - Math.max(a.left, b.left), oy = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
        check(pageId + '/' + orient + ': ' + rects[i].id + ' и ' + rects[j].id + ' не накладываются', ox <= 0.5 || oy <= 0.5, ox.toFixed(1) + '×' + oy.toFixed(1));
      }
    return { colW: colW, rh: rh };
  }
  function swipe(dx) {
    var rack = $('#rack'), r = rack.getBoundingClientRect(), y = r.top + r.height / 2, x0 = dx < 0 ? r.right - 40 : r.left + 40;
    function ev(type, x) { return new w.PointerEvent(type, { pointerId: 7, pointerType: 'touch', isPrimary: true, bubbles: true, cancelable: true, clientX: x, clientY: y }); }
    rack.dispatchEvent(ev('pointerdown', x0));
    for (var k = 1; k <= 6; k++) rack.dispatchEvent(ev('pointermove', x0 + dx * k / 6));
    rack.dispatchEvent(ev('pointerup', x0 + dx));
  }

  var tests = [];
  function test(name, fn) { tests.push({ name: name, fn: fn }); }

  test('гость: раскладки с сервера нет — своя страница показателей, переключателя нет, подписка только pc', async function () {
    try { localStorage.removeItem(KEY); localStorage.removeItem(PAGE_KEY); } catch (e) { }
    await load();
    await until(function () { return w.Link.state && w.Link.state.guest === true && w.Link.status === 'online'; }, 5000, 'state guest');
    await sleep(200);
    check('лист гостя на месте', !w.document.getElementById('sheet-guest').hidden);
    check('плитки гостя — только показатели', $$('#rack .m').map(function (e) { return e.getAttribute('data-type'); }).join() === 'fps,gpu,cpu,ram,net,clock', $$('#rack .m').length);
    check('раскладки нет (Grid.layout пуст)', w.Grid.layout === null);
    check('переключатель скрыт', !$('#pages') || $('#pages').hidden);
    check('подписка pc', JSON.stringify(w.Grid.topics()) === '["pc"]', JSON.stringify(w.Grid.topics()));
  });

  test('ключ «Пробы»: страницы «Игра · Стрим · Работа» в переключателе, открыта первая', async function () {
    var tok = (await ctl('token')).token;
    check('ключ пробы', !!tok);
    localStorage.setItem(KEY, tok);
    await load();
    await until(built, 6000, 'сетка построена');
    var names = $$('#pages button').map(function (b) { return b.textContent.trim(); });
    var titles = w.Grid.layout.pages.map(function (p) { return p.title; });
    check('названия страниц', JSON.stringify(names) === JSON.stringify(titles) && titles.join(' · ') === 'Игра · Стрим · Работа', JSON.stringify(names));
    check('открыта «Игра»', w.Grid.page() === 'game' && $('#pages button.cur').textContent.trim() === 'Игра', w.Grid.page());
    check('вертикально', w.Grid.orient() === 'p');
  });

  test('вертикально 3×6: размеры как в макете (клетка 120,7×116, переключатель 48 px снизу 18), плитки без наложений', async function () {
    ['game', 'stream', 'work'].forEach(function (id) {
      var g = geometry(id, 'p');
      check('ширина клетки', Math.abs(g.colW - 120.67) < 1, g.colW);
      check('высота ряда', Math.abs(g.rh - 116) < 1, g.rh);
    });
    var p = $('#pages').getBoundingClientRect();
    check('переключатель 48 px, снизу 18', Math.abs(p.height - 48) < 1 && Math.abs(844 - p.bottom - 18) < 1, p.height + ' / ' + (844 - p.bottom));
    var m = $('.pg[data-page="game"] > .m');
    check('скругление плитки 10 px', w.getComputedStyle(m).borderTopLeftRadius === '10px', w.getComputedStyle(m).borderTopLeftRadius);
    check('плашка FPS — sys', w.getComputedStyle($('.pg[data-page="game"] > .m[data-id="fps"]')).backgroundColor === 'rgb(43, 44, 41)');
    check('плашка микрофона — live', w.getComputedStyle($('.pg[data-page="game"] > .m[data-id="mic"]')).backgroundColor === 'rgb(106, 39, 23)');
  });

  test('поворот: горизонтальная раскладка 6×3 без перезагрузки и без нового соединения', async function () {
    w.__mark = 1;
    var opens = w.Link.stats.opens, builds = w.Grid.builds;
    size(844, 390);
    await until(function () { return w.Grid.orient() === 'l'; }, 3000, 'горизонтально');
    check('та же страница (без перезагрузки)', w.__mark === 1);
    check('то же соединение', w.Link.stats.opens === opens, w.Link.stats.opens + ' / ' + opens);
    check('одна перестройка', w.Grid.builds === builds + 1, w.Grid.builds - builds);
    ['game', 'stream', 'work'].forEach(function (id) {
      var g = geometry(id, 'l');
      check('ширина клетки', Math.abs(g.colW - 129) < 1, g.colW);
      check('высота ряда', Math.abs(g.rh - 106) < 1, g.rh);
    });
    var p = $('#pages').getBoundingClientRect();
    check('переключатель 34 px, снизу 8', Math.abs(p.height - 34) < 1 && Math.abs(390 - p.bottom - 8) < 1, p.height + ' / ' + (390 - p.bottom));
    check('верхней строки нет', w.getComputedStyle(w.document.getElementById('top')).display === 'none');
    check('открыта та же страница', w.Grid.page() === 'game');
    size(390, 844);
    await until(function () { return w.Grid.orient() === 'p'; }, 3000, 'снова вертикально');
    check('соединение то же', w.Link.stats.opens === opens);
    geometry('game', 'p');
  });

  test('данные — через update плитки, без перестройки; patch layout перестраивает', async function () {
    var calls = { mount: 0, update: 0, data: null };
    w.Tiles.register('gpu', {
      mount: function (el, tile, ctx) { calls.mount++; var s = w.document.createElement('span'); s.className = 'lab'; s.textContent = 'spy'; el.appendChild(s); },
      update: function (el, data, ctx) { if (ctx.topic === 'pc') { calls.update++; calls.data = data; } },
    });
    var builds = w.Grid.builds;
    await ctl('nogame');                                            // без игры привязка не открывает страницу сама
    await ctl('bind-stream');                                       // правка раскладки → patch layout
    await until(function () { return w.Grid.builds === builds + 1; }, 4000, 'перестройка по patch layout');
    check('плитка смонтирована заново', calls.mount >= 1, calls.mount);
    var el = $('.pg[data-page="game"] > .m[data-id="gpu"]');
    var n0 = calls.update;
    await until(function () { return calls.update >= n0 + 2; }, 5000, 'два patch pc');
    check('данные pc', calls.data && typeof calls.data.gpu === 'number', JSON.stringify(calls.data));
    check('без перестройки', w.Grid.builds === builds + 1, w.Grid.builds - builds);
    check('тот же элемент', $('.pg[data-page="game"] > .m[data-id="gpu"]') === el);
    await ctl('unbind-stream');
    await until(function () { return w.Grid.builds === builds + 2; }, 4000, 'перестройка после снятия привязки');
    await ctl('game');
  });

  test('подписки: level:mic — только когда микрофон на видимой странице, pc — только с плитками показателей', async function () {
    w.Grid.go('work');
    await until(function () { return w.Grid.page() === 'work'; }, 1000, 'Работа');
    await sleep(100);
    var s = lastSub();
    check('Работа: без level:*', levels(s).length === 0, JSON.stringify(s));
    check('Работа: без pc (нет показателей)', s.indexOf('pc') < 0, JSON.stringify(s));
    check('Работа: audio (громкость)', s.indexOf('audio') >= 0, JSON.stringify(s));
    w.Grid.go('stream');
    await sleep(100);
    s = lastSub();
    check('Стрим: level:mic', JSON.stringify(levels(s)) === '["level:mic"]' && s.indexOf('pc') >= 0 && s.indexOf('audio') >= 0, JSON.stringify(s));
    w.Grid.go('game');
    await sleep(100);
    s = lastSub();
    check('Игра: pc, audio, level:mic', s.indexOf('pc') >= 0 && s.indexOf('audio') >= 0 && JSON.stringify(levels(s)) === '["level:mic"]', JSON.stringify(s));
    var n = subs.length;
    w.Grid.go('game');
    await sleep(100);
    check('та же страница — sub не повторяется', subs.length === n, subs.length - n);
    var vis = w.Grid.visibleTiles().map(function (t) { return t.id; });
    check('visibleTiles — плитки «Игры»', vis.length === w.Grid.layout.pages[0].portrait.length && vis.indexOf('mic') >= 0, vis.join(','));
  });

  test('страница скрыта — подписка пуста (уровни микрофона не идут), видна — прежняя', async function () {
    w.Grid.go('game');
    await sleep(100);
    var want = lastSub();
    check('на видимой «Игре» есть темы', want.indexOf('pc') >= 0 && levels(want).length === 1, JSON.stringify(want));
    var d = w.document;
    Object.defineProperty(d, 'visibilityState', { configurable: true, get: function () { return 'hidden'; } });
    try {
      d.dispatchEvent(new w.Event('visibilitychange'));
      await sleep(100);
      check('скрыта: sub []', lastSub().length === 0 && w.Grid.topics().length === 0, JSON.stringify(lastSub()));
      w.Grid.go('stream');
      await sleep(100);
      check('скрыта: смена страницы подписку не будит', lastSub().length === 0, JSON.stringify(lastSub()));
    } finally { Reflect.deleteProperty(d, 'visibilityState'); }
    d.dispatchEvent(new w.Event('visibilitychange'));
    await sleep(100);
    var back = lastSub();
    check('снова видна: темы страницы заново', back.indexOf('pc') >= 0 && JSON.stringify(levels(back)) === '["level:mic"]', JSON.stringify(back));
    w.dispatchEvent(new w.Event('pagehide'));
    await sleep(100);
    check('pagehide: sub []', lastSub().length === 0, JSON.stringify(lastSub()));
    w.dispatchEvent(new w.Event('pageshow'));
    await sleep(100);
    check('pageshow: темы вернулись', lastSub().indexOf('pc') >= 0, JSON.stringify(lastSub()));
    w.Grid.go('game');
  });

  test('свайп и переключатель меняют страницу', async function () {
    w.Grid.go('game');
    swipe(-200);
    await until(function () { return w.Grid.page() === 'stream'; }, 1500, 'свайп влево → Стрим');
    check('переключатель отмечает «Стрим»', $('#pages button.cur').textContent.trim() === 'Стрим');
    swipe(-200);
    await until(function () { return w.Grid.page() === 'work'; }, 1500, 'свайп влево → Работа');
    swipe(-200);
    await sleep(400);
    check('дальше последней не листается', w.Grid.page() === 'work', w.Grid.page());
    swipe(200);
    await until(function () { return w.Grid.page() === 'stream'; }, 1500, 'свайп вправо → Стрим');
    swipe(20);
    await sleep(400);
    check('короткий сдвиг не листает', w.Grid.page() === 'stream', w.Grid.page());
    $$('#pages button')[2].click();
    await until(function () { return w.Grid.page() === 'work'; }, 1000, 'нажатие «Работа»');
    $$('#pages button')[0].click();
    await until(function () { return w.Grid.page() === 'game'; }, 1000, 'нажатие «Игра»');
    await sleep(400);
    var pr = $('.pg[data-page="game"]').getBoundingClientRect(), rr = $('#rack').getBoundingClientRect();
    check('видна «Игра»', Math.abs(pr.left - rr.left) < 1, pr.left + ' / ' + rr.left);
  });

  test('страница с привязкой к игре открывается сама, пока игра идёт, и возвращается после', async function () {
    try {
      w.Grid.go('game');
      await ctl('bind-work');
      await until(function () { return w.Grid.page() === 'work'; }, 5000, 'Работа открылась сама (игра Deadlock идёт)');
      await ctl('nogame');
      await until(function () { return w.Grid.page() === 'game'; }, 5000, 'игра кончилась — снова «Игра»');
    } finally { await ctl('unbind-work'); await ctl('game'); }
    await until(function () { return !w.Grid.layout.pages.some(function (p) { return p.game; }); }, 4000, 'привязка снята');
  });

  test('строки плиток ru и en полные', async function () {
    check('ключи ru = en', w.Tiles.missing().length === 0, w.Tiles.missing().join(', '));
    check('подпись по типу', w.Tiles.label({ type: 'gpu', opt: {} }) === 'Видеокарта', w.Tiles.label({ type: 'gpu', opt: {} }));
  });

  async function run() {
    var fails = 0;
    await ctl('reset');                       // проба как после запуска: тест не зависит от прежних страниц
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
  run();
})();
