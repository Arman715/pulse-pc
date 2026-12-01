/* Пульс ПК — плитка «Сейчас играет» (макет «Стойки»: плитки.html, «Музыка и задачи»; страницы.html, «Работа»). ES2019, без библиотек.
 *
 * Табак. Любой плеер Windows (Spotify, Яндекс Музыка, браузер): название, исполнитель, обложка, позиция; кнопки «предыдущий»,
 * «играть / пауза», «следующий» → media.play {act}. 2×1 — обложка, название и круглая кнопка; 3×1 и 2×2 — с полосой и кнопками;
 * 3×2 — крупная обложка, полоса с бегунком: перемотка пальцем → media.seek {ms} (на отпускании).
 * Темы: 'now' (ПК читает плеер раз в 1 с, только пока плитка видна, и шлёт только изменения — позицию между ними двигает телефон),
 * 'now:cover' — обложка трека ({k, img}), показывается, если k совпадает с now.cover. Право — PanelRight.Media.
 *
 * API — window.NowTiles: t(key), missing(), data() — последнее 'now' (для тестов), pos() — позиция у телефона, мс.
 */
(function () {
  'use strict';
  var S = {
    ru: { nothing: 'Ничего не играет', hint: 'включите музыку на ПК', music: 'Музыка', keys: 'управление медиаклавишами', prev: 'Предыдущий', next: 'Следующий', play: 'Играть', pause: 'Пауза', wait: 'ждём ПК…' },
    en: { nothing: 'Nothing playing', hint: 'play some music on the PC', music: 'Music', keys: 'controlled with media keys', prev: 'Previous', next: 'Next', play: 'Play', pause: 'Pause', wait: 'waiting for PC…' },
  };
  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k) { var v = S[lang()][k]; return v === undefined ? (S.ru[k] === undefined ? k : S.ru[k]) : v; }

  var K = Controls.kit, h = K.h, icon = K.icon;
  var now = null, at = 0, cover = null, live = [], ticker = 0, ownPos = null;

  function playing() { return !!(now && now.on && now.st === 'play'); }
  function pos() {
    if (!now || !now.on) return 0;
    if (ownPos !== null) return ownPos;
    var p = now.pos + (playing() ? Date.now() - at : 0);
    return now.dur > 0 ? Math.min(p, now.dur) : p;
  }
  function mmss(ms) { var s = Math.max(0, Math.floor((ms || 0) / 1000)), m = Math.floor(s / 60); return m + ':' + (s % 60 < 10 ? '0' : '') + (s % 60); }
  function can(tile) { return !K.readOnly() && Controls.allowed(tile); }
  function syncTicker() {
    var need = playing() && live.length > 0;
    if (need && !ticker) ticker = setInterval(function () { live.forEach(function (m) { m.tick(); }); }, 1000);
    else if (!need && ticker) { clearInterval(ticker); ticker = 0; }
  }
  function render() { live.forEach(function (m) { m.render(); }); syncTicker(); }

  function act(m, a) {
    if (!K.gate(m.tile)) return;
    m.busy = true;
    m.el.classList.add('wait');
    try { if (navigator.vibrate) navigator.vibrate(10); } catch (e) { /* нет вибрации */ }
    // Сразу показываем ожидаемое (играть ↔ пауза), patch с ПК поправит.
    if (now && now.on && (a === 'toggle')) { now.pos = pos(); at = Date.now(); now.st = now.st === 'play' ? 'pause' : 'play'; render(); }
    Link.cmd('media.play', { act: a }).then(function () { m.busy = false; m.el.classList.remove('wait'); }, function (e) {
      m.busy = false; m.el.classList.remove('wait');
      m.err = (e && e.message) || ''; m.render();
      setTimeout(function () { m.err = ''; m.render(); }, 3000);
    });
  }

  function mount(el, tile) {
    var w = tile.w || 2, hh = tile.h || 1, big = w >= 3 && hh >= 2, small = w === 2 && hh === 1, tall = w === 2 && hh === 2;
    var m = { el: el, tile: tile, err: '', busy: false };
    el.classList.add('now', small ? 'now-s' : big ? 'now-b' : tall ? 'now-t' : 'now-w');
    var cv = h('span', 'cover'), img = document.createElement('img');
    img.alt = ''; img.hidden = true; img.draggable = false;
    cv.appendChild(icon('i-note', 'ph'));
    cv.appendChild(img);
    var tr = h('div', 'tr'), ar = h('div', 'ar');
    var info = h('div', 'ninfo');
    info.appendChild(tr); info.appendChild(ar);
    var posRow = null, cur = null, end = null, ln = null, fill = null, knob = null, ctl = null, pbtn = null, prev = null, next = null;
    function button(cls, sym, label, a) {
      var b = h('button', cls);
      b.type = 'button';
      b.setAttribute('aria-label', label);
      b.appendChild(icon(sym));
      b.addEventListener('click', function (e) { e.stopPropagation(); act(m, a); });
      return b;
    }
    if (small) {
      pbtn = button('rb sm np', 'i-play', t('play'), 'toggle');
      el.appendChild(cv); el.appendChild(info); el.appendChild(pbtn);
    } else {
      posRow = h('div', 'pos');
      cur = h('span', '', '0:00'); end = h('span', '', '0:00');
      ln = h('span', 'ln'); fill = h('b'); ln.appendChild(fill);
      if (big) { knob = h('i'); ln.appendChild(knob); posRow.appendChild(ln); }
      else { posRow.appendChild(cur); posRow.appendChild(ln); posRow.appendChild(end); }
      ctl = h('div', 'ctl');
      prev = button('', 'i-prev', t('prev'), 'prev');
      pbtn = button('p', 'i-play', t('play'), 'toggle');
      next = button('', 'i-next', t('next'), 'next');
      ctl.appendChild(prev); ctl.appendChild(pbtn); ctl.appendChild(next);
      if (big) {
        var col = h('div', 'ncol'), times = h('div', 'row j');
        times.appendChild(cur); times.appendChild(end);
        cur.className = end.className = 's dim';
        var pwrap = h('div', 'npw');
        pwrap.appendChild(posRow); pwrap.appendChild(times);
        col.appendChild(info); col.appendChild(pwrap); col.appendChild(ctl);
        el.appendChild(cv); el.appendChild(col);
        seekable();
      } else if (tall) {
        var top = h('div', 'row ntop');
        top.appendChild(cv); top.appendChild(info);
        el.appendChild(top); el.appendChild(posRow); el.appendChild(ctl);
      } else {
        var col2 = h('div', 'ncol');
        col2.appendChild(info); col2.appendChild(posRow); col2.appendChild(ctl);
        el.appendChild(cv); el.appendChild(col2);
      }
    }

    // Перемотка пальцем по полосе (3×2): значение у телефона, пока палец на ней; на отпускании — media.seek.
    function seekable() {
      el.setAttribute('data-noswipe', '');
      var drag = null;
      function frac(e) { var b = ln.getBoundingClientRect(); return Math.max(0, Math.min(1, (e.clientX - b.left) / Math.max(1, b.width))); }
      posRow.addEventListener('pointerdown', function (e) {
        if (e.button > 0 || !now || !now.on || !now.seek || !can(tile)) return;
        drag = { id: e.pointerId };
        try { posRow.setPointerCapture(e.pointerId); } catch (x) { /* синтетическое касание */ }
        ownPos = frac(e) * now.dur; render();
      });
      posRow.addEventListener('pointermove', function (e) { if (drag && e.pointerId === drag.id) { ownPos = frac(e) * now.dur; render(); } });
      function up(e) {
        if (!drag || e.pointerId !== drag.id) return;
        drag = null;
        var ms = Math.round(ownPos || 0);
        now.pos = ms; at = Date.now(); ownPos = null; render();
        Link.cmd('media.seek', { ms: ms }).then(null, function (x) { m.err = (x && x.message) || ''; m.render(); setTimeout(function () { m.err = ''; m.render(); }, 3000); });
      }
      posRow.addEventListener('pointerup', up);
      posRow.addEventListener('pointercancel', function (e) { if (drag && e.pointerId === drag.id) { drag = null; ownPos = null; render(); } });
    }

    m.tick = function () {
      if (!posRow || !now || !now.on) return;
      var p = pos(), f = now.dur > 0 ? Math.min(1, p / now.dur) : 0;
      fill.style.width = (f * 100).toFixed(1) + '%';
      if (knob) knob.style.left = (f * 100).toFixed(1) + '%';
      cur.textContent = mmss(p);
      end.textContent = now.dur > 0 ? mmss(now.dur) : '';
    };
    m.render = function () {
      var on = !!(now && now.on);
      el.classList.toggle('idle', !on);
      // ПК не видит плеер через Windows (GSMTC недоступен): что играет — неизвестно, кнопки работают медиаклавишами.
      var keys = !!(now && !now.on && now.avail === false);
      tr.textContent = m.err ? m.err : on ? (now.title || now.app) : keys ? t('music') : now ? t('nothing') : t('wait');
      tr.classList.toggle('bad', !!m.err);
      var who = on ? [now.artist, small ? '' : now.app].filter(function (x) { return !!x; }).join(', ') : keys ? t('keys') : (now ? t('hint') : '');
      ar.textContent = who;
      var showImg = on && cover && cover.k === now.cover && !!cover.img;
      if (showImg && img.getAttribute('src') !== cover.img) img.src = cover.img;
      img.hidden = !showImg;
      cv.classList.toggle('has', showImg);
      var pl = playing();
      K.setIcon(pbtn.firstChild, pl ? 'i-pause' : 'i-play');
      pbtn.setAttribute('aria-label', pl ? t('pause') : t('play'));
      pbtn.disabled = !on && !!now && !keys;
      if (prev) { prev.disabled = !keys && (!on || now.prev === false); next.disabled = !keys && (!on || now.next === false); }
      if (posRow) { posRow.hidden = !on || !(now.dur > 0); m.tick(); }
      el.classList.toggle('nr', !Controls.allowed(tile));
    };
    live.push(m);
    el._now = m;
    m.render();
    syncTicker();
  }

  Tiles.register('now', {
    topics: function () { return ['now', 'now:cover']; },
    mount: mount,
    update: function () { },
    unmount: function (el) { var m = el._now; live = live.filter(function (x) { return x !== m; }); el._now = null; syncTicker(); },
  });

  Link.on('patch', function (topic, data) {
    if (topic === 'now' && data && typeof data === 'object') { now = data; at = Date.now(); render(); }
    else if (topic === 'now:cover' && data && typeof data === 'object') { cover = data; render(); }
    else if (topic === 'rights') render();
  });
  Link.on('state', function () { render(); });

  window.NowTiles = {
    t: t, data: function () { return now; }, pos: pos,
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
    },
  };
})();
