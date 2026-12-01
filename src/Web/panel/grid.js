/* Пульс ПК — сетка плиток, страницы и поворот страницы панели (по макету «Стойки», страницы.html). ES2019, без библиотек.
 *
 * Раскладка — state.layout и patch 'layout' (PhoneLayout: {v, rev, cols, pages:[{id, title, game, portrait, landscape}]}); portrait и
 * landscape — один и тот же набор плиток с местами в своей сетке (собирает компьютер, PanelLayouts.Sync), сетка показывает список поворота.
 * Вертикально — cols столбцов (3) × 6 рядов, горизонтально — cols×2 (6) × 3 ряда (лишние ряды листаются вниз);
 * поворот — по размерам окна (ширина больше высоты; см. measure). Ширина клетки — от ширины экрана, высота ряда — по пропорции клетки
 * макета (116 px при 390×844, 106 px при 844×390), но не выше, чем помещается на экран.
 * DOM строится заново только при новой раскладке (state с другой раскладкой, patch layout) и при повороте; данные тем
 * идут в def.update плиток (tiles.js), смена страницы — сдвиг, без перестройки.
 * Страницы — свайп влево/вправо и переключатель внизу (названия страниц). Страница с привязкой к игре (page.game)
 * открывается сама, когда эта игра идёт (pc.game), и после игры возвращается прежняя (если человек не листал).
 * Подписка (Link.sub) — темы плиток видимой страницы: 'pc' — есть плитка показателей (или у страницы есть привязка
 * к игре — без pc игру не узнать), 'audio' — есть плитка звука, 'level:<канал>' — только для видимого микрофона.
 * Без раскладки (гость) — только 'pc', экран гостя — app.js. Гостю — своя неизменная страница показателей (GUEST: fps 3×2, gpu, cpu, ram,
 * net, часы; раскладка с сервера не нужна) — лист «попросить управление» ложится поверх неё, цифры видны без сопряжения.
 *
 * API — объект window.Grid:
 *   Grid.visibleTiles()   плитки видимой страницы в текущем повороте (объекты раскладки).
 *   Grid.topics()         последний отправленный набор тем.
 *   Grid.page()           id видимой страницы; Grid.go(id | номер) — открыть страницу.
 *   Grid.orient()         'p' — вертикально, 'l' — горизонтально.
 *   Grid.layout           текущая раскладка (null — гость); Grid.builds — сколько раз строился DOM (для тестов);
 *   Grid.rowHeight()      высота ряда в px.
 *   Grid.screen(topics)   экран во весь телефон (громкость…) закрыл плитки: подписка — ровно эти темы; null — снова плитки.
 *   Для правки (edit.js): Grid.apply(layout) — принять раскладку (ответ «stale» приносит актуальную); Grid.onChange(fn) —
 *   fn() после каждой перестройки и смены страницы; Grid.freeze(on) — пока открыт ввод (клавиатура меняет размер окна),
 *   поворот и размер не перестраивают сетку, по freeze(false) — перестроить по текущему повороту; Grid.refit() — пересчитать ряды.
 *   Grid.onRotate(fn) — fn(orient) после поворота (тачпад, правка); Grid.flipHint(id, rect) — откуда «едет» плитка при следующей
 *   перестройке (правка: отпущенная пальцем уже стоит на новом месте); Grid.rotations — сколько было поворотов (для тестов).
 * Перестройка той же страницы (правка раскладки) — плитки переезжают плавно (FLIP, Web Animations, 220 мс); поворот и новая
 * раскладка — без перехода. Ряд не ниже MINH: на коротком экране (iPhone в Safari) страница листается, а не сжимает плитки.
 *   Плитка с tile.missing строится видом Tiles.get('~missing') (edit.js), если он есть.
 * Тот же файл строит вид телефона в редакторе раскладок на ПК (editor/phone.html, план 3): там App и Link — заглушки
 * (editor/phone.js), App.preview = true — номер страницы не запоминается в localStorage; раскладка — Grid.apply, страница — Grid.go.
 */
