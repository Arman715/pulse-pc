/* Пульс ПК — связь страницы панели с компьютером (одно WebSocket-соединение /<ключ>/ws). ES2019, без библиотек.
 *
 * API для задач 3–6 — объект window.Link:
 *   Link.connect()            открыть связь (app.js зовёт один раз при загрузке; повторный вызов ничего не делает).
 *   Link.on(event, fn)        подписка, возвращает функцию отписки. События:
 *     'state'  (st)             снимок после каждого входа и переподключения: {guest, rights, layout, seq, lang, host, data,
 *                               secure, via ('cable' | 'tls' | 'wifi'), tls ({fp, port} или null)}.
 *                               После него всё на экране надо перерисовать из st (раскладка, права) — patch тем придут заново.
 *     'patch'  (topic, data)    данные темы ('pc', 'audio', 'level:…', 'layout', …); последний кешированный приходит сразу после sub.
 *     'setack' (m)              ответ на set: {ch, seq, v, error?}. Может не прийти (канал двигал другой телефон).
 *     'status' (status)         'connecting' — связь рвётся/восстанавливается (меньше 1,5 с, экран не меняется);
 *                               'online' — вход прошёл, state получен; 'offline' — связи нет 1,5 с и дольше;
 *                               'replaced' — 4409, панель открыта в другом месте, сама не переподключается (Link.retry()).
 *     'mode'   (mode)           'guest' — без ключа (только показатели), 'paired' — с ключом,
 *                               'off' — 4403: управление выключено на ПК (или телефон отключён) — вход гостем, показатели идут.
 *     'forgot' ()               4401: ключ не подошёл и стёрт, вход гостем — страница предлагает сопряжение.
 *   Link.sub(topics)          нужный набор тем (массив, заменяет прежний); шлётся сразу и заново после каждого входа.
 *   Link.cmd(op, args)        Promise: value из ack или Error с .code: 'server' (отказ ПК, .message — его текст, .value — приложенное к отказу, если есть), 'timeout'
 *                             (нет ack за 8 с), 'lost' (связь оборвалась, когда команда была отправлена — могла выполниться),
 *                             'offline' (нет связи или 'replaced' — нажатия не копятся). Пока 'connecting', команда ждёт входа.
 *   Link.set(ch, v)           ползунок: {t:'set', ch, v, seq}, seq растёт от state.seq. true — отправлено или ждёт входа
 *                             (хранится только последнее значение канала); false — нет связи, значение отброшено.
 *   Link.state                последний state (null до первого входа). Link.status, Link.mode — текущие значения.
 *   Link.hasToken()           есть ли сохранённый ключ телефона.
 *   Link.retry()              переподключиться сейчас («Повторить сейчас», «Открыть здесь» после 4409).
 *   Link.attempt, Link.nextAt номер попытки переподключения и время следующей (Date.now()), для баннера «нет связи».
 *   Link.lastSeen             Date.now() последнего сообщения от ПК (для «цифры — N секунд назад»).
 *   Link.pair(name, kind)     POST pair → Promise {id, code}; ошибка — Error с .status (403 — управление выключено, 429 — много запросов).
 *   Link.pairPoll(id)         GET pair/<id> → Promise {state:'wait'|'ok'|'no'|'gone', token}.
 *   Link.adopt(token)         сохранить ключ (после «Разрешить») и войти с ним. Link.forget() — стереть ключ и войти гостем.
 *   Link.markOff()            ПК ответил «управление выключено» (POST pair → 403): режим 'off' до включения.
 *   Link.stats                {opens, lastToken}: для тестов страницы.
 *   Link.input(m)             тачпад (план 5а): {t:'in', …m} без ответа; false — нет связи, не отправлено.
 *   Link.uploadToken()        ключ для POST up (файлы с телефона) — только если канал защищён (state.secure), иначе null.
 *
 * Ключ телефона: localStorage 'pulsepc.token'; приложение Android передаёт его в адресе #t=<ключ> (адрес сразу очищается).
 * Коды закрытия (договор плана 1):
 *   4401 — ключ не подходит: стереть ключ, войти гостем ('forgot').
 *   4403 — управление выключено на ПК или телефон отключён: войти гостем (показатели видны всегда), режим 'off';
 *          раз в 10 с и при возврате на страницу проверить GET pair/… (403 — всё ещё выключено) и тогда войти с ключом.
 *   4409 — открыто новое соединение этого телефона: не переподключаться ('replaced').
 *   4408 (телефон не успевал читать), 4429 (гостей на ПК уже 8), обрыв и прочие — переподключение 0,5→1→2→4→8 с;
 *          при visibilitychange (страница снова видна) и online — сразу.
 * Сокет после сна телефона или тихой потери Wi-Fi может оставаться «открытым»: при visibilitychange и online страница шлёт
 * cmd 'ping' (ПК сразу отвечает ack «Такой команды нет», ничего не выполняя); нет ни одного сообщения за 1,5 с —
 * соединение бросается и открывается новое.
 */
