/* Пульс ПК — экраны страницы панели (по макету «Стойки», подключение.html): гость с листом «Запросить управление»,
 * ждём «Разрешить» (код из 4 цифр), отказ или истёкший запрос, «управление выключено на компьютере», «нет связи»
 * (только после 1,5 с обрыва — это решает link.js), «открыта в другом месте» (4409). ES2019, без библиотек.
 *
 * API для задач 3–6 — объект window.App:
 *   App.rack            элемент #rack: место сетки плиток (grid.js; он же шлёт Link.sub). У #app класс ro — только показ (гость, управление
 *                       выключено), stale — нет связи (цифры серые).
 *   App.readOnly()      true, пока кнопки не работают (гость или управление выключено на ПК).
 *   App.askControl()    открыть лист «Запросить управление» (гость нажал кнопку плитки).
 *   App.t(key, a, b)    строка страницы на текущем языке; App.lang — 'ru' | 'en'; App.setLang(l) — сменить и перерисовать.
 *   App.missing()       ключи, которых нет в одном из языков (для теста).
 * Язык — из state.lang (язык программы на ПК), до первого входа — прошлый или язык телефона.
 */
(function () {
  'use strict';
  var S = {
    ru: {
      offTitle: 'Нет связи с компьютером',
      ago: 'Цифры на плитках — {0} назад. Нажатия не отправляются, пока связь не вернётся.',
      agoNever: 'Компьютер пока не ответил. Нажатия не отправляются, пока связи нет.',
      tryNext: 'Wi-Fi: переподключаюсь, попытка {0}, следующая через {1} с',
      tryNow: 'Wi-Fi: переподключаюсь, попытка {0}',
      tip1: 'Телефон и компьютер — в одной сети Wi-Fi',
      tip2: 'Пульс ПК открыт на компьютере',
      tip3: 'Компьютер не спит и не выключен',
      retryNow: 'Повторить сейчас', whatCheck: 'Что проверить',
      ctlOffTitle: 'Управление выключено на компьютере',
      ctlOffText: 'Показатели видны, кнопки не работают. Включить: на компьютере «Система» → «Телефон» → «Разрешить управление с телефона».',
      gotIt: 'Понятно',
      replTitle: 'Панель открыта в другом месте',
      replText: 'Этот телефон открыл панель в другой вкладке или окне. Здесь она остановлена, чтобы они не мешали друг другу.',
      replGo: 'Открыть здесь',
      guestTitle: 'Пульс ПК на {0}', guestTitleBare: 'Пульс ПК',
      guestText: 'Показатели уже видны. Чтобы нажимать кнопки, двигать звук и управлять музыкой, попросите управление — на компьютере нужно будет нажать «Разрешить».',
      nameLabel: 'Как назвать этот телефон',
      request: 'Запросить управление',
      guestNote: 'Пока не разрешено, плитки только показывают.',
      errNet: 'Запрос не ушёл: нет связи с компьютером.',
      waitTitle: 'Нажмите «Разрешить» на компьютере',
      waitText: 'На {0} пришло уведомление: «{1}» хочет управлять компьютером. Разрешить можно в разделе «Телефон». Проверьте, что код там тот же:',
      waitNote: 'Уведомления нет? Пульс ПК должен быть открыт. Запрос живёт 2 минуты.',
      cancel: 'Отменить запрос',
      noTitle: 'Компьютер не разрешил управление',
      noText: 'Показатели по-прежнему видны. Попросить снова можно в любой момент.',
      goneTitle: 'Запрос истёк',
      goneText: 'На компьютере не нажали «Разрешить» за 2 минуты. Показатели по-прежнему видны.',
      askAgain: 'Попросить ещё раз', justWatch: 'Только смотреть',
      noLink: 'нет связи', stopped: 'остановлена', phone: 'Телефон', browser: 'Браузер', thisPc: 'компьютере',
      sec: ['секунду', 'секунды', 'секунд'], min: ['минуту', 'минуты', 'минут'], hourPlus: 'больше часа',
    },
    en: {
      offTitle: 'No connection to the PC',
      ago: 'The numbers on the tiles are from {0} ago. Presses are not sent until the connection is back.',
      agoNever: 'The PC has not answered yet. Presses are not sent while there is no connection.',
      tryNext: 'Wi-Fi: reconnecting, attempt {0}, next in {1} s',
      tryNow: 'Wi-Fi: reconnecting, attempt {0}',
      tip1: 'The phone and the PC are on the same Wi-Fi network',
      tip2: 'Pulse PC is running on the PC',
      tip3: 'The PC is not asleep or turned off',
      retryNow: 'Retry now', whatCheck: 'What to check',
      ctlOffTitle: 'Control is turned off on the PC',
      ctlOffText: 'Readings are visible, buttons do not work. To turn it on, on the PC: System → Phone → Allow control from phone.',
      gotIt: 'Got it',
      replTitle: 'The panel is open elsewhere',
      replText: 'This phone opened the panel in another tab or window. It is paused here so the two do not get in each other’s way.',
      replGo: 'Use it here',
      guestTitle: 'Pulse PC on {0}', guestTitleBare: 'Pulse PC',
      guestText: 'Readings are already visible. To press buttons, change the sound and control music, ask for control — you will need to click “Allow” on the PC.',
      nameLabel: 'Name this phone',
      request: 'Request control',
      guestNote: 'Until it is allowed, tiles only show readings.',
      errNet: 'The request was not sent: no connection to the PC.',
      waitTitle: 'Click “Allow” on the PC',
      waitText: '{0} got a notification: “{1}” wants to control the PC. You can allow it in the Phone section. Check that the code there is the same:',
      waitNote: 'No notification? Pulse PC must be running. The request lasts 2 minutes.',
      cancel: 'Cancel request',
      noTitle: 'The PC did not allow control',
      noText: 'Readings are still visible. You can ask again at any time.',
      goneTitle: 'The request expired',
      goneText: 'Nobody clicked “Allow” on the PC within 2 minutes. Readings are still visible.',
      askAgain: 'Ask again', justWatch: 'Just watch',
      noLink: 'no connection', stopped: 'paused', phone: 'Phone', browser: 'Browser', thisPc: 'The PC',
      sec: ['second', 'seconds'], min: ['minute', 'minutes'], hourPlus: 'more than an hour',
    },
  };
  var LANG_KEY = 'pulsepc.lang', NAME_KEY = 'pulsepc.name';
  var RING = 226, PAIR_MS = 120000, POLL_MS = 1500;

  function load(k) { try { return localStorage.getItem(k); } catch (e) { return null; } }
  function save(k, v) { try { localStorage.setItem(k, v); } catch (e) { /* без памяти */ } }
  function $(id) { return document.getElementById(id); }
  function show(id, on) { var e = $(id); if (e.hidden === !!on) e.hidden = !on; }
  // Один проход и функция замены: «$» и «{1}» в имени телефона или ПК остаются как есть.
  function fmt(s, a, b) { var v = [a, b]; return s.replace(/\{(\d)\}/g, function (m, i) { return v[+i] === undefined ? m : String(v[+i]); }); }

  var lang = load(LANG_KEY) || ((navigator.language || 'ru').toLowerCase().indexOf('ru') === 0 ? 'ru' : 'en');
  if (!S[lang]) lang = 'ru';
  function t(k, a, b) { var v = S[lang][k]; if (v === undefined) v = S.ru[k]; return typeof v === 'string' ? fmt(v, a, b) : v; }

  function plural(n, forms) {
    if (lang !== 'ru') return n + ' ' + (n === 1 ? forms[0] : forms[1]);
    var d = n % 10, h = n % 100;
    return n + ' ' + (d === 1 && h !== 11 ? forms[0] : d >= 2 && d <= 4 && (h < 12 || h > 14) ? forms[1] : forms[2]);
  }
  function ago(ms) {
    var s = Math.max(1, Math.round(ms / 1000));
    if (s < 60) return plural(s, t('sec'));
    if (s < 3600) return plural(Math.floor(s / 60), t('min'));
    return t('hourPlus');
  }

  // Имя телефона по умолчанию: модель из строки браузера Android («Pixel 7»), iPhone, iPad или «Браузер».
  function guessName() {
    var ua = navigator.userAgent || '';
    var m = /Android [\d.]+; ([^;)]+?)(?: Build|\))/.exec(ua);
    if (m && m[1] && m[1] !== 'K' && !/^wv$/i.test(m[1])) return m[1].trim().slice(0, 40);
    if (/iPhone/.test(ua)) return 'iPhone';
    if (/iPad/.test(ua)) return 'iPad';
    if (/Android/.test(ua)) return 'Android';
    return t('browser');
  }
  // Приложение Android открывает страницу по /<ключ>/r.
  var kind = /\/r$/.test(location.pathname) ? 'android' : 'browser';

  var view = 'main';            // main | wait | result
  var sheetClosed = false, offSeen = false, help = false;
  var pair = null;              // {id, code, name, at, timer}
  var resultKind = 'no';

  function applyLang() {
    document.documentElement.lang = lang;
    Array.prototype.forEach.call(document.querySelectorAll('[data-t]'), function (e) { e.textContent = t(e.getAttribute('data-t')); });
    render();
  }

  function host() { return Link.state && Link.state.host ? Link.state.host : ''; }
  function clock() { var d = new Date(); $('top-time').textContent = d.getHours() + ':' + ('0' + d.getMinutes()).slice(-2); }

  function render() {
    var st = Link.status, mode = Link.mode, online = st === 'online';
    var top = $('top'), name = $('top-name');
    if (st === 'offline') { top.className = 'top down'; name.textContent = t('noLink'); }
    else if (st === 'replaced') { top.className = 'top'; name.textContent = t('stopped'); }
    else if (online) { top.className = 'top ' + (mode === 'off' ? 'warn' : 'ok'); name.textContent = host(); }
    var app = $('app');
    app.classList.toggle('ro', mode !== 'paired');
    app.classList.toggle('stale', st === 'offline');
    document.body.classList.toggle('full', view !== 'main');

    show('ban-offline', st === 'offline' && view === 'main');
    show('ban-replaced', st === 'replaced' && view === 'main');
    show('ban-off', online && mode === 'off' && !offSeen && view === 'main');
    var sheet = online && mode === 'guest' && !sheetClosed && view === 'main';
    show('sheet-guest', sheet);
    show('scrim', sheet);
    show('scr-wait', view === 'wait');
    show('scr-result', view === 'result');
    show('offline-tips', help);
    $('guest-title').textContent = host() ? t('guestTitle', host()) : t('guestTitleBare');
    if (st === 'offline') renderOffline();
    if (view === 'wait' && pair) $('wait-text').textContent = t('waitText', host() || t('thisPc'), pair.name);
    if (view === 'result') {
      $('result-title').textContent = t(resultKind === 'gone' ? 'goneTitle' : 'noTitle');
      $('result-text').textContent = t(resultKind === 'gone' ? 'goneText' : 'noText');
    }
  }

  function renderOffline() {
    $('offline-ago').textContent = Link.lastSeen ? t('ago', ago(Date.now() - Link.lastSeen)) : t('agoNever');
    var left = Math.ceil((Link.nextAt - Date.now()) / 1000);
    $('offline-try').textContent = left > 0 ? t('tryNext', Link.attempt, left) : t('tryNow', Link.attempt);
  }

  // ───── сопряжение ─────
  function request() {
    var input = $('pair-name'), btn = $('pair-go'), err = $('pair-err');
    var name = input.value.trim().slice(0, 40) || guessName();
    save(NAME_KEY, name);
    btn.disabled = true; err.hidden = true;
    Link.pair(name, kind).then(function (r) {
      btn.disabled = false;
      stopPair();
      pair = { id: r.id, code: String(r.code || ''), name: name, at: Date.now() };
      Array.prototype.forEach.call($('wait-code').children, function (s, i) { s.textContent = pair.code.charAt(i); });
      view = 'wait';
      tickRing();
      pair.timer = setInterval(poll, POLL_MS);
      pair.ring = setInterval(tickRing, 1000);
      render();
    }, function (e) {
      btn.disabled = false;
      if (e.status === 403) { Link.markOff(); offSeen = false; render(); return; }
      err.textContent = e.status ? e.message : t('errNet');
      err.hidden = false;
    });
  }
  function tickRing() {
    if (!pair) return;
    $('ring-arc').setAttribute('stroke-dashoffset', String(Math.round(RING * Math.min(1, (Date.now() - pair.at) / PAIR_MS))));
  }
  function poll() {
    var p = pair;
    if (!p) return;
    Link.pairPoll(p.id).then(function (r) {
      if (pair !== p) return;
      if (r.state === 'ok' && r.token) { stopPair(); view = 'main'; Link.adopt(r.token); render(); }
      else if (r.state === 'no' || r.state === 'gone') { stopPair(); resultKind = r.state; view = 'result'; render(); }
    }, function () {
      // Нет связи или управление выключили, пока ждали: запрос живёт 2 минуты, дальше — «истёк».
      if (pair === p && Date.now() - p.at > PAIR_MS + 10000) { stopPair(); resultKind = 'gone'; view = 'result'; render(); }
    });
  }
  function stopPair() { if (pair) { clearInterval(pair.timer); clearInterval(pair.ring); } pair = null; }

  function wire() {
    $('pair-name').value = load(NAME_KEY) || guessName();
    $('pair-go').addEventListener('click', request);
    $('pair-name').addEventListener('keydown', function (e) { if (e.key === 'Enter') request(); });
    $('sheet-grab').addEventListener('click', function () { sheetClosed = true; render(); });
    $('scrim').addEventListener('click', function () { sheetClosed = true; render(); });
    $('wait-cancel').addEventListener('click', function () { stopPair(); view = 'main'; sheetClosed = false; render(); });
    $('result-again').addEventListener('click', function () { view = 'main'; sheetClosed = false; render(); request(); });
    $('result-close').addEventListener('click', function () { view = 'main'; sheetClosed = true; render(); });
    $('offline-retry').addEventListener('click', function () { Link.retry(); });
    $('offline-help').addEventListener('click', function () { help = !help; render(); });
    $('off-ok').addEventListener('click', function () { offSeen = true; render(); });
    $('replaced-go').addEventListener('click', function () { Link.retry(); });
  }

  window.App = {
    rack: $('rack'),
    lang: lang,
    t: t,
    readOnly: function () { return Link.mode !== 'paired'; },
    askControl: function () { if (Link.mode === 'guest') { sheetClosed = false; view = 'main'; render(); } },
    setLang: function (l) { if (S[l]) { lang = App.lang = l; save(LANG_KEY, l); applyLang(); } },
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
    },
  };
  var App = window.App;

  Link.on('state', function (st) {
    if (st.lang && S[st.lang] && st.lang !== lang) App.setLang(st.lang);
    if (!st.guest) { stopPair(); if (view === 'wait') view = 'main'; }
    render();
  });
  Link.on('status', render);
  Link.on('mode', function (m) { if (m === 'off') offSeen = false; render(); });
  Link.on('forgot', function () { sheetClosed = false; render(); });

  // Страница стала «только показ» (гость, управление выключено, права сняты, открыта в другом месте) или скрыта:
  // правка, экран громкости, лист подтверждения и выбор программы закрываются — на них уже ничего нельзя нажать.
  var had = 0;
  function closeOverlays(what) {
    if (what !== 'sound' && window.Edit) Edit.end();
    if (what !== 'buttons' && window.VolumeScreen) VolumeScreen.close();
    if (what !== 'sound' && window.AppPicker) AppPicker.close();
    if (window.Controls && Controls.closeAsk) Controls.closeAsk();
    // Тачпад, диспетчер, файлы (план 5а) сами закрываются, когда их права сняли; здесь — «только показ», скрытие страницы, 4409.
    if (!what) ['TouchpadScreen', 'TasksScreen', 'FilesScreen'].forEach(function (n) { if (window[n]) window[n].close(); });
  }
  function rightsNow(r) {
    var lost = had & ~r;
    had = r;
    if (lost & 1) closeOverlays('buttons');
    if (lost & 2) closeOverlays('sound');
  }
  Link.on('state', function (st) { if (st.guest) { had = 0; closeOverlays(); } else rightsNow(st.rights | 0); });
  Link.on('patch', function (topic, data) { if (topic === 'rights') rightsNow(data | 0); });
  Link.on('mode', function (m) { if (m !== 'paired') closeOverlays(); });
  Link.on('forgot', function () { had = 0; closeOverlays(); });
  Link.on('status', function (s) { if (s === 'replaced') closeOverlays(); });
  document.addEventListener('visibilitychange', function () { if (document.visibilityState === 'hidden') closeOverlays(); });
  window.addEventListener('pagehide', function () { closeOverlays(); });

  // Safari на iPhone включает :active (отклик касания плиток и кнопок) только при слушателе touchstart.
  document.addEventListener('touchstart', function () { }, { passive: true });
  wire();
  clock();
  setInterval(clock, 15000);
  setInterval(function () { if (Link.status === 'offline') renderOffline(); }, 1000);
  applyLang();
  Link.connect();
})();
/* Старые Chrome (до 84 — Android 4.4 и часть 5.x): flex не понимает gap, и плитки и кнопки идут вплотную (п. 2 обновления 1.6.1).
 * Там, и только там, отступ ставится полем у второго и следующих видимых детей flex-контейнера — если своего поля у ребёнка нет
 * (margin-left:auto и прочие свои поля не трогаются). Новые браузеры сюда не заходят. */
