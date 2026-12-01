// Тесты связи и экранов страницы панели (задача 2 плана 2). Гоняются в браузере против --panel-probe-server.
// Итог: заголовок «OK n» или «FAIL k из n», подробности — в <pre id="out"> и в window.TEST.
(function () {
  'use strict';
  var KEY = 'pulsepc.token';
  var base = location.pathname.replace(/p\/test\/[^/]*$/, '');          // /<ключ>/
  var wsUrl = 'ws://' + location.host + base + 'ws';
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var T = window.TEST = { results: [], done: false, log: [] };
  var frame = null, w = null;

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
  function el(id) { return w.document.getElementById(id); }
  function vis(id) { var e = el(id); return !!e && !e.hidden && e.getClientRects().length > 0; }
  function text(id) { var e = el(id); return e ? e.textContent.trim() : ''; }
  function store() { try { return localStorage.getItem(KEY); } catch (e) { return null; } }
  function load(hash) {
    return new Promise(function (res) {
      if (frame) frame.remove();
      frame = document.createElement('iframe');
      frame.className = 'phone';
      frame.onload = function () { w = frame.contentWindow; res(w); };
      frame.src = base + (hash || '');
      box.appendChild(frame);
    });
  }
  // Ещё одно соединение тем же ключом (как вторая вкладка): hello, ждём state.
  function sock(token) {
    return new Promise(function (res, rej) {
      var s = new WebSocket(wsUrl);
      s.onopen = function () { s.send(JSON.stringify({ t: 'hello', token: token })); };
      s.onmessage = function () { res(s); };
      s.onclose = function (e) { rej(new Error('второе соединение закрыто ' + e.code)); };
    });
  }
  function counter(topic) { var c = { n: 0 }; w.Link.on('patch', function (t) { if (t === topic) c.n++; }); return c; }
  var guest = function () { return w.Link && w.Link.state && w.Link.state.guest === true && w.Link.status === 'online'; };
  var paired = function () { return w.Link && w.Link.state && w.Link.state.guest === false && w.Link.status === 'online'; };

  var tests = [];
  function test(name, fn) { tests.push({ name: name, fn: fn }); }

  test('гость: без ключа — state guest, лист «Запросить управление», имя ПК сверху, идут показатели', async function () {
    try { localStorage.removeItem(KEY); } catch (e) { }
    await load();
    await until(guest, 5000, 'state guest');
    check('режим guest', w.Link.mode === 'guest', w.Link.mode);
    await until(function () { return vis('sheet-guest'); }, 2000, 'лист гостя');
    check('имя ПК в state', typeof w.Link.state.host === 'string' && w.Link.state.host.length > 0, w.Link.state.host);
    check('имя ПК сверху', text('top-name') === w.Link.state.host, text('top-name'));
    check('имя ПК в заголовке листа', text('guest-title').indexOf(w.Link.state.host) >= 0, text('guest-title'));
    check('нет «нет связи»', !vis('ban-offline'));
    var pc = counter('pc');
    await until(function () { return pc.n >= 1; }, 4000, 'patch pc');
  });

  test('гость: команда — отказ с текстом компьютера', async function () {
    var e = await w.Link.cmd('apps', {}).then(function () { return null; }, function (x) { return x; });
    check('отказ', e && e.code === 'server' && e.message.length > 0, e && (e.code + ' ' + e.message));
  });

  test('язык: строки ru и en полные, en переводит экран', async function () {
    check('ключи ru = en', w.App.missing().length === 0, w.App.missing().join(', '));
    w.App.setLang('en');
    check('кнопка по-английски', text('pair-go') === 'Request control', text('pair-go'));
    w.App.setLang('ru');
    check('кнопка по-русски', text('pair-go') === 'Запросить управление', text('pair-go'));
  });

  test('4401: неверный ключ стирается, страница входит гостем и предлагает сопряжение', async function () {
    localStorage.setItem(KEY, 'bogus-token-123456');
    await load();
    await until(guest, 6000, 'гость после 4401');
    check('ключ стёрт', store() === null, store());
    await until(function () { return vis('sheet-guest'); }, 2000, 'лист сопряжения');
  });

  test('сопряжение: отмена возвращает лист, «Отклонить» на ПК — экран отказа', async function () {
    el('pair-name').value = 'Отмена';
    el('pair-go').click();
    await until(function () { return vis('scr-wait'); }, 4000, 'экран ожидания');
    el('wait-cancel').click();
    await until(function () { return vis('sheet-guest') && !vis('scr-wait'); }, 2000, 'лист после отмены');
    await ctl('deny');
    el('pair-name').value = 'Отказ';
    el('pair-go').click();
    await until(function () { return vis('scr-wait'); }, 4000, 'экран ожидания');
    await ctl('deny');
    await until(function () { return vis('scr-result'); }, 5000, 'экран отказа');
    check('гость остаётся', guest());
    el('result-close').click();
    await until(function () { return !vis('scr-result'); }, 2000, 'закрыть отказ');
  });

  test('сопряжение: код из 4 цифр совпадает с ПК; после «Разрешить» ключ сохранён, state с правами', async function () {
    w.App.askControl();
    el('pair-name').value = 'Тест страницы';
    el('pair-go').click();
    await until(function () { return vis('scr-wait'); }, 4000, 'экран ожидания');
    var code = Array.prototype.map.call(el('wait-code').children, function (s) { return s.textContent; }).join('');
    check('4 цифры', /^\d{4}$/.test(code), code);
    var p = await ctl('pending');
    check('тот же код на ПК', p.codes.indexOf(code) >= 0, JSON.stringify(p));
    check('имя телефона на ПК', p.names.indexOf('Тест страницы') >= 0, JSON.stringify(p));
    await ctl('approve');
    await until(function () { return store(); }, 6000, 'ключ сохранён');
    await until(paired, 6000, 'state с ключом');
    check('права — число, раскладка есть', typeof w.Link.state.rights === 'number' && !!w.Link.state.layout);
    check('режим paired', w.Link.mode === 'paired', w.Link.mode);
    await until(function () { return !vis('scr-wait') && !vis('sheet-guest'); }, 2000, 'экраны сопряжения закрыты');
  });

  test('#t= из приложения Android: ключ сохраняется, адрес очищается, вход с ключом', async function () {
    var tok = store();
    localStorage.removeItem(KEY);
    await load('#t=' + encodeURIComponent(tok));
    await until(paired, 6000, 'вход по #t=');
    check('ключ в localStorage', store() === tok);
    check('адрес без ключа', w.location.hash === '', w.location.hash);
  });

  test('set: seq растёт от state.seq, приходит setack', async function () {
    var acks = [];
    w.Link.on('setack', function (m) { acks.push(m); });
    var s0 = w.Link.state.seq;
    w.Link.set('test:nope', 0.5);
    await until(function () { return acks.length > 0; }, 3000, 'setack');
    check('seq = state.seq + 1', acks[0].seq === s0 + 1, acks[0].seq + ' / ' + s0);
  });

  test('обрыв: переподключение ≤ 8 с и полный state; 4408 — тоже', async function () {
    var states = 0;
    w.Link.on('state', function () { states++; });
    var t0 = Date.now();
    await ctl('drop');
    await until(function () { return states >= 1 && paired(); }, 8000, 'state после обрыва');
    var dt = Date.now() - t0;
    check('≤ 8 с', dt <= 8000, dt + ' мс');
    check('state полный', !!w.Link.state.layout && typeof w.Link.state.rights === 'number');
    states = 0;
    await ctl('close-4408');
    await until(function () { return states >= 1 && paired(); }, 8000, 'state после 4408');
  });

  test('короткий обрыв < 1,5 с — «нет связи» не появляется', async function () {
    var seen = false, iv = setInterval(function () { if (vis('ban-offline') || w.Link.status === 'offline') seen = true; }, 20);
    await ctl('drop');
    await until(paired, 3000, 'вернулись');
    await sleep(1700);
    clearInterval(iv);
    check('баннер не мигнул', !seen);
  });

  test('долгий обрыв — «нет связи» не раньше 1,5 с; команды сразу отказ; после возврата баннер уходит', async function () {
    await ctl('refuse-3500');
    var t0 = Date.now();
    await ctl('drop');
    var at = await until(function () { return vis('ban-offline') && Date.now(); }, 4000, 'баннер «нет связи»');
    check('не раньше 1,5 с', at - t0 >= 1400, (at - t0) + ' мс');
    check('статус offline', w.Link.status === 'offline', w.Link.status);
    check('сверху «нет связи»', vis('top') && el('top').classList.contains('down'));
    check('попытка в баннере', /\d/.test(text('offline-try')), text('offline-try'));
    var e = await w.Link.cmd('apps', {}).then(function () { return null; }, function (x) { return x; });
    check('команда без связи — сразу отказ', e && e.code === 'offline', e && e.code);
    check('ползунок без связи не копится', w.Link.set('test:nope', 0.1) === false);
    await until(paired, 12000, 'связь вернулась');
    await until(function () { return !vis('ban-offline'); }, 1000, 'баннер ушёл');
  });

  test('живое соединение: online/возврат на страницу — ping, соединение не рвётся', async function () {
    var opens = w.Link.stats.opens;
    w.dispatchEvent(new Event('online'));
    w.document.dispatchEvent(new Event('visibilitychange'));
    await sleep(2200);
    check('та же связь', w.Link.stats.opens === opens && paired(), w.Link.stats.opens + ' / ' + opens + ' ' + w.Link.status);
  });

  test('тихий обрыв (сокет «открыт», ПК молчит): online → через ≤ 1,5 с новое соединение и state; отправленная команда — lost, не timeout', async function () {
    var states = 0, opens = w.Link.stats.opens;
    w.Link.on('state', function () { states++; });
    await ctl('mute');
    var t0 = Date.now();
    var p = w.Link.cmd('apps', {}).then(function () { return null; }, function (x) { return x; });
    w.dispatchEvent(new Event('online'));
    var e = await p;
    var dt = Date.now() - t0;
    check('команда — lost', e && e.code === 'lost', e && e.code);
    check('lost быстрее тайм-аута', dt < 4000, dt + ' мс');
    await until(function () { return states >= 1 && paired(); }, 5000, 'новый state после тихого обрыва');
    check('открыто новое соединение', w.Link.stats.opens === opens + 1, w.Link.stats.opens + ' / ' + opens);
  });

  test('строки: «$» и «{1}» в имени выводятся как есть', async function () {
    var s = w.App.t('guestTitle', '$& {1} $1');
    check('без подстановок', s === 'Пульс ПК на $& {1} $1', s);
  });

  test('4409: новое соединение того же телефона — страница не переподключается, «Открыть здесь» возвращает', async function () {
    var tok = store(), opens = w.Link.stats.opens;
    var a = await sock(tok), b = await sock(tok);
    await until(function () { return w.Link.status === 'replaced'; }, 4000, 'статус replaced');
    await until(function () { return vis('ban-replaced'); }, 1000, 'баннер «открыта в другом месте»');
    await sleep(2500);
    check('нет новых попыток', w.Link.stats.opens === opens, w.Link.stats.opens + ' / ' + opens);
    a.close(); b.close();
    await sleep(300);
    el('replaced-go').click();
    await until(paired, 5000, 'снова на связи');
    check('баннер ушёл', !vis('ban-replaced'));
  });

  test('4403: управление выключено — вход гостем, показатели идут, баннер; включили — снова с ключом', async function () {
    var pc = counter('pc');
    try {
      await ctl('off');
      await until(function () { return w.Link.mode === 'off' && guest(); }, 6000, 'гость после 4403');
      check('ключ не стёрт', !!store());
      check('вход без ключа', w.Link.stats.lastToken === false);
      await until(function () { return vis('ban-off'); }, 1000, 'баннер «управление выключено»');
      var n0 = pc.n;
      await until(function () { return pc.n >= n0 + 2; }, 5000, 'показатели идут');
    } finally { await ctl('on'); }
    await until(function () { return w.Link.mode === 'paired' && paired(); }, 15000, 'снова с ключом');
    check('баннер ушёл', !vis('ban-off'));
  });

  test('вид: 390×844, Geologica, фон стойки', async function () {
    var cs = w.getComputedStyle(w.document.body);
    check('шрифт Geologica', /Geologica/.test(cs.fontFamily), cs.fontFamily);
    check('фон чёрный', cs.backgroundColor === 'rgb(0, 0, 0)', cs.backgroundColor);
    await w.document.fonts.ready;
    check('шрифт загружен', w.document.fonts.check('500 16px Geologica', 'Пульс'));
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
    try { await ctl('deny'); } catch (e) { }
  }
  run();
})();
