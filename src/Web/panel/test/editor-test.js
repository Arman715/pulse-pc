// Тесты редактора раскладки на ПК (задача 2 плана 3). Гоняются в браузере против --panel-probe-server: раскладки — настоящие
// PanelLayouts во временной папке, программы — выдуманные (PanelWeb.SampleApps), нажатий редактор не делает вовсе.
// Итог: заголовок «OK n» или «FAIL k из n», подробности — в <pre id="out"> и в window.TEST.
(function () {
  'use strict';
  var base = location.pathname.replace(/p\/test\/[^/]*$/, '');          // /<ключ>/
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var T = window.TEST = { results: [], done: false, log: [] };
  var frame = null, w = null, key = '';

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
  function $(sel) { return w.document.querySelector(sel); }
  function $$(sel) { return Array.prototype.slice.call(w.document.querySelectorAll(sel)); }
  function E() { return w.Editor.state(); }
  function fw() { return $('#frame').contentWindow; }
  function load(k) {
    return new Promise(function (res) {
      if (frame) frame.remove();
      frame = document.createElement('iframe');
      frame.style.width = '1180px'; frame.style.height = '760px'; frame.style.border = '0'; frame.style.background = '#F2EEE5';
      frame.onload = function () { w = frame.contentWindow; res(w); };
      frame.src = base + 'editor/#e=' + encodeURIComponent(k);
      box.appendChild(frame);
    });
  }
  // Раскладка показана: состояние редактора и сетка фрейма с той же ревизией, страница на месте.
  function shown() {
    var s = E(), g = fw().Grid;
    return s.status === 'online' && s.layout && !s.busy && g && g.layout && g.layout.rev === s.layout.rev && g.orient() === s.orient
      && g.page() === s.page && fw().document.querySelector('.pg.on');
  }
  function page() { var s = E(); return s.layout.pages.filter(function (p) { return p.id === s.page; })[0]; }
  function tiles() { var s = E(), p = page(); return (s.orient === 'l' ? p.landscape : p.portrait) || []; }
  function tile(id) { return tiles().filter(function (x) { return x.id === id; })[0] || null; }
  function free(wd, ht, skip) {
    var s = E(), cols = s.layout.cols * (s.orient === 'l' ? 2 : 1), rows = s.orient === 'l' ? 3 : 6;
    for (var y = 0; y < rows; y++) for (var x = 0; x + wd <= cols; x++) {
      if (y + ht > rows) continue;
      var hit = tiles().some(function (o) { return o.id !== skip && x < o.x + o.w && o.x < x + wd && y < o.y + ht && o.y < y + o.h; });
      if (!hit) return { x: x, y: y };
    }
    return null;
  }
  function pe(target, type, x, y) {
    target.dispatchEvent(new w.PointerEvent(type, { pointerId: 1, pointerType: 'mouse', isPrimary: true, bubbles: true, cancelable: true,
      clientX: x, clientY: y, button: 0, buttons: type === 'pointerup' ? 0 : 1 }));
  }
  function mid(el) { var r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }
  async function drag(el, from, to) {
    pe(el, 'pointerdown', from.x, from.y);
    await sleep(20);
    pe(w, 'pointermove', from.x + 8, from.y + 8);
    await sleep(20);
    pe(w, 'pointermove', to.x, to.y);
    await sleep(40);
    pe(w, 'pointerup', to.x, to.y);
  }
  function row(k) { return $('.trow2[data-k="' + k + '"]'); }
  function rev() { return E().layout.rev; }

  var tests = [
    { name: 'неверный ключ — «Ключ редактора не подошёл», раскладки нет', fn: async function () {
      await load('nope');
      await until(function () { return $('#empty-lbl').textContent === w.Editor.t('badKey'); }, 4000, 'сообщение о ключе');
      check('столбцы скрыты', $('#cols').hidden);
    } },
    { name: 'вход: ключ убран из адреса и нигде не сохранён, раскладка показана', fn: async function () {
      await load(key);
      await until(shown, 6000, 'раскладка во фрейме');
      check('адрес без #e=', w.location.hash === '' && w.location.href.indexOf(key) < 0, w.location.href);
      var stores = [];
      [w.localStorage, w.sessionStorage].forEach(function (st) { for (var i = 0; i < st.length; i++) stores.push(st.getItem(st.key(i))); });
      check('ключа нет в localStorage/sessionStorage', !stores.some(function (v) { return String(v).indexOf(key) >= 0; }));
      check('телефон «Проба» выбран', $('#dev').selectedOptions[0].textContent === 'Проба');
      check('страницы вкладками', $$('#ptabs button[data-page]').length === E().layout.pages.length);
      check('строки ру/en все', w.Editor.missing().length === 0, w.Editor.missing().join(','));
    } },
    { name: 'цвета обвязки: в браузере тёмные по умолчанию, тема программы — только цвета #RRGGBB из списка', fn: async function () {
      await load(key);
      await until(shown, 6000, 'раскладка во фрейме');
      function v(k) { return w.getComputedStyle(w.document.documentElement).getPropertyValue('--' + k).trim().toUpperCase(); }
      check('тёмная бумага по умолчанию', v('base') === '#1C1B19' && v('ink1') === '#EEE9DF', v('base') + ' ' + v('ink1'));
      check('в браузере своя строка выбора телефона и «Повернуть»', !$('#dev-box').hidden && $('#rotate').offsetWidth > 0 && !w.document.documentElement.classList.contains('hosted'));
      check('значки у строк плиток', $$('#lib .trow2 svg use').length === 19);
      w.Editor.theme({ base: '#F2EEE5', ink1: 'red', ink2: '#12345', accent: '#C23B22', bogus: '#000000' }, 'light');
      check('цвет темы применён', v('base') === '#F2EEE5' && v('accent') === '#C23B22', v('base') + ' ' + v('accent'));
      check('не-цвет и чужие имена — мимо', v('ink1') === '#EEE9DF' && v('ink2') === '#CBC4B7' && w.document.documentElement.style.getPropertyValue('--bogus') === '');
      var bg = w.getComputedStyle(w.document.body).backgroundColor;
      check('бумага страницы — из темы', bg === 'rgb(242, 238, 229)', bg);
      var pbg = w.getComputedStyle(fw().document.body).backgroundColor, pane = fw().getComputedStyle(fw().document.documentElement).getPropertyValue('--base');
      check('телефон не перекрашен (вид «Стойки»)', pbg !== bg && pane.trim() === '', pbg + ' / ' + pane);
    } },
    { name: 'телефон целиком в высоту центра: на низком окне уменьшается, на высоком — обычный размер', fn: async function () {
      await load(key);
      await until(shown, 6000, 'раскладка во фрейме');
      function inside() {
        var pv = $('#preview').getBoundingClientRect(), st = $('#stage').getBoundingClientRect();
        return { ok: pv.bottom <= st.bottom + 1 && pv.bottom <= w.innerHeight && pv.top >= st.top - 1, pv: Math.round(pv.bottom), st: Math.round(st.bottom), h: w.innerHeight };
      }
      frame.style.height = '640px';
      await until(function () { return w.innerHeight === 640 && parseFloat($('#preview').style.getPropertyValue('--k')) < 1; }, 3000, 'уменьшение на низком окне');
      var low = inside();
      check('низкое окно (640): телефон виден целиком', low.ok, JSON.stringify(low));
      check('низкое окно: размер уменьшен', $('#preview').getBoundingClientRect().height < 518 - 4, $('#preview').getBoundingClientRect().height);
      frame.style.height = '860px';
      await until(function () { return w.innerHeight === 860 && $('#preview').getBoundingClientRect().height > 517; }, 3000, 'обычный размер на высоком окне');
      check('высокое окно (860): телефон виден целиком, 518 px', inside().ok, JSON.stringify(inside()));
      frame.style.height = '700px';
      await until(function () { return w.innerHeight === 700; }, 3000, 'окно 700');
      await new Promise(function (r) { setTimeout(r, 200); });
      check('окно 700: виден целиком', inside().ok, JSON.stringify(inside()));
      frame.style.height = '760px';
      await until(function () { return w.innerHeight === 760; }, 3000, 'окно 760');
    } },
    { name: 'список плиток: 4 группы, 19 строк (с «Клавишами» и «Выключить ПК»), поиск', fn: async function () {
      check('группы', $$('#lib .lbl').length === 4, $$('#lib .lbl').length);
      check('строки', $$('#lib .trow2').length === 19, $$('#lib .trow2').length);
      var f = $('#find');
      f.value = 'проц'; f.dispatchEvent(new w.Event('input'));
      check('поиск «проц» — процессор', $$('#lib .trow2').length === 1 && row('cpu'));
      f.value = 'диск'; f.dispatchEvent(new w.Event('input'));
      check('поиск «диск» — сеть, пинг, диски', $$('#lib .trow2').length === 1 && row('netdisk'));
      f.value = ''; f.dispatchEvent(new w.Event('input'));
      f.value = 'выкл'; f.dispatchEvent(new w.Event('input'));
      check('поиск «выкл» — «Выключить ПК» и таймер выключения', $$('#lib .trow2').length === 2 && row('pcOff') && row('timer'));
      f.value = ''; f.dispatchEvent(new w.Event('input'));
      check('поиск очищен', $$('#lib .trow2').length === 19);
    } },
    { name: 'страница: «+» добавляет пустую страницу и открывает её', fn: async function () {
      var n0 = E().layout.pages.length;
      $('#ptabs button.add').click();
      await until(function () { return E().layout.pages.length === n0 + 1 && E().page === E().layout.pages[n0].id && shown(); }, 4000, 'новая страница');
      check('пустая, вкладка выбрана', tiles().length === 0 && $('#ptabs button.on').getAttribute('data-page') === E().page);
      check('сетка 3 × 6, занято 0 из 18', $('#pg-grid').textContent.indexOf('0') >= 0 && $('#pg-grid').textContent.indexOf('18') >= 0, $('#pg-grid').textContent);
    } },
    { name: 'добавление: плитка из списка на свободную клетку', fn: async function () {
      var spot = free(1, 1), r0 = rev(), n0 = tiles().length;
      check('есть свободная клетка', !!spot);
      await drag(row('cpu'), mid(row('cpu')), w.Editor.cellPoint(spot.x, spot.y));
      await until(function () { return rev() > r0 && shown(); }, 4000, 'новая раскладка');
      var nw = tiles().filter(function (x) { return x.type === 'cpu' && x.x === spot.x && x.y === spot.y; })[0];
      check('процессор на месте', !!nw && tiles().length === n0 + 1, JSON.stringify(tiles()));
      await until(function () { return E().sel === nw.id; }, 2000, 'новая плитка выбрана');
      check('рамка выбранной во фрейме', fw().document.querySelector('.m.selt[data-id="' + nw.id + '"]'));
      T.added = nw.id;
    } },
    { name: 'перенос: плитка мышью на другую клетку', fn: async function () {
      var id = T.added, tl = tile(id), to = null;
      // другая клетка, справа от которой тоже свободно (для проверки размера дальше)
      for (var y = 0; y < 6 && !to; y++) for (var x = 0; x < 2 && !to; x++) {
        if (x === tl.x && y === tl.y) continue;
        var busy = tiles().some(function (o) { return o.id !== id && x < o.x + o.w && o.x < x + 2 && y < o.y + o.h && o.y < y + 1; });
        if (!busy) to = { x: x, y: y };
      }
      check('есть место 2×1', !!to);
      var r0 = rev();
      await drag($('#hit'), w.Editor.cellPoint(tl.x, tl.y), w.Editor.cellPoint(to.x, to.y));
      await until(function () { return rev() > r0 && shown(); }, 4000, 'раскладка после переноса');
      var now = tile(id);
      check('плитка перенесена', now && now.x === to.x && now.y === to.y, JSON.stringify(now));
    } },
    { name: 'размер: угол выбранной мышью и кнопки «Размер»', fn: async function () {
      var id = T.added, tl = tile(id);
      await until(function () { return !$('#rh').hidden; }, 2000, 'угол размера');
      var r0 = rev();
      await drag($('#rh'), mid($('#rh')), w.Editor.cellPoint(tl.x + 1, tl.y));
      await until(function () { return rev() > r0 && shown(); }, 4000, 'раскладка после угла');
      var now = tile(id);
      check('стала 2×1', now.w === 2 && now.h === 1, JSON.stringify(now));
      r0 = rev();
      $('#props [data-size="1x1"]').click();
      await until(function () { return rev() > r0 && shown(); }, 4000, 'раскладка после «1×1»');
      check('снова 1×1', tile(id).w === 1);
    } },
    { name: 'удаление: «Убрать плитку» и подтверждение', fn: async function () {
      var id = T.added, r0 = rev();
      $('#tile-remove').click();
      await sleep(50);
      check('сначала спрашивает', $('#tile-remove').textContent === w.Editor.t('sure') && rev() === r0);
      $('#tile-remove').click();
      await until(function () { return rev() > r0 && shown(); }, 4000, 'раскладка после удаления');
      check('плитки нет', !tile(id) && E().sel === '');
    } },
    { name: 'программа: выбор из списка; «Добавить свою программу…» — мост WPF или «доступно в программе»', fn: async function () {
      var r0 = rev();
      pe(row('button'), 'pointerdown', mid(row('button')).x, mid(row('button')).y);
      pe(w, 'pointerup', mid(row('button')).x, mid(row('button')).y);      // щелчок — в первое свободное место
      await until(function () { return rev() > r0 && shown() && E().sel && tile(E().sel).type === 'button'; }, 4000, 'новая кнопка');
      var id = E().sel;
      $('#tile-program').click();
      await until(function () { return $$('#pick .opt[data-app]').length > 1; }, 6000, 'список программ');
      $('#pick-add').click();
      check('в браузере — подсказка', !$('#pick-hint').hidden && $('#pick-hint').textContent === w.Editor.t('inApp'));
      var got = [];
      w.chrome = w.chrome || {};
      w.chrome.webview = { postMessage: function (m) { got.push(m); } };
      $('#pick-add').click();
      check('в программе — postMessage({t:"addApp"})', got.length === 1 && got[0].t === 'addApp', JSON.stringify(got));
      delete w.chrome.webview;
      $('#tile-program').click();
      await until(function () { return $$('#pick .opt[data-app]').length > 1; }, 6000, 'список программ снова');
      var opt = $$('#pick .opt[data-app]')[0], app = opt.getAttribute('data-app');
      r0 = rev();
      opt.click();
      await until(function () { return rev() > r0 && shown(); }, 4000, 'раскладка после выбора');
      var b = tile(id);
      check('кнопка открывает программу', b.do && b.do.kind === 'app' && b.do.app === app, JSON.stringify(b));
      check('подпись — имя программы', b.opt.label === opt.textContent, b.opt.label + ' / ' + opt.textContent);
    } },
    { name: 'stale: раскладку поправили мимо редактора — свежая раскладка и «Раскладка обновилась»', fn: async function () {
      w.Editor.pause(true);
      var r0 = rev();
      var b = await ctl('bind-game');
      check('правка «с телефона» прошла', b.ok, JSON.stringify(b));
      await sleep(150);
      check('редактор её не видел', rev() === r0);
      w.Editor.pause(false);
      pe(row('ram'), 'pointerdown', mid(row('ram')).x, mid(row('ram')).y);
      pe(w, 'pointerup', mid(row('ram')).x, mid(row('ram')).y);
      await until(function () { return !$('#msg').hidden; }, 4000, 'сообщение');
      check('сообщение', $('#msg').textContent === w.Editor.t('stale'), $('#msg').textContent);
      await until(function () { return rev() === b.rev && shown(); }, 4000, 'свежая раскладка');
      check('в ней правка «с телефона»', E().layout.pages.filter(function (p) { return p.id === 'game'; })[0].game === 'Deadlock');
    } },
    { name: 'переключение телефона: второй телефон, правка уходит ему, первый не меняется', fn: async function () {
      var p2 = await ctl('phone2'), r1 = rev(), first = E().device;
      await until(function () { return $$('#dev option').some(function (o) { return o.value === p2.id; }); }, 4000, 'второй телефон в списке');
      $('#dev').value = p2.id;
      $('#dev').dispatchEvent(new w.Event('change'));
      await until(function () { return E().device === p2.id && shown(); }, 4000, 'раскладка второго');
      $('#ptabs button[data-page="work"]').click();                       // на «Работе» есть свободные клетки
      await until(function () { return E().page === 'work' && shown(); }, 4000, 'страница «Работа»');
      var r0 = rev();
      pe(row('gpu'), 'pointerdown', mid(row('gpu')).x, mid(row('gpu')).y);
      pe(w, 'pointerup', mid(row('gpu')).x, mid(row('gpu')).y);
      await until(function () { return rev() > r0 && shown(); }, 4000, 'правка второго');
      $('#dev').value = first;
      $('#dev').dispatchEvent(new w.Event('change'));
      await until(function () { return E().device === first && shown(); }, 4000, 'снова первый');
      check('у первого ревизия прежняя', rev() === r1, rev() + ' / ' + r1);
    } },
    { name: 'поворот: горизонтальный вид и правка горизонтальной раскладки', fn: async function () {
      var last = E().layout.pages[E().layout.pages.length - 1].id;            // страница из теста «+»: на ней есть место
      $('#ptabs button[data-page="' + last + '"]').click();
      await until(function () { return E().page === last && shown(); }, 4000, 'новая страница');
      $('#rotate').click();
      await until(function () { return E().orient === 'l' && shown() && fw().innerWidth === 844; }, 4000, 'горизонтально');
      check('фрейм 844×390, сетка горизонтальная', fw().innerHeight === 390 && fw().Grid.orient() === 'l');
      var tl = tiles().filter(function (x) { return x.w === 1 && x.h === 1; })[0], to = free(1, 1);
      check('есть плитка 1×1 и место', !!tl && !!to);
      function pt(id) { return page().portrait.filter(function (x) { return x.id === id; })[0] || null; }
      function same() { var p = page(), a = p.portrait.map(function (x) { return x.id; }).sort().join(), b = p.landscape.map(function (x) { return x.id; }).sort().join(); return a === b ? '' : a + ' / ' + b; }
      var was = JSON.parse(JSON.stringify(pt(tl.id))), r0 = rev();
      await drag($('#hit'), w.Editor.cellPoint(tl.x, tl.y), w.Editor.cellPoint(to.x, to.y));
      await until(function () { return rev() > r0 && shown(); }, 4000, 'раскладка после переноса');
      var p = page(), now = p.landscape.filter(function (x) { return x.id === tl.id; })[0];
      check('перенесена в горизонтальной и закреплена там', now.x === to.x && now.y === to.y && now.lPinned === true, JSON.stringify(now));
      check('горизонтальная больше не собирается сама', p.landscapeAuto === false);
      check('в вертикальной место прежнее', pt(tl.id).x === was.x && pt(tl.id).y === was.y, JSON.stringify(pt(tl.id)));
      // Добавили в горизонтальной — есть и в вертикальной; убрали в горизонтальной — пропала и там.
      var spot = free(1, 1), n0 = page().portrait.length;
      check('есть свободная клетка в горизонтальной', !!spot);
      r0 = rev();
      await drag(row('gpu'), mid(row('gpu')), w.Editor.cellPoint(spot.x, spot.y));
      await until(function () { return rev() > r0 && shown(); }, 4000, 'раскладка после добавления');
      var nw = tiles().filter(function (x) { return x.type === 'gpu' && x.x === spot.x && x.y === spot.y; })[0];
      check('добавленная в горизонтальной встала на место и есть в вертикальной', !!nw && !!pt(nw.id) && page().portrait.length === n0 + 1 && !same(), same() || JSON.stringify(tiles()));
      await until(function () { return E().sel === nw.id; }, 2000, 'новая плитка выбрана');
      r0 = rev();
      $('#tile-remove').click(); await sleep(50); $('#tile-remove').click();
      await until(function () { return rev() > r0 && shown(); }, 4000, 'раскладка после удаления');
      check('убранная в горизонтальной пропала и в вертикальной', !tile(nw.id) && !pt(nw.id) && page().portrait.length === n0 && !same(), same());
      $('#rotate').click();
      await until(function () { return E().orient === 'p' && shown() && fw().innerWidth === 390; }, 4000, 'снова вертикально');
    } },
    { name: 'клавиши, значок, «Выключить ПК», пустая кнопка на телефоне — «Добавить» (1.6.1)', fn: async function () {
      var last = E().layout.pages[E().layout.pages.length - 1].id;
      $('#ptabs button[data-page="' + last + '"]').click();
      await until(function () { return E().page === last && shown(); }, 4000, 'страница из теста «+»');
      function add(k) {
        var r0 = rev(), n0 = tiles().length;
        pe(row(k), 'pointerdown', mid(row(k)).x, mid(row(k)).y);
        pe(w, 'pointerup', mid(row(k)).x, mid(row(k)).y);
        return until(function () { return rev() > r0 && shown() && tiles().length === n0 + 1 && E().sel && tile(E().sel); }, 4000, 'новая плитка ' + k)
          .then(function () { return E().sel; });
      }
      var id = await add('keys');
      check('новая «Клавиши»: без действия, значок клавиш', tile(id).do.kind === 'none' && tile(id).opt.icon === 'keys' && tile(id).opt.label === w.Editor.t('keys'), JSON.stringify(tile(id)));
      check('у неё поле «Клавиши», а не «Программа»; значка, пока нет сочетания, нет', $('#tile-keys') && !$('#tile-program') && !$('#tile-icons'));
      check('на телефоне — «настроить на ПК»', fw().document.querySelector('.m.empty[data-id="' + id + '"]'));
      var r0 = rev();
      $('#tile-keys').focus();
      $('#tile-keys').dispatchEvent(new w.KeyboardEvent('keydown', { code: 'ShiftLeft', key: 'Shift', shiftKey: true, ctrlKey: true, bubbles: true, cancelable: true }));
      check('одни модификаторы — не сохраняются', rev() === r0 && E().busy === false);
      $('#tile-keys').dispatchEvent(new w.KeyboardEvent('keydown', { code: 'Slash', key: '/', ctrlKey: true, bubbles: true, cancelable: true }));
      check('Ctrl + / — не сохраняется, и сказано почему', rev() === r0 && !$('#msg').hidden && $('#msg').textContent === w.Editor.t('keysUnsupported'), $('#msg').textContent);
      $('#tile-keys').dispatchEvent(new w.KeyboardEvent('keydown', { code: 'KeyS', key: 'S', shiftKey: true, ctrlKey: true, bubbles: true, cancelable: true }));
      await until(function () { return rev() > r0 && shown() && tile(id).do.kind === 'keys'; }, 4000, 'сочетание сохранено');
      check('Ctrl + Shift + S', tile(id).do.keys.join() === 'ctrl,shift,s', JSON.stringify(tile(id).do));
      await until(function () { return $('#tile-keys') && $('#tile-keys').value === 'Ctrl + Shift + S' && $('#tile-icons'); }, 2000, 'поле показывает сочетание, появился «Значок»');
      r0 = rev();
      $('#tile-keys-win').click();
      await until(function () { return rev() > r0 && shown(); }, 4000, 'Win добавлен');
      check('Win — галочкой, по порядку', tile(id).do.keys.join() === 'ctrl,shift,win,s', JSON.stringify(tile(id).do));
      var m = fw().document.querySelector('.m[data-id="' + id + '"]');
      check('на телефоне — кнопка с клавишами', m && !m.classList.contains('empty') && m.querySelectorAll('.kc span').length === 4, m && m.outerHTML.slice(0, 200));
      r0 = rev();
      $('#tile-icons button[data-icon="shot"]').click();
      await until(function () { return rev() > r0 && shown(); }, 4000, 'значок');
      check('значок — снимок', tile(id).opt.icon === 'shot' && $('#tile-icons button.on').getAttribute('data-icon') === 'shot');
      check('у каждого значка — имя для экранного диктора и подсказка', $$('#tile-icons button').every(function (x) {
        var n = x.getAttribute('aria-label'); return n && n.indexOf('ic_') !== 0 && x.title === n; }) && $('#tile-icons button[data-icon="shot"]').getAttribute('aria-label') === w.Editor.t('ic_shot'));
      var off = await add('pcOff');
      check('«Выключить ПК»: pc off, подпись, значок', tile(off).do.kind === 'pc' && tile(off).do.name === 'off' && tile(off).opt.label === w.Editor.t('pcOff') && tile(off).opt.icon === 'power', JSON.stringify(tile(off)));
      check('касание — удержание 1 с', $$('#props .fld.ro')[0].textContent === w.Editor.t('tapHold'));
      var b = await add('button');
      check('пустая кнопка на телефоне — «Добавить»', fw().document.querySelector('.m.empty[data-id="' + b + '"]') && fw().document.querySelector('.m[data-id="' + b + '"] .nm').textContent === fw().Controls.t('add'));
      check('у пустой — «Программа», значка нет (на телефоне она — «Добавить»)', $('#tile-program') && !$('#tile-icons'));
    } },
    { name: 'страница: «Убрать страницу» — сначала спрашивает, потом убирает и открывает соседнюю (1.6.1)', fn: async function () {
      var pages = E().layout.pages, n0 = pages.length, last = pages[n0 - 1].id, prev = pages[n0 - 2].id;
      $('#ptabs button[data-page="' + last + '"]').click();
      await until(function () { return E().page === last && shown(); }, 4000, 'последняя страница');
      var r0 = rev();
      $('#pg-del').click();
      await sleep(50);
      check('сначала спрашивает', $('#pg-del').textContent === w.Editor.t('sure') && $('#pg-del').classList.contains('sure') && rev() === r0);
      $('#pg-del').click();
      await until(function () { return E().layout.pages.length === n0 - 1 && shown(); }, 4000, 'страница убрана');
      check('открыта соседняя', E().page === prev, E().page + ' / ' + prev);
      check('вкладок на одну меньше', $$('#ptabs button[data-page]').length === n0 - 1);
      check('кнопка снова «Убрать страницу»', $('#pg-del').textContent === w.Editor.t('delPage'));
    } },
  ];

  async function run() {
    var fails = 0;
    await ctl('reset');
    key = (await ctl('editor')).key;
    for (var i = 0; i < tests.length; i++) {
      var t = tests[i], t0 = Date.now();
      try { await t.fn(); T.results.push({ name: t.name, ok: true }); log('OK   ' + t.name + ' (' + (Date.now() - t0) + ' мс)'); }
      catch (e) { fails++; T.results.push({ name: t.name, ok: false, error: String(e.message || e) }); log('FAIL ' + t.name + ' — ' + (e.message || e)); }
    }
    T.done = true;
    sum.textContent = fails ? 'FAIL ' + fails + ' из ' + tests.length : 'OK ' + tests.length;
    sum.className = fails ? 'bad' : 'ok';
    document.title = sum.textContent;
  }

  // Снимок (не тест): ?shot=1 — редактор на всё окно, выбрана громкость Discord, как на макете.
  async function shot() {
    document.body.style.margin = '0';
    sum.hidden = true; out.hidden = true;
    box.style.float = 'none'; box.style.margin = '0';
    await ctl('reset');
    key = (await ctl('editor')).key;
    await load(key);
    frame.style.width = '100vw'; frame.style.height = '100vh'; frame.style.display = 'block';
    // ?theme=light — цвета светлой темы программы, как их передаёт окно программы по мосту (без параметра — тёмные по умолчанию)
    if (new URLSearchParams(location.search).get('theme') === 'light') {
      frame.style.background = '#F2EEE5';
      w.Editor.theme({ base: '#F2EEE5', raised: '#F8F5EE', line: '#CFC7B8', ink1: '#1A1917', ink2: '#45423C', ink3: '#6F6A60', ink4: '#A8A194',
        accent: '#C23B22', good: '#2E7D4F', warn: '#95580F', bad: '#9E1B32' }, 'light');
    } else frame.style.background = '#1C1B19';
    // ?hosted=1 — вид как в окне программы (без своей строки выбора телефона и «Повернуть»: их даёт строка WPF)
    if (new URLSearchParams(location.search).get('hosted')) { w.document.documentElement.classList.add('hosted'); w.dispatchEvent(new w.Event('resize')); }
    await until(shown, 6000, 'раскладка');
    var vol = tiles().filter(function (x) { return x.type === 'vol'; })[0] || tiles()[0];
    pe($('#hit'), 'pointerdown', w.Editor.cellPoint(vol.x, vol.y).x, w.Editor.cellPoint(vol.x, vol.y).y);
    pe(w, 'pointerup', w.Editor.cellPoint(vol.x, vol.y).x, w.Editor.cellPoint(vol.x, vol.y).y);
    await sleep(800);
    document.title = 'shot ready';
    T.done = true;
  }

  if (new URLSearchParams(location.search).get('shot')) shot().catch(function (e) { document.title = 'shot FAIL ' + e.message; T.done = true; });
  else run();
})();