(function () {
  'use strict';
  function flexGapWorks() {
    var d = document.createElement('div');
    d.style.cssText = 'display:flex;flex-direction:column;row-gap:1px;position:absolute;visibility:hidden';
    d.appendChild(document.createElement('div')); d.appendChild(document.createElement('div'));
    document.body.appendChild(d);
    var ok = d.scrollHeight === 1;
    d.parentNode.removeChild(d);
    return ok;
  }
  function fix() {
    var all = document.body.getElementsByTagName('*');
    for (var i = 0; i < all.length; i++) {
      var el = all[i], cs = getComputedStyle(el);
      if (cs.display !== 'flex' && cs.display !== 'inline-flex') continue;
      var dir = cs.flexDirection, col = dir.indexOf('column') === 0, rev = dir.indexOf('reverse') > 0;
      var g = parseFloat(col ? cs.rowGap : cs.columnGap);
      if (!(g > 0)) continue;
      var side = col ? (rev ? 'marginBottom' : 'marginTop') : (rev ? 'marginRight' : 'marginLeft'), first = true;
      for (var c = el.firstElementChild; c; c = c.nextElementSibling) {
        var ccs = getComputedStyle(c);
        if (ccs.display === 'none' || ccs.position === 'absolute' || ccs.position === 'fixed') continue;
        if (first) { first = false; continue; }
        if (c.getAttribute('data-gap') === side) continue;
        if (parseFloat(ccs[side]) !== 0 || c.style[side]) continue;
        c.style[side] = g + 'px';
        c.setAttribute('data-gap', side);
      }
    }
  }
  function start() {
    if (flexGapWorks()) return;
    document.documentElement.className += ' nogap';
    var pending = 0;
    fix();
    new MutationObserver(function () {
      if (pending) return;
      pending = setTimeout(function () { pending = 0; fix(); }, 1500);
    }).observe(document.body, { childList: true, subtree: true });
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
})();
