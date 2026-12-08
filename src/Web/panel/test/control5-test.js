// Тесты экранов плана 5а (тачпад и клавиатура, диспетчер задач, файлы и буфер). Гоняются в браузере против --panel-probe-server:
// ввод — подставной (do/inputs — что «ввёл» бы SendInput), процессы — выдуманные, «закрыть / завершить» — подставные (do/tasks-done),
// файлы — временная папка пробы (do/files), буфер ПК — подставной (do/clip). Настоящая система не трогается.
// Итог: заголовок «OK n» или «FAIL k из n», подробности — в <pre id="out"> и в window.TEST.
(function () {
  'use strict';
  var KEY = 'pulsepc.token', PAGE_KEY = 'pulsepc.page';
  var base = location.pathname.replace(/p\/test\/[^/]*$/, '');          // /<ключ>/
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var T = window.TEST = { results: [], done: false, log: [] };
  var frame = null, w = null, sent = [];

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
    proto.send = function (s) { try { sent.push(JSON.parse(s)); } catch (e) { } return send.apply(this, arguments); };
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
  function ins() { return sent.filter(function (m) { return m.t === 'in'; }); }
  function cmds(op) { return sent.filter(function (m) { return m.t === 'cmd' && (!op || m.op === op); }); }
  function pe(el, type, x, y, id) {
    el.dispatchEvent(new w.PointerEvent(type, { pointerId: id || 5, pointerType: 'touch', isPrimary: (id || 5) === 5, bubbles: true, cancelable: true,
      clientX: x, clientY: y, button: 0, buttons: type === 'pointerup' || type === 'pointercancel' ? 0 : 1 }));
  }
  function mid(el) { var r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2, r: r }; }
  function tap(el) { var c = mid(el); pe(el, 'pointerdown', c.x, c.y); pe(el, 'pointerup', c.x, c.y); }
  function key(label) { return $$('#scr-pad .full-kb .k').filter(function (k) { return k.textContent === label || k.getAttribute('aria-label') === label; })[0]; }
  // Ждать, пока подставной ввод получит нужное; do/inputs отдаёт и очищает.
  async function waitInputs(pred, what) {
    var got = [], t0 = Date.now();
    while (Date.now() - t0 < 3000) {
      var r = await ctl('inputs');
      got = got.concat(r.list);
      if (pred(got)) return got;
      await sleep(80);
    }
    throw new Error('не дождался: ' + what + ' — ' + got.join(','));
  }
  var paired = function () { return w.Link && w.Link.state && w.Link.state.guest === false && w.Link.status === 'online'; };
  async function openPage(page) {
    w.Grid.go(page);
    await until(function () { return w.Grid.page() === page && $('.pg[data-page="' + page + '"]'); }, 3000, 'страница ' + page);
    await sleep(60);
  }
  function tile(id) { return $('.m[data-id="' + id + '"]'); }

  async function start(rights) {
    var d = await ctl('demo5');
    check('do/demo5', d.ok, JSON.stringify(d));
    await ctl('rights-' + rights);
    await ctl('tasks-reset');
    localStorage.setItem(KEY, (await ctl('token')).token);
    localStorage.setItem(PAGE_KEY, 'p5');
    await load();
    await until(function () { return paired() && w.Grid && w.Grid.layout && tile('pad'); }, 6000, 'сетка с плитками-входами');
    await openPage('p5');
  }

  var tests = [];
  function test(name, fn) { tests.push({ name: name, fn: fn }); }

  test('плитки-входы: тачпад, файлы, диспетчер; без прав — приглушены', async function () {
    await start(1);
    check('три плитки', tile('pad') && tile('fls') && tile('tsk'));
    check('без прав — приглушены', tile('pad').classList.contains('nr') && tile('tsk').classList.contains('nr'));
    tile('pad').click();
    await sleep(150);
    check('без права тачпад не открывается', !w.TouchpadScreen.isOpen() && cmds('input.start').length === 0);
    await ctl('rights-255');
    await until(function () { return !tile('pad').classList.contains('nr'); }, 2000, 'права пришли');
  });

  test('тачпад: открытие — сеанс, движение, щелчки, прокрутка, кнопки мыши', async function () {
    await ctl('inputs');
    tile('pad').click();
    await until(function () { return w.TouchpadScreen.state().on; }, 3000, 'сеанс input.start');
    check('экран открыт, подписка пустая', w.TouchpadScreen.isOpen() && !$('#scr-pad').hidden && w.Grid.topics().length === 0, JSON.stringify(w.Grid.topics()));
    check('канал в шапке — «по кабелю»', $('#scr-pad .hdr .r').textContent.indexOf('кабел') >= 0);
    var s = $('#pad-surf'), c = mid(s);
    pe(s, 'pointerdown', c.x, c.y);
    for (var i = 1; i <= 6; i++) { pe(s, 'pointermove', c.x + i * 12, c.y + i * 5); await sleep(20); }
    pe(s, 'pointerup', c.x + 72, c.y + 30);
    var got = await waitInputs(function (g) { return g.some(function (x) { return /^move /.test(x); }); }, 'движение');
    await sleep(250);
    got = got.concat((await ctl('inputs')).list);
    var dx = got.filter(function (x) { return /^move /.test(x); }).reduce(function (a, x) { return a + +x.split(' ')[1].split(',')[0]; }, 0);
    check('движение вправо (с ускорением)', dx >= 72, got.join(','));
    check('смещение за сообщение — не больше ±200', ins().filter(function (m) { return m.m; }).every(function (m) { return Math.abs(m.m[0]) <= 200 && Math.abs(m.m[1]) <= 200; }));
    tap(s);
    await waitInputs(function (g) { return g.join(',').indexOf('btn 0 down,btn 0 up') >= 0; }, 'касание — левый щелчок');
    pe(s, 'pointerdown', c.x, c.y, 5); pe(s, 'pointerdown', c.x + 30, c.y, 6); pe(s, 'pointerup', c.x, c.y, 5); pe(s, 'pointerup', c.x + 30, c.y, 6);
    await waitInputs(function (g) { return g.join(',').indexOf('btn 1 down,btn 1 up') >= 0; }, 'два пальца — правая кнопка');
    pe(s, 'pointerdown', c.x, c.y, 5); pe(s, 'pointerdown', c.x + 30, c.y, 6);
    for (var j = 1; j <= 5; j++) { pe(s, 'pointermove', c.x, c.y + j * 15, 5); pe(s, 'pointermove', c.x + 30, c.y + j * 15, 6); await sleep(20); }
    pe(s, 'pointerup', c.x, c.y + 75, 5); pe(s, 'pointerup', c.x + 30, c.y + 75, 6);
    await waitInputs(function (g) { return g.some(function (x) { return /^wheel -/.test(x); }); }, 'два пальца вниз — прокрутка');
    var lb = $('#pad-left');
    pe(lb, 'pointerdown', mid(lb).x, mid(lb).y, 9);
    await waitInputs(function (g) { return g.indexOf('btn 0 down') >= 0; }, 'левая нажата');
    await sleep(1500);
    var mean = await ctl('inputs');
    check('пока держат — hb, ПК не отпускает сам', mean.list.indexOf('btn 0 up') < 0 && ins().some(function (m) { return m.hb; }), mean.list.join(','));
    pe(lb, 'pointerup', mid(lb).x, mid(lb).y, 9);
    await waitInputs(function (g) { return g.indexOf('btn 0 up') >= 0; }, 'левая отпущена');
  });

  test('клавиатура: текст, Ctrl залипает (Ctrl+С = Ctrl+C), Win одним касанием, стрелки', async function () {
    await ctl('inputs');
    key('й').dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    await waitInputs(function (g) { return g.indexOf('char й') >= 0; }, 'буква — текстом');
    var ctrl = $$('#scr-pad .full-kb [data-mod="ctrl"]')[0];
    ctrl.dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    check('Ctrl залип (кирпичный)', ctrl.classList.contains('hold') && w.TouchpadScreen.state().mods.join() === 'ctrl');
    key('с').dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    await waitInputs(function (g) { return g.join(',').indexOf('key 11 down,key 43 down,key 43 up,key 11 up') >= 0; }, 'Ctrl+С → Ctrl+C');
    check('после сочетания Ctrl отпущен', !ctrl.classList.contains('hold'));
    var win = $$('#scr-pad .full-kb [data-mod="win"]')[0];
    win.dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    win.dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    await waitInputs(function (g) { return g.join(',').indexOf('key 5B down,key 5B up') >= 0; }, 'Win, Win — нажать Win');
    $$('#scr-pad .full-kb .k.ar')[0].dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    $$('#scr-pad .full-kb .k.ar')[0].dispatchEvent(new w.PointerEvent('pointerup', { bubbles: true, cancelable: true }));
    await waitInputs(function (g) { return g.join(',').indexOf('key 25 down,key 25 up') >= 0; }, 'стрелка влево');
    var fnb = $$('#scr-pad .full-kb .k').filter(function (k) { return k.textContent === 'F1–F12'; })[0];
    fnb.dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    check('F1–F12 вместо цифр', key('F5') && !key('5'));
    fnb.dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    // Окно администратора впереди (подставное): клавиши не идут, на экране — заметка, сеанс продолжается.
    await ctl('guard-keys'); await ctl('inputs');
    key('ж').dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    await until(function () { return w.TouchpadScreen.state().note; }, 3000, 'заметка «окно администратора»');
    var g = await ctl('inputs');
    check('в окно администратора текст не ушёл, сеанс идёт', g.list.indexOf('char ж') < 0 && w.TouchpadScreen.state().on, g.list.join(','));
    await ctl('guard-off');
    $('#pad-kb').click();
    check('«Скрыть клавиатуру» — тачпад больше', $('#scr-pad .full-kb').hidden && !$('#scr-pad').classList.contains('kb-on'));
    $('#pad-kb').click();
  });

  test('клавиатура: «стереть» с повтором останавливается отпусканием, даже если ряд перестроен под пальцем (1.6.1)', async function () {
    check('клавиатура видна', !$('#scr-pad .full-kb').hidden);
    var sh = key('Shift');
    sh.dispatchEvent(new w.PointerEvent('pointerdown', { bubbles: true, cancelable: true }));
    check('Shift залип', w.TouchpadScreen.state().shift === true);
    var bk = key('Bksp'), c = mid(bk);
    pe(bk, 'pointerdown', c.x, c.y, 7);
    await sleep(700);
    check('держат — повтор идёт', w.TouchpadScreen.state().repeat === true);
    var nb = key('Bksp');
    check('ряд перестроен под пальцем (Shift отпущен)', nb && nb !== bk && !bk.isConnected);
    pe(nb, 'pointerup', c.x, c.y, 7);                  // «отпускание» приходит уже на новую клавишу
    check('отпустили — повтор кончился', w.TouchpadScreen.state().repeat === false);
    await sleep(100);
    await ctl('inputs');
    await sleep(400);
    var g = await ctl('inputs');
    check('после отпускания «стереть» больше не уходит', !g.list.some(function (x) { return /^key 0?8 /.test(x); }), g.list.join(','));
    pe(key('Bksp'), 'pointerdown', c.x, c.y, 8);
    await sleep(600);
    // страница видна: повтор идёт дальше (во фрейме скрытой вкладки это событие закрыло бы экран — тогда не шлём)
    if (w.document.visibilityState === 'visible') w.document.dispatchEvent(new w.Event('visibilitychange'));
    check('повтор снова идёт', w.TouchpadScreen.state().repeat === true);
    w.dispatchEvent(new w.Event('blur'));
    check('окно потеряло фокус — повтор кончился', w.TouchpadScreen.state().repeat === false);
    pe(key('Bksp'), 'pointerup', c.x, c.y, 8);
  });

  test('тачпад горизонтально: справа кнопки, модификаторы и стрелки; клавиатура — поверх', async function () {
    size(844, 390);
    // Поворот приходит с отрисовкой: во фрейме скрытой вкладки — с задержкой.
    await until(function () { return $('#scr-pad').classList.contains('land'); }, 8000, 'поворот');
    check('шапки нет, мини-клавиши видны, полная клавиатура скрыта', getComputedStyle($('#scr-pad .hdr')).display === 'none'
      && getComputedStyle($('#scr-pad .kb.mini')).display !== 'none' && $('#scr-pad .full-kb').hidden);
    var pad = $('#scr-pad .padw').getBoundingClientRect();
    check('тачпад — больше половины ширины', pad.width > 844 * 0.5, pad.width);
    $('#pad-kb').click();
    check('«Клавиатура» — полная поверх тачпада', !$('#scr-pad .full-kb').hidden);
    $('#pad-kb').click();
    size(390, 844);
    await until(function () { return !$('#scr-pad').classList.contains('land'); }, 8000, 'обратно');
  });

  test('обрыв связи — ПК отпускает зажатое сам; «Стоп» на ПК — сеанс кончен, право снято', async function () {
    await ctl('inputs');
    var lb = $('#pad-left');
    pe(lb, 'pointerdown', mid(lb).x, mid(lb).y, 9);
    await waitInputs(function (g) { return g.indexOf('btn 0 down') >= 0; }, 'левая нажата');
    await ctl('drop');
    await waitInputs(function (g) { return g.indexOf('btn 0 up') >= 0; }, 'обрыв — отпущено на ПК');
    pe(lb, 'pointercancel', mid(lb).x, mid(lb).y, 9);
    await until(function () { return paired() && w.TouchpadScreen.state().on; }, 6000, 'после переподключения — новый сеанс');
    var r = await ctl('input-stop');
    check('Стоп снял право у телефона', r.n === 1);
    await until(function () { return !w.TouchpadScreen.isOpen(); }, 3000, 'экран закрыт (право снято)');
    check('плитка приглушена', tile('pad').classList.contains('nr'));
    await ctl('rights-255');
  });

  test('диспетчер: тяжёлые сверху, Chrome одной строкой, системные скрыты, Пульс ПК с замком', async function () {
    await until(function () { return !tile('tsk').classList.contains('nr'); }, 2000, 'права');
    await until(function () { return $$('.m[data-id="tsk"] .li').length === 4; }, 5000, 'плитка: 4 самые тяжёлые');
    tile('tsk').click();
    await until(function () { return w.TasksScreen.isOpen() && $$('#scr-tasks .trow').length > 5; }, 5000, 'строки');
    check('подписка — только tasks', w.Grid.topics().join() === 'tasks', w.Grid.topics().join());
    // Первый снимок — без процентов (нужны два замера); ждём второй.
    await until(function () { return $('#scr-tasks .trow').getAttribute('data-id') === 'cs2.exe'; }, 5000, 'CS2 — сверху (18 %)');
    var ids = $$('#scr-tasks .trow').map(function (r) { return r.getAttribute('data-id'); });
    check('системные скрыты', ids.indexOf('svchost.exe') < 0 && ids.indexOf('system') < 0, ids.join());
    var chrome = $('#scr-tasks .trow[data-id="chrome.exe"]');
    check('Chrome — одна строка, 14 процессов', chrome && $('.hint', chrome).textContent.indexOf('14') >= 0, chrome && $('.hint', chrome).textContent);
    var me = $('#scr-tasks .trow[data-id="pulsepc.exe"]');
    check('Пульс ПК — внизу с замком, без «Закрыть»', me && me.classList.contains('lock') && !$('.pill', me) && ids[ids.length - 1] === 'pulsepc.exe');
    $('#tasks-mem').click();
    ids = $$('#scr-tasks .trow').map(function (r) { return r.getAttribute('data-id'); });
    check('«Память» — Chrome сверху (3 ГБ)', ids[0] === 'chrome.exe', ids.join());
    $('#tasks-cpu').click();
  });

  test('диспетчер: «Закрыть» — WM_CLOSE; нет окна — лист «Завершить», завершено подставным', async function () {
    $('#scr-tasks .trow[data-id="discord.exe"] .pill').click();
    await until(function () { return w.TasksScreen.sheet(); }, 3000, 'лист «нет окна»');
    check('вопрос про Discord', /Discord/.test(w.TasksScreen.sheet()), w.TasksScreen.sheet());
    $('#kill-go').click();
    await until(function () { return ctl('tasks-done').then(function (r) { T.td = r; }) && T.td && T.td.killed.indexOf(1400) >= 0; }, 3000, 'завершён подставным');
    await until(function () { return !$('#scr-tasks .trow[data-id="discord.exe"]'); }, 5000, 'Discord пропал из списка');
    $('#scr-tasks .trow[data-id="chrome.exe"] .pill').click();
    await until(function () { return ctl('tasks-done').then(function (r) { T.td = r; }) && T.td.closed.indexOf('chrome.exe') >= 0; }, 3000, 'WM_CLOSE Chrome');
    await until(function () { return w.TasksScreen.sheet(); }, 5000, 'не закрылась за 3 с — лист');
    $('#kill-cancel').click();
    check('«Отмена» — ничего не завершено', T.td.killed.length === 1);
    var v = await w.Link.cmd('tasks.kill', { id: 'explorer.exe', confirm: true });
    check('проводник — второй вопрос', v && v.confirm && v.explorer, JSON.stringify(v));
    var err = null;
    try { await w.Link.cmd('tasks.kill', { id: 'pulsepc.exe', confirm: true }); } catch (e) { err = e; }
    check('Пульс ПК — отказ', err && err.code === 'server', err && err.message);
    w.TasksScreen.close();
    await until(function () { return w.Grid.topics().indexOf('tasks') >= 0; }, 2000, 'подписка вернулась к плиткам');
  });

  test('файлы и буфер: «Забрать» — буфер ПК, «В буфер ПК», отданное на ПК', async function () {
    var o = await ctl('offer');
    check('отдано на ПК', o.n >= 2, JSON.stringify(o));
    tile('fls').click();
    await until(function () { return w.FilesScreen.isOpen() && $$('#files-offers .frow').length >= 2; }, 4000, 'отданные файлы видны');
    check('огонёк плитки — с ПК что-то ждёт', $('.m[data-id="fls"] .led').classList.contains('on'));
    check('папка — «в …»', /в |to /.test($('#scr-files .blk.sys .t span').textContent), $('#scr-files .blk.sys .t span').textContent);
    check('буфер ПК не показан до нажатия', w.FilesScreen.clip() === null && $('#files-clip').classList.contains('empty'));
    var copied = null;
    var chan = 'cable-open';
    w.PulseAndroid = { copy: function (t) { copied = t; return true; }, download: function (u, n) { T.dl = { u: u, n: n }; return true; }, channel: function () { return chan; } };
    var links0 = cmds('files.link').length;
    var row0 = $$('#files-offers .frow')[0];
    row0.querySelector('.pill').click();
    var hint0 = row0.querySelector('.hint'), said = hint0.classList.contains('bad') && hint0.textContent === w.FilesScreen.t('appOnly');
    await sleep(200);
    check('приложение по кабелю без проверки — «доступно по кабелю с шифрованием…», ссылка не берётся',
      cmds('files.link').length === links0 && said, hint0.textContent);
    chan = 'cable-tls';
    $('#files-take').click();
    await until(function () { return w.FilesScreen.clip(); }, 3000, 'clip.get');
    var pcClip = (await ctl('clip')).text;
    check('текст буфера ПК — на экране и в буфере телефона', $('#files-clip').textContent.indexOf(pcClip) === 0 && copied === pcClip && w.FilesScreen.clip() === pcClip);
    $('#files-text').value = 'с телефона: Ёлка';
    $('#files-send').click();
    await until(function () { return ctl('clip').then(function (r) { T.clip = r.text; }) && T.clip === 'с телефона: Ёлка'; }, 3000, 'clip.set');
    $$('#files-offers .frow')[0].querySelector('.pill').click();
    await until(function () { return T.dl; }, 3000, 'files.link → мост download');
    var r1 = await fetch(base + T.dl.u, { cache: 'no-store' }), body = await r1.text();
    var r2 = await fetch(base + T.dl.u, { cache: 'no-store' });
    check('ссылка отдаёт файл один раз', r1.status === 200 && /bind q/.test(body) && r2.status === 404, r1.status + '/' + r2.status);
  });

  test('файлы: загрузка с телефона потоком, без перезаписи «(2)», отмена', async function () {
    var data = new Uint8Array(400000);
    for (var i = 0; i < data.length; i++) data[i] = i % 251;
    // Имя каждый прогон своё: проба живёт дольше одного прогона, а папка пробы не чистится.
    var nm = 'клип ' + Date.now() + '.mp4', nm2 = nm.replace('.mp4', ' (2).mp4');
    w.FilesScreen.upload(new w.File([data], nm));
    await until(function () { return w.FilesScreen.uploads()[0].state === 'done'; }, 8000, 'загрузка готова');
    w.FilesScreen.upload(new w.File([data.slice(0, 1000)], nm));
    await until(function () { return w.FilesScreen.uploads()[0].state === 'done'; }, 8000, 'вторая готова');
    check('второе имя — «(2)»', w.FilesScreen.uploads()[0].name === nm2, JSON.stringify(w.FilesScreen.uploads()[0]));
    check('галочка — на ПК', $$('#files-ups .frow .okc').length === 2);
    var f = await ctl('files');
    check('оба файла в папке пробы', f.list.indexOf(nm) >= 0 && f.list.indexOf(nm2) >= 0, f.list.join());
    var big = new Uint8Array(60 * 1024 * 1024);
    w.FilesScreen.upload(new w.File([big], 'большой.bin'));
    await until(function () { return w.FilesScreen.uploads()[0].state === 'run'; }, 3000, 'идёт');
    $('#files-ups .frow .mute').click();
    await until(function () { return w.FilesScreen.uploads()[0].state === 'canceled'; }, 3000, 'отменено');
    await sleep(600);
    f = await ctl('files');
    check('отменённое не осталось на ПК (и .part тоже)', f.list.indexOf('большой.bin') < 0 && !f.list.some(function (n) { return /\.part$/.test(n); }), f.list.join());
    w.FilesScreen.close();
  });

  test('строки ru и en полные (тачпад, диспетчер, файлы)', async function () {
    var m = w.TouchpadScreen.missing().concat(w.TasksScreen.missing(), w.FilesScreen.missing());
    check('ключи ru = en', m.length === 0, m.join(', '));
  });

  async function run() {
    var fails = 0;
    await ctl('reset');
    for (var i = 0; i < tests.length; i++) {
      var t = tests[i], t0 = Date.now();
      try { await t.fn(); T.results.push({ name: t.name, ok: true }); log('OK   ' + t.name + ' (' + (Date.now() - t0) + ' мс)'); }
      catch (e) { fails++; T.results.push({ name: t.name, ok: false, error: String(e.message || e) }); log('FAIL ' + t.name + ' — ' + (e.message || e)); }
    }
    try { if (w && w.TouchpadScreen) w.TouchpadScreen.close(); } catch (e) { }
    T.done = true;
    sum.textContent = fails ? 'FAIL ' + fails + ' из ' + tests.length : 'OK ' + tests.length;
    sum.className = fails ? 'bad' : 'ok';
    document.title = sum.textContent;
    try { if (frame) size(390, 844); } catch (e) { }
  }

  // Снимки (не тесты): ?shot=pad|files|tasks|kill[&land=1] — фрейм на всё окно.
  async function shot(kind, land) {
    document.body.style.margin = '0';
    sum.hidden = true; out.hidden = true;
    box.style.cssText = 'float:none;margin:0';
    await ctl('reset');
    await start(255);
    frame.style.display = 'block';
    if (land) size(844, 390);
    if (kind === 'pad') { tile('pad').click(); await until(function () { return w.TouchpadScreen.state().on; }, 3000, 'тачпад'); $$('#scr-pad [data-mod="ctrl"]').forEach(function (x) { x.classList.add('hold'); }); }
    if (kind === 'files') {
      await ctl('offer');
      w.PulseAndroid = { copy: function () { return true; }, channel: function () { return 'cable-tls'; } };
      tile('fls').click();
      await until(function () { return $$('#files-offers .frow').length >= 2; }, 4000, 'файлы');
      $('#files-take').click();
      await until(function () { return w.FilesScreen.clip(); }, 3000, 'буфер');
      w.FilesScreen.upload(new w.File([new Uint8Array(2400000)], 'скриншот 23-38.png'));
      await until(function () { return w.FilesScreen.uploads()[0].state === 'done'; }, 8000, 'загрузка');
    }
    if (kind === 'tasks' || kind === 'kill') {
      tile('tsk').click();
      // headless Edge — виртуальное время: ждём настоящие 0,5 с запросом к пробе, пока не придут строки с процентами.
      for (var n = 0; n < 12 && !($$('#scr-tasks .trow').length > 5 && $('#scr-tasks .trow').getAttribute('data-id') === 'cs2.exe'); n++) await ctl('sleep');
      if (kind === 'kill') { $('#scr-tasks .trow[data-id="discord.exe"] .pill').click(); await until(function () { return w.TasksScreen.sheet(); }, 3000, 'лист'); }
    }
    await sleep(900);
    document.title = 'shot ready';
    T.done = true;
  }
  var sm = /[?&]shot=(\w+)/.exec(location.search);
  if (sm) shot(sm[1], /[?&]land=1/.test(location.search)); else run();
})();
