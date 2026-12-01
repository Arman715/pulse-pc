/* Пульс ПК — погода и ночной режим (макеты «Стойки»: плитки.html «Часы и погода», подключение.html «Ночной режим»).
 * ES2019, без библиотек. Часы (clock) — в tiles/metrics.js (план 2): время телефона, без темы.
 *
 * Погода (weather): тема 'weather' (ПК спрашивает Open-Meteo раз в 30 мин, только пока плитка видна; город выбирают на ПК).
 *   1×1 — температура, значок и погода словами, подпись — город; 2×1 — ещё ветер и три часа вперёд (00, 03, 06).
 *   Город не выбран — «Город выбирают на ПК». Нет связи — прошлое (stale) или текст ошибки.
 * Ночной режим: настройка с ПК (state.night, patch 'night': mode off | on | sched, from, to, dim). Ночью (вручную, по расписанию
 *   или — если включено — через 10 минут без касаний) у body класс 'night': панели чёрные с тонкими краями, цифры на 60 %;
 *   касание будит на минуту (само это касание ничего не нажимает); раз в 3 минуты рисунок сдвигается на 2 px против выгорания.
 *   В редакторе на ПК (App.preview) ночного режима нет.
 *
 * API — window.WeatherTiles: t(key), missing(), weather() — последнее 'weather', icon(code, day) и say(code) — значок и слова погоды;
 *   window.Night: active(), prefs(), now (функция «который час» — подменяется в тестах), check() — пересчитать сейчас, shift() — сдвиг.
 */
