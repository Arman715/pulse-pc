/* Пульс ПК — плитки показателей страницы панели (по макету «Стойки», плитки.html): fps, gpu, cpu, ram, net, disk, clock.
 * Данные — тема 'pc' (PanelHub.PcData): fps, low, game, sec, cpu, cpuT, gpu, gpuT, vram, ramF, ramT, ping; null — показания нет: мелкие
 * строки — «—», большое число — тусклая строка обычного размера в окошке («нет игры», «нет данных»; класс none).
 * График каждой плитки — последние 120 показаний (за 2 мин при одном patch в секунду); без данных — пустой, без ошибок.
 * ES2019, без библиотек; стили — panel.css, только классы и CSSOM (CSP без встроенных стилей). */
(function () {
  'use strict';
  if (!window.Tiles) return;
  var HIST = 120, DASH = '—', HOT = 80, SVGNS = 'http://www.w3.org/2000/svg';
  var S = {
    ru: {
      lowLbl: 'худший 1 %', low1: '1 %: ', fpsWord: 'кадров в секунду', fpsWord2: 'кадров в секунду', load: 'загрузка', temp: 'Температура', mem: 'Память',
      used: 'занято', free: 'Свободно', total: 'Всего', gb: 'ГБ', tb: 'ТБ', min: 'мин', ms: 'мс', ping: 'Пинг', netPing: 'Сеть и пинг',
      ofGb: 'из {0} ГБ', diskFree: 'Свободно', onSys: 'системный', sysDrive: 'Системный', freeWord: 'свободно', clock: 'Часы', fps: 'FPS',
      noGame: 'нет игры', noData: 'нет данных',
    },
    en: {
      lowLbl: 'worst 1 %', low1: '1 %: ', fpsWord: 'frames per second', fpsWord2: 'frames per second', load: 'load', temp: 'Temperature', mem: 'Memory',
      used: 'used', free: 'Free', total: 'Total', gb: 'GB', tb: 'TB', min: 'min', ms: 'ms', ping: 'Ping', netPing: 'Network and ping',
      ofGb: 'of {0} GB', diskFree: 'Free', onSys: 'system', sysDrive: 'System', freeWord: 'free', clock: 'Clock', fps: 'FPS',
      noGame: 'no game', noData: 'no data',
    },
  };
  var states = new WeakMap();
  // История живёт дольше плитки: перестройка (поворот, новая раскладка) её не обнуляет. Ключ — вид и id плитки.
  var hist = {}, EMPTY = {};
  function record(tile) { var k = tile.type + '|' + tile.id; return hist[k] || (hist[k] = { h: [], last: null }); }
  function mkst(tile) { var r = record(tile); return { h: r.h, r: r }; }

  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function T(k) { var v = S[lang()][k]; return v === undefined ? S.ru[k] : v; }
  function num(v) { return typeof v === 'number' && isFinite(v); }
  function fmt(v, d) {
    if (!num(v)) return DASH;
    var s = v.toFixed(d || 0);
    return lang() === 'ru' ? s.replace('.', ',') : s;
  }
  function mk(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text !== undefined) e.textContent = text;
    return e;
  }
  function add(parent) { for (var i = 1; i < arguments.length; i++) parent.appendChild(arguments[i]); return parent; }
  function clamp(v, a, b) { return Math.max(a, Math.min(b, v)); }
  function row(cls) { return mk('div', 'row' + (cls ? ' ' + cls : '')); }
  function label(tile, text) { return mk('div', 'lab', text || Tiles.label(tile)); }

  // Большое число с маленькой единицей («72 %»). Нет значения — не «—» шрифтом цифр (на 104 px это белая полоса), а тусклая
  // строка обычного размера (класс none): word («нет игры») или «—».
  function setNum(e, text, unit, word) {
    var none = text === DASH;
    if (e.classList.contains('none') !== none) e.classList.toggle('none', none);
    e.textContent = none ? word || DASH : text;
    if (unit && !none) e.appendChild(mk('small', '', unit));
  }
  // Четыре цифры (FPS за тысячу) — мельче, чтобы влезли.
  function wide4(e) { e.classList.toggle('x4', !e.classList.contains('none') && e.textContent.length > 3); }
  function show(e, on) { if (e.hidden === on) e.hidden = !on; }
  // FPS нет: игры нет — «нет игры», игра идёт, а кадров не видно — «нет данных».
  function fpsNone(d) { return d.game ? T('noData') : T('noGame'); }
  function setHot(e, hot) { e.classList.toggle('hot', !!hot); }
  function tempText(v) { return num(v) ? fmt(v) + ' °C' : DASH; }
  // Короткое имя игры для узкой подписи: «Counter-Strike 2» → «CS2».
  function shortGame(g) {
    if (!g || g.length <= 8) return g || '';
    var parts = g.split(/[\s\-:]+/).filter(Boolean);
    if (parts.length > 1) return parts.map(function (x) { return /^\d+$/.test(x) ? x : x.charAt(0).toUpperCase(); }).join('').slice(0, 7);
    return g.slice(0, 7) + '…';
  }
  function kind(tile) { var w = tile.w || 1, h = tile.h || 1; return h >= 2 ? (w >= 3 ? 'xl' : 'big') : (w >= 2 ? 'wide' : 'one'); }
  // Один показатель — одна точка: тот же объект данных (повтор кеша после перестройки) и пустая отрисовка точку не добавляют.
  function push(st, d, v) {
    if (d === EMPTY || st.r.last === d) return;
    st.r.last = d;
    st.h.push(num(v) ? v : null);
    if (st.h.length > HIST) st.h.shift();
  }

  // Строка «подпись — значение» (2×2).
  function pair(k) {
    var r = row('j pr'), s = mk('span', 's val2', DASH);
    add(r, mk('span', 's dim', k), s);
    return { el: r, val: s, set: function (t, hot) { s.textContent = t; setHot(s, hot); } };
  }

  // График-линия (svg): последние показания слева направо, пустые места — пропуск. max — значение, соответствующее верху.
  function spark(cls) {
    var svg = document.createElementNS(SVGNS, 'svg');
    svg.setAttribute('class', 'spark ' + cls);
    svg.setAttribute('viewBox', '0 0 200 60');
    svg.setAttribute('preserveAspectRatio', 'none');
    var area = document.createElementNS(SVGNS, 'polyline'), line = document.createElementNS(SVGNS, 'polyline');
    area.setAttribute('class', 'a'); line.setAttribute('class', 'l');
    svg.appendChild(area); svg.appendChild(line);
    return {
      el: svg,
      draw: function (h, max) {
        var pts = [], first = null, last = null;
        for (var i = 0; i < h.length; i++) {
          if (h[i] === null) continue;
          var x = ((HIST - h.length + i) * 200 / (HIST - 1)).toFixed(1);
          var y = (60 - clamp(h[i] / max * 100, 4, 98) * 0.6).toFixed(1);
          if (first === null) first = x;
          last = x;
          pts.push(x + ',' + y);
        }
        line.setAttribute('points', pts.join(' '));
        area.setAttribute('points', pts.length ? first + ',60 ' + pts.join(' ') + ' ' + last + ',60' : '');
      },
    };
  }

  // Полоски кадров: n полосок на 120 показаний, высота — среднее по отрезку, охра — отрезок с провалом, последняя — яркая.
  function bars(n) {
    var box = mk('div', 'bars'), it = [];
    for (var i = 0; i < n; i++) { var b = mk('i'); b.style.height = '6%'; it.push(b); box.appendChild(b); }
    return {
      el: box,
      draw: function (h) {
        var vals = h.filter(function (v) { return v !== null; });
        var mean = vals.length ? vals.reduce(function (a, b) { return a + b; }, 0) / vals.length : 0, max = Math.max.apply(null, vals.concat([1]));
        var off = HIST - h.length;
        for (var j = 0; j < n; j++) {
          var a = Math.round(j * HIST / n), z = Math.round((j + 1) * HIST / n), sum = 0, c = 0, mn = Infinity;
          for (var k = a; k < z; k++) { var v = h[k - off]; if (v === undefined || v === null) continue; sum += v; c++; if (v < mn) mn = v; }
          var bar = it[j];
          bar.style.height = (c ? clamp(sum / c / max * 100, 6, 100) : 6) + '%';
          bar.className = !c ? '' : (j === n - 1 ? 'n' : (mean > 0 && mn < mean * 0.6 ? 's' : ''));
        }
      },
    };
  }

  // Вертикальная шкала температуры справа (1×1): охра от порога.
  function tbar() {
    var i = mk('i', 'tbar'), b = mk('b');
    b.style.height = '0%';
    i.appendChild(b);
    return { el: i, set: function (v) { b.style.height = (num(v) ? clamp(v, 0, 100) : 0) + '%'; setHot(b, num(v) && v >= HOT); } };
  }

  // ───── fps ─────
  function mountFps(el, tile) {
    var k = kind(tile), st = mkst(tile), fps = mk('div', 'n'), low = mk('div', 'n sub'), win = mk('div', 'win'), bs = null, gl = null, tm = null, out;
    if (k === 'one') {
      fps.classList.add('f42');
      var s = mk('div', 's');
      gl = label(tile, T('fps'));
      add(win, fps, s);
      add(el, win, gl);
      out = function (d) {
        setNum(fps, fmt(d.fps), '', fpsNone(d)); wide4(fps);
        s.textContent = num(d.fps) ? T('low1') + fmt(d.low) : '';
        gl.textContent = d.game ? T('fps') + ', ' + shortGame(d.game) : T('fps');
      };
    } else if (k === 'wide') {
      fps.classList.add('f54'); low.classList.add('f28');
      win.classList.add('hz', 'sb');
      gl = label(tile, T('fps'));
      var lowBox = add(mk('div', 'rt'), mk('div', 's dim', T('lowLbl')), low);
      add(win, fps, lowBox);
      add(el, win, gl);
      out = function (d) {
        setNum(fps, fmt(d.fps), '', fpsNone(d)); wide4(fps); setNum(low, fmt(d.low), '');
        show(lowBox, num(d.fps));
        gl.textContent = (d.game || T('fps')) + (num(d.sec) && d.game ? ', ' + Math.floor(d.sec / 60) + ' ' + T('min') : '');
      };
    } else {
      gl = mk('span', 'lab', T('fps')); tm = mk('span', 't', '');
      bs = bars(k === 'xl' ? 56 : 34);
      win.classList.add('tp');
      var word, lowBox;
      if (k === 'xl') {
        fps.classList.add('f104'); low.classList.add('f42');
        word = mk('div', 's dim mt2', T('fpsWord')); lowBox = add(mk('div', 'rt pt'), mk('div', 's dim', T('lowLbl')), low);
        add(win, add(row('j tp'), add(mk('div'), fps, word), lowBox));
      } else {
        fps.classList.add('f72'); low.classList.add('f26');
        word = mk('span', 's dim wrap', T('fpsWord2')); lowBox = add(row('mt2'), mk('span', 's dim', T('lowLbl')), low);
        add(win, add(row('mid'), fps, word), lowBox);
      }
      add(win, bs.el);
      add(el, add(mk('div', 'hd'), gl, tm), win);
      out = function (d) {
        setNum(fps, fmt(d.fps), '', fpsNone(d)); wide4(fps); setNum(low, fmt(d.low), '');
        show(word, num(d.fps)); show(lowBox, num(d.fps));
        gl.textContent = d.game || T('fps');
        tm.textContent = num(d.sec) && d.game ? Math.floor(d.sec / 60) + ' ' + T('min') : '';
        bs.draw(st.h);
      };
    }
    st.upd = function (d) { push(st, d, d.fps); out(d); };
    st.upd(EMPTY);
    return st;
  }

  // ───── gpu / cpu ─────
  function mountLoad(el, tile) {
    var isGpu = tile.type === 'gpu', LK = isGpu ? 'gpu' : 'cpu', TK = isGpu ? 'gpuT' : 'cpuT';
    var k = kind(tile), st = mkst(tile), n = mk('div', 'n'), tmp = mk('div', 's'), win = mk('div', 'win'), tb = null, sp = null, rows = [], lab = label(tile);
    if (k === 'one') {
      n.classList.add('f40'); tmp.classList.add('mt6');
      tb = tbar();
      add(win, n, tmp, tb.el);
      add(el, win, lab);
    } else if (k === 'wide') {
      n.classList.add('f40'); tmp.classList.add('mt6');
      sp = spark('h52');
      win.classList.add('hz', 'gap10');
      add(win, add(mk('div', 'fn'), n, tmp), sp.el);
      add(el, win, lab);
    } else {
      n.classList.add('f52');
      sp = spark('h34');
      win.classList.add('tp', 'gap4');
      var t = pair(T('temp'));
      add(win, add(row(), n, mk('span', 's dim', T('load'))), sp.el, t.el);
      rows.push(function (d) { t.set(tempText(d[TK]), num(d[TK]) && d[TK] >= HOT); });
      if (isGpu) {
        var m = pair(T('mem'));
        win.appendChild(m.el);
        rows.push(function (d) { m.set(num(d.vram) ? fmt(d.vram, 1) + ' ' + T('gb') : DASH); });
      }
      add(el, add(row('j'), lab), win);
    }
    st.upd = function (d) {
      var v = d[LK];
      push(st, d, v);
      setNum(n, fmt(v), '%', T('noData')); n.classList.toggle('x3', fmt(v) === '100');
      tmp.textContent = tempText(d[TK]);
      setHot(tmp, num(d[TK]) && d[TK] >= HOT);
      if (tb) tb.set(d[TK]);
      if (sp) sp.draw(st.h, 100);
      rows.forEach(function (f) { f(d); });
    };
    st.upd(EMPTY);
    return st;
  }

  // ───── ram ─────
  function mountRam(el, tile) {
    var k = kind(tile), st = mkst(tile), n = mk('div', 'n'), sub = mk('div', 's'), win = mk('div', 'win'), sp = null, rows = [], lab = label(tile);
    if (k === 'one') {
      n.classList.add('f30'); sub.classList.add('mt6');
      add(win, n, sub);
      add(el, win, lab);
    } else if (k === 'wide') {
      n.classList.add('f40'); sub.classList.add('mt6');
      sp = spark('h52');
      win.classList.add('hz', 'gap10');
      add(win, add(mk('div', 'fn'), n, sub), sp.el);
      add(el, win, lab);
    } else {
      n.classList.add('f52');
      sp = spark('h34');
      win.classList.add('tp', 'gap4');
      var fr = pair(T('free')), tt = pair(T('total'));
      add(win, add(row(), n, mk('span', 's dim', T('used'))), sp.el, fr.el, tt.el);
      add(el, add(row('j'), lab), win);
      rows.push(function (d) { fr.set(num(d.ramF) ? fmt(d.ramF, 1) + ' ' + T('gb') : DASH); tt.set(num(d.ramT) ? fmt(d.ramT, 1) + ' ' + T('gb') : DASH); });
    }
    st.upd = function (d) {
      var u = num(d.ramT) && num(d.ramF) ? Math.max(0, d.ramT - d.ramF) : null;
      push(st, d, u !== null && d.ramT > 0 ? u / d.ramT * 100 : null);
      setNum(n, fmt(u, u >= 100 ? 0 : 1), T('gb'), T('noData'));
      sub.textContent = num(d.ramT) ? T('ofGb').replace('{0}', fmt(d.ramT, 0)) : DASH;
      if (sp) sp.draw(st.h, 100);
      rows.forEach(function (f) { f(d); });
    };
    st.upd(EMPTY);
    return st;
  }

  // ───── net ─────
  function mountNet(el, tile) {
    var k = kind(tile), st = mkst(tile), n = mk('div', 'n f40'), win = mk('div', 'win'), sp = null;
    if (k === 'one') {
      add(win, n);
      add(el, win, label(tile, T('ping')));
    } else {
      sp = spark('h52');
      win.classList.add('hz', 'gap10');
      add(win, add(mk('div', 'fn'), n), sp.el);
      add(el, win, label(tile, T('netPing')));
    }
    st.upd = function (d) {
      push(st, d, d.ping);
      setNum(n, fmt(d.ping), T('ms'), T('noData')); n.classList.toggle('x3', num(d.ping) && fmt(d.ping).length > 2);
      if (sp) sp.draw(st.h, Math.max.apply(null, st.h.filter(function (v) { return v !== null; }).concat([50])));
    };
    st.upd(EMPTY);
    return st;
  }

  // ───── disk (системный диск: diskF — свободно, diskT — всего, ГБ) ─────
  function mountDisk(el, tile) {
    var k = kind(tile), st = mkst(tile), win = mk('div', 'win'), bar = mk('div', 'dbar'), fill = mk('b'), n, fr, tt;
    fill.style.width = '0%';
    bar.appendChild(fill);
    // от 1000 ГБ — в терабайтах, чтобы число влезало
    function gb(v) { return num(v) ? (v >= 1000 ? fmt(v / 1024, 1) + ' ' + T('tb') : fmt(v, v >= 100 ? 0 : 1) + ' ' + T('gb')) : DASH; }
    function big(v) { return num(v) && v >= 1000 ? [fmt(v / 1024, 1), T('tb')] : [num(v) ? fmt(v, v >= 100 ? 0 : 1) : DASH, T('gb')]; }
    if (k === 'one') {
      n = mk('div', 'n f30');
      add(win, n, mk('div', 's mt6', T('onSys')), bar);
    } else {
      win.classList.add('gap7');
      fr = mk('span', 's val2', DASH); tt = mk('span', 's val2', DASH);
      add(win, add(mk('div'), add(row('j'), mk('span', 's', T('sysDrive')), fr), bar), add(row('j'), mk('span', 's dim', T('total')), tt));
    }
    add(el, win, label(tile, T('diskFree')));
    st.upd = function (d) {
      var f = d.diskF, t = d.diskT, ok = num(f) && num(t) && t > 0, usedPct = ok ? clamp((t - f) / t * 100, 0, 100) : 0;
      fill.style.width = usedPct + '%';
      setHot(fill, ok && f / t < 0.1);
      if (n) { var b = big(f); setNum(n, b[0], b[1], T('noData')); }
      else { fr.textContent = num(f) ? gb(f) + ' ' + T('freeWord') : DASH; tt.textContent = gb(t); }
      setHot(fr || n, ok && f / t < 0.1);
    };
    st.upd(EMPTY);
    return st;
  }

  // ───── clock (часы самого телефона, тема не нужна) ─────
  function mountClock(el, tile) {
    var k = kind(tile), st = { h: [], timer: 0 }, win = mk('div', 'win'), n = mk('div', 'n'), d1 = mk('div', 's'), d2 = mk('div', 's'), last = '';
    if (k === 'one') {
      n.classList.add('f30'); d1.classList.add('mt6');
      add(win, n, d1);
    } else {
      n.classList.add('f42', 'mid500');
      win.classList.add('hz', 'sb');
      d1.classList.add('bone');
      add(win, n, add(mk('div', 'rt'), d1, d2));
    }
    add(el, win, label(tile, T('clock')));
    function pad(v) { return (v < 10 ? '0' : '') + v; }
    function dt(now, opts) { try { return new Intl.DateTimeFormat(lang() === 'en' ? 'en-GB' : 'ru-RU', opts).format(now); } catch (e) { return ''; } }
    st.upd = function () {
      var now = new Date(), txt = pad(now.getHours()) + ':' + pad(now.getMinutes()), key = txt + '|' + now.getDate() + '|' + lang();
      if (key === last) return;
      last = key;
      n.textContent = txt;
      if (k === 'one') d1.textContent = dt(now, { weekday: 'short', day: 'numeric', month: 'short' });
      else { d1.textContent = dt(now, { weekday: 'long' }); d2.textContent = dt(now, { day: 'numeric', month: 'long' }); }
    };
    st.upd();
    st.timer = setInterval(st.upd, 1000);
    return st;
  }

  function reg(type, mount) {
    Tiles.register(type, {
      mount: function (el, tile) { el.classList.add('mt', 'k-' + kind(tile)); states.set(el, mount(el, tile)); },
      update: function (el, data) {
        var st = states.get(el);
        if (st) st.upd(data && typeof data === 'object' ? data : {});
      },
      unmount: function (el) { var st = states.get(el); if (st && st.timer) clearInterval(st.timer); states.delete(el); },
    });
  }
  reg('fps', mountFps); reg('gpu', mountLoad); reg('cpu', mountLoad); reg('ram', mountRam);
  reg('net', mountNet); reg('disk', mountDisk); reg('clock', mountClock);

  window.MetricTiles = {
    HIST: HIST,
    history: function (el) { var st = states.get(el); return st ? st.h.slice() : null; },
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
    },
  };
})();