(function () {
  'use strict';
  var PAGE_KEY = 'pulsepc.page', GAP = 6, SWIPE = 50, MOVE = 10;
  var ROWS = { p: 6, l: 3 };
  // Ниже этого ряд не сжимается — лишнее листается вниз (на iPhone в Safari высота окна меньше 844: панели браузера, SE —
  // раньше ряды сжимались до 70–86 px, и подписи плиток обрезались). Короткие ряды и узкие клетки — компактный вид (css: cmp, tight).
  var MINH = { p: 96, l: 88 }, CMP = 104, TIGHT = 118;
  // Пропорция клетки по макету: 390×844 — клетка 120,67×116; 844×390 — 129×106.
  var ASPECT = { p: 116 / ((374 - 2 * GAP) / 3), l: 106 / ((804 - 5 * GAP) / 6) };

  // Страница гостя: только показ, один раз заданная здесь. Вертикально — 3 столбца, горизонтально — 6.
  var GUEST = { cols: 3, pages: [{
    id: 'guest', title: '', game: '',
    portrait: [
      { id: 'g-fps', type: 'fps', x: 0, y: 0, w: 3, h: 2 }, { id: 'g-gpu', type: 'gpu', x: 0, y: 2, w: 1, h: 1 }, { id: 'g-cpu', type: 'cpu', x: 1, y: 2, w: 1, h: 1 },
      { id: 'g-ram', type: 'ram', x: 2, y: 2, w: 1, h: 1 }, { id: 'g-net', type: 'net', x: 0, y: 3, w: 1, h: 1 }, { id: 'g-clock', type: 'clock', x: 1, y: 3, w: 2, h: 1 },
    ],
    landscape: [
      { id: 'g-fps', type: 'fps', x: 0, y: 0, w: 3, h: 2 }, { id: 'g-gpu', type: 'gpu', x: 3, y: 0, w: 1, h: 1 }, { id: 'g-cpu', type: 'cpu', x: 4, y: 0, w: 1, h: 1 },
      { id: 'g-ram', type: 'ram', x: 5, y: 0, w: 1, h: 1 }, { id: 'g-net', type: 'net', x: 3, y: 1, w: 1, h: 1 }, { id: 'g-clock', type: 'clock', x: 4, y: 1, w: 2, h: 1 },
    ],
  }] };

  var rack = App.rack, nav = document.getElementById('pages');
  // Поворот — по размерам окна (как @media (orientation) в panel.css: ширина больше высоты), а не по mq.matches:
  // в Safari на iPhone matches внутри resize бывает ещё прежним (до пересчёта стилей), а change приходит не всегда.
  var mq = window.matchMedia ? window.matchMedia('(orientation: landscape)') : null;
  function measure() {
    var de = document.documentElement, w = window.innerWidth || de.clientWidth || 0, h = window.innerHeight || de.clientHeight || 0;
    if (!w || !h) return mq && mq.matches ? 'l' : 'p';
    return w > h ? 'l' : 'p';
  }
  var orient = measure();
  var layout = null, guest = false, json = '', cur = 0, pgs = [], tabs = [], mounted = [], cache = {}, sent = null, rowH = 0, builds = 0;
  var restored = false, screenTopics = null, frozen = false, changeFns = [], rotFns = [], away = false, flipHint = {}, hideT = 0, rotations = 0;
  var rm = window.matchMedia ? window.matchMedia('(prefers-reduced-motion: reduce)') : null;
  function calm() { return !!(rm && rm.matches); }
  var EASE = 'cubic-bezier(.2,.8,.2,1)';
  var game = { key: '', page: null, back: null };   // страница, открытая сама под игру, и куда вернуться

  // Вид телефона в редакторе на ПК (editor/phone.html, App.preview): страницу выбирает редактор, в память браузера ничего не пишется.
  function load(k) { if (App.preview) return null; try { return localStorage.getItem(k); } catch (e) { return null; } }
  function save(k, v) { if (App.preview) return; try { localStorage.setItem(k, v); } catch (e) { /* без памяти */ } }
  function view() { return layout || (guest ? GUEST : null); }
  function pages() { var v = view(); return v && v.pages ? v.pages : []; }
  function tilesOf(page) { return (orient === 'l' ? page.landscape : page.portrait) || []; }
  function index(id) {
    if (typeof id === 'number') return id;
    var ps = pages();
    for (var i = 0; i < ps.length; i++) if (ps[i].id === id) return i;
    return -1;
  }
  function norm(s) { return String(s || '').trim().toLowerCase(); }
  function fail(e) { setTimeout(function () { throw e; }); }
  function changed() { changeFns.forEach(function (f) { try { f(); } catch (e) { fail(e); } }); }

  // ───── построение ─────
  function unmountAll() {
    mounted.forEach(function (m) { if (m.def.unmount) { try { m.def.unmount(m.el, m.ctx); } catch (e) { fail(e); } } });
    mounted = [];
  }

  function mountTile(page, k, tile) {
    var el = document.createElement('div');
    var def = (tile.missing && Tiles.get('~missing')) || Tiles.get(tile.type) || Tiles.placeholder;
    el.className = 'm ' + Tiles.group(tile) + (tile.missing ? ' dead' : '');
    el.setAttribute('data-id', tile.id);
    el.setAttribute('data-type', tile.type);
    el.style.gridColumn = (tile.x + 1) + ' / span ' + Math.max(1, tile.w);
    el.style.gridRow = (tile.y + 1) + ' / span ' + Math.max(1, tile.h);
    var ctx = {
      tile: tile, page: page, orient: orient, topic: null, link: window.Link, app: window.App, t: Tiles.t,
      visible: function () { return k === cur; },
    };
    try { def.mount(el, tile, ctx); }
    catch (e) { fail(e); def = Tiles.placeholder; el.textContent = ''; def.mount(el, tile, ctx); }
    var m = { el: el, def: def, ctx: ctx, topics: Tiles.topics(tile) };
    mounted.push(m);
    return m;
  }

  // Плитки видимой страницы: где стояли до перестройки (для плавного переезда, FLIP). flipHint — подсказка правки
  // (плитку отпустили пальцем: она уже стоит на новом месте — оттуда и «едет», то есть стоит).
  function rects() {
    var out = {}, pg = pgs[cur];
    if (!pg) return out;
    var l = pg.querySelectorAll('.m[data-id]');
    for (var i = 0; i < l.length; i++) out[l[i].getAttribute('data-id')] = l[i].getBoundingClientRect();
    Object.keys(flipHint).forEach(function (id) { out[id] = flipHint[id]; });
    return out;
  }
  function flipFrom(before) {
    var pg = pgs[cur];
    if (!pg || !pg.animate) return;
    var l = pg.querySelectorAll('.m[data-id]');
    for (var i = 0; i < l.length; i++) {
      var el = l[i], b = before[el.getAttribute('data-id')], r = el.getBoundingClientRect(), from;
      if (!b) from = [{ opacity: 0, transform: 'scale(.94)' }, { opacity: 1, transform: 'none' }];
      else {
        var dx = b.left - r.left, dy = b.top - r.top, sx = b.width / (r.width || 1), sy = b.height / (r.height || 1);
        if (Math.abs(dx) < 1 && Math.abs(dy) < 1 && Math.abs(sx - 1) < .01 && Math.abs(sy - 1) < .01) continue;
        from = [{ transformOrigin: '0 0', transform: 'translate(' + dx + 'px,' + dy + 'px) scale(' + sx + ',' + sy + ')' }, { transformOrigin: '0 0', transform: 'none' }];
      }
      try { el.animate(from, { duration: 220, easing: EASE }); } catch (e) { /* без WAAPI */ }
    }
  }

  function build(flip) {
    var before = flip && !calm() ? rects() : null;
    flipHint = {};
    unmountAll();
    builds++;
    rack.textContent = '';
    nav.textContent = '';
    pgs = []; tabs = [];
    var ps = pages();
    nav.hidden = ps.length < 2;
    if (!ps.length) { resub(); changed(); return; }
    if (cur >= ps.length) cur = ps.length - 1;
    var cols = Math.max(1, view().cols || 3) * (orient === 'l' ? 2 : 1);
    var fresh = [];
    ps.forEach(function (page, k) {
      var pg = document.createElement('div');
      pg.className = 'pg';
      pg.setAttribute('data-page', page.id);
      pg.style.gridTemplateColumns = 'repeat(' + cols + ', minmax(0, 1fr))';
      tilesOf(page).forEach(function (tile) { var m = mountTile(page, k, tile); pg.appendChild(m.el); fresh.push(m); });
      rack.appendChild(pg);
      pgs.push(pg);
      var b = document.createElement('button');
      b.type = 'button';
      var s = document.createElement('span');
      s.textContent = page.title || String(k + 1);
      b.appendChild(s);
      b.addEventListener('click', function () { go(k, true); });
      nav.appendChild(b);
      tabs.push(b);
    });
    fit();
    // Новые страницы встают на места без перехода (иначе все разом «прилетают» из одной точки — и при каждом повороте).
    rack.classList.add('still');
    place(0);
    mark();
    reveal([cur]);
    void rack.offsetWidth;
    rack.classList.remove('still');
    // последние данные тем — сразу в новые плитки
    fresh.forEach(function (m) { m.topics.forEach(function (tp) { if (tp in cache) feed(m, tp, cache[tp]); }); });
    if (before) flipFrom(before);
    resub();
    checkGame();
    changed();
  }

  // Высота ряда: по пропорции клетки макета, но не выше, чем помещается ROWS рядов.
  function fit() {
    if (!view()) return;
    var cols = Math.max(1, view().cols || 3) * (orient === 'l' ? 2 : 1), rows = ROWS[orient];
    var wd = rack.clientWidth, ht = rack.clientHeight;
    if (!wd || !ht) return;
    var colW = (wd - (cols - 1) * GAP) / cols;
    var r = Math.max(MINH[orient], Math.min(colW * ASPECT[orient], (ht - (rows - 1) * GAP) / rows));
    if (rack.classList.contains('cmp') !== r < CMP) rack.classList.toggle('cmp', r < CMP);
    if (rack.classList.contains('tight') !== colW < TIGHT) rack.classList.toggle('tight', colW < TIGHT);
    if (r === rowH && rack.style.getPropertyValue('--rh')) return;      // без лишней записи: каждая — пересчёт стилей всей сетки
    rowH = r;
    rack.style.setProperty('--rh', rowH + 'px');
  }

  // Сдвиг страниц: соседи текущей — на ±100 %, дальние — там же (они скрыты), поэтому переход на любую страницу —
  // один экран, а не пролёт через все. Пишется только то, что изменилось (палец двигает две-три страницы).
  function place(dx) {
    for (var k = 0; k < pgs.length; k++) {
      var off = Math.max(-1, Math.min(1, k - cur)) * 100, d = Math.abs(k - cur) <= 1 ? dx : 0;      // дальние — скрыты, их не двигаем
      var tf = d ? 'translate3d(calc(' + off + '% + ' + d + 'px),0,0)' : 'translate3d(' + off + '%,0,0)';
      if (pgs[k]._tf !== tf) { pgs[k].style.transform = tf; pgs[k]._tf = tf; }
    }
  }
  // Текущая страница: класс, aria и переключатель — только при смене страницы, не на каждое движение пальца.
  function mark() {
    pgs.forEach(function (pg, k) {
      var on = k === cur;
      if (pg.classList.contains('on') === on) return;
      pg.classList.toggle('on', on);
      if (on) pg.removeAttribute('aria-hidden'); else pg.setAttribute('aria-hidden', 'true');
    });
    tabs.forEach(function (b, k) { if (b.classList.contains('cur') !== (k === cur)) b.classList.toggle('cur', k === cur); });
    var t = tabs[cur];
    if (t && nav.scrollWidth > nav.clientWidth + 1) {                  // страниц больше, чем влезает: текущая — в поле зрения
      var l = t.offsetLeft, r = l + t.offsetWidth;
      if (l < nav.scrollLeft || r > nav.scrollLeft + nav.clientWidth) nav.scrollLeft = Math.max(0, l - (nav.clientWidth - t.offsetWidth) / 2);
    }
    edges();
  }
  // Переключатель шире экрана: у края, за которым есть ещё страницы, — затухание (css more-l, more-r).
  function edges() {
    var over = nav.scrollWidth > nav.clientWidth + 1, x = nav.scrollLeft;
    var l = over && x > 2, r = over && x < nav.scrollWidth - nav.clientWidth - 2;
    if (nav.classList.contains('more-l') !== l) nav.classList.toggle('more-l', l);
    if (nav.classList.contains('more-r') !== r) nav.classList.toggle('more-r', r);
  }
  nav.addEventListener('scroll', edges, { passive: true });
  // Рисуются только видимые страницы (прочие — visibility:hidden: телефон их не красит и не держит слоями).
  function reveal(list) {
    clearTimeout(hideT); hideT = 0;
    pgs.forEach(function (pg, k) { var v = list.indexOf(k) >= 0; if (pg.classList.contains('vis') !== v) pg.classList.toggle('vis', v); });
  }
  function settle() { clearTimeout(hideT); hideT = setTimeout(function () { hideT = 0; if (!drag || !drag.on) reveal([cur]); }, calm() ? 0 : 300); }

  function go(id, byHand) {
    var k = index(id), ps = pages();
    if (k < 0 || k >= ps.length) return;
    if (byHand) { save(PAGE_KEY, ps[k].id); game.page = null; }   // человек выбрал сам — после игры не возвращаем
    if (k === cur) { place(0); settle(); return; }
    var from = cur;
    cur = k;
    reveal([from, k]);
    place(0);
    mark();
    settle();
    resub();
    changed();
  }

  // ───── подписки ─────
  function visibleTiles() { var p = pages()[cur]; return p ? tilesOf(p).slice() : []; }
  function resub() {
    var set = {};
    if (screenTopics) screenTopics.forEach(function (tp) { set[tp] = 1; });
    else if (!layout) set.pc = 1;
    else {
      visibleTiles().forEach(function (t) { Tiles.topics(t).forEach(function (tp) { set[tp] = 1; }); });
      if (pages().some(function (p) { return !!norm(p.game); })) set.pc = 1;
    }
    var list = away ? [] : Object.keys(set).sort(), key = list.join('|');     // страница скрыта — ничего не слушаем (уровни микрофона, поток звука)
    if (key === sent) return;
    sent = key;
    Link.sub(list);
  }

  // Страница скрыта (вкладка в фоне, экран погас, pagehide): подписки сняты, перетаскивания прерваны; вернулась — подписка заново.
  function setAway(on) {
    if (on === away) return;
    away = on;
    if (on && window.Controls && Controls.abortDrags) Controls.abortDrags();
    sent = null;
    resub();
  }
  document.addEventListener('visibilitychange', function () { setAway(document.visibilityState === 'hidden'); });
  window.addEventListener('pagehide', function () { setAway(true); });
  window.addEventListener('pageshow', function () { setAway(document.visibilityState === 'hidden'); });

  // ───── данные ─────
  function feed(m, topic, data) {
    m.ctx.topic = topic;
    try { m.def.update(m.el, data, m.ctx); } catch (e) { fail(e); }
  }

  // Страница под игру: игра началась — открыть её страницу; кончилась — вернуть прежнюю, если человек не листал.
  function checkGame() {
    if (!layout) return;
    var g = norm(cache.pc && cache.pc.game), ps = pages(), k = -1;
    if (g) for (var i = 0; i < ps.length; i++) if (norm(ps[i].game) === g) { k = i; break; }
    if (k >= 0) {
      if (game.key === g) return;
      game.key = g;
      game.back = ps[cur] ? ps[cur].id : null;
      game.page = ps[k].id;
      go(k, false);
    } else if (game.key) {
      var back = game.page && ps[cur] && ps[cur].id === game.page ? game.back : null;
      game.key = ''; game.page = null; game.back = null;
      if (back !== null && index(back) >= 0) go(back, false);
    }
  }

  function setLayout(l, isGuest) {
    var j = l ? JSON.stringify(l) : (isGuest ? 'guest' : '');
    if (j === json) { resub(); return; }
    var was = pages()[cur], had = !!layout;
    layout = l || null;
    guest = !l && !!isGuest;
    json = j;
    var ps = pages();
    if (!restored && layout && ps.length) {
      restored = true;
      var k = index(load(PAGE_KEY) || '');
      cur = k >= 0 ? k : 0;
    } else if (was) {
      var n = index(was.id);
      cur = n >= 0 ? n : Math.min(cur, Math.max(0, ps.length - 1));
    }
    // Правка той же страницы (переставили, сменили размер, убрали): плитки переезжают плавно, а не перескакивают.
    build(had && !!layout && !!was && !!ps[cur] && ps[cur].id === was.id);
  }

  Link.on('state', function (st) { setLayout(st && !st.guest ? st.layout : null, !!(st && st.guest)); });
  Link.on('patch', function (topic, data) {
    if (topic === 'layout') { setLayout(data); return; }
    cache[topic] = data;
    mounted.forEach(function (m) { if (m.topics.indexOf(topic) >= 0) feed(m, topic, data); });
    if (topic === 'pc') checkGame();
  });

  // ───── поворот и размер ─────
  // Safari на iPhone: orientationchange приходит до смены размеров, resize — один раз и иногда с промежуточным размером,
  // change у matchMedia может не прийти вовсе. Поэтому слушаем всё (resize, orientationchange, visualViewport, screen.orientation,
  // matchMedia) и проверяем ещё раз чуть позже; каждая проверка дешёвая: поворот не сменился — только высота ряда.
  function rotated() {
    if (frozen) return;
    var o = measure();
    if (o === orient) { fit(); return; }
    orient = o;
    rotations++;
    cancelSwipe();
    if (view()) build(false);
    rotFns.forEach(function (f) { try { f(o); } catch (e) { fail(e); } });
  }
  var later = [];
  function soon() {
    rotated();
    later.forEach(clearTimeout);
    later = [80, 250, 600].map(function (ms) { return setTimeout(rotated, ms); });
  }
  window.addEventListener('resize', rotated);
  window.addEventListener('orientationchange', soon);
  if (window.visualViewport && visualViewport.addEventListener) visualViewport.addEventListener('resize', rotated);
  try { if (screen.orientation && screen.orientation.addEventListener) screen.orientation.addEventListener('change', soon); } catch (e) { /* нет */ }
  if (mq) { if (mq.addEventListener) mq.addEventListener('change', soon); else if (mq.addListener) mq.addListener(soon); }
  // Панель Safari прячется и появляется без смены поворота — меняется только высота места под сетку.
  if (window.ResizeObserver) new ResizeObserver(function () { if (!frozen) fit(); }).observe(rack);

  // ───── свайп ─────
  // Палец двигает страницы не чаще кадра (requestAnimationFrame), только transform; соседние страницы видимы, пока тянут.
  var drag = null, swallow = false, swipeRaf = 0;
  function cancelSwipe() {
    if (swipeRaf) { cancelAnimationFrame(swipeRaf); swipeRaf = 0; }
    if (drag && drag.on) rack.classList.remove('drag');
    drag = null;
  }
  rack.addEventListener('pointerdown', function (e) {
    if (e.button > 0 || pgs.length < 2) return;
    if (e.target && e.target.closest && e.target.closest('[data-noswipe]')) return;
    drag = { id: e.pointerId, x: e.clientX, y: e.clientY, on: false, dx: 0 };
  });
  window.addEventListener('pointermove', function (e) {
    if (!drag || e.pointerId !== drag.id) return;
    var dx = e.clientX - drag.x, dy = e.clientY - drag.y;
    if (!drag.on) {
      if (Math.abs(dx) > MOVE && Math.abs(dx) > Math.abs(dy)) { drag.on = true; rack.classList.add('drag'); reveal([cur - 1, cur, cur + 1]); }
      else if (Math.abs(dy) > MOVE) { drag = null; return; }
      else return;
    }
    if ((cur === 0 && dx > 0) || (cur === pgs.length - 1 && dx < 0)) dx /= 3;      // край: тянется с сопротивлением
    drag.dx = dx;
    if (!swipeRaf) swipeRaf = requestAnimationFrame(function () { swipeRaf = 0; if (drag && drag.on) place(drag.dx); });
  });
  function release(e, cancel) {
    if (!drag || e.pointerId !== drag.id) return;
    var d = drag;
    drag = null;
    if (swipeRaf) { cancelAnimationFrame(swipeRaf); swipeRaf = 0; }
    if (!d.on) return;
    rack.classList.remove('drag');
    swallow = true;
    setTimeout(function () { swallow = false; }, 350);
    var k = cur;
    if (!cancel && Math.abs(d.dx) > SWIPE) k = d.dx < 0 ? cur + 1 : cur - 1;
    if (k !== cur && k >= 0 && k < pgs.length) go(k, true); else { place(0); settle(); }
  }
  window.addEventListener('pointerup', function (e) { release(e, false); });
  window.addEventListener('pointercancel', function (e) { release(e, true); });
  // нажатие, которым закончился свайп, — не нажатие плитки
  rack.addEventListener('click', function (e) { if (swallow) { swallow = false; e.stopPropagation(); e.preventDefault(); } }, true);

  window.Grid = {
    visibleTiles: visibleTiles,
    topics: function () { return sent === null ? [] : sent ? sent.split('|') : []; },
    page: function () { var p = pages()[cur]; return p ? p.id : null; },
    go: function (id) { go(id, true); },
    orient: function () { return orient; },
    rowHeight: function () { return rowH; },
    screen: function (list) { screenTopics = list ? list.slice() : null; resub(); },
    apply: function (l) { setLayout(l); },
    onChange: function (fn) { if (typeof fn === 'function') changeFns.push(fn); },
    freeze: function (on) { on = !!on; if (frozen === on) return; frozen = on; if (!on) rotated(); },
    refit: function () { fit(); },
    onRotate: function (fn) { if (typeof fn === 'function') rotFns.push(fn); },
    flipHint: function (id, rect) { if (id && rect) flipHint[id] = rect; },
    get rotations() { return rotations; },
    get layout() { return layout; },
    get builds() { return builds; },
  };
  resub();
})();
