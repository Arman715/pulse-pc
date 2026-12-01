/* Пульс ПК — экран «Громкость» во весь телефон (макет «Стойки»: экраны.html, «Громкость полностью»). ES2019, без библиотек.
 * Сверху — вывод звука (все устройства), дальше общая громкость и все программы со звуком (фейдер, число, «без звука»),
 * внизу — оба микрофона: основной и «для связи» (кнопка, живой уровень, подсказка «Слушать уровень»).
 * Открывается касанием шапки плитки громкости (tiles/controls.js) и кнопкой «Громкость» листа правки (edit.js) или VolumeScreen.open(); «Назад» и кнопка «назад»
 * телефона закрывают. Пока открыт, подписка — только audio и уровни микрофонов (Grid.screen), плитки под ним не слушаются.
 * Ползунки — те же, что у плиток (Controls.kit.slider): значение у страницы, пока палец на нём, set не чаще 50 мс, последнее — всегда.
 * Открытая программа без звука (silent:true) — серая строка «не звучит» в конце списка (порядок — с ПК), ползунок и «без звука»
 * не работают; у микрофона — «сейчас слушает: …» (users), когда с него кто-то пишет.
 *
 * API — window.VolumeScreen: open(), close(), isOpen().
 */
(function () {
  'use strict';
  var K = Controls.kit, t = Controls.t, h = K.h, icon = K.icon;
  var SOUND = { type: 'vol' };                       // право плиток звука (Sound)
  var scr = null, body = null, outs = null, rows = {}, mics = {}, order = '', opened = false, pushed = false, outKey = '', pend = null;

  function can() { return !K.readOnly() && Controls.allowed(SOUND); }

  function build() {
    scr = h('section', 'vscr');
    scr.id = 'scr-vol';
    scr.hidden = true;
    var hdr = h('div', 'hdr'), back = h('button', 'back');
    back.type = 'button';
    back.id = 'vol-back';
    back.appendChild(icon('i-back'));
    hdr.appendChild(back);
    var h2 = h('h2', '', t('volume'));
    hdr.appendChild(h2);
    scr._h2 = h2; scr._back = back;
    body = h('div', 'body');
    outs = h('div', 'm snd outs');
    outs.appendChild(h('div', 'segs'));
    body.appendChild(outs);
    scr.appendChild(hdr);
    scr.appendChild(body);
    document.body.appendChild(scr);
    back.addEventListener('click', function () { close(); });
    window.addEventListener('popstate', function () { if (opened) { pushed = false; close(true); } });
    K.onAudio(render);
    Link.on('patch', function (topic, data) {
      if (topic.indexOf('level:') !== 0 || !opened) return;
      var m = mics[topic.slice(6)];
      if (m) m.level(data);
    });
  }

  // ───── вывод ─────
  function renderOuts(a) {
    var segs = outs.firstChild, list = K.sortOuts(a && a.outputs), key = list.map(function (o) { return o.id + '=' + o.name; }).join('|');
    if (key !== outKey) {
      outKey = key;
      segs.textContent = '';
      list.forEach(function (o) {
        var s = h('button', 'seg col');
        s.type = 'button';
        s.setAttribute('data-id', o.id);
        s.appendChild(icon(K.devIcon(o.name)));
        s.appendChild(h('span', '', K.short(o.name)));
        s.addEventListener('click', function () {
          var cur = Controls.audio();
          if (!can() || (cur && cur.outputId === o.id)) { if (K.readOnly()) K.gate(SOUND); return; }
          pend = o.id;
          renderOuts(cur);
          Link.cmd('audio.output', { id: o.id }).then(function () { pend = null; if (cur) cur.outputId = o.id; renderOuts(Controls.audio()); },
            function () { pend = null; renderOuts(Controls.audio()); });
        });
        segs.appendChild(s);
      });
    }
    Array.prototype.forEach.call(segs.children, function (s) {
      var id = s.getAttribute('data-id');
      s.classList.toggle('on', !!a && id === a.outputId);
      s.classList.toggle('pre', id === pend);
    });
  }

  // ───── строка громкости ─────
  function makeRow(c) {
    var el = h('div', 'vrow'), ch = c.ch;
    el.setAttribute('data-ch', ch);
    el.setAttribute('data-noswipe', '');
    var ico = ch === 'out' || !c.iconId ? icon('i-spk', 'sp') : K.appIcon(c.iconId, 'ap');
    var nm = h('span', 'nm', ch === 'out' ? t('system') : c.name);
    var fd = h('div', 'fd sm'), slot = h('div', 'slot'), fill = h('b'), cap = h('i', 'cap');
    slot.appendChild(fill); fd.appendChild(slot); fd.appendChild(cap); fd.appendChild(h('span', 'qt', t('notPlaying')));
    var val = h('span', 'val', '0'), mb = h('button', 'mute');
    mb.type = 'button';
    mb.setAttribute('aria-label', t('mute'));
    mb.appendChild(icon('i-spk'));
    el.appendChild(ico); el.appendChild(nm); el.appendChild(fd); el.appendChild(val); el.appendChild(mb);
    function show(v) {
      var x = K.channel(ch), p = K.pct(v), muted = !!(x && x.muted), sil = !!(x && x.silent);
      el.classList.toggle('muted', muted);
      el.classList.toggle('silent', sil);
      mb.disabled = sil;
      val.textContent = sil ? '—' : String(p);
      fill.style.width = p + '%';
      cap.style.left = p + '%';
      mb.classList.toggle('on', muted);
      K.setIcon(mb.firstChild, muted ? 'i-mute' : 'i-spk');
    }
    var sl = K.slider({
      surface: fd, track: fd, axis: 'x', range: function () { return fd.clientWidth; },
      ch: function () { return K.channel(ch) ? ch : null; }, get: function () { return K.level(ch); }, show: show,
      can: function () { var x = K.channel(ch); return can() && !(x && x.silent); },
    });
    mb.addEventListener('click', function () {
      var x = K.channel(ch);
      if (!x || x.silent || !K.gate(SOUND)) return;
      K.mute(ch, !x.muted, null);
    });
    return {
      el: el, nm: nm,
      render: function () { var x = K.channel(ch); if (x && ch !== 'out') nm.textContent = x.name; show(K.level(ch)); },
      end: function () { sl.stop(); },
      stop: function () { sl.stop(); if (ico.stop) ico.stop(); },
    };
  }

  // ───── микрофон ─────
  function makeMic(c, tag) {
    var el = h('div', 'mrow'), ch = c.ch, lvl = { v: 0, idle: false, listen: false };
    el.setAttribute('data-ch', ch);
    var rb = h('button', 'rb sm'), ic = icon('i-mic');
    rb.type = 'button';
    rb.appendChild(ic);
    var tx = h('div', 'tx'), nm = h('div', 'nm'), name = h('span', 'nmt'), meter = K.bars('hvu', 22), hint = h('div', 'hint'), lsn = h('button', 'lsn', t('listen'));
    var who = h('div', 'hint who');
    who.hidden = true;
    lsn.type = 'button';
    lsn.hidden = true;
    nm.appendChild(name);
    if (tag) nm.appendChild(h('span', 'tag', tag));
    tx.appendChild(nm); tx.appendChild(meter); tx.appendChild(hint); tx.appendChild(who); tx.appendChild(lsn);
    el.appendChild(rb); el.appendChild(tx);
    function render() {
      var x = K.channel(ch), off = !!(x && x.muted);
      name.textContent = x ? K.short(x.device) : '';
      el.classList.toggle('off', off);
      rb.classList.toggle('off', off);
      K.setIcon(ic, off ? 'i-micoff' : 'i-mic');
      meter.classList.toggle('g', off);
      K.lit(meter, off ? 0 : lvl.v);
      var ask = !off && lvl.idle && !lvl.listen;
      hint.textContent = off ? t('micMuted') : t('micOpen');
      hint.hidden = ask;
      lsn.hidden = !ask;
      var u = K.usersText(x);
      if (who.textContent !== u) who.textContent = u;
      who.hidden = !u;
    }
    rb.addEventListener('click', function () {
      var x = K.channel(ch);
      if (!x || !K.gate(SOUND)) return;
      K.mute(ch, !x.muted, null);
    });
    lsn.addEventListener('click', function () {
      if (!K.gate(SOUND)) return;
      Link.cmd('audio.listen', { on: true }).then(function () { lvl.listen = true; render(); }, function () { /* причина — в следующем уровне */ });
    });
    return {
      el: el, render: render, stop: function () { },
      level: function (d) { if (d && typeof d === 'object') { lvl.v = +d.v || 0; lvl.idle = !!d.idle; lvl.listen = !!d.listen; render(); } },
    };
  }

  function topics(a) {
    var list = ['audio', 'level:mic:console'];
    if (a && a.channels && a.channels.some(function (c) { return c.ch === 'mic:comms'; })) list.push('level:mic:comms');
    return list;
  }

  function render(a) {
    if (!scr) return;
    a = a || Controls.audio();
    renderOuts(a);
    var chans = (a && a.channels) || [];
    var vol = chans.filter(function (c) { return c.ch === 'out' || c.ch.indexOf('app:') === 0; });
    var mic = chans.filter(function (c) { return c.ch.indexOf('mic:') === 0; });
    var key = vol.map(function (c) { return c.ch; }).concat(mic.map(function (c) { return c.ch; })).join('|');
    if (key !== order) {
      order = key;
      var keep = {}, keepM = {};
      vol.forEach(function (c) { keep[c.ch] = rows[c.ch] || makeRow(c); });
      Object.keys(rows).forEach(function (ch) { if (!keep[ch]) { rows[ch].stop(); rows[ch].el.remove(); } });
      rows = keep;
      var two = mic.length > 1;
      mic.forEach(function (c) { keepM[c.ch] = mics[c.ch] && mics[c.ch].two === two ? mics[c.ch] : makeMic(c, two ? (c.ch === 'mic:comms' ? t('comms') : t('main')) : ''); keepM[c.ch].two = two; });
      Object.keys(mics).forEach(function (ch) { if (keepM[ch] !== mics[ch]) mics[ch].el.remove(); });
      mics = keepM;
      vol.forEach(function (c) { body.appendChild(rows[c.ch].el); });
      mic.forEach(function (c) { body.appendChild(mics[c.ch].el); });
      if (opened && window.Grid && Grid.screen) Grid.screen(topics(a));
    }
    Object.keys(rows).forEach(function (ch) { rows[ch].render(); });
    Object.keys(mics).forEach(function (ch) { mics[ch].render(); });
  }

  function open() {
    if (!can()) return;                               // только показ или нет права «Звук» — экрана нет
    if (!scr) build();
    scr._h2.textContent = t('volume');
    scr._back.setAttribute('aria-label', t('back'));
    if (opened) return;
    opened = true;
    scr.hidden = false;
    document.body.classList.add('vol-open');
    render(Controls.audio());
    if (window.Grid && Grid.screen) Grid.screen(topics(Controls.audio()));
    try { history.pushState({ pulseVol: 1 }, ''); pushed = true; } catch (e) { pushed = false; }
  }

  function close(fromHistory) {
    if (!opened) return;
    opened = false;
    Object.keys(rows).forEach(function (ch) { rows[ch].end(); });
    scr.hidden = true;
    document.body.classList.remove('vol-open');
    if (window.Grid && Grid.screen) Grid.screen(null);
    if (!fromHistory && pushed) { pushed = false; try { history.back(); } catch (e) { /* без истории */ } }
  }

  window.VolumeScreen = { open: open, close: function () { close(false); }, isOpen: function () { return opened; } };
})();
