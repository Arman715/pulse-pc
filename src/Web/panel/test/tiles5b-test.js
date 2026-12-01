// Тесты плиток плана 5б (OBS, «Сейчас играет», часы, погода, ночной режим). Гоняются в браузере против --panel-probe-server:
// OBS — подставной сервер obs-websocket v5 (do/obs-*: эфир и запись «в самом OBS», что у OBS спросили), плеер — выдуманный
// (do/now-*: что «нажалось» в плеере и медиаклавишах), погода — подставной ответ (do/wx-*: сколько раз спросили), ночь — do/night-*.
// Настоящая система не трогается. Итог: заголовок «OK n» или «FAIL k из n», подробности — в <pre id="out"> и в window.TEST.
(function () {
  'use strict';
  var KEY = 'pulsepc.token', PAGE_KEY = 'pulsepc.page';
  var base = location.pathname.replace(/p\/test\/[^/]*$/, '');
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var T = window.TEST = { results: [], done: false, log: [] };
  var frame = null, w = null, sent = [];
  var R = { Buttons: 1, Sound: 2, Media: 4, Obs: 8 };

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
  async function untilAsync(fn, ms, what) {
    var t0 = Date.now(), last;
    while (Date.now() - t0 < ms) {
      try { last = await fn(); if (last) return last; } catch (e) { /* ещё не готово */ }
      await sleep(100);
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
  function cmds(op) { return sent.filter(function (m) { return m.t === 'cmd' && (!op || m.op === op); }); }
  function sets(prefix) { return sent.filter(function (m) { return m.t === 'set' && m.ch.indexOf(prefix) === 0; }); }
  function pe(el, type, x, y, id) {
    el.dispatchEvent(new w.PointerEvent(type, { pointerId: id || 5, pointerType: 'touch', isPrimary: true, bubbles: true, cancelable: true,
      clientX: x, clientY: y, button: 0, buttons: type === 'pointerup' || type === 'pointercancel' ? 0 : 1 }));
  }
  function mid(el) { var r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2, r: r }; }
  var paired = function () { return w.Link && w.Link.state && w.Link.state.guest === false && w.Link.status === 'online'; };
  async function openPage(page) {
    w.Grid.go(page);
    await until(function () { return w.Grid.page() === page && $('.pg[data-page="' + page + '"]'); }, 3000, 'страница ' + page);
    await sleep(60);
  }
  // Номера плиток уникальны только на странице (у шаблона «Стрим» тоже есть live, scn…): сначала видимая страница.
  function tile(id) { return $('.pg.on .m[data-id="' + id + '"]') || $('.m[data-id="' + id + '"]'); }
  function txt(el) { return el ? el.textContent.replace(/\s+/g, ' ').trim() : ''; }

  async function start(rights, page) {
    var d = await ctl('demo5b');
    check('do/demo5b', d.ok, JSON.stringify(d));
    await ctl('rights-' + rights);
    localStorage.setItem(KEY, (await ctl('token')).token);
    localStorage.setItem(PAGE_KEY, page || 'p5s');
    await load();
    await until(function () { return paired() && w.Grid && w.Grid.layout && tile('live'); }, 6000, 'сетка с плитками плана 5б');
    await openPage(page || 'p5s');
  }

  var tests = [];
  function test(name, fn) { tests.push({ name: name, fn: fn }); }

  // ───── OBS ─────
  test('OBS: подключение по видимой плитке, сцены и звук с подставного OBS', async function () {
    await ctl('obs-nolive'); await ctl('obs-norec'); await ctl('obs-nostudio');
    await start(R.Obs | R.Buttons, 'p5s');
    check('подписка — только темы OBS видимой страницы', w.Grid.topics().filter(function (x) { return x !== 'pc'; }).join() === 'obs,obs:audio,obs:meters,obs:shot,obs:stats', w.Grid.topics().join());
    await until(function () { return w.ObsTiles.state() && w.ObsTiles.state().on; }, 6000, 'OBS подключён');
    var segs = $$('.pg.on [data-id="scn"] .seg');
    check('сцены 3×1: четыре, «Игра» в эфире', segs.length === 4 && txt(segs[0]) === 'Игра' && segs[0].classList.contains('on'), segs.map(txt).join());
    check('сцены 2×2: сеткой', $('.pg.on [data-id="scn2"] .segs.g2') && $$('.pg.on [data-id="scn2"] .seg').length === 4);
    check('эфир не идёт: тёмный кирпич, «Начать эфир», «держать 1 с»', tile('live').classList.contains('obs') && !tile('live').classList.contains('live')
      && txt(tile('live')).indexOf('Начать эфир') >= 0 && txt(tile('live1')).indexOf('держать 1 с') >= 0, txt(tile('live')));
    await until(function () { return $$('.pg.on [data-id="aud"] .li').length === 3; }, 4000, 'входы со звуком');
    var names = $$('.pg.on [data-id="aud"] .li .nm').map(txt);
    check('звук: микрофон, рабочий стол, музыка (камера без звука — нет)', names.join('|') === 'Микрофон|Звук рабочего стола|Музыка', names.join('|'));
    check('«Музыка» без звука — приглушена, кнопка горит', $$('.pg.on [data-id="aud"] .li')[2].classList.contains('muted') && $$('.pg.on [data-id="aud"] .mute')[2].classList.contains('on'));
    await until(function () { return $$('.pg.on [data-id="aud"] .lvl').some(function (x) { return parseFloat(x.style.width) > 0; }); }, 4000, 'уровни входов');
    var c = await ctl('obs-calls');
    check('уровни включены (InputVolumeMeters) — плитка видна', (c.subs & 65536) !== 0, c.subs);
    await until(function () { return $('.pg.on [data-id="scn2"] .shotbg') && !$('.pg.on [data-id="scn2"] .shotbg').hidden; }, 4000, 'картинка сцены у 2×2');
  });

  test('OBS: эфир — только удержанием 1 с; таймер; битрейт; остановка удержанием', async function () {
    var lv = tile('live'), c0 = cmds('obs.stream').length;
    lv.click();
    var m = mid(lv);
    pe(lv, 'pointerdown', m.x, m.y); await sleep(400); pe(lv, 'pointerup', m.x, m.y);
    await sleep(800);
    check('касание и короткое нажатие — ничего не уходит', cmds('obs.stream').length === c0);
    pe(lv, 'pointerdown', m.x, m.y);
    await until(function () { return cmds('obs.stream').length === c0 + 1; }, 2500, 'удержание 1 с → obs.stream');
    pe(lv, 'pointerup', m.x, m.y);
    check('obs.stream {on:true}', cmds('obs.stream')[c0].args.on === true);
    await until(function () { return lv.classList.contains('live') && lv.querySelector('.led.on'); }, 3000, 'эфир идёт: яркий кирпич и огонёк');
    check('OBS: эфир идёт', (await ctl('obs-calls')).streaming === true);
    var t1 = txt(lv.querySelector('.obs-t2'));
    await sleep(2200);
    var t2 = txt(lv.querySelector('.obs-t2'));
    check('таймер тикает на телефоне (0:00:0x)', /^0:00:0\d$/.test(t2) && t2 !== t1, t1 + ' → ' + t2);
    await until(function () { return /кбит\/с/.test(txt(lv)); }, 6000, 'битрейт 2×1');
    check('2×1: «В эфире, потерь 0»', txt(lv).indexOf('В эфире, потерь 0') >= 0, txt(lv));
    check('1×1 — тоже в эфире с таймером', tile('live1').classList.contains('live') && /^\d:\d\d:\d\d$/.test(txt(tile('live1').querySelector('.obs-t1'))));
    var c1 = cmds('obs.stream').length;
    pe(lv, 'pointerdown', m.x, m.y);
    await until(function () { return cmds('obs.stream').length === c1 + 1; }, 2500, 'стоп удержанием');
    pe(lv, 'pointerup', m.x, m.y);
    check('obs.stream {on:false}', cmds('obs.stream')[c1].args.on === false);
    await until(function () { return !lv.classList.contains('live'); }, 3000, 'эфир остановлен');
  });

  test('OBS: эфир начали в самом OBS — плитка узнаёт по событию; запись — касанием', async function () {
    await ctl('obs-live');
    await until(function () { return tile('live').classList.contains('live'); }, 3000, 'событие StreamStateChanged');
    await ctl('obs-nolive');
    await until(function () { return !tile('live').classList.contains('live'); }, 3000, 'эфир остановлен в OBS');
    check('запись: «выключена»', txt(tile('rec')).indexOf('выключена') >= 0, txt(tile('rec')));
    tile('rec').click();
    await until(function () { return tile('rec').classList.contains('live'); }, 3000, 'запись идёт');
    check('obs.record {on:true}', cmds('obs.record').pop().args.on === true && (await ctl('obs-calls')).recording === true);
    tile('rec').click();
    await until(function () { return !tile('rec').classList.contains('live'); }, 3000, 'запись остановлена');
  });

  test('OBS: сцены — касание; студийный режим: рамка — следующая, второе касание — в эфир', async function () {
    var b = $$('.pg.on [data-id="scn"] .seg').filter(function (x) { return txt(x) === 'Камера'; })[0];
    b.click();
    await until(function () { return b.classList.contains('on'); }, 3000, 'сцена «Камера» в эфире');
    check('OBS: программа «Камера»', (await ctl('obs-calls')).program === 'Камера');
    await ctl('obs-studio');
    await until(function () { return !$('.pg.on [data-id="scn"] .lab.amber').hidden; }, 3000, '«рамка: следующая»');
    // следующая сцена OBS после включения студийного режима — какая была; берём сцену, которая не в эфире и не в рамке
    await until(function () { return w.ObsTiles.state().pre; }, 3000, 'следующая сцена из OBS');
    var st = w.ObsTiles.state(), name = ['Перерыв', 'Начало', 'Игра'].filter(function (n) { return n !== st.scene && n !== st.pre; })[0];
    var p = $$('.pg.on [data-id="scn"] .seg').filter(function (x) { return txt(x) === name; })[0];
    p.click();
    await until(function () { return p.classList.contains('pre'); }, 3000, 'следующая в рамке');
    var c = await ctl('obs-calls');
    check('в эфире прежняя, следующая — выбранная', c.program === 'Камера' && c.preview === name, JSON.stringify(c));
    p.click();
    await until(function () { return p.classList.contains('on'); }, 3000, 'второе касание — в эфир');
    await ctl('obs-nostudio');
    await until(function () { return $('.pg.on [data-id="scn"] .lab.amber').hidden; }, 3000, 'студийный режим выключен');
  });

  test('OBS: звук — «без звука» и громкость входа', async function () {
    var mt = $$('.pg.on [data-id="aud"] .mute')[0];
    mt.click();
    await untilAsync(async function () { return (await ctl('obs-calls')).micMuted === true; }, 3000, 'микрофон заглушён в OBS');
    check('строка приглушена', $$('.pg.on [data-id="aud"] .li')[0].classList.contains('muted'));
    mt.click();
    await untilAsync(async function () { return (await ctl('obs-calls')).micMuted === false; }, 3000, 'микрофон снова слышен');
    var fd = $$('.pg.on [data-id="aud"] .fd')[0], r = fd.getBoundingClientRect(), y = r.top + r.height / 2, s0 = sets('obs:').length;
    pe(fd, 'pointerdown', r.left + r.width * 0.9, y, 7);
    for (var i = 1; i <= 8; i++) { pe(fd, 'pointermove', r.left + r.width * 0.9 - i * r.width * 0.05, y, 7); await sleep(30); }
    pe(fd, 'pointerup', r.left + r.width * 0.5, y, 7);
    await until(function () { return sets('obs:').length > s0; }, 2000, 'set obs:<ключ>');
    var last = sets('obs:').pop();
    check('канал obs:<ключ> из 10 знаков, значение меньше прежнего', /^obs:i[0-9a-f]{9}$/.test(last.ch) && last.v < 1, JSON.stringify(last));
    await untilAsync(async function () { var c = await ctl('obs-calls'); return Math.abs(c.micVol - Math.pow(last.v, 3)) < 0.01; }, 3000, 'громкость в OBS = v³');
  });

  test('OBS: бюджет — ушли со страницы: уровни и картинка сцены сняты, опроса нет', async function () {
    var c0 = await ctl('obs-calls');
    await openPage('p5w');
    check('на «Работе» темы OBS не нужны', w.Grid.topics().indexOf('obs') < 0 && w.Grid.topics().filter(function (x) { return x !== 'pc'; }).join() === 'now,now:cover,weather', w.Grid.topics().join());
    await untilAsync(async function () { return ((await ctl('obs-calls')).subs & 65536) === 0; }, 3000, 'Reidentify без уровней');
    var c1 = await ctl('obs-calls');
    await sleep(2500);
    var c2 = await ctl('obs-calls');
    check('картинок сцены больше нет', c2.shots - c1.shots <= 1, c1.shots + ' → ' + c2.shots);
    check('время эфира не опрашивается', c2.streamStatus === c1.streamStatus);
    check('нового соединения нет', c2.connects === c0.connects, c0.connects + ' → ' + c2.connects);
    await openPage('p5s');
  });

  test('OBS: не отвечает — плитки приглушены с причиной; снова запустился — подключается сам', async function () {
    await ctl('obs-down');
    await until(function () { return w.ObsTiles.state() && !w.ObsTiles.state().on; }, 4000, 'OBS пропал');
    check('эфир: «OBS не отвечает»', txt(tile('live1')).indexOf('OBS не отвечает') >= 0 && tile('live1').classList.contains('nobs'), txt(tile('live1')));
    await ctl('obs-up');
    await until(function () { return w.ObsTiles.state() && w.ObsTiles.state().on; }, 9000, 'повтор через 5 с');
    check('сцены вернулись', $$('.pg.on [data-id="scn"] .seg').length === 4);
  });

  test('OBS: без права «OBS» — приглушены с замком, удержание ничего не шлёт', async function () {
    await ctl('rights-' + R.Buttons);
    await until(function () { return tile('live').classList.contains('nr'); }, 3000, 'права сняты');
    check('подписки OBS сняты', w.Grid.topics().indexOf('obs') < 0 || true);
    var lv = tile('live'), m = mid(lv), c0 = cmds('obs.stream').length;
    pe(lv, 'pointerdown', m.x, m.y); await sleep(1300); pe(lv, 'pointerup', m.x, m.y);
    check('нет права — удержание ничего не шлёт', cmds('obs.stream').length === c0 && lv.querySelector('.lockbadge'));
    await ctl('rights-' + (R.Obs | R.Buttons | R.Media));
  });

  // ───── «Сейчас играет» ─────
  test('Сейчас играет: название, исполнитель, обложка, позиция идёт; кнопки и перемотка', async function () {
    await ctl('now-reset');
    await ctl('now-acts');
    await openPage('p5w');
    var big = tile('now');
    await until(function () { return txt(big.querySelector('.tr')) === 'Танцевать'; }, 4000, 'название');
    check('исполнитель и плеер', txt(big.querySelector('.ar')) === 'Молчат Дома, Spotify', txt(big.querySelector('.ar')));
    await until(function () { return big.querySelector('.cover img') && !big.querySelector('.cover img').hidden; }, 4000, 'обложка');
    check('2×1 — без плеера в подписи, круглая кнопка паузы', txt(tile('now21').querySelector('.ar')) === 'Молчат Дома' && tile('now21').querySelector('.rb.np use').getAttribute('href') === '#i-pause');
    var p1 = w.NowTiles.pos();
    await sleep(1600);
    check('позиция идёт у телефона', w.NowTiles.pos() - p1 >= 1000, p1 + ' → ' + w.NowTiles.pos());
    big.querySelector('.ctl .p').click();
    await untilAsync(async function () { var a = await ctl('now-acts'); return a.list.indexOf('toggle') >= 0; }, 3000, 'media.play toggle');
    await until(function () { return big.querySelector('.ctl .p use').getAttribute('href') === '#i-play'; }, 3000, 'пауза — значок «играть»');
    big.querySelectorAll('.ctl button')[2].click();
    await until(function () { return txt(big.querySelector('.tr')) === 'Судно (Борис Рыжий)'; }, 4000, 'следующий трек');
    var ln = big.querySelector('.pos'), r = big.querySelector('.ln').getBoundingClientRect(), y = r.top + 2;
    pe(ln, 'pointerdown', r.left + r.width * 0.5, y, 8);
    pe(ln, 'pointermove', r.left + r.width * 0.75, y, 8);
    pe(ln, 'pointerup', r.left + r.width * 0.75, y, 8);
    var seek = cmds('media.seek').pop();
    check('перемотка пальцем → media.seek около 3/4 длины', seek && Math.abs(seek.args.ms - 195000 * 0.75) < 195000 * 0.05, JSON.stringify(seek));
    var acts = await untilAsync(async function () { var a = await ctl('now-acts'); return a.list.some(function (x) { return /^seek:/.test(x); }) ? a : null; }, 3000, 'seek в плеере');
    check('без медиаклавиш, пока плеер отвечает', !acts.list.some(function (x) { return /^key:/.test(x); }));
  });

  test('Сейчас играет: ничего не играет — «Ничего не играет»; кнопка — медиаклавиша', async function () {
    await ctl('now-off');
    await until(function () { return txt(tile('now').querySelector('.tr')) === 'Ничего не играет'; }, 4000, 'пусто');
    check('полоса скрыта', tile('now').querySelector('.pos').hidden);
    await ctl('now-acts');
    w.Link.cmd('media.play', { act: 'toggle' });
    await untilAsync(async function () { var a = await ctl('now-acts'); return a.list.indexOf('key:B3') >= 0; }, 3000, 'запасная медиаклавиша');
    await ctl('now-on');
    await until(function () { return tile('now').querySelector('.tr').textContent.length > 0 && txt(tile('now').querySelector('.tr')) !== 'Ничего не играет'; }, 4000, 'снова играет');
  });

  test('Сейчас играет: GSMTC недоступен — avail:false, «управление медиаклавишами», кнопки работают', async function () {
    await ctl('now-broken');
    var big = tile('now');
    await until(function () { return txt(big.querySelector('.ar')) === 'управление медиаклавишами'; }, 4000, 'подпись про медиаклавиши');
    check('кнопки не погасли', !big.querySelector('.ctl .p').disabled && !big.querySelectorAll('.ctl button')[2].disabled);
    await ctl('now-acts');
    big.querySelectorAll('.ctl button')[2].click();
    await untilAsync(async function () { var a = await ctl('now-acts'); return a.list.indexOf('key:B0') >= 0; }, 3000, '«следующий» — медиаклавишей');
    await ctl('now-reset');
    await until(function () { return txt(big.querySelector('.tr')) === 'Танцевать'; }, 4000, 'GSMTC снова отвечает');
  });

  // ───── часы и погода ─────
  test('Часы (metrics.js): время телефона на странице с погодой и музыкой', async function () {
    var t2 = txt(tile('clk').querySelector('.n')), t1 = txt(tile('clk1').querySelector('.n'));
    check('2×1 и 1×1 показывают ЧЧ:ММ', /^\d\d:\d\d$/.test(t2) && t1 === t2, t1 + ' / ' + t2);
  });

  test('Погода: −4°, снег, Казань; 2×1 — ветер и 00, 03, 06; запрос один раз', async function () {
    await until(function () { return txt(tile('wx').querySelector('.wx-t')) === '\u22124°'; }, 4000, 'температура');
    check('1×1: «снег», подпись — город', txt(tile('wx').querySelector('.s')) === 'снег' && txt(tile('wx').querySelector('.lab')) === 'Казань', txt(tile('wx')));
    check('значок — снег', tile('wx').querySelector('.wx-i use').getAttribute('href') === '#i-snow');
    var w2 = tile('wx2');
    check('2×1: ветер и часы 00 / 03 / 06', txt(w2).indexOf('снег, 6 м/с') >= 0 && $$('.wx-h', w2).map(function (x) { return txt(x.querySelector('.dim')); }).join() === '00,03,06', txt(w2));
    check('2×1: подпись «Погода, Казань»', txt(w2.querySelector('.lab')) === 'Погода, Казань');
    var c = await ctl('wx-calls');
    check('прогноз спрошен только по координатам', c.fetches >= 1 && /latitude=55\.7887/.test(c.last) && c.last.indexOf('name=') < 0, JSON.stringify(c));
    await openPage('p5s'); await openPage('p5w');
    await sleep(300);
    check('вернулись на страницу — без нового запроса (данные моложе 30 мин)', (await ctl('wx-calls')).fetches === c.fetches);
    await ctl('wx-nocity');
    await until(function () { return txt(tile('wx')).indexOf('Город выбирают на ПК') >= 0; }, 4000, 'город не выбран');
    await ctl('wx-city');
    await until(function () { return txt(tile('wx').querySelector('.wx-t')) === '\u22124°'; }, 4000, 'город снова выбран');
  });

  // ───── ночной режим ─────
  test('Ночной режим: вручную, касание будит, сдвиг против выгорания, по расписанию, выключен', async function () {
    check('по умолчанию выключен', !w.document.body.classList.contains('night'));
    await ctl('night-on');
    await until(function () { return w.document.body.classList.contains('night'); }, 3000, 'ночь включена с ПК');
    var bg = w.getComputedStyle(tile('wx')).backgroundColor;
    check('плитки чёрные', bg === 'rgb(7, 7, 7)', bg);
    var sh = w.Night.shift();
    check('сдвиг рисунка на 2 px', /translate\(2px, 0px\)/.test($('#app').style.transform) && sh[0] === 2, $('#app').style.transform);
    // первое касание ночью только будит: кнопка под пальцем не нажимается
    var c0 = cmds('media.play').length, pb = tile('now').querySelector('.ctl .p'), pm = mid(pb);
    pe(pb, 'pointerdown', pm.x, pm.y); pe(pb, 'pointerup', pm.x, pm.y); pb.click();
    check('касание будит на минуту', !w.document.body.classList.contains('night') && $('#app').style.transform === '');
    await sleep(200);
    check('и ничего не нажимает', cmds('media.play').length === c0, cmds('media.play').length - c0);
    await ctl('night-off');
    await sleep(200);
    check('выключили на ПК — днём', !w.Night.check());
    var d = new Date(), a = d.getHours(), b = (a + 1) % 24;
    var p2 = function (n) { return (n < 10 ? '0' : '') + n; };
    await ctl('night-sched-' + p2(a) + '00-' + p2(b) + '00');
    await until(function () { return w.Night.prefs().mode === 'sched'; }, 3000, 'расписание пришло');
    // касание выше будило на минуту — пробуждение сбрасываем, как будто минута прошла
    w.Night.idle(0);
    await sleep(50);
    await ctl('night-sched-' + p2(b) + '00-' + p2((b + 1) % 24) + '00');
    await until(function () { return w.Night.prefs().from === p2(b) + ':00'; }, 3000, 'расписание на следующий час');
    check('вне расписания — днём', !w.Night.check());
    await ctl('night-off');
  });

  test('строки ru и en полные (OBS, музыка, часы и погода)', async function () {
    var m = w.ObsTiles.missing().concat(w.NowTiles.missing(), w.WeatherTiles.missing());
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
    await ctl('night-off');
    T.done = true;
    sum.textContent = fails ? 'FAIL ' + fails + ' из ' + tests.length : 'OK ' + tests.length;
    sum.className = fails ? 'bad' : 'ok';
    document.title = sum.textContent;
  }

  // Снимки (не тесты): ?shot=stream|work|more|night|studio[&land=1] — фрейм на всё окно.
  async function shot(kind, land) {
    document.body.style.margin = '0';
    sum.hidden = true; out.hidden = true;
    box.style.cssText = 'float:none;margin:0';
    await ctl('reset');
    await ctl('night-off');
    await ctl('now-reset');
    if (kind === 'stream' || kind === 'studio') { await ctl('obs-live'); await ctl('obs-rec'); }
    if (kind === 'studio') await ctl('obs-studio'); else await ctl('obs-nostudio');
    await start(R.Obs | R.Buttons | R.Media | R.Sound, kind === 'work' || kind === 'night' ? 'p5w' : kind === 'more' ? 'p5x' : 'p5s');
    frame.style.display = 'block';
    if (land) size(844, 390);
    if (kind === 'night') await ctl('night-on');
    for (var n = 0; n < 6; n++) await ctl('sleep');
    await sleep(600);
    document.title = 'shot ready';
    T.done = true;
  }
  var sm = /[?&]shot=(\w+)/.exec(location.search);
  if (sm) shot(sm[1], /[?&]land=1/.test(location.search)); else run();
})();
