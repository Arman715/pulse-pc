// Тесты кнопок, громкости, микрофона, вывода и экрана «Громкость» (задача 5 плана 2). Гоняются в браузере против
// --panel-probe-server (звук — заглушка TestAudioBackend, нажатия — RemoteActions.DryRun: на ПК ничего не выполняется).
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
  function tile(id) { return $('.m[data-id="' + id + '"]'); }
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

  test('вход «Пробы», тестовые страницы: кнопки, громкость, микрофон и вывод построены', async function () {
    var d = await ctl('demo');
    check('do/demo', d.ok, JSON.stringify(d.errors));
    await ctl('rights-3');
    await ctl('icons-404');              // значки пока не отдаются — проверка повтора ниже
    var tok = (await ctl('token')).token;
    localStorage.setItem(KEY, tok);
    localStorage.setItem(PAGE_KEY, 'demo');
    await load();
    w.Controls && (w.Controls.ICON_RETRY = [300, 600, 1200]);
    await until(built, 6000, 'сетка построена');
    await open('demo');
    await until(function () { return lastAudio && chOf('CS2'); }, 4000, 'audio с программами');
    // Повторный прогон на той же пробе: звук — как в начале (уровни, без «без звука», вывод — динамики).
    var want = { out: 0.5 }; want[chOf('CS2')] = 0.85; want[chOf('Discord')] = 0.6; want[chOf('Spotify')] = 0.35;
    for (var c of lastAudio.channels) if (c.muted) await w.Link.cmd('audio.mute', { ch: c.ch, on: false });
    if (lastAudio.outputId !== 'o1') await w.Link.cmd('audio.output', { id: 'o1' });
    Object.keys(want).forEach(function (ch) { w.Link.set(ch, want[ch]); });
    await until(function () { return Object.keys(want).every(function (ch) { var x = chan(ch); return x && !x.muted && Math.abs(x.level - want[ch]) < 0.002; }) && lastAudio.outputId === 'o1'; }, 4000, 'звук как в начале');
    check('кнопки: подпись', $('.nm', tile('keys')).textContent === 'Снимок' && $('.nm', tile('sleep')).textContent === 'Сон ПК');
    check('сочетание клавиш — клавиши', $$('.kc span', tile('keys')).map(function (e) { return e.textContent; }).join(' ') === 'Win Shift S');
    check('сон — «держать 1 с»', /держать/.test($('.hint', tile('sleep')).textContent), $('.hint', tile('sleep')).textContent);
    check('программа 2×1 — широкая кнопка', tile('app2').classList.contains('wide-key'));
    check('папка — значки кнопок и число', $$('.fgrid > *', tile('fold')).length === 4 && $('.hint', tile('fold')).textContent === '4');
    check('громкость: фейдеры по размерам', $('.vfd', tile('v12')) && $('.fd', tile('v21')) && $('.fd', tile('v31')) && $('.mute', tile('v31')) && !$('.fd', tile('v1')));
    check('громкость: подписи', $('.lab', tile('v1')).textContent === 'Система' && $('.lab', tile('v12')).textContent === 'Discord' && $('.lab', tile('v21')).textContent === 'CS2');
    await until(function () { return v(tile('v21')) === 85 && v(tile('v12')) === 60; }, 3000, 'уровни из audio (85, 60)');
    check('микрофон — круглая кнопка', !!$('.rb', tile('mic1')));
    check('вывод — подпись устройства', $('.nm', tile('out1')).textContent === 'Динамики', $('.nm', tile('out1')).textContent);
    check('ползунки не листают страницу', ['v1', 'v12', 'v21', 'v31'].every(function (id) { return tile(id).hasAttribute('data-noswipe'); }));
  });

  test('значок: 404 повторяется (5/15/60 с, в тесте быстрее) и потом показывается', async function () {
    var id = w.Grid.layout.pages.filter(function (p) { return p.id === 'demo'; })[0].portrait.filter(function (t) { return t.id === 'app1'; })[0].do.app;
    var img = $('img', tile('app1'));
    check('значок программы — img по /ic/', img && img.getAttribute('src').indexOf('ic/' + id) >= 0, img && img.getAttribute('src'));
    // Значок, которого браузер ещё не видел (в кеше прошлых прогонов его нет): тот же appIcon, что у плиток.
    var fresh = 'u:probe-' + Date.now(), box = w.Controls.kit.appIcon(fresh, 'ap');
    tile('app1').appendChild(box);
    var hits = function (x) { return ctl('icons').then(function (r) { return r.hits[x] || 0; }); };
    check('пока значка нет — нейтральная плашка', box.classList.contains('none') && $('img', box).hidden);
    var h = 0;
    for (var k = 0; k < 120 && h < 2; k++) { h = await hits(fresh); if (h < 2) await sleep(100); }
    check('значок спросили повторно после 404', h >= 2, h);
    check('после 404 — всё ещё плашка', box.classList.contains('none'));
    await ctl('icons-ok');
    await until(function () { var i = $('img', box); return i.complete && i.naturalWidth > 0 && !i.hidden && !box.classList.contains('none'); }, 8000, 'значок показан');
    check('запросов значка ≥ 3', (await hits(fresh)) >= 3);
    box.stop(); box.remove();
    await until(function () { var i = $('img', tile('app1')); return i && i.complete && i.naturalWidth > 0 && !i.hidden; }, 8000, 'значок плитки показан');
  });

  test('кнопка: нажатие → press, «ждём ПК» до ack, на ПК — только DryRun', async function () {
    var before = (await ctl('presses')).list.length;
    sent = [];
    tile('keys').click();
    check('press ушёл', cmds('press').length === 1 && cmds('press')[0].args.tile === 'keys' && cmds('press')[0].args.page === 'demo', JSON.stringify(cmds()));
    check('ждём ПК: огонёк охрой', tile('keys').classList.contains('wait'));
    await until(function () { return !tile('keys').classList.contains('wait'); }, 3000, 'ack');
    var list = (await ctl('presses')).list;
    check('DryRun: keys:win+shift+s', list.length === before + 1 && list[list.length - 1] === 'keys:win+shift+s', JSON.stringify(list));
    tile('keys').click(); tile('keys').click();
    check('пока ждём ответ — повторное нажатие не шлётся', cmds('press').length === 2, cmds('press').length);
    await until(function () { return !tile('keys').classList.contains('wait'); }, 3000, 'ack 2');
  });

  test('удержание: меньше 1 с — press не уходит; 1 с — уходит с подтверждением', async function () {
    var before = (await ctl('presses')).list.length;
    sent = [];
    var el = tile('sleep'), c = mid(el);
    tile('sleep').click();
    check('простое нажатие сна ничего не шлёт', cmds().length === 0);
    pe(el, 'pointerdown', c.x, c.y);
    await sleep(80);
    check('кольцо удержания', el.classList.contains('holding') && !!$('.hring', el));
    await sleep(520);
    pe(el, 'pointerup', c.x, c.y);
    check('кольцо снято', !el.classList.contains('holding'));
    await sleep(700);
    check('удержание 0,6 с: press не ушёл', cmds('press').length === 0, JSON.stringify(cmds()));
    pe(el, 'pointerdown', c.x, c.y); await sleep(300); pe(el, 'pointermove', c.x + 30, c.y); await sleep(900); pe(el, 'pointerup', c.x + 30, c.y);
    check('палец ушёл с плитки — удержание отменено', cmds('press').length === 0);
    await hold(el, 1150);
    await until(function () { return cmds('press').length === 1; }, 2000, 'press после удержания');
    check('press с confirm', cmds('press')[0].args.confirm === true && cmds('press')[0].args.tile === 'sleep', JSON.stringify(cmds('press')[0]));
    await until(function () { return !el.classList.contains('wait'); }, 3000, 'ack');
    var list = (await ctl('presses')).list;
    check('DryRun: pc:sleep (сон не настоящий)', list.length === before + 1 && list[list.length - 1] === 'pc:sleep', JSON.stringify(list));
  });

  test('удержание прерывается, когда страница скрыта (экран погас, другое приложение), и мышь ушла с плитки', async function () {
    var before = (await ctl('presses')).list.length, el = tile('off'), c = mid(el), doc = w.document;
    function hide(on) {
      if (on) Object.defineProperty(doc, 'visibilityState', { configurable: true, get: function () { return 'hidden'; } });
      else delete doc.visibilityState;
    }
    sent = [];
    try {
      pe(el, 'pointerdown', c.x, c.y);
      await sleep(300);
      hide(true); doc.dispatchEvent(new w.Event('visibilitychange'));
      check('скрыта — удержание снято', !el.classList.contains('holding'));
      await sleep(900);
      hide(false); doc.dispatchEvent(new w.Event('visibilitychange'));
      pe(el, 'pointerup', c.x, c.y);
      check('после возврата — press не ушёл', cmds('press').length === 0, JSON.stringify(cmds()));
      pe(el, 'pointerdown', c.x, c.y);
      await sleep(300);
      w.dispatchEvent(new w.Event('pagehide'));
      check('pagehide — удержание снято', !el.classList.contains('holding'));
      w.dispatchEvent(new w.Event('pageshow'));                  // страница «вернулась»: сетка снова слушает
      pe(el, 'pointerup', c.x, c.y);
      pe(el, 'pointerdown', c.x, c.y);
      await sleep(300);
      hide(true);                                             // событие потерялось — проверка в момент срабатывания
      await sleep(900);
      hide(false);
      pe(el, 'pointerup', c.x, c.y);
      check('скрыта к концу секунды — press не ушёл', cmds('press').length === 0, JSON.stringify(cmds()));
      el.dispatchEvent(new w.PointerEvent('pointerdown', { pointerId: 9, pointerType: 'mouse', isPrimary: true, bubbles: true, cancelable: true, clientX: c.x, clientY: c.y, button: 0, buttons: 1 }));
      await sleep(300);
      check('мышью — удержание идёт', el.classList.contains('holding'));
      el.dispatchEvent(new w.PointerEvent('pointerleave', { pointerId: 9, pointerType: 'mouse', bubbles: false, clientX: c.x + 200, clientY: c.y }));
      check('мышь ушла с плитки — удержание снято', !el.classList.contains('holding'));
      await sleep(900);
      check('ничего не ушло', cmds('press').length === 0, JSON.stringify(cmds()));
    } finally { hide(false); }
    check('DryRun не тронут', (await ctl('presses')).list.length === before);
  });

  test('ответ value.confirm → лист подтверждения: «Отмена» ничего не шлёт, подтверждение — press confirm', async function () {
    var real = w.Link.cmd, calls = [];
    w.Link.cmd = function (op, args) {
      calls.push({ op: op, args: args });
      if (op === 'press' && !args.confirm) return Promise.resolve({ text: 'Открыть сайт?', confirm: true });
      return real.call(w.Link, op, args);
    };
    try {
      tile('url').click();
      await until(function () { return !$('#sheet-confirm').hidden; }, 2000, 'лист подтверждения');
      check('текст ПК в листе', $('#confirm-text').textContent === 'Открыть сайт?', $('#confirm-text').textContent);
      $('#confirm-cancel').click();
      check('лист закрыт', $('#sheet-confirm').hidden);
      await sleep(100);
      check('отмена — ничего не ушло', calls.length === 1);
      tile('url').click();
      await until(function () { return !$('#sheet-confirm').hidden; }, 2000, 'лист снова');
      $('#confirm-go').click();
      await until(function () { return calls.length === 3; }, 2000, 'press с подтверждением');
      check('подтверждение — press confirm', calls[2].op === 'press' && calls[2].args.confirm === true && calls[2].args.tile === 'url', JSON.stringify(calls[2]));
      await until(function () { return !tile('url').classList.contains('wait'); }, 3000, 'ack');
    } finally { w.Link.cmd = real; }
  });

  test('страница скрыта посреди перетаскивания: последнее значение уходит, ползунок свободен; лист подтверждения закрыт', async function () {
    var el = tile('v21'), cap = $('.cap', el), slot = $('.slot', el).getBoundingClientRect(), ch = chOf('CS2');
    sent = [];
    var c = mid(cap);
    pe(cap, 'pointerdown', c.x, c.y);
    pe(cap, 'pointermove', c.x - slot.width * 0.2, c.y);
    pe(cap, 'pointermove', c.x - slot.width * 0.3, c.y);       // pointerup «потерян»: страницу прячут
    hide(true);
    await sleep(120);
    check('скрыта: подписка пуста', w.Grid.topics().length === 0, JSON.stringify(w.Grid.topics()) + ' vis=' + w.document.visibilityState);
    var ss = sets(ch);
    check('последнее значение ушло', ss.length > 0 && Math.abs(ss[ss.length - 1].v - (v(el) / 100)) < 0.02, JSON.stringify(ss));
    check('плитка без «drag»', !el.classList.contains('drag'));
    hide(false);
    sent = [];
    c = mid(cap);
    pe(cap, 'pointerdown', c.x, c.y, 6);
    pe(cap, 'pointermove', c.x + slot.width * 0.2, c.y, 6);
    pe(cap, 'pointerup', c.x + slot.width * 0.2, c.y, 6);
    await until(function () { return sets(ch).length > 0; }, 3000, 'после возврата ползунок снова ходит (set ушёл)');
    w.Link.set(ch, 0.85);                                      // как было: следующие проверки считают от 85
    await until(function () { var x = chan(ch); return x && Math.abs(x.level - 0.85) < 0.002; }, 3000, 'громкость CS2 вернулась');
    await sleep(500);
    var real = w.Link.cmd;
    w.Link.cmd = function (op, args) { if (op === 'press' && !args.confirm) return Promise.resolve({ text: 'Открыть сайт?', confirm: true }); return real.call(w.Link, op, args); };
    try {
      tile('url').click();
      await until(function () { return !$('#sheet-confirm').hidden; }, 2000, 'лист подтверждения');
      hide(true);
      check('скрыта: лист подтверждения закрыт', $('#sheet-confirm').hidden);
    } finally { w.Link.cmd = real; hide(false); }
  });

  test('ползунок: 100 движений за 1 с → set не больше 22, последнее значение совпадает и применено', async function () {
    var el = tile('v21'), cap = $('.cap', el), slot = $('.slot', el).getBoundingClientRect(), ch = chOf('CS2');
    sent = [];
    var c = mid(cap), x0 = c.x, t0 = Date.now();
    pe(cap, 'pointerdown', x0, c.y);
    for (var i = 1; i <= 100; i++) {
      pe(cap, 'pointermove', x0 - slot.width * 0.6 * i / 100, c.y);
      var due = t0 + i * 10 - Date.now();
      if (due > 0) await sleep(due);
    }
    pe(cap, 'pointerup', x0 - slot.width * 0.6, c.y);
    var took = Date.now() - t0, ss = sets(ch), lastV = ss.length ? ss[ss.length - 1].v : NaN;
    log('     100 движений за ' + took + ' мс, set: ' + ss.length + ', последнее ' + lastV + ', на плитке ' + v(el));
    check('движения шли около секунды', took < 1500, took);
    check('set не больше 22 и не меньше 10', ss.length <= 22 && ss.length >= 10, ss.length);
    check('последнее отправленное = значение плитки', Math.round(lastV * 100) === v(el) && Math.abs(lastV - 0.25) < 0.02, lastV + ' / ' + v(el));
    check('шапка там же', Math.abs(capX(el) - lastV) < 0.03, capX(el));
    await until(function () { var x = chan(ch); return x && Math.abs(x.level - lastV) < 0.002; }, 3000, 'ПК применил последнее');
    await sleep(500);
    check('после отпускания плитка показывает то же', v(el) === Math.round(lastV * 100), v(el));
  });

  test('входящий patch audio во время перетаскивания не двигает ползунок (и 400 мс после)', async function () {
    var el = tile('v21'), cap = $('.cap', el), slot = $('.slot', el).getBoundingClientRect(), ch = chOf('CS2');
    var c = mid(cap);
    pe(cap, 'pointerdown', c.x, c.y);
    pe(cap, 'pointermove', c.x + slot.width * 0.3, c.y);
    await sleep(80);
    var mine = v(el);
    function fake(level) {
      var a = JSON.parse(JSON.stringify(lastAudio));
      a.channels.forEach(function (x) { if (x.ch === ch) x.level = level; });
      inject({ t: 'patch', topic: 'audio', data: a });
    }
    fake(0.05);
    await sleep(50);
    check('пока палец на ползунке — значение страницы', v(el) === mine && Math.abs(capX(el) - mine / 100) < 0.03, v(el) + ' / ' + mine);
    pe(cap, 'pointerup', c.x + slot.width * 0.3, c.y);
    await sleep(150);
    fake(0.07);
    await sleep(50);
    check('сразу после отпускания (< 400 мс) — тоже', v(el) === mine, v(el) + ' / ' + mine);
    await sleep(450);
    fake(0.09);
    await sleep(50);
    check('потом — снова за ПК', v(el) === 9, v(el));
    // вернуть настоящее значение ПК
    w.Link.set(ch, mine / 100);
    await until(function () { var x = chan(ch); return x && Math.abs(x.level - mine / 100) < 0.002; }, 3000, 'ПК вернул');
  });

  test('поворот посреди перетаскивания: значение не прыгает, последнее уходит', async function () {
    var el = tile('v21'), cap = $('.cap', el), slot = $('.slot', el).getBoundingClientRect(), ch = chOf('CS2');
    var c = mid(cap), start = v(el) / 100, want = Math.min(0.95, start + 0.4);
    sent = [];
    pe(cap, 'pointerdown', c.x, c.y);
    pe(cap, 'pointermove', c.x + slot.width * 0.1, c.y);
    await sleep(10);
    pe(cap, 'pointermove', c.x + slot.width * (want - start), c.y);   // в пределах 50 мс: ещё не отправлено
    var shown = v(el);
    size(844, 390);
    await until(function () { return w.Grid.orient() === 'l' && tile('v21') && tile('v21') !== el; }, 3000, 'перестройка');
    var ss = sets(ch), lastV = ss.length ? ss[ss.length - 1].v : NaN;
    check('последнее значение отправлено', Math.round(lastV * 100) === shown, lastV + ' / ' + shown);
    check('новая плитка показывает значение страницы', v(tile('v21')) === shown, v(tile('v21')) + ' / ' + shown);
    await until(function () { var x = chan(ch); return x && Math.round(x.level * 100) === shown; }, 3000, 'ПК применил');
    await sleep(500);
    check('после 400 мс — то же (ПК применил)', v(tile('v21')) === shown, v(tile('v21')));
    size(390, 844);
    await until(function () { return w.Grid.orient() === 'p' && tile('v21'); }, 3000, 'обратно');
    await sleep(100);
  });

  test('громкость 1×1: провести вверх — громче, касание — без звука', async function () {
    var el = tile('v1'), c = mid(el), was = v(el);
    sent = [];
    pe(el, 'pointerdown', c.x, c.y + 30); pe(el, 'pointermove', c.x, c.y + 10); pe(el, 'pointermove', c.x, c.y - 10); pe(el, 'pointerup', c.x, c.y - 10);
    check('вверх — громче, set out', v(el) > was && sets('out').length > 0, was + ' → ' + v(el));
    await until(function () { return chan('out') && Math.round(chan('out').level * 100) === v(el); }, 3000, 'out применён');
    sent = [];
    pe(el, 'pointerdown', c.x, c.y); pe(el, 'pointerup', c.x, c.y);
    el.click();
    check('касание — audio.mute out', cmds('audio.mute').length === 1 && cmds('audio.mute')[0].args.ch === 'out' && cmds('audio.mute')[0].args.on === true, JSON.stringify(cmds()));
    await until(function () { return tile('v1').classList.contains('muted'); }, 3000, 'выключен');
    tile('v1').click();
    await until(function () { return !tile('v1').classList.contains('muted'); }, 3000, 'включён');
  });

  test('микрофон: нажатие → audio.mute, «Выключен»; уровень живой; «Слушать уровень» при idle', async function () {
    var el = tile('mic1');
    await until(function () { return $$('.vu i.a', tile('mic1')).length > 0; }, 3000, 'уровень микрофона');
    sent = [];
    el.click();
    check('audio.mute mic on', cmds('audio.mute').length === 1 && cmds('audio.mute')[0].args.ch === 'mic' && cmds('audio.mute')[0].args.on === true, JSON.stringify(cmds()));
    await until(function () { return tile('mic1').classList.contains('off'); }, 3000, 'выключен');
    check('значок перечёркнут, подпись «Выключен»', $('.rb', tile('mic1')).classList.contains('off') && $('.lab', tile('mic1')).textContent === 'Выключен');
    tile('mic1').click();
    await until(function () { return !tile('mic1').classList.contains('off'); }, 3000, 'включён');
    await ctl('quiet');
    await until(function () { var b = $('.lsn', tile('mic1')); return b && !b.hidden; }, 5000, '«Слушать уровень»');
    check('тишина — ни одного столбика уровня', $$('.vu i.a, .hvu i.a', tile('mic1')).length === 0, tile('mic1').innerHTML);
    sent = [];
    $('.lsn', tile('mic1')).click();
    check('audio.listen on', cmds('audio.listen').length === 1 && cmds('audio.listen')[0].args.on === true, JSON.stringify(cmds()));
    await until(function () { var b = $('.lsn', tile('mic1')); return b && b.hidden; }, 3000, 'слушаем — подсказка скрыта');
    check('нажатие «Слушать» не выключило микрофон', cmds('audio.mute').length === 0);
    await ctl('loud');
    check('уровень подписан на видимой странице', w.Grid.topics().indexOf('level:mic') >= 0, JSON.stringify(w.Grid.topics()));
    await open('work');
    check('страница без микрофона — уровень не подписан', w.Grid.topics().every(function (x) { return x.indexOf('level:') !== 0; }), JSON.stringify(w.Grid.topics()));
    await open('demo');
  });

  test('вывод: 1×1 переключает на другое устройство, 2×1 — оба видно', async function () {
    sent = [];
    tile('out1').click();
    check('audio.output o2', cmds('audio.output').length === 1 && cmds('audio.output')[0].args.id === 'o2', JSON.stringify(cmds()));
    await until(function () { return $('.nm', tile('out1')).textContent === 'Наушники'; }, 3000, 'наушники');
    await open('demo2');
    var segs = $$('.seg', tile('out2'));
    check('2×1: два устройства, текущее светлое', segs.length === 2 && segs[1].classList.contains('on') && !segs[0].classList.contains('on'), segs.map(function (s) { return s.className; }).join());
    sent = [];
    segs[0].click();
    check('нажатие сегмента — audio.output o1', cmds('audio.output').length === 1 && cmds('audio.output')[0].args.id === 'o1');
    await until(function () { return $$('.seg', tile('out2'))[0].classList.contains('on'); }, 3000, 'динамики');
    await open('demo');
  });

  test('плитка без права приглушена с замком и не шлёт команд', async function () {
    await ctl('rights-2');                    // только звук: кнопки — без права
    await until(function () { return tile('keys').classList.contains('nr'); }, 3000, 'кнопки без права');
    check('замок на кнопке', !!$('.lockbadge', tile('keys')) && !$('.lockbadge', tile('v21')));
    sent = [];
    tile('keys').click(); tile('url').click();
    await hold(tile('sleep'), 1150);
    tile('fold').click();
    await sleep(200);
    check('кнопки без права ничего не шлют', cmds().length === 0, JSON.stringify(cmds()));
    check('папка без права не открывается', w.Grid.page() === 'demo');
    await ctl('rights-1');                    // только кнопки: звук — без права
    await until(function () { return tile('v21').classList.contains('nr') && !tile('keys').classList.contains('nr'); }, 3000, 'звук без права');
    sent = [];
    var el = tile('v21'), cap = $('.cap', el), c = mid(cap);
    pe(cap, 'pointerdown', c.x, c.y); pe(cap, 'pointermove', c.x + 40, c.y); pe(cap, 'pointerup', c.x + 40, c.y);
    var e1 = tile('v1'), m1 = mid(e1);
    pe(e1, 'pointerdown', m1.x, m1.y); pe(e1, 'pointermove', m1.x, m1.y - 30); pe(e1, 'pointerup', m1.x, m1.y - 30);
    tile('v1').click(); tile('mic1').click(); tile('out1').click(); $('.mute', tile('v31')).click();
    await sleep(200);
    check('звук без права: ни set, ни cmd', sets().length === 0 && cmds().length === 0, JSON.stringify(sent));
    check('текст «нет права» на 2×1', /выключен для этого телефона/.test(tile('v21').textContent), tile('v21').textContent);
    lastAudio = null;
    await ctl('rights-3');
    await until(function () { return !tile('v21').classList.contains('nr') && !tile('keys').classList.contains('nr'); }, 3000, 'права вернулись');
    // право звука вернулось уже после входа: страница просит набор тем заново, и звук снова идёт (без перезагрузки)
    await until(function () { return lastAudio && lastAudio.channels && lastAudio.channels.length; }, 3000, 'звук после возврата права');
  });

  test('папка открывает свою страницу', async function () {
    tile('fold').click();
    await until(function () { return w.Grid.page() === 'box'; }, 2000, 'страница папки');
    await open('demo');
  });

  test('экран «Громкость» (касание шапки плитки громкости): все программы, оба микрофона, вывод', async function () {
    var topicsBefore = w.Grid.topics().join();
    $('.hd', tile('v12')).click();
    check('касание шапки не сдвинуло громкость', sets().length === 0, JSON.stringify(sets()));
    await until(function () { return w.VolumeScreen.isOpen() && !$('#scr-vol').hidden; }, 2000, 'экран открыт');
    var rows = $$('#scr-vol .vrow:not(.silent)').map(function (r) { return $('.nm', r).textContent; });
    check('строки: Система и 5 программ', rows[0] === 'Система' && rows.slice(1).sort().join(',') === 'CS2,Chrome,Discord,OBS,Spotify', rows.join(','));
    var mics = $$('#scr-vol .mrow');
    check('оба микрофона с метками', mics.length === 2 && /основной/.test(mics[0].textContent) && /для связи/.test(mics[1].textContent), mics.map(function (m) { return m.textContent; }).join(' | '));
    check('вывод: оба устройства', $$('#scr-vol .seg').length === 2);
    await until(function () { var t = w.Grid.topics(); return t.indexOf('audio') >= 0 && t.indexOf('level:mic:console') >= 0 && t.indexOf('level:mic:comms') >= 0; }, 2000, 'подписка экрана');
    check('уровень плиток под экраном не подписан', w.Grid.topics().indexOf('level:mic') < 0, w.Grid.topics().join());
    var spot = function () { return $$('#scr-vol .vrow').filter(function (r) { return $('.nm', r).textContent === 'Spotify'; })[0]; };
    var row = $$('#scr-vol .vrow')[2], cap = $('.cap', row), c = mid(cap), slot = $('.slot', row).getBoundingClientRect(), ch = row.getAttribute('data-ch');
    sent = [];
    pe(cap, 'pointerdown', c.x, c.y); pe(cap, 'pointermove', c.x - slot.width * 0.2, c.y); pe(cap, 'pointerup', c.x - slot.width * 0.2, c.y);
    check('строка — set канала', sets(ch).length > 0 && Math.round(sets(ch)[sets(ch).length - 1].v * 100) === +$('.val', row).textContent, JSON.stringify(sets(ch)));
    sent = [];
    $('.mute', spot()).click();
    check('кнопка строки — audio.mute программы', cmds('audio.mute').length === 1 && cmds('audio.mute')[0].args.ch === spot().getAttribute('data-ch'));
    await until(function () { return spot().classList.contains('muted'); }, 3000, 'Spotify заглушён');
    $('.mute', spot()).click();
    await until(function () { return !spot().classList.contains('muted'); }, 3000, 'Spotify включён');
    sent = [];
    $('.rb', mics[1]).click();
    check('микрофон «для связи» — audio.mute mic:comms', cmds('audio.mute').length === 1 && cmds('audio.mute')[0].args.ch === 'mic:comms', JSON.stringify(cmds()));
    await until(function () { return $$('#scr-vol .mrow')[1].classList.contains('off'); }, 3000, 'для связи выключен');
    $('.rb', $$('#scr-vol .mrow')[1]).click();
    await until(function () { return !$$('#scr-vol .mrow')[1].classList.contains('off'); }, 3000, 'для связи включён');
    $('#vol-back').click();
    await until(function () { return !w.VolumeScreen.isOpen() && $('#scr-vol').hidden; }, 2000, 'закрыт');
    await until(function () { return w.Grid.topics().join() === topicsBefore; }, 2000, 'подписка страницы вернулась');
  });

  test('без переполнения: тестовые страницы 390×844 и 844×390, экран «Громкость»', async function () {
    function fit(root, what) {
      $$('.nm, .hint, .lab, .val, .seg, .n', root).forEach(function (x) {
        if (x.closest('.tag')) return;
        check(what + ': «' + x.textContent + '» не обрезано', x.scrollWidth <= x.clientWidth + 1, x.scrollWidth + ' > ' + x.clientWidth);
      });
    }
    async function pages(what) {
      for (var p of ['demo', 'demo2']) {
        await open(p);
        $$('.pg[data-page="' + p + '"] > .m').forEach(function (el) {
          var id = el.getAttribute('data-id');
          check(what + ' ' + id + ': по высоте помещается', el.scrollHeight <= el.clientHeight + 1, el.scrollHeight + ' > ' + el.clientHeight);
          fit(el, what + ' ' + id);
        });
      }
    }
    await pages('верт.');
    size(844, 390);
    await until(function () { return w.Grid.orient() === 'l'; }, 3000, 'горизонтально');
    await sleep(150);
    await pages('гориз.');
    w.VolumeScreen.open();
    await sleep(150);
    $$('#scr-vol .vrow, #scr-vol .mrow').forEach(function (r) { fit(r, 'экран гориз.'); });
    w.VolumeScreen.close();
    size(390, 844);
    await until(function () { return w.Grid.orient() === 'p'; }, 3000, 'вертикально');
    await sleep(150);
    w.VolumeScreen.open();
    await sleep(150);
    $$('#scr-vol .vrow, #scr-vol .mrow').forEach(function (r) { fit(r, 'экран'); });
    w.VolumeScreen.close();
    await open('demo');
  });

  // Проба без --audio: Telegram открыт, но не звучит (silent:true) — строка в конце, серая, «не звучит», ползунок и «без звука»
  // не работают; тот же канал без silent — снова живой. Discord пишет с микрофона «для связи» — «сейчас слушает: Discord».
  test('звук: открытая программа без звука («не звучит») и кто слушает микрофон', async function () {
    await until(function () { return lastAudio && lastAudio.channels.some(function (c) { return c.silent; }); }, 4000, 'silent в audio');
    var orig = JSON.parse(JSON.stringify(lastAudio));            // подставные patch ниже меняют lastAudio — возврат к этому
    var tg = lastAudio.channels.filter(function (c) { return c.silent; })[0];
    check('silent — Telegram, уровень 0, без устройства', tg.name === 'Telegram' && !+tg.level && !tg.device, JSON.stringify(tg));
    var chs = lastAudio.channels.filter(function (c) { return c.ch === 'out' || c.ch.indexOf('app:') === 0; });
    check('порядок с ПК: тихие — в конце', chs[chs.length - 1].silent === true, chs.map(function (c) { return c.name + (c.silent ? '·' : ''); }).join());
    w.VolumeScreen.open();
    await until(function () { return w.VolumeScreen.isOpen() && $('#scr-vol .vrow.silent'); }, 2000, 'серая строка');
    var row = $('#scr-vol .vrow.silent'), all = $$('#scr-vol .vrow');
    check('строка Telegram — последняя, «не звучит», «—»', all[all.length - 1] === row && $('.nm', row).textContent === 'Telegram' && $('.qt', row).textContent === 'не звучит'
      && w.getComputedStyle($('.qt', row)).display !== 'none' && $('.val', row).textContent === '—', row.textContent);
    check('кнопка «без звука» выключена', $('.mute', row).disabled);
    var cap = $('.cap', row), c = mid($('.fd', row));
    sent = [];
    pe(cap, 'pointerdown', c.x, c.y); pe(cap, 'pointermove', c.x + 60, c.y); pe(cap, 'pointerup', c.x + 60, c.y);
    $('.mute', row).click();
    await sleep(100);
    check('ползунок и «без звука» ничего не шлют', sets().length === 0 && cmds('audio.mute').length === 0, JSON.stringify(sent));
    // Тот же канал без silent (звук появился): строка оживает — подставной patch, как пришёл бы с ПК.
    var a2 = JSON.parse(JSON.stringify(orig));
    a2.channels.forEach(function (x) { if (x.ch === tg.ch) { x.silent = false; x.level = 0.4; } });
    inject({ t: 'patch', topic: 'audio', data: a2 });
    await until(function () { var r = $('#scr-vol .vrow[data-ch="' + tg.ch + '"]'); return r && !r.classList.contains('silent') && $('.val', r).textContent === '40'; }, 2000, 'строка ожила');
    check('ожила: «без звука» работает', !$('#scr-vol .vrow[data-ch="' + tg.ch + '"] .mute').disabled);
    inject({ t: 'patch', topic: 'audio', data: orig });
    // Микрофон «для связи»: Discord пишет с него.
    var comms = orig.channels.filter(function (x) { return x.ch === 'mic:comms'; })[0];
    check('users у mic:comms — Discord', comms && JSON.stringify(comms.users) === '["Discord"]', JSON.stringify(comms));
    var mrow = $('#scr-vol .mrow[data-ch="mic:comms"]'), who = $('.who', mrow);
    check('«сейчас слушает: Discord»', who && !who.hidden && who.textContent === 'сейчас слушает: Discord', who && who.textContent);
    var con = $('#scr-vol .mrow[data-ch="mic:console"] .who');
    check('у основного никто не слушает — подписи нет', !con || con.hidden || !con.textContent, con && con.textContent);
    var a3 = JSON.parse(JSON.stringify(orig));
    a3.channels.forEach(function (x) { if (x.ch === 'mic:comms') x.users = []; });
    inject({ t: 'patch', topic: 'audio', data: a3 });
    await until(function () { return who.hidden; }, 2000, 'users пуст — подписи нет');
    inject({ t: 'patch', topic: 'audio', data: orig });
    w.VolumeScreen.close();
    // Плитка громкости на тихой программе (подставная раскладка: v21 на Telegram) — серая, «не звучит».
    var lay0 = JSON.parse(JSON.stringify(w.Grid.layout)), lay = JSON.parse(JSON.stringify(lay0)), pg = lay.pages.filter(function (p) { return p.id === 'demo'; })[0];
    pg.portrait.forEach(function (x) { if (x.id === 'v21') x.opt = Object.assign({}, x.opt, { target: 'Telegram' }); });
    w.Grid.apply(lay);
    await until(function () { var e = tile('v21'); return e && e.classList.contains('silent'); }, 3000, 'плитка серая');
    var e = tile('v21');
    check('плитка: «не звучит», число «—», ползунка не видно', $('.qt', e).textContent === 'не звучит' && w.getComputedStyle($('.qt', e)).display !== 'none'
      && $('.val', e).textContent === '—' && w.getComputedStyle($('.fd', e)).display === 'none', e.textContent);
    // Широкая плитка микрофона: вместо устройства — кто слушает (на странице demo2 — mic2, канал «для связи»).
    await open('demo2');
    var m2 = $('.pg.on .m.mic.k21');
    if (m2) check('широкий микрофон: «слушает: Discord»', /слушает: Discord/.test(m2.textContent), m2.textContent);
    await open('demo');
    w.Grid.apply(lay0);                                   // подмена была только на странице — раскладка как на ПК
    await until(function () { var x = tile('v21'); return x && !x.classList.contains('silent'); }, 4000, 'раскладка как была');
  });

  // Все страницы пробы (demo, demo2, game, stream, work, box) на трёх ширинах телефона, в обоих поворотах, по-русски и по-английски:
  // ни одна подпись, число и строка не обрезаны (многоточие — тоже обрезка), содержимое плитки по высоте помещается.
  test('без переполнения: все страницы пробы — 375, 390, 430, вертикально и горизонтально, ru и en', async function () {
    var SIZES = [[375, 667], [390, 844], [430, 932]], bad = [];
    var TEXT = '.nm, .hint, .lab, .val, .seg span, .n, .s, .tr, .ar, .lsn, .kc, .qt, .wx-t, .obs-t1, .obs-t2';
    function frameDone() { return new Promise(function (r) { w.requestAnimationFrame(function () { setTimeout(r, 30); }); }); }
    function scan(what) {
      $$('#rack .pg').forEach(function (pg) {
        $$('.pg[data-page="' + pg.getAttribute('data-page') + '"] > .m').forEach(function (el) {
          var id = pg.getAttribute('data-page') + '/' + el.getAttribute('data-id');
          if (el.scrollHeight > el.clientHeight + 1) bad.push(what + ' ' + id + ': по высоте ' + el.scrollHeight + ' > ' + el.clientHeight);
          $$(TEXT, el).forEach(function (x) {
            if (x.closest('.tag') || x.closest('[hidden]') || !x.getClientRects().length || w.getComputedStyle(x).display === 'none') return;
            if (x.scrollWidth > x.clientWidth + 1) bad.push(what + ' ' + id + ': «' + x.textContent + '» ' + x.scrollWidth + ' > ' + x.clientWidth);
          });
        });
      });
      $$('#pages button span').forEach(function (x) {
        if (x.scrollWidth > x.clientWidth + 1) bad.push(what + ' переключатель: «' + x.textContent + '»');
      });
    }
    async function lang(l) {
      w.App.setLang(l);
      var lay = JSON.parse(JSON.stringify(w.Grid.layout));
      lay.lang = l;                                     // та же раскладка, другой язык: перестройка со строками языка
      w.Grid.apply(lay);
      await frameDone();
    }
    await ctl('demo');
    await until(function () { return w.Grid.layout && w.Grid.layout.pages.length >= 6; }, 4000, 'страницы пробы');
    try {
      for (var l of ['ru', 'en']) {
        await lang(l);
        for (var sz of SIZES) {
          for (var o of ['p', 'l']) {
            size(o === 'p' ? sz[0] : sz[1], o === 'p' ? sz[1] : sz[0]);
            await until(function () { return w.Grid.orient() === o; }, 3000, 'поворот ' + o);
            await frameDone(); await frameDone();
            scan(l + ' ' + (o === 'p' ? sz[0] + '×' + sz[1] : sz[1] + '×' + sz[0]));
          }
        }
      }
    } finally {
      size(390, 844);
      await lang('ru');
    }
    check('ничего не обрезано (' + bad.length + ')', bad.length === 0, '\n  ' + bad.slice(0, 300).join('\n  '));
  });

  test('строки ru и en полные', async function () {
    check('ключи ru = en', w.Controls.missing().length === 0, w.Controls.missing().join(', '));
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

  // Снимки (не тесты): ?shot=demo|demo2|vol[&land=1] — фрейм на всё окно (headless Edge снимает окно 390×844 / 844×390).
  async function shot(kind, land) {
    document.body.style.margin = '0';
    sum.hidden = true; out.hidden = true;
    box.style.cssText = 'float:none;margin:0';
    await ctl('demo'); await ctl('rights-3'); await ctl('icons-ok'); await ctl('loud');
    localStorage.setItem(KEY, (await ctl('token')).token);
    await load();
    frame.style.display = 'block';
    if (land) size(844, 390);
    await until(built, 6000, 'сетка');
    await open(kind === 'demo2' ? 'demo2' : 'demo');
    await sleep(600);
    if (kind === 'vol') w.VolumeScreen.open();
    await sleep(1200);
    document.title = 'shot ready';
    T.done = true;
  }
  var sm = /[?&]shot=(\w+)/.exec(location.search);
  if (sm) shot(sm[1], /[?&]land=1/.test(location.search)); else run();
})();
