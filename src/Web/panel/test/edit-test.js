// Тесты правки раскладки на телефоне и выбора программы (задача 6 плана 2). Гоняются в браузере против
// --panel-probe-server (раскладка — настоящая PanelLayouts, список программ — выдуманный и «Елка», нажатия — RemoteActions.DryRun).
// Итог: заголовок «OK n» или «FAIL k из n», подробности — в <pre id="out"> и в window.TEST.
(function () {
  'use strict';
  var KEY = 'pulsepc.token', PAGE_KEY = 'pulsepc.page';
  var base = location.pathname.replace(/p\/test\/[^/]*$/, '');          // /<ключ>/
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var T = window.TEST = { results: [], done: false, log: [] };
  var frame = null, w = null, sent = [], sock = null, lastAudio = null;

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
  // Всё отправленное — в sent; сокет страницы — в sock (для подставных patch); последний audio с ПК — копией в lastAudio
  // (копия: плитки меняют свой кеш сразу по ack, а тест сверяет с тем, что прислал ПК).
  function hook() {
    var proto = w.WebSocket.prototype, send = proto.send;
    proto.send = function (s) {
      sock = this;
      try { sent.push(JSON.parse(s)); } catch (e) { }
      return send.apply(this, arguments);
    };
  }
  function load() {
    return new Promise(function (res) {
      if (frame) frame.remove();
      frame = document.createElement('iframe');
      frame.className = 'phone';
      frame.onload = function () {
        w = frame.contentWindow; sent = []; hook();
        // первый audio мог прийти до onload (сокет открылся раньше, пока грузились шрифты)
        var a0 = w.Controls && w.Controls.audio();
        lastAudio = a0 ? JSON.parse(JSON.stringify(a0)) : null;
        w.Link.on('patch', function (topic, data) { if (topic === 'audio') lastAudio = JSON.parse(JSON.stringify(data)); });
        res(w);
      };
      frame.src = base;
      box.appendChild(frame);
      size(390, 844);
    });
  }
  function inject(msg) { sock.onmessage({ data: JSON.stringify(msg) }); }
  function cmds(op) { return sent.filter(function (m) { return m.t === 'cmd' && (!op || m.op === op); }); }
  function sets(ch) { return sent.filter(function (m) { return m.t === 'set' && (!ch || m.ch === ch); }); }
  function tile(id) { var pg = $('.pg.on'); return pg ? $('.m[data-id="' + id + '"]', pg) : null; }       // страница шаблона «work» тоже знает «lock»
  function chOf(name) {
    var c = (lastAudio && lastAudio.channels || []).filter(function (x) { return x.name.toLowerCase() === name.toLowerCase(); })[0];
    return c ? c.ch : null;
  }
  function chan(ch) { return (lastAudio && lastAudio.channels || []).filter(function (x) { return x.ch === ch; })[0]; }
  function pe(el, type, x, y, id) {
    el.dispatchEvent(new w.PointerEvent(type, { pointerId: id || 5, pointerType: 'touch', isPrimary: true, bubbles: true, cancelable: true,
      clientX: x, clientY: y, button: 0, buttons: type === 'pointerup' || type === 'pointercancel' ? 0 : 1 }));
  }
  function mid(el) { var r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2, r: r }; }
  async function hold(el, ms) { var c = mid(el); pe(el, 'pointerdown', c.x, c.y); await sleep(ms); pe(el, 'pointerup', c.x, c.y); }
  var paired = function () { return w.Link && w.Link.state && w.Link.state.guest === false && w.Link.status === 'online'; };
  var built = function () { return paired() && w.Grid && w.Grid.layout && $$('.pg').length === w.Grid.layout.pages.length; };
  async function open(page) {
    w.Grid.go(page);
    await until(function () { return w.Grid.page() === page && $('.pg[data-page="' + page + '"]'); }, 3000, 'страница ' + page);
    await sleep(60);
  }
  function v(el) { return +el.getAttribute('data-v'); }
  function capX(el) { var c = $('.cap', el), s = $('.slot', el).getBoundingClientRect(), r = c.getBoundingClientRect(); return (r.left + r.width / 2 - s.left) / s.width; }

  function hide(on) {                       // страница скрыта / видна: visibilityState фрейма и событие
    var d = w.document;
    if (on) Object.defineProperty(d, 'visibilityState', { configurable: true, get: function () { return 'hidden'; } });
    else Reflect.deleteProperty(d, 'visibilityState');
    d.dispatchEvent(new w.Event('visibilitychange'));
  }

  var tests = [];
  function test(name, fn) { tests.push({ name: name, fn: fn }); }
  function layoutOps() { return cmds('layout.op'); }
  function srv() { return w.Grid.layout; }
  function tileData(page, id) { return srv().pages.filter(function (p) { return p.id === page; })[0].portrait.filter(function (t) { return t.id === id; })[0]; }
  function copy(x) { return JSON.parse(JSON.stringify(x)); }
  function vis(el) { return !!el && !el.hidden && el.getClientRects().length > 0; }
  async function longPress(id) { await hold(tile(id), 750); await until(function () { return w.Edit.selected() === id; }, 2000, 'выбрана ' + id); }
  async function leave() { if (w.Edit.active()) $('#ed-done').click(); await until(function () { return !w.Edit.active(); }, 1000, 'правка закончена'); }
  async function waitRev(n) { await until(function () { return srv().rev >= n; }, 3000, 'раскладка rev ' + n); await sleep(30); }
  // Правки вне интерфейса (подготовка и возврат): прямой layout.op с актуальным rev.
  async function raw(op) { return w.Link.cmd('layout.op', { rev: srv().rev, op: op }); }
  function mv(page, id, x, y, wd, ht) { return { op: 'tile.move', page: page, orient: 'p', tile: { id: id, x: x, y: y, w: wd || 1, h: ht || 1 } }; }
  function rowsOf() { return $$('#pick-list .prow .nm').map(function (e) { return e.textContent; }); }
  function rowByName(n) { return $$('#pick-list .prow').filter(function (r) { return $('.nm', r).textContent === n; })[0]; }
  function typeQ(s) { var q = $('#pick-q'); q.value = s; q.dispatchEvent(new w.Event('input', { bubbles: true })); }

  test('вход «Пробы», тестовые страницы: раскладка построена', async function () {
    var d = await ctl('demo');
    check('do/demo', d.ok, JSON.stringify(d.errors));
    await ctl('rights-3');
    await ctl('icons-ok');
    localStorage.setItem(KEY, (await ctl('token')).token);
    localStorage.setItem(PAGE_KEY, 'demo2');
    await load();
    await until(built, 6000, 'сетка построена');
    await open('demo2');
    check('скрипты правки подключены', !!w.Edit && !!w.AppPicker && typeof w.Grid.freeze === 'function');
  });

  test('долгое нажатие на любой плитке включает правку; короткое и удержание сна — нет', async function () {
    await open('demo');
    sent = [];
    await hold(tile('v21'), 200);
    check('короткое нажатие — не правка', !w.Edit.active());
    await hold(tile('sleep'), 750);
    check('сон: долгое нажатие — не правка и не нажатие', !w.Edit.active() && cmds('press').length === 0, JSON.stringify(cmds()));
    var topics = w.Grid.topics().join();
    await longPress('v12');
    check('громкость: долгое нажатие — правка, а не экран «Громкость»', w.Edit.active() && !w.VolumeScreen.isOpen() && sets().length === 0);
    check('рамки: выбранная плитка и #app.ed', tile('v12').classList.contains('sel') && $('#app').classList.contains('ed') && $$('.m.sel').length === 1);
    check('заголовок «Правка: Тест»', $('#ed-title').textContent === 'Правка: Тест', $('#ed-title').textContent);
    check('у громкости кнопка «Громкость», без «Программа»', vis($('#ed-vol')) && !vis($('#ed-prog')) && vis($('#ed-size')) && vis($('#ed-move')) && vis($('#ed-del')));
    tile('v21').click();
    check('касание другой плитки выбирает её (ничего не нажимается)', w.Edit.selected() === 'v21' && !tile('v12').classList.contains('sel') && cmds().length === 0 && sets().length === 0, JSON.stringify(sent));
    tile('app1').click();
    check('у кнопки-программы есть «Программа»', vis($('#ed-prog')) && !vis($('#ed-vol')));
    tile('keys').click();
    check('у кнопки с клавишами «Программы» нет', w.Edit.selected() === 'keys' && !vis($('#ed-prog')));
    $('#ed-done').click();
    check('«Готово» — правка закончена', !w.Edit.active() && !$('#app').classList.contains('ed') && $$('.m.sel').length === 0);
    check('подписка не изменилась', w.Grid.topics().join() === topics);
    await ctl('rights-2');
    await until(function () { return (w.Controls.rights() & 1) === 0; }, 3000, 'права: только звук');
    await hold(tile('v21'), 750);
    check('без права «Кнопки» правки нет', !w.Edit.active());
    await ctl('rights-3');
    await until(function () { return (w.Controls.rights() & 1) === 1; }, 3000, 'права вернулись');
  });

  test('размер: одна операция tile.move с верным rev', async function () {
    await open('demo2');
    await longPress('mic2');
    $('#ed-size').click();
    var chips = $$('#ed-sub .chip[data-size]').map(function (c) { return c.getAttribute('data-size') + (c.classList.contains('on') ? '*' : ''); });
    check('размеры микрофона из PanelLayouts.Sizes', chips.join() === '1x1,2x1*', chips.join());
    sent = [];
    var rev = srv().rev;
    $('#ed-sub .chip[data-size="1x1"]').click();
    await waitRev(rev + 1);
    var ops = layoutOps();
    check('одна команда layout.op', ops.length === 1, JSON.stringify(ops));
    var a = ops[0].args;
    check('rev — последний известный', a.rev === rev, a.rev + ' ≠ ' + rev);
    check('правка tile.move: страница, поворот, плитка', a.op.op === 'tile.move' && a.op.page === 'demo2' && a.op.orient === 'p' && a.op.tile.id === 'mic2' && a.op.tile.w === 1 && a.op.tile.h === 1 && a.op.tile.x === 0 && a.op.tile.y === 0, JSON.stringify(a));
    await until(function () { return tile('mic2').style.gridColumn === '1 / span 1'; }, 2000, 'плитка стала 1×1');
    check('выбор и режим «Размер» сохранились после перестройки', w.Edit.selected() === 'mic2' && tile('mic2').classList.contains('sel') && $('#ed-sub .chip[data-size="1x1"]').classList.contains('on'));
    $('#ed-sub .chip[data-size="2x1"]').click();
    await waitRev(rev + 2);
    check('вернули 2×1', tileData('demo2', 'mic2').w === 2 && layoutOps().length === 2);
    await leave();
  });

  test('переставить стрелками; нет места — без команды; наложение — отказ ПК текстом', async function () {
    await open('demo2');
    await longPress('lock');
    $('#ed-move').click();
    check('четыре стрелки и «Назад»', ['#ed-l', '#ed-u', '#ed-d', '#ed-r', '#ed-back'].every(function (s) { return vis($(s)); }));
    sent = [];
    var rev = srv().rev;
    $('#ed-d').click();
    await waitRev(rev + 1);
    check('вниз: одна правка x=2 y=3 с rev', layoutOps().length === 1 && layoutOps()[0].args.rev === rev && layoutOps()[0].args.op.tile.x === 2 && layoutOps()[0].args.op.tile.y === 3, JSON.stringify(layoutOps()));
    await until(function () { return tile('lock').style.gridRow === '4 / span 1'; }, 2000, 'плитка на 4-м ряду');
    sent = [];
    $('#ed-r').click();
    await sleep(150);
    check('за край — команды нет, подсказка «Здесь нет места»', layoutOps().length === 0 && /нет места/.test($('#ed-msg').textContent) && vis($('#ed-msg')), $('#ed-msg').textContent);
    $('#ed-u').click();
    await waitRev(rev + 2);
    sent = [];
    $('#ed-u').click();
    await until(function () { return /налезает/.test($('#ed-msg').textContent); }, 3000, 'отказ ПК: плитка налезает');
    check('отказ ПК показан, раскладка прежняя', layoutOps().length === 1 && tileData('demo2', 'lock').y === 2 && $('#ed-msg').classList.contains('bad'), $('#ed-msg').textContent);
    await leave();
  });

  test('убрать — второе касание подтверждает; одна операция tile.remove', async function () {
    await open('demo2');
    var saved = copy(tileData('demo2', 'lock'));
    await longPress('lock');
    sent = [];
    var rev = srv().rev;
    $('#ed-del').click();
    check('первое касание только спрашивает', layoutOps().length === 0 && $('#ed-del').textContent === 'Точно убрать?', $('#ed-del').textContent);
    $('#ed-del').click();
    await waitRev(rev + 1);
    check('одна правка tile.remove с rev', layoutOps().length === 1 && layoutOps()[0].args.rev === rev && layoutOps()[0].args.op.op === 'tile.remove' && layoutOps()[0].args.op.tile.id === 'lock', JSON.stringify(layoutOps()));
    await until(function () { return !tile('lock'); }, 2000, 'плитка исчезла');
    check('выбор снят, остались подсказка и «Готово»', w.Edit.selected() === '' && vis($('#ed-hint')) && !vis($('#ed-del')));
    await leave();
    delete saved.missing;
    await raw({ op: 'tile.add', page: 'demo2', orient: 'p', tile: saved });
    await until(function () { return !!tile('lock'); }, 3000, 'плитка возвращена');
  });

  test('stale: раскладка с ПК, «Раскладка обновилась», правка не повторяется', async function () {
    await open('demo2');
    var old = copy(srv());
    await raw(mv('demo2', 'lock', 2, 3));
    await waitRev(old.rev + 1);
    var real = srv().rev;
    w.Grid.apply(old);                                              // телефон «отстал»: патч раскладки до него не дошёл
    check('телефон видит старую раскладку', srv().rev === old.rev && tileData('demo2', 'lock').y === 2);
    await longPress('lock');
    $('#ed-move').click();
    sent = [];
    $('#ed-d').click();                                             // со старого места вниз: на ПК плитка уже там
    await until(function () { return /обновилась/.test($('#ed-msg').textContent); }, 3000, 'сообщение «Раскладка обновилась»');
    check('ушла ровно одна команда со старым rev', layoutOps().length === 1 && layoutOps()[0].args.rev === old.rev, JSON.stringify(layoutOps()));
    check('раскладка с ПК принята (rev, положение плитки)', srv().rev === real && tileData('demo2', 'lock').y === 3, srv().rev + ' / ' + real);
    await sleep(500);
    check('правка не повторена молча', layoutOps().length === 1);
    await until(function () { return tile('lock').style.gridRow === '4 / span 1'; }, 2000, 'плитка на новом месте');
    await leave();
    await raw(mv('demo2', 'lock', 2, 2));
    await until(function () { return tile('lock').style.gridRow === '3 / span 1'; }, 3000, 'плитка на месте');
  });

  test('лимит 10 правок в секунду: «Слишком часто», интерфейс цел', async function () {
    await open('demo2');
    await sleep(1100);
    await longPress('lock');
    $('#ed-move').click();
    sent = [];
    for (var i = 0; i < 14; i++) $(i % 2 ? '#ed-u' : '#ed-d').click();
    await until(function () { return /Слишком часто/.test($('#ed-msg').textContent) && vis($('#ed-msg')); }, 5000, 'сообщение «Слишком часто»');
    var n = layoutOps().length;
    check('до отказа — 10 правок, потом очередь сброшена', n >= 10 && n <= 12, String(n));
    await sleep(1200);
    check('интерфейс цел: правка идёт, плитка выбрана', w.Edit.active() && w.Edit.selected() === 'lock' && vis($('#ed-d')));
    var y = tileData('demo2', 'lock').y;
    $('#ed-d').click();
    await until(function () { return tileData('demo2', 'lock').y === y + 1 && tile('lock').style.gridRow === (y + 2) + ' / span 1'; }, 3000, 'правка после лимита прошла');
    await leave();
    await raw(mv('demo2', 'lock', 2, 2));
    await until(function () { return tile('lock').style.gridRow === '3 / span 1'; }, 3000, 'плитка на месте');
  });

  test('выбор программы: группы, «ёлка» находит «Елка», выбор — одна tile.update', async function () {
    await open('demo');
    var saved = copy(tileData('demo', 'app1'));
    await longPress('app1');
    $('#ed-prog').click();
    await until(function () { return vis($('#pick')) && w.AppPicker.isOpen() && rowsOf().length > 3; }, 3000, 'лист и список');
    var names = rowsOf();
    check('«Все»: программы и игры', names.indexOf('Telegram') >= 0 && names.indexOf('Елка') >= 0 && names.indexOf('PUBG') >= 0, names.join());
    var cur = $$('#pick-list .prow.sel');
    check('«сейчас на кнопке» у прежней программы', cur.length === 1 && /Telegram/.test(cur[0].textContent) && /сейчас на кнопке/.test(cur[0].textContent), cur.map(function (x) { return x.textContent; }).join());
    check('в поиске — число программ', /\d+ программам/.test($('#pick-q').placeholder), $('#pick-q').placeholder);
    check('три вкладки «Игры · Открыто · Все»', $$('#pick .tabs button').map(function (b) { return b.textContent; }).join() === 'Игры,Открыто,Все');
    sent = [];
    $$('#pick .tabs button')[0].click();
    await until(function () { var r = rowsOf(); return r.length >= 2 && r.indexOf('Telegram') < 0; }, 3000, 'только игры');
    check('«Игры» — apps group=games', cmds('apps').some(function (m) { return m.args.group === 'games' && m.args.skip === 0; }), JSON.stringify(cmds('apps')));
    check('в «Играх» PUBG, Deadlock, Елка', ['PUBG', 'Deadlock', 'Елка'].every(function (n) { return rowsOf().indexOf(n) >= 0; }), rowsOf().join());
    $$('#pick .tabs button')[1].click();
    await until(function () { return /ничего не открыто/.test($('#pick-status').textContent) || rowsOf().length > 0; }, 3000, '«Открыто»');
    $$('#pick .tabs button')[2].click();
    await until(function () { return rowsOf().indexOf('Telegram') >= 0; }, 3000, 'вернулись на «Все»');
    sent = [];
    typeQ('ёлка');
    await until(function () { var r = rowsOf(); return r.length === 1 && r[0] === 'Елка'; }, 3000, 'поиск «ёлка» нашёл «Елка»');
    check('запрос apps с q «ёлка»', cmds('apps').some(function (m) { return m.args.q === 'ёлка'; }), JSON.stringify(cmds('apps')));
    typeQ('qqqzzz');
    await until(function () { return /Ничего не найдено/.test($('#pick-status').textContent) && rowsOf().length === 0; }, 3000, 'пустой результат');
    typeQ('ёлка');
    await until(function () { return rowsOf().length === 1; }, 3000, 'снова «Елка»');
    var id = $('#pick-list .prow').getAttribute('data-id');
    sent = [];
    var rev = srv().rev;
    $('#pick-list .prow').click();
    await waitRev(rev + 1);
    check('лист закрыт', !w.AppPicker.isOpen() && !vis($('#pick')));
    var ops = layoutOps();
    check('одна tile.update с rev', ops.length === 1 && ops[0].args.rev === rev && ops[0].args.op.op === 'tile.update' && ops[0].args.op.page === 'demo', JSON.stringify(ops));
    var tl = ops[0].args.op.tile;
    check('плитка: та же клетка, действие app = выбранная программа, подпись', tl.id === 'app1' && tl.type === 'button' && tl.x === 0 && tl.y === 0 && tl.do.kind === 'app' && tl.do.app === id && tl.opt.label === 'Елка', JSON.stringify(tl));
    await until(function () { return $('.nm', tile('app1')) && $('.nm', tile('app1')).textContent === 'Елка'; }, 3000, 'на плитке «Елка»');
    await leave();
    delete saved.missing;
    await raw({ op: 'tile.update', page: 'demo', orient: 'p', tile: saved });
    await until(function () { return $('.nm', tile('app1')).textContent === 'Telegram'; }, 3000, 'вернули Telegram');
  });

  test('список: подгрузка по страницам и «Список готовится»', async function () {
    await open('demo');
    var real = w.Link.cmd, calls = [], prepared = false;
    w.Link.cmd = function (op, a) {
      if (op !== 'apps') return real.apply(this, arguments);
      calls.push(copy(a));
      var skip = a.skip || 0, items = [];
      for (var i = 0; i < Math.min(50, 120 - skip); i++) items.push({ id: 'u:p' + (skip + i), name: 'Прог ' + (skip + i), from: 'start', game: false, open: false, icon: false });
      return Promise.resolve({ total: 120, skip: skip, items: items });
    };
    try {
      await longPress('app1');
      $('#ed-prog').click();
      await until(function () { return rowsOf().length === 50; }, 3000, 'первые 50');
      var list = $('#pick-list');
      list.scrollTop = list.scrollHeight;
      list.dispatchEvent(new w.Event('scroll'));
      await until(function () { return rowsOf().length === 100; }, 3000, 'ещё 50');
      list.scrollTop = list.scrollHeight;
      list.dispatchEvent(new w.Event('scroll'));
      await until(function () { return rowsOf().length === 120; }, 3000, 'все 120');
      list.scrollTop = list.scrollHeight;
      list.dispatchEvent(new w.Event('scroll'));
      await sleep(200);
      check('запросы skip 0, 50, 100 и больше ни одного', calls.map(function (c) { return c.skip; }).join() === '0,50,100', JSON.stringify(calls));
      w.AppPicker.close();
      var n = 0;                                                    // каталог не собран: первая страница «Все» пуста
      w.Link.cmd = function (op, a) {
        if (op !== 'apps') return real.apply(this, arguments);
        n++;
        if (n === 1) return Promise.resolve({ total: 0, skip: 0, items: [] });
        return Promise.resolve({ total: 1, skip: 0, items: [{ id: 'u:ok', name: 'Готово', from: 'start', game: false, open: false, icon: false }] });
      };
      $('#ed-prog').click();
      await until(function () { return /Список готовится/.test($('#pick-status').textContent) && vis($('#pick-status')); }, 3000, 'сообщение «Список готовится»');
      await until(function () { return rowsOf().join() === 'Готово' && $('#pick-status').hidden; }, 6000, 'список появился сам');
      prepared = true;
    } finally { w.Link.cmd = real; w.AppPicker.close(); }
    check('готовится, затем список', prepared);
    await leave();
  });

  test('клавиатура и поворот: пока лист открыт, сетка не перестраивается', async function () {
    await open('demo');
    await longPress('app1');
    $('#ed-prog').click();
    await until(function () { return w.AppPicker.isOpen(); }, 2000, 'лист');
    $('#pick-q').focus();
    var b = w.Grid.builds;
    size(844, 390);
    await sleep(400);
    check('при открытом листе поворот не перестраивает сетку', w.Grid.orient() === 'p' && w.Grid.builds === b, w.Grid.orient() + ' ' + w.Grid.builds + ' / ' + b);
    $('#pick-x').click();
    await until(function () { return w.Grid.orient() === 'l'; }, 3000, 'после закрытия — по текущему повороту');
    check('после закрытия сетка перестроена', w.Grid.builds > b);
    await sleep(100);
    check('правка продолжается в горизонтальной раскладке', w.Edit.active() && w.Edit.selected() === 'app1' && tile('app1').classList.contains('sel'));
    size(390, 844);
    await until(function () { return w.Grid.orient() === 'p'; }, 3000, 'вертикально');
    await leave();
  });

  test('«программа не найдена»: серая плитка, касание открывает выбор, выбор — tile.update', async function () {
    await open('demo');
    var lay = copy(srv());
    lay.pages.filter(function (p) { return p.id === 'demo'; })[0].portrait.filter(function (t) { return t.id === 'app1'; })[0].missing = true;
    inject({ t: 'patch', topic: 'layout', data: lay });
    await until(function () { return tile('app1') && tile('app1').classList.contains('dead'); }, 2000, 'плитка помечена');
    check('серая плашка с подписью «программа не найдена»', tile('app1').classList.contains('nf') && /программа не найдена/.test(tile('app1').textContent) && /Telegram/.test(tile('app1').textContent), tile('app1').textContent);
    sent = [];
    tile('app1').click();
    check('касание открывает выбор программы, ничего не нажато', w.AppPicker.isOpen() && cmds('press').length === 0, JSON.stringify(cmds('press')));
    await until(function () { return rowsOf().indexOf('Telegram') >= 0; }, 3000, 'список');
    check('«сейчас на кнопке» нет (программы нет)', $$('#pick-list .prow.sel').length === 0);
    var row = rowByName('Telegram'), id = row.getAttribute('data-id');
    sent = [];
    var rev = srv().rev;
    row.click();
    await until(function () { return layoutOps().length === 1; }, 3000, 'правка ушла');
    var a = layoutOps()[0].args;
    check('tile.update с rev, без «missing», программа выбрана', a.rev === rev && a.op.op === 'tile.update' && a.op.tile.id === 'app1' && a.op.tile.do.app === id && !('missing' in a.op.tile), JSON.stringify(a));
    await until(function () { return tile('app1') && !tile('app1').classList.contains('dead'); }, 3000, 'ПК принял, плитка снова кнопка');
    check('снова обычная кнопка «Telegram»', $('.nm', tile('app1')).textContent === 'Telegram');
  });

  test('панель действий — под сеткой; скрытая страница и потеря прав закрывают правку, громкость и выбор программы', async function () {
    await open('demo');
    await longPress('app1');
    var bar = $('#ed-bar').getBoundingClientRect(), low = 0;
    $$('.pg.on .m').forEach(function (m) { low = Math.max(low, m.getBoundingClientRect().bottom); });
    check('панель сразу под сеткой, а не у края экрана', bar.top >= low - 1 && bar.top - low < 30, 'сетка до ' + low + ', панель с ' + bar.top + ', экран ' + w.innerHeight);
    check('кнопка «Размер» на месте', !!$('#ed-size'));
    $('#ed-prog').click();
    check('выбор программы открыт', w.AppPicker.isOpen());
    hide(true);
    check('скрыта: правка и выбор закрыты', !w.Edit.active() && !w.AppPicker.isOpen() && !$('#app').classList.contains('ed'));
    hide(false);
    w.VolumeScreen.open();
    check('экран «Громкость» открыт', w.VolumeScreen.isOpen());
    hide(true);
    check('скрыта: экран «Громкость» закрыт', !w.VolumeScreen.isOpen());
    hide(false);
    await longPress('app1');
    await ctl('rights-2');
    await until(function () { return !w.Edit.active(); }, 2000, 'права кнопок сняты — правка закрыта');
    w.VolumeScreen.open();
    check('право «Звук» есть — экран открылся', w.VolumeScreen.isOpen());
    await ctl('rights-1');
    await until(function () { return !w.VolumeScreen.isOpen(); }, 2000, 'право звука снято — экран закрыт');
    w.VolumeScreen.open();
    check('без права «Звук» экран не открывается', !w.VolumeScreen.isOpen());
    await ctl('rights-3');
    await until(function () { return w.Controls.rights() === 3; }, 2000, 'права вернулись');
  });

  test('плитка без права «Кнопки»: первое касание отвечает (не молчит)', async function () {
    await open('demo');
    var lay0 = copy(srv()), lay = copy(srv());
    lay.pages.filter(function (p) { return p.id === 'demo'; })[0].portrait.filter(function (t) { return t.id === 'app2'; })[0].missing = true;
    inject({ t: 'patch', topic: 'layout', data: lay });
    await until(function () { return tile('app2') && tile('app2').classList.contains('dead'); }, 2000, 'плитка помечена');
    await ctl('rights-2');
    await until(function () { return w.Controls.rights() === 2; }, 2000, 'права сняты');
    tile('app2').click();
    check('вздрогнула, подпись — причина, выбор не открыт', tile('app2').classList.contains('nope') && /разрешены кнопки/.test($('.hint', tile('app2')).textContent) && !w.AppPicker.isOpen(), tile('app2').textContent);
    await ctl('rights-3');
    await until(function () { return w.Controls.rights() === 3; }, 2000, 'права вернулись');
    inject({ t: 'patch', topic: 'layout', data: lay0 });
    await until(function () { return tile('app2') && !tile('app2').classList.contains('dead'); }, 2000, 'плитка снова кнопка');
  });

  // Горизонтальная, собранная из вертикальной: плитки вертикальной «сверху вниз, слева направо» — в первую свободную клетку 6 × 12.
  function autoLand(portrait) {
    var busy = {}, out = {};
    portrait.slice().sort(function (a, b) { return a.y - b.y || a.x - b.x; }).forEach(function (t) {
      for (var y = 0; y < 12; y++) for (var x = 0; x + t.w <= 6; x++) {
        var free = true;
        for (var dy = 0; dy < t.h && free; dy++) for (var dx = 0; dx < t.w && free; dx++) free = !busy[(x + dx) + ',' + (y + dy)];
        if (!free) continue;
        for (dy = 0; dy < t.h; dy++) for (dx = 0; dx < t.w; dx++) busy[(x + dx) + ',' + (y + dy)] = 1;
        out[t.id] = x + ',' + y;
        return;
      }
    });
    return out;
  }
  function pageData(id) { return srv().pages.filter(function (p) { return p.id === id; })[0]; }
  function ids(list) { return list.map(function (t) { return t.id; }).sort().join(); }
  function noHole(p) {
    var a = autoLand(p.portrait);
    return p.landscapeAuto && p.landscape.every(function (t) { return !t.lPinned && a[t.id] === t.x + ',' + t.y; });
  }
  test('поворот: плитки одни на оба — убрали в горизонтальной, пропала и в вертикальной без дыры; добавили — есть в обоих; перенос закрепляет', async function () {
    await open('demo');
    var saved = copy(tileData('demo', 'keys'));
    delete saved.missing;
    size(844, 390);
    await until(function () { return w.Grid.orient() === 'l' && !!tile('keys'); }, 3000, 'горизонтально');
    await sleep(100);
    await longPress('keys');
    var rev = srv().rev;
    $('#ed-del').click(); $('#ed-del').click();
    await waitRev(rev + 1);
    await until(function () { return !tile('keys'); }, 2000, 'плитка исчезла в горизонтальной');
    var p = pageData('demo');
    check('убрана из обоих поворотов', p.portrait.concat(p.landscape).every(function (t) { return t.id !== 'keys'; }), ids(p.portrait) + ' / ' + ids(p.landscape));
    check('горизонтальная пересобрана без дыры', ids(p.portrait) === ids(p.landscape) && noHole(p), JSON.stringify(p.landscape.map(function (t) { return t.id + ':' + t.x + ',' + t.y; })));
    await leave();
    size(390, 844);
    await until(function () { return w.Grid.orient() === 'p'; }, 3000, 'вертикально');
    await sleep(100);
    check('в вертикальной её тоже нет', !tile('keys') && $$('.pg.on .m').length === pageData('demo').portrait.length);
    await raw({ op: 'tile.add', page: 'demo', orient: 'p', tile: saved });
    await until(function () { return !!tile('keys'); }, 3000, 'добавлена в вертикальной');
    p = pageData('demo');
    check('добавленная в вертикальной есть и в горизонтальной, без дыр', ids(p.portrait) === ids(p.landscape) && noHole(p));
    size(844, 390);
    await until(function () { return w.Grid.orient() === 'l' && !!tile('keys'); }, 3000, 'горизонтально, плитка видна');
    var lk = p.landscape.filter(function (t) { return t.id === 'keys'; })[0], pk = copy(tileData('demo', 'keys'));
    await raw({ op: 'tile.move', page: 'demo', orient: 'l', tile: { id: 'keys', x: 5, y: 5, w: 1, h: 1 } });
    await until(function () { var t = pageData('demo').landscape.filter(function (x) { return x.id === 'keys'; })[0]; return t && t.x === 5 && t.y === 5; }, 3000, 'перенесена в горизонтальной');
    p = pageData('demo');
    var nk = p.landscape.filter(function (t) { return t.id === 'keys'; })[0], np = tileData('demo', 'keys');
    check('перенос в горизонтальной закрепляет место, вертикальная не меняется', nk.lPinned === true && p.landscapeAuto === false && np.x === pk.x && np.y === pk.y, JSON.stringify([lk, nk, np]));
    await until(function () { return tile('keys') && tile('keys').style.gridColumn === '6 / span 1' && tile('keys').style.gridRow === '6 / span 1'; }, 2000, 'плитка на сетке на новом месте');
    await raw({ op: 'page.update', page: 'demo', pageData: { id: 'demo', title: p.title, game: p.game || '', landscapeAuto: true } });
    await until(function () { return pageData('demo').landscapeAuto === true; }, 3000, '«Собрать из вертикальной»');
    check('после «Собрать из вертикальной» снова без ручных мест', noHole(pageData('demo')));
    size(390, 844);
    await until(function () { return w.Grid.orient() === 'p'; }, 3000, 'вертикально');
  });

  test('строки ru и en полные', async function () {
    check('Edit', w.Edit.missing().length === 0, w.Edit.missing().join(', '));
    check('AppPicker', w.AppPicker.missing().length === 0, w.AppPicker.missing().join(', '));
  });

  async function run() {
    var fails = 0;
    await ctl('reset');                       // проба как после запуска: тест не зависит от прежних страниц
    for (var i = 0; i < tests.length; i++) {
      var t = tests[i], t0 = Date.now();
      try { await t.fn(); T.results.push({ name: t.name, ok: true }); log('OK   ' + t.name + ' (' + (Date.now() - t0) + ' мс)'); }
      catch (e) {
        fails++; T.results.push({ name: t.name, ok: false, error: String(e.message || e) }); log('FAIL ' + t.name + ' — ' + (e.message || e));
        try { if (w.Edit.active()) w.Edit.end(); w.AppPicker.close(); size(390, 844); } catch (x) { /* страницы нет */ }
      }
    }
    T.done = true;
    sum.textContent = fails ? 'FAIL ' + fails + ' из ' + tests.length : 'OK ' + tests.length;
    sum.className = fails ? 'bad' : 'ok';
    document.title = sum.textContent;
    try { if (frame) size(390, 844); } catch (e) { /* нет фрейма */ }
  }

  // Снимки (не тесты): ?shot=edit|size|pick|missing[&land=1] — фрейм на всё окно.
  async function shot(kind, land) {
    document.body.style.margin = '0';
    sum.hidden = true; out.hidden = true;
    box.style.cssText = 'float:none;margin:0';
    await ctl('demo'); await ctl('rights-3'); await ctl('icons-ok');
    localStorage.setItem(KEY, (await ctl('token')).token);
    localStorage.setItem(PAGE_KEY, 'demo');
    await load();
    frame.style.display = 'block';
    if (land) size(844, 390);
    await until(built, 6000, 'сетка');
    await open('demo');
    await sleep(500);
    if (kind === 'missing') {
      var lay = copy(srv());
      lay.pages.filter(function (p) { return p.id === 'demo'; })[0].portrait.filter(function (t) { return t.id === 'app2'; })[0].missing = true;
      inject({ t: 'patch', topic: 'layout', data: lay });
      await sleep(300);
    } else {
      await longPress(kind === 'pick' ? 'app1' : 'v12');
      if (kind === 'size') $('#ed-size').click();
      if (kind === 'pick') { $('#ed-prog').click(); await until(function () { return rowsOf().length > 3; }, 3000, 'список'); }
    }
    await sleep(600);
    document.title = 'shot ready';
    T.done = true;
  }

  var qs = new URLSearchParams(location.search);
  if (qs.get('shot')) shot(qs.get('shot'), qs.get('land') === '1').catch(function (e) { document.title = 'shot FAIL ' + e.message; T.done = true; });
  else run();
})();