(function () {
  'use strict';
  var KEY = 'pulsepc.token';
  var DELAYS = [500, 1000, 2000, 4000, 8000];
  var OFFLINE_MS = 1500, ACK_MS = 8000, OFF_POLL_MS = 10000, PING_MS = 1500, YOUNG_MS = 3000;
  var base = location.pathname.replace(/[^/]*$/, '');               // /<ключ>/ (страница — /<ключ>/ или /<ключ>/r)
  // Страница по https (приложение Android по Wi-Fi с шифрованием) — WebSocket тоже шифрованный, тем же сертификатом.
  var wsUrl = (location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + base + 'ws';

  var mem = null;                                                    // ключ, если localStorage недоступен
  var insecureOnly = false;                                          // 4412: ключ годится только по защищённому каналу
  function getToken() { try { var t = localStorage.getItem(KEY); return t || mem; } catch (e) { return mem; } }
  // Приложение Android хранит ключ у себя: у кабеля (127.0.0.1), https и http разные origin и разный localStorage, а ключ один.
  function setToken(t) {
    mem = t || null;
    try { if (t) localStorage.setItem(KEY, t); else localStorage.removeItem(KEY); } catch (e) { /* только в памяти */ }
    try { if (window.PulseAndroid && PulseAndroid.saveToken) PulseAndroid.saveToken(t || ''); } catch (e) { /* старое приложение */ }
  }

  // Ключ из адреса (#t=…, приложение Android): сохранить и убрать из адреса и истории.
  (function () {
    var m = /(?:^#|&)t=([^&]+)/.exec(location.hash || '');
    if (!m) return;
    try { setToken(decodeURIComponent(m[1])); } catch (e) { /* испорченный адрес */ }
    try { history.replaceState(null, '', location.pathname + location.search); } catch (e) { location.hash = ''; }
  })();

  var MSG = {
    ru: { offline: 'Нет связи с компьютером', timeout: 'Компьютер не ответил', lost: 'Связь прервалась — неизвестно, выполнено ли' },
    en: { offline: 'No connection to the PC', timeout: 'The PC did not answer', lost: 'Connection lost — it may or may not have run' },
  };
  function fail(code, text) {
    var lang = Link.state && Link.state.lang === 'en' ? 'en' : 'ru';
    var e = new Error(text || MSG[lang][code] || code);
    e.code = code;
    return e;
  }

  var handlers = {};
  function emit(ev) {
    var list = handlers[ev], args = Array.prototype.slice.call(arguments, 1);
    if (!list) return;
    list.slice().forEach(function (fn) { try { fn.apply(null, args); } catch (e) { setTimeout(function () { throw e; }); } });
  }

  var ws = null, wsAt = 0, started = false, timer = null, offTimer = null, offPoll = null, pingTimer = null, backoff = 0;
  var topics = [], nextId = 1, inflight = {}, waiting = [], sets = {}, seq = 0, sentToken = false;

  var Link = window.Link = {
    state: null, status: 'connecting', mode: getToken() ? 'paired' : 'guest',
    attempt: 0, nextAt: 0, lastSeen: 0, stats: { opens: 0, lastToken: null },
  };

  function setStatus(s) {
    if (Link.status === s) return;
    Link.status = s;
    if (s === 'offline' || s === 'replaced') dropQueued();
    emit('status', s);
  }
  function setMode(m) { if (Link.mode !== m) { Link.mode = m; emit('mode', m); } }

  // Связь пропала: сразу 'connecting', через 1,5 с без входа — 'offline' (короткий обрыв не виден).
  function down() {
    if (Link.status === 'online') setStatus('connecting');
    if (!offTimer && Link.status === 'connecting')
      offTimer = setTimeout(function () { offTimer = null; if (Link.status === 'connecting') setStatus('offline'); }, OFFLINE_MS);
  }

  function open() {
    clearTimeout(timer); timer = null;
    if (ws || Link.status === 'replaced') return;
    Link.stats.opens++;
    var s;
    try { s = new WebSocket(wsUrl); } catch (e) { later(); return; }
    ws = s; wsAt = Date.now();
    s.onopen = function () {
      if (ws !== s) return;
      var tok = Link.mode === 'off' || insecureOnly ? null : getToken();
      sentToken = !!tok;
      Link.stats.lastToken = sentToken;
      var hello = { t: 'hello', caps: { v: 1 } };
      if (tok) hello.token = tok;
      s.send(JSON.stringify(hello));
    };
    s.onmessage = function (e) {
      if (ws !== s) return;
      Link.lastSeen = Date.now();
      var m;
      try { m = JSON.parse(e.data); } catch (x) { return; }
      if (!m || typeof m.t !== 'string') return;
      if (m.t === 'state') onState(m);
      // Компьютер заменил ключ при первом входе по защищённому каналу: прежний больше не подходит.
      else if (m.t === 'token' && typeof m.token === 'string' && m.token) setToken(m.token);
      else if (m.t === 'patch') {
        emit('patch', m.topic, m.data);
        // Права поменялись на ПК: компьютер снял подписки, которых больше нельзя, а новые сам не добавит — просим набор заново
        // (иначе после «Разрешить» звук и музыка молчат до перезагрузки страницы).
        if (m.topic === 'rights' && Link.status === 'online') send({ t: 'sub', topics: topics });
      }
      else if (m.t === 'ack') onAck(m);
      else if (m.t === 'setack') emit('setack', m);
      // Замер задержки (ПК шлёт ping, пока открыта страница с ней): отвечаем сразу, с тем же n.
      else if (m.t === 'ping') send({ t: 'pong', n: m.n });
    };
    s.onclose = function (e) { if (ws === s) { ws = null; onClose(e.code); } };
    s.onerror = function () { /* за ним всегда onclose */ };
  }

  function send(obj) { if (ws && ws.readyState === 1) { ws.send(JSON.stringify(obj)); return true; } return false; }

  // Приложение Android запоминает отпечаток сертификата и порт TLS (для Wi-Fi с шифрованием); мост сам примет их,
  // только если страница открыта по кабелю, — ответ ПК по Wi-Fi без шифрования мог подменить кто угодно в сети.
  function tellApp(m) {
    try { if (m.tls && window.PulseAndroid && PulseAndroid.tls) PulseAndroid.tls(String(m.tls.fp || ''), +m.tls.port || 0); } catch (e) { /* старое приложение */ }
    // MAC и широковещательный адрес для «Включить компьютер» (приложение шлёт магический пакет само, когда ПК выключен).
    try { if (m.wake && m.wake.mac && window.PulseAndroid && PulseAndroid.wake) PulseAndroid.wake(JSON.stringify({ mac: String(m.wake.mac), broadcast: String(m.wake.broadcast || '') })); } catch (e) { /* старое приложение */ }
  }

  function onState(m) {
    Link.state = m;
    tellApp(m);
    seq = Math.max(seq, +m.seq || 0);
    backoff = 0; Link.attempt = 0; Link.nextAt = 0;
    clearTimeout(offTimer); offTimer = null;
    if (!m.guest) { stopOffPoll(); setMode('paired'); }
    else if (Link.mode !== 'off') setMode('guest');
    setStatus('online');
    emit('state', m);
    if (topics.length) send({ t: 'sub', topics: topics });
    var q = waiting; waiting = [];
    q.forEach(sendCmd);
    // Гостю ползунки не положены (ПК всё равно откажет) — отложенные значения просто отбрасываются.
    if (!m.guest) Object.keys(sets).forEach(function (ch) { send({ t: 'set', ch: ch, v: sets[ch], seq: ++seq }); });
    sets = {};
  }

  // Отправленные команды могли выполниться, а ответ уже не придёт.
  function loseInflight() {
    Object.keys(inflight).forEach(function (id) { var c = inflight[id]; delete inflight[id]; clearTimeout(c.timer); c.rej(fail('lost')); });
  }
  // Бросить текущий сокет, не дожидаясь его onclose (тот уже не придёт сюда: ws !== s).
  function abandon() {
    clearTimeout(pingTimer); pingTimer = null;
    if (!ws) return;
    var old = ws; ws = null;
    loseInflight();
    try { old.close(); } catch (e) { /* уже закрыт */ }
  }

  function onClose(code) {
    clearTimeout(pingTimer); pingTimer = null;
    loseInflight();
    if (code === 4409) { clearTimeout(offTimer); offTimer = null; setStatus('replaced'); return; }
    if (code === 4401 && sentToken) { setToken(null); setMode('guest'); emit('forgot'); down(); open(); return; }
    if (code === 4403 && sentToken) { setMode('off'); startOffPoll(); down(); open(); return; }
    // 4412: ключ этого телефона принимается только по кабелю или с шифрованием — ключ не стирается, вход гостем.
    if (code === 4412 && sentToken) { insecureOnly = true; setMode('guest'); down(); open(); return; }
    down();
    later();
  }

  function later() {
    var d = DELAYS[Math.min(backoff, DELAYS.length - 1)];
    backoff++; Link.attempt++;
    Link.nextAt = Date.now() + d;
    clearTimeout(timer);
    timer = setTimeout(open, d);
  }

  // Переподключиться сейчас (кнопки, возврат на страницу, online). Живое соединение проверяется ping-ом, а не рвётся;
  // соединение, которое ещё открывается (моложе 3 с), не пересоздаётся.
  function now() {
    if (Link.status === 'replaced') setStatus('connecting');
    backoff = 0;
    if (ws && ws.readyState === 1 && Link.status === 'online') { ping(); return; }
    if (ws && ws.readyState === 0 && Date.now() - wsAt < YOUNG_MS) return;
    abandon();
    down();
    open();
  }
  function reopen() { abandon(); down(); open(); }

  // Жив ли сокет: любое сообщение за PING_MS после ping — да; тишина — сокет мёртв (сон телефона, тихая потеря Wi-Fi).
  function ping() {
    if (pingTimer || !ws) return;
    var s = ws, since = Date.now();
    send({ t: 'cmd', id: nextId++, op: 'ping', args: {} });
    pingTimer = setTimeout(function () {
      pingTimer = null;
      if (ws === s && Link.lastSeen < since) reopen();
    }, PING_MS);
  }

  // Режим «управление выключено»: GET pair/<несуществующий> отвечает 403, пока выключено, и 200 {state:'gone'} после включения.
  function startOffPoll() { if (!offPoll) offPoll = setInterval(checkOff, OFF_POLL_MS); }
  function stopOffPoll() { clearInterval(offPoll); offPoll = null; }
  function checkOff() {
    if (Link.mode !== 'off') { stopOffPoll(); return; }
    fetch(base + 'pair/0000000000000000', { cache: 'no-store' }).then(function (r) {
      if (r.status !== 200 || Link.mode !== 'off') return;
      stopOffPoll();
      var tok = getToken();
      setMode(tok ? 'paired' : 'guest');
      if (tok && ws) reopen();
    }, function () { /* нет связи — проверим позже */ });
  }

  function sendCmd(c) {
    if (!send({ t: 'cmd', id: c.id, op: c.op, args: c.args })) { waiting.push(c); return; }
    inflight[c.id] = c;
  }
  function onAck(m) {
    var c = inflight[m.id];
    if (!c) return;
    delete inflight[m.id];
    clearTimeout(c.timer);
    if (m.ok) c.res(m.value);
    else { var er = fail('server', m.error || ''); if (m.value !== undefined && m.value !== null) er.value = m.value; c.rej(er); }   // .value — то, что ПК приложил к отказу (layout.op: актуальная раскладка)
  }
  function dropQueued() {
    var q = waiting; waiting = []; sets = {};
    q.forEach(function (c) { clearTimeout(c.timer); c.rej(fail('offline')); });
  }

  Link.connect = function () {
    if (started) return;
    started = true;
    document.addEventListener('visibilitychange', function () {
      if (document.visibilityState !== 'visible') return;
      if (Link.mode === 'off') checkOff();
      if (Link.status !== 'replaced') now();
    });
    window.addEventListener('online', function () { if (Link.status !== 'replaced') now(); });
    open();
  };
  Link.on = function (ev, fn) {
    (handlers[ev] = handlers[ev] || []).push(fn);
    return function () { var l = handlers[ev]; var i = l ? l.indexOf(fn) : -1; if (i >= 0) l.splice(i, 1); };
  };
  Link.sub = function (list) {
    topics = (list || []).slice();
    if (Link.status === 'online') send({ t: 'sub', topics: topics });
  };
  Link.cmd = function (op, args) {
    return new Promise(function (res, rej) {
      if (Link.status === 'offline' || Link.status === 'replaced') { rej(fail('offline')); return; }
      var c = { id: nextId++, op: op, args: args || {}, res: res, rej: rej };
      c.timer = setTimeout(function () {
        delete inflight[c.id];
        var i = waiting.indexOf(c); if (i >= 0) waiting.splice(i, 1);
        rej(fail('timeout'));
      }, ACK_MS);
      if (Link.status === 'online') sendCmd(c); else waiting.push(c);
    });
  };
  Link.set = function (ch, v) {
    if (Link.status === 'offline' || Link.status === 'replaced') return false;
    if (Link.status === 'online' && send({ t: 'set', ch: ch, v: v, seq: ++seq })) return true;
    sets[ch] = v;
    return true;
  };
  Link.hasToken = function () { return !!getToken(); };
  // Тачпад: сообщение {t:'in', …} без ответа и без очереди — нет связи, значит не ушло (нажатое ПК отпустит сам через 1 с).
  Link.input = function (m) {
    if (Link.status !== 'online' || !ws || ws.readyState !== 1) return false;
    m.t = 'in';
    ws.send(JSON.stringify(m));
    return true;
  };
  // Ключ телефона для загрузки файла (POST up, заголовок X-Pulse-Token): только по защищённому каналу — ПК по Wi-Fi без шифрования
  // всё равно откажет, а ключ в открытой сети не нужен.
  Link.uploadToken = function () { return Link.state && Link.state.secure ? getToken() : null; };
  Link.retry = now;
  Link.adopt = function (token) { setToken(token); setMode('paired'); reopen(); };
  Link.forget = function () { setToken(null); setMode('guest'); reopen(); };
  Link.markOff = function () { setMode('off'); startOffPoll(); };

  function json(r) {
    return r.json().catch(function () { return {}; }).then(function (j) {
      if (r.ok) return j;
      var e = new Error(j && j.error ? j.error : 'HTTP ' + r.status);
      e.status = r.status;
      throw e;
    });
  }
  Link.pair = function (name, kind) {
    // Приложение открыло страницу по кабелю без проверенного сертификата (только чтобы взять отпечаток): здесь не сопрягаемся —
    // на 127.0.0.1 телефона могла ответить чужая программа. Сопряжение — после подтверждения отпечатка, по шифрованному каналу.
    try {
      if (window.PulseAndroid && PulseAndroid.channel && PulseAndroid.channel() === 'cable-open') {
        // До первого state (hello) языка ПК ещё нет: язык страницы (App.lang — прошлый или язык телефона).
        var lang = Link.state && Link.state.lang ? (Link.state.lang === 'en' ? 'en' : 'ru') : window.App && App.lang === 'en' ? 'en'
          : !window.App && !/^ru/i.test(navigator.language || 'ru') ? 'en' : 'ru';
        var e = new Error(lang === 'en' ? 'First confirm the PC fingerprint on the phone — then request control.' : 'Сначала подтвердите отпечаток компьютера на телефоне — потом запросите управление.');
        e.status = 409;
        return Promise.reject(e);
      }
    } catch (x) { /* старое приложение */ }
    return fetch(base + 'pair', { method: 'POST', cache: 'no-store', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name: name, kind: kind }) }).then(json);
  };
  Link.pairPoll = function (id) { return fetch(base + 'pair/' + id, { cache: 'no-store' }).then(json); };
})();