(function () {
  'use strict';
  var S = {
    ru: {
      weather: 'Погода', noCity: 'Город выбирают на ПК', ms: '{0} м/с', nightTill: 'ночь до {0}',
      w0: 'ясно', w1: 'малооблачно', w2: 'облачно', w3: 'пасмурно', w45: 'туман', w51: 'морось', w61: 'дождь', w66: 'ледяной дождь',
      w71: 'снег', w77: 'снежная крупа', w80: 'ливень', w85: 'снегопад', w95: 'гроза', wait: 'ждём ПК…',
    },
    en: {
      weather: 'Weather', noCity: 'Choose the city on the PC', ms: '{0} m/s', nightTill: 'night till {0}',
      w0: 'clear', w1: 'mostly clear', w2: 'partly cloudy', w3: 'overcast', w45: 'fog', w51: 'drizzle', w61: 'rain', w66: 'freezing rain',
      w71: 'snow', w77: 'snow grains', w80: 'showers', w85: 'snow showers', w95: 'thunderstorm', wait: 'waiting for PC…',
    },
  };
  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k, a) { var v = S[lang()][k]; if (v === undefined) v = S.ru[k]; if (v === undefined) return k; return a === undefined ? v : v.replace('{0}', a); }

  var K = Controls.kit, h = K.h, icon = K.icon;
  var weathers = [], wx = null;
  var Night = { now: function () { return new Date(); } };

  function deg(v) { v = Math.round(+v || 0); return (v < 0 ? '−' + (-v) : String(v)) + '°'; }

  // ───── погода ─────
  function sayKey(c) {
    c = +c;
    return c === 0 ? 'w0' : c === 1 ? 'w1' : c === 2 ? 'w2' : c === 3 ? 'w3' : c === 45 || c === 48 ? 'w45' : c >= 51 && c <= 57 ? 'w51'
      : c === 66 || c === 67 ? 'w66' : c >= 61 && c <= 65 ? 'w61' : c === 77 ? 'w77' : c >= 71 && c <= 75 ? 'w71' : c >= 80 && c <= 82 ? 'w80'
        : c === 85 || c === 86 ? 'w85' : c >= 95 ? 'w95' : 'w3';
  }
  function say(c) { return t(sayKey(c)); }
  function wicon(c, day) {
    var k = sayKey(c);
    return k === 'w0' || k === 'w1' ? (day === false ? 'i-moon' : 'i-sun') : k === 'w45' ? 'i-fog' : k === 'w51' || k === 'w61' || k === 'w66' || k === 'w80' ? 'i-rain'
      : k === 'w71' || k === 'w77' || k === 'w85' ? 'i-snow' : k === 'w95' ? 'i-storm' : 'i-cloud';
  }

  function mountWeather(el, tile) {
    var wide = (tile.w || 1) >= 2, win = h('div', 'win'), lab = h('div', 'lab');
    el.classList.add('wx');
    var row = h('div', 'row mid wx-now'), tv = h('span', 'n wx-t'), ic = icon('i-cloud', 'wx-i'), say1 = h('div', 's mt6');
    row.appendChild(tv); row.appendChild(ic);
    var hours = [];
    if (wide) {
      win.classList.add('hz', 'sb', 'wx-w');
      var left = h('div', 'wx-l');
      left.appendChild(row); left.appendChild(say1);
      win.appendChild(left);
      for (var i = 0; i < 3; i++) {
        var col = h('div', 'wx-h'), hl = h('div', 's dim'), hi = icon('i-cloud', 'wx-hi'), ht = h('div', 's bone');
        col.appendChild(hl); col.appendChild(hi); col.appendChild(ht);
        win.appendChild(col);
        hours.push({ col: col, h: hl, i: hi, t: ht });
      }
    } else { win.appendChild(row); win.appendChild(say1); }
    var none = h('div', 's wrap wx-none');
    win.appendChild(none);
    el.appendChild(win); el.appendChild(lab);
    var m = { el: el, render: function () {
      var d = wx, ok = !!(d && d.city && !d.none && d.t !== undefined);
      row.hidden = say1.hidden = !ok;
      hours.forEach(function (x) { x.col.hidden = !ok; });
      none.hidden = ok;
      el.classList.toggle('stale', !!(d && d.stale));
      if (!ok) {
        none.textContent = !d ? t('wait') : d.none ? t('noCity') : (d.error || t('wait'));
        lab.textContent = d && d.city ? d.city : t('weather');
        return;
      }
      tv.textContent = deg(d.t);
      K.setIcon(ic, wicon(d.code, d.day));
      say1.textContent = say(d.code) + (wide && d.wind !== null && d.wind !== undefined ? ', ' + t('ms', d.wind) : '');
      (d.hours || []).slice(0, 3).forEach(function (x, k) { var c = hours[k]; if (!c) return; c.h.textContent = x.h; K.setIcon(c.i, wicon(x.code, x.day)); c.t.textContent = deg(x.t); });
      hours.forEach(function (c, k) { c.col.hidden = !(d.hours && d.hours[k]); });
      lab.textContent = wide ? t('weather') + ', ' + d.city : d.city;
    } };
    weathers.push(m);
    el._wx = m;
    m.render();
  }

  Tiles.register('weather', {
    topics: function () { return ['weather']; },
    mount: mountWeather, update: function () { },
    unmount: function (el) { weathers = weathers.filter(function (x) { return x !== el._wx; }); el._wx = null; },
  });
  Link.on('patch', function (topic, data) {
    if (topic === 'weather' && data && typeof data === 'object') { wx = data; weathers.forEach(function (m) { m.render(); }); }
    else if (topic === 'night' && data && typeof data === 'object') setPrefs(data);
  });

  // ───── ночной режим ─────
  var prefs = { mode: 'off', from: '23:00', to: '08:00', dim: false }, wakeUntil = 0, lastTouch = Date.now(), on = false, shiftN = 0, checkT = 0, shiftT = 0, nightLab = null;
  var IDLE_MS = 10 * 60000, WAKE_MS = 60000, SHIFT_MS = 3 * 60000;
  var SHIFTS = [[0, 0], [2, 0], [2, 2], [0, 2]];

  function mins(s) { var p = String(s || '').split(':'); return (+p[0] || 0) * 60 + (+p[1] || 0); }
  function byClock(d) {
    if (prefs.mode === 'on') return true;
    if (prefs.mode !== 'sched') return false;
    var x = d.getHours() * 60 + d.getMinutes(), a = mins(prefs.from), b = mins(prefs.to);
    return a === b ? false : a < b ? x >= a && x < b : x >= a || x < b;
  }
  function wanted() {
    if (window.App && App.preview) return false;
    var d = Night.now(), clockOn = byClock(d), idleOn = !!prefs.dim && Date.now() - lastTouch >= IDLE_MS;
    return (clockOn || idleOn) && Date.now() >= wakeUntil;
  }
  function label() {
    if (!nightLab) {
      var r = document.querySelector('#top .r');
      if (!r) return;
      nightLab = h('span', 'nlab');
      nightLab.hidden = true;
      r.appendChild(nightLab);
    }
    var sched = prefs.mode === 'sched' && byClock(Night.now());
    nightLab.textContent = sched ? t('nightTill', prefs.to.replace(/^0(\d)/, '$1')) : '';
    nightLab.hidden = !(on && sched);
    var name = document.getElementById('top-name');
    if (name) name.hidden = on && sched;
  }
  function apply(v) {
    if (v === on) { label(); return; }
    on = v;
    document.body.classList.toggle('night', on);
    clearInterval(shiftT); shiftT = 0;
    if (on) shiftT = setInterval(shift, SHIFT_MS);
    else { shiftN = 0; place(); }
    label();
  }
  function place() {
    var app = document.getElementById('app');
    if (!app) return;
    var s = SHIFTS[shiftN % SHIFTS.length];
    app.style.transform = s[0] || s[1] ? 'translate(' + s[0] + 'px, ' + s[1] + 'px)' : '';
  }
  function shift() { shiftN++; place(); }
  function check() { apply(wanted()); }
  function sync() {
    clearInterval(checkT); checkT = 0;
    if (prefs.mode !== 'off' || prefs.dim) checkT = setInterval(check, 20000);
    check();
  }
  function setPrefs(p) {
    prefs = { mode: p.mode === 'on' || p.mode === 'sched' ? p.mode : 'off', from: p.from || '23:00', to: p.to || '08:00', dim: !!p.dim };
    sync();
  }
  // Касание будит на минуту и считается «касанием» для автозатемнения. Само нажатие проходит как обычно.
  // Касание ночью только будит: само нажатие (кнопка в темноте) не проходит — ни pointerdown, ни click после него.
  var swallowClick = false;
  document.addEventListener('pointerdown', function (e) {
    lastTouch = Date.now();
    if (!on) return;
    wakeUntil = Date.now() + WAKE_MS; apply(false); setTimeout(check, WAKE_MS + 50);
    e.stopPropagation(); e.preventDefault();
    swallowClick = true;
    setTimeout(function () { swallowClick = false; }, 600);
  }, true);
  document.addEventListener('click', function (e) { if (swallowClick) { swallowClick = false; e.stopPropagation(); e.preventDefault(); } }, true);
  Link.on('state', function (st) { if (st && st.night) setPrefs(st.night); });

  Night.active = function () { return on; };
  Night.prefs = function () { return prefs; };
  Night.check = function () { check(); return on; };
  Night.shift = function () { shift(); return SHIFTS[shiftN % SHIFTS.length]; };
  Night.idle = function (ms) { lastTouch = Date.now() - ms; check(); return on; };
  window.Night = Night;

  window.WeatherTiles = {
    t: t, weather: function () { return wx; }, icon: wicon, say: say,
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
    },
  };
})();
