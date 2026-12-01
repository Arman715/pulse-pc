/* Пульс ПК — экран «Файлы и буфер» и плитка «Файлы» (макет «Стойки»: экраны.html, плитки.html). ES2019, без библиотек.
 * Только по защищённому каналу (кабель или приложение с шифрованием) — ПК всё равно откажет; права: буфер — Clipboard, файлы — Files
 * (чего нет — того блока на экране нет).
 *  • «Буфер обмена на ПК»: пусто, пока не нажали «Забрать на телефон» (clip.get) — тогда текст виден здесь и кладётся в буфер
 *    телефона (мост приложения PulseAndroid.copy, иначе navigator.clipboard в защищённом контексте). Без автосинхронизации.
 *  • «С телефона на ПК»: поле текста → «В буфер ПК» (clip.set); «Выбрать файлы» — POST up по одному (XMLHttpRequest: ход и
 *    отмена), ключ телефона — в заголовке X-Pulse-Token, имя — X-Pulse-Name.
 *  • «Передача» — файлы этого открытия (ход, «ещё N с», отмена, галочка); «С ПК для телефона» — отданное на ПК (тема «files»):
 *    «Забрать» → files.link → одноразовая ссылка dl/…: в приложении — мостом PulseAndroid.download, в браузере — ссылкой.
 * Плитка 2×1 (1×1): значок, «Файлы и буфер», огонёк — с ПК что-то ждёт.
 *
 * API — window.FilesScreen: open(), close(), isOpen(), t(key), missing(); для тестов — uploads() [{name, state, sent, size, error}],
 * offers(), clip() (показанный текст буфера ПК), upload(File) — как «Выбрать файлы».
 */
(function () {
  'use strict';
  var S = {
    ru: {
      title: 'Файлы и буфер', clipPc: 'Буфер обмена на ПК', onTap: 'по нажатию', clipEmpty: 'Нажмите «Забрать», чтобы увидеть, что скопировано на ПК.',
      take: 'Забрать на телефон', taken: 'забрано в {0}', copied: 'скопировано и на телефон', copyHand: 'выделите текст, чтобы скопировать',
      chars: 'текст, {0} знаков', toPc: 'С телефона на ПК', placeholder: 'Вставьте или напишите текст', send: 'В буфер ПК', pick: 'Выбрать файлы',
      sentClip: 'Текст в буфере ПК.', transfer: 'Передача', toDir: 'в {0}', fromPc: 'С ПК для телефона', given: 'отдано на ПК', get: 'Забрать',
      noOffers: 'Пока ничего. На ПК: «Телефон» → «Подключение» → «Отправить на телефон…» или перетащите файл на раздел.',
      noUploads: 'Файлы с телефона попадут в одну папку на ПК, без перезаписи.', ofMb: '{0} из {1}', left: 'ещё {0} с', onPc: '{0}, на ПК',
      failed: 'Не получилось', cut: 'Передача прервалась', canceled: 'отменено', queued: 'в очереди', saving: 'сохраняю на телефон…', saved: 'скачивание началось', appOnly: 'Доступно по кабелю с шифрованием или в браузере.',
      cable: 'по кабелю', tls: 'с шифрованием', wifi: 'нужен кабель', insecure: 'Файлы и буфер — только по кабелю или в приложении с шифрованием.',
      tile: 'Файлы и буфер', waiting: '{0} ждёт', kb: 'КБ', mb: 'МБ', gb: 'ГБ', b: 'Б', big: 'Файл больше {0} — так не передать.',
    },
    en: {
      title: 'Files & clipboard', clipPc: 'PC clipboard', onTap: 'on tap', clipEmpty: 'Tap “Take” to see what is copied on the PC.',
      take: 'Take to phone', taken: 'taken at {0}', copied: 'also copied on the phone', copyHand: 'select the text to copy it',
      chars: 'text, {0} characters', toPc: 'From phone to PC', placeholder: 'Paste or type text', send: 'To PC clipboard', pick: 'Choose files',
      sentClip: 'The text is in the PC clipboard.', transfer: 'Transfers', toDir: 'to {0}', fromPc: 'From PC for the phone', given: 'shared on the PC', get: 'Take',
      noOffers: 'Nothing yet. On the PC: “Phone” → “Connection” → “Send to phone…”, or drop a file on the section.',
      noUploads: 'Files from the phone go to one folder on the PC, never overwriting.', ofMb: '{0} of {1}', left: '{0} s left', onPc: '{0}, on the PC',
      failed: 'Failed', cut: 'Transfer interrupted', canceled: 'canceled', queued: 'queued', saving: 'saving to the phone…', saved: 'download started', appOnly: 'Available by cable with encryption or in a browser.',
      cable: 'by cable', tls: 'encrypted', wifi: 'cable needed', insecure: 'Files and clipboard work only by cable or in the app with encryption.',
      tile: 'Files & clipboard', waiting: '{0} waiting', kb: 'KB', mb: 'MB', gb: 'GB', b: 'B', big: 'The file is larger than {0} — it can’t be sent.',
    },
  };
  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k, a, b) { var v = S[lang()][k]; if (v === undefined) v = S.ru[k]; if (v === undefined) return k; if (a !== undefined) v = v.replace('{0}', a); if (b !== undefined) v = v.replace('{1}', b); return v; }

  var K = Controls.kit, h = K.h, icon = K.icon;
  var R_FILES = 64, R_CLIP = 128;
  var base = location.pathname.replace(/[^/]*$/, '');
  var scr = null, opened = false, pushed = false, el = {}, info = null, ups = [], busy = false, clipText = null;

  function rights() { return Controls.rights ? Controls.rights() : 0; }
  function can() { return !K.readOnly() && (rights() & (R_FILES | R_CLIP)) !== 0; }
  function num(v, d) { var s = (+v).toFixed(d); return lang() === 'en' ? s : s.replace('.', ','); }
  function size(b) {
    if (b >= 1073741824) return num(b / 1073741824, 1) + ' ' + t('gb');
    if (b >= 1048576) return num(b / 1048576, b >= 10485760 ? 0 : 1) + ' ' + t('mb');
    if (b >= 1024) return Math.round(b / 1024) + ' ' + t('kb');
    return b + ' ' + t('b');
  }
  function ext(name) { var m = /\.([A-Za-z0-9]{1,4})$/.exec(name || ''); return m ? m[1].toUpperCase() : '•'; }
  function hhmm() { var d = new Date(); return (d.getHours() < 10 ? '0' : '') + d.getHours() + ':' + (d.getMinutes() < 10 ? '0' : '') + d.getMinutes(); }

  // ───── буфер ─────
  function toPhone(text) {
    try { if (window.PulseAndroid && PulseAndroid.copy && PulseAndroid.copy(text)) return Promise.resolve(true); } catch (e) { /* старое приложение */ }
    if (navigator.clipboard && window.isSecureContext) return navigator.clipboard.writeText(text).then(function () { return true; }, function () { return false; });
    return Promise.resolve(false);
  }
  function take() {
    if (!(rights() & R_CLIP) || K.readOnly()) return;
    el.take.disabled = true;
    Link.cmd('clip.get', {}).then(function (v) {
      el.take.disabled = false;
      clipText = (v && typeof v.text === 'string') ? v.text : '';
      copyNote = '';
      showClip();
      el.clipSt.textContent = t('taken', hhmm());
      toPhone(clipText).then(function (ok) { copyNote = ok ? t('copied') : t('copyHand'); showClip(); });
    }, function (e) { el.take.disabled = false; el.clipSt.textContent = (e && e.message) || t('failed'); });
  }
  var copyNote = '';
  function showClip() {
    el.clip.textContent = '';
    el.clip.classList.toggle('empty', clipText === null);
    if (clipText === null) { el.clip.textContent = t('clipEmpty'); return; }
    el.clip.appendChild(document.createTextNode(clipText));
    el.clip.appendChild(h('small', '', t('chars', clipText.length) + (copyNote ? ' · ' + copyNote : '')));
  }
  function sendClip() {
    var text = el.text.value;
    if (!text || !(rights() & R_CLIP) || K.readOnly()) return;
    el.send.disabled = true;
    Link.cmd('clip.set', { text: text }).then(function () {
      el.send.disabled = false; el.text.value = ''; say(t('sentClip'), 'ok');
    }, function (e) { el.send.disabled = false; say((e && e.message) || t('failed'), 'bad'); });
  }
  function say(text, cls) { el.msg.textContent = text || ''; el.msg.className = 'fmsg' + (cls ? ' ' + cls : ''); el.msg.hidden = !text; }

  // ───── загрузка на ПК ─────
  function upload(file) {
    var u = { file: file, name: file.name, size: file.size, sent: 0, state: 'queued', error: '', xhr: null, t0: 0 };
    if (info && info.max && file.size > info.max) { u.state = 'error'; u.error = t('big', size(info.max)); }
    ups.unshift(u);
    renderUps();
    next();
    return u;
  }
  function next() {
    if (busy) return;
    var u = ups.slice().reverse().filter(function (x) { return x.state === 'queued'; })[0];
    if (!u) return;
    var tok = Link.uploadToken();
    if (!tok) { u.state = 'error'; u.error = t('insecure'); renderUps(); next(); return; }
    busy = true;
    u.state = 'run'; u.t0 = Date.now();
    var x = u.xhr = new XMLHttpRequest();
    x.open('POST', base + 'up');
    x.setRequestHeader('X-Pulse-Token', tok);
    x.setRequestHeader('X-Pulse-Name', encodeURIComponent(u.name));
    x.setRequestHeader('Content-Type', 'application/octet-stream');
    x.upload.onprogress = function (e) { if (e.lengthComputable) { u.sent = e.loaded; renderUps(); } };
    function done(state, error, name) {
      if (u.state !== 'run') return;
      u.state = state; u.error = error || ''; if (name) u.name = name;
      if (state === 'done') u.sent = u.size;
      u.xhr = null; busy = false;
      renderUps(); next();
    }
    x.onload = function () {
      var j = null;
      try { j = JSON.parse(x.responseText); } catch (e) { /* не JSON */ }
      if (x.status === 200) done('done', '', j && j.name);
      else done('error', (j && j.error) || (t('failed') + ' (' + x.status + ')'));
    };
    x.onerror = function () { done('error', t('cut')); };
    x.onabort = function () { done('canceled'); };
    x.send(u.file);
  }
  function cancel(u) {
    if (u.state === 'run' && u.xhr) u.xhr.abort();
    else if (u.state === 'queued') { u.state = 'canceled'; renderUps(); }
  }
  function renderUps() {
    if (!scr) return;
    var l = el.ups;
    l.textContent = '';
    if (!ups.length) { l.appendChild(h('p', 'fempty', t('noUploads'))); return; }
    ups.slice(0, 20).forEach(function (u) {
      var r = h('div', 'frow up-' + u.state), tx = h('div', 'tx'), hint = h('div', 'hint');
      r.appendChild(h('span', 'fi', ext(u.name)));
      tx.appendChild(h('div', 'nm', u.name));
      tx.appendChild(hint);
      r.appendChild(tx);
      if (u.state === 'run' || u.state === 'queued') {
        if (u.state === 'run') {
          var el2 = (Date.now() - u.t0) / 1000, speed = el2 > 0.5 ? u.sent / el2 : 0;
          var rest = speed > 0 ? Math.ceil((u.size - u.sent) / speed) : 0;
          hint.textContent = t('ofMb', size(u.sent), size(u.size)) + (rest > 0 ? ', ' + t('left', rest) : '');
          var p = h('div', 'prog'), b = h('b');
          b.style.width = (u.size ? Math.round(u.sent * 100 / u.size) : 0) + '%';
          p.appendChild(b); tx.appendChild(p);
        } else hint.textContent = t('queued') + ', ' + size(u.size);
        var x = h('button', 'mute');
        x.type = 'button';
        x.setAttribute('aria-label', '×');
        x.appendChild(icon('i-x'));
        x.addEventListener('click', function () { cancel(u); });
        r.appendChild(x);
      } else if (u.state === 'done') {
        hint.textContent = t('onPc', size(u.size));
        var ok = h('span', 'okc'); ok.appendChild(icon('i-check')); r.appendChild(ok);
      } else {
        hint.textContent = u.state === 'canceled' ? t('canceled') : u.error;
        hint.classList.toggle('bad', u.state === 'error');
      }
      l.appendChild(r);
    });
  }

  // ───── с ПК на телефон ─────
  function getOffer(o, hint) {
    if (!(rights() & R_FILES) || K.readOnly()) return;
    // В приложении скачивает только мост по проверенному сертификату; <a download> там некуда сохранить (и на 127.0.0.1 без
    // проверки ответить мог кто угодно) — тогда честно сказать, где это работает.
    var app = !!window.PulseAndroid, ch = '';
    try { ch = app && PulseAndroid.channel ? String(PulseAndroid.channel()) : ''; } catch (e) { ch = ''; }
    if (app && !(PulseAndroid.download && (ch === 'cable-tls' || ch === 'tls'))) { hint.textContent = t('appOnly'); hint.classList.add('bad'); return; }
    hint.classList.remove('bad');
    hint.textContent = t('saving');
    Link.cmd('files.link', { id: o.id }).then(function (v) {
      var url = v && v.url;
      if (!url) throw new Error(t('failed'));
      if (app) {
        var ok = false;
        try { ok = !!PulseAndroid.download(url, o.name); } catch (e) { ok = false; }
        hint.textContent = ok ? t('saving') : t('appOnly');
        hint.classList.toggle('bad', !ok);
        return;
      }
      var a = document.createElement('a');
      a.href = base + url;
      a.download = o.name;
      a.rel = 'noopener';
      document.body.appendChild(a);
      a.click();
      a.remove();
      hint.textContent = t('saved');
    }).catch(function (e) { hint.textContent = (e && e.message) || t('failed'); hint.classList.add('bad'); });
  }
  function renderOffers() {
    if (!scr) return;
    var l = el.offers, list = (info && info.offers) || [];
    l.textContent = '';
    el.dir.textContent = info && info.dir ? t('toDir', info.dir) : '';
    if (!list.length) { l.appendChild(h('p', 'fempty', t('noOffers'))); return; }
    list.forEach(function (o) {
      var r = h('div', 'frow offer'), tx = h('div', 'tx'), hint = h('div', 'hint', size(o.size));
      r.setAttribute('data-id', o.id);
      r.appendChild(h('span', 'fi', ext(o.name)));
      tx.appendChild(h('div', 'nm', o.name)); tx.appendChild(hint);
      r.appendChild(tx);
      var g = h('button', 'pill');
      g.type = 'button';
      g.appendChild(icon('i-get')); g.appendChild(h('span', '', t('get')));
      g.addEventListener('click', function () { getOffer(o, hint); });
      r.appendChild(g);
      l.appendChild(r);
    });
  }

  // ───── экран ─────
  function blk(cls, title, right) {
    var b = h('div', 'blk ' + cls), tt = h('div', 't');
    tt.appendChild(h('b', '', title));
    if (right) tt.appendChild(right);
    b.appendChild(tt);
    return b;
  }
  function pill(cls, sym, text) {
    var p = h('button', 'pill' + (cls ? ' ' + cls : ''));
    p.type = 'button';
    p.appendChild(icon(sym));
    p.appendChild(h('span', '', text));
    return p;
  }
  function build() {
    scr = h('section', 'vscr files');
    scr.id = 'scr-files';
    scr.hidden = true;
    var hdr = h('div', 'hdr'), back = h('button', 'back');
    back.type = 'button';
    back.id = 'files-back';
    back.appendChild(icon('i-back'));
    el.h2 = h('h2', '', t('title'));
    el.via = h('span', 'r');
    el.via.appendChild(icon('i-lock'));
    el.viaTx = h('span', '');
    el.via.appendChild(el.viaTx);
    hdr.appendChild(back); hdr.appendChild(el.h2); hdr.appendChild(el.via);
    var body = h('div', 'body');

    el.clipSt = h('span', '', t('onTap'));
    el.bClip = blk('run', t('clipPc'), el.clipSt);
    el.clip = h('div', 'clipbox empty');
    el.clip.id = 'files-clip';
    el.take = pill('pri', 'i-get', t('take'));
    el.take.id = 'files-take';
    var r1 = h('div', 'prow2');
    r1.appendChild(el.take);
    el.bClip.appendChild(el.clip); el.bClip.appendChild(r1);

    el.bSend = blk('run', t('toPc'));
    el.text = document.createElement('textarea');
    el.text.className = 'cliptext';
    el.text.id = 'files-text';
    el.text.rows = 2;
    el.text.maxLength = 30000;
    el.send = pill('', 'i-send', t('send'));
    el.send.id = 'files-send';
    el.pickBtn = pill('', 'i-files', t('pick'));
    el.pickBtn.id = 'files-pick';
    el.input = document.createElement('input');
    el.input.type = 'file';
    el.input.multiple = true;
    el.input.hidden = true;
    el.input.id = 'files-input';
    var r2 = h('div', 'prow2');
    r2.appendChild(el.send); r2.appendChild(el.pickBtn);
    el.msg = h('p', 'fmsg');
    el.msg.hidden = true;
    el.bSend.appendChild(el.text); el.bSend.appendChild(r2); el.bSend.appendChild(el.msg); el.bSend.appendChild(el.input);

    el.dir = h('span', '');
    el.bFiles = blk('sys', t('transfer'), el.dir);
    el.ups = h('div', 'flist');
    el.ups.id = 'files-ups';
    el.fromT = h('div', 't');
    el.fromT.appendChild(h('b', '', t('fromPc'))); el.fromT.appendChild(h('span', '', t('given')));
    el.offers = h('div', 'flist');
    el.offers.id = 'files-offers';
    el.bFiles.appendChild(el.ups); el.bFiles.appendChild(el.fromT); el.bFiles.appendChild(el.offers);

    el.insecure = h('p', 'fmsg bad', t('insecure'));
    body.appendChild(el.insecure);
    body.appendChild(el.bClip); body.appendChild(el.bSend); body.appendChild(el.bFiles);
    scr.appendChild(hdr); scr.appendChild(body);
    document.body.appendChild(scr);

    back.addEventListener('click', function () { close(); });
    el.take.addEventListener('click', take);
    el.send.addEventListener('click', sendClip);
    el.pickBtn.addEventListener('click', function () { if (rights() & R_FILES) el.input.click(); });
    el.input.addEventListener('change', function () {
      Array.prototype.forEach.call(el.input.files || [], function (f) { upload(f); });
      el.input.value = '';
    });
    window.addEventListener('popstate', function () { if (opened) { pushed = false; close(true); } });
  }

  function apply() {
    var r = rights(), st = Link.state || {}, secure = !!st.secure;
    el.bClip.hidden = !(r & R_CLIP);
    el.send.hidden = !(r & R_CLIP);
    el.text.hidden = !(r & R_CLIP);
    el.pickBtn.hidden = !(r & R_FILES);
    el.bFiles.hidden = !(r & R_FILES);
    el.insecure.hidden = secure;
    el.viaTx.textContent = secure ? (st.via === 'tls' ? t('tls') : t('cable')) : t('wifi');
    el.via.classList.toggle('bad', !secure);
  }

  function texts() {
    el.h2.textContent = t('title');
    el.bClip.firstChild.firstChild.textContent = t('clipPc');
    el.bSend.firstChild.firstChild.textContent = t('toPc');
    el.bFiles.firstChild.firstChild.textContent = t('transfer');
    el.fromT.firstChild.textContent = t('fromPc'); el.fromT.lastChild.textContent = t('given');
    el.take.lastChild.textContent = t('take'); el.send.lastChild.textContent = t('send'); el.pickBtn.lastChild.textContent = t('pick');
    el.text.placeholder = t('placeholder');
    el.insecure.textContent = t('insecure');
    if (clipText === null) el.clipSt.textContent = t('onTap');
  }

  function open() {
    if (!can()) { K.gate({ type: 'files' }); return; }
    if (!scr) build();
    texts();
    if (opened) return;
    opened = true;
    scr.hidden = false;
    document.body.classList.add('files-open');
    if (window.Grid && Grid.screen) Grid.screen(['files']);
    apply();
    showClip();
    renderUps();
    renderOffers();
    try { history.pushState({ pulseFiles: 1 }, ''); pushed = true; } catch (e) { pushed = false; }
  }
  function close(fromHistory) {
    if (!opened) return;
    opened = false;
    // Идущая загрузка не прерывается: «Назад» — не отмена (отмена — крестик на строке).
    scr.hidden = true;
    document.body.classList.remove('files-open');
    if (window.Grid && Grid.screen) Grid.screen(null);
    if (!fromHistory && pushed) { pushed = false; try { history.back(); } catch (e) { /* без истории */ } }
  }

  Link.on('patch', function (topic, d) {
    if (topic === 'files' && d && typeof d === 'object') { info = d; renderOffers(); tiles(); }
    if (topic === 'rights') { if (opened) { if (!can()) close(); else apply(); } tiles(); }
  });
  Link.on('state', function (st) { if (opened) { if (st.guest || !can()) close(); else apply(); } });

  // ───── плитка ─────
  var mounted = [];
  function tiles() {
    // Отсоединённые (страница ещё строится или уже перестроена) — пропускаются; убирает их unmount.
    mounted.forEach(function (m) {
      var n = ((info && info.offers) || []).length;
      m.led.classList.toggle('on', n > 0);
      m.hint.textContent = n > 0 ? t('waiting', n) : '';
      m.el.classList.toggle('nr', !can());
    });
  }
  Tiles.register('files', {
    topics: function () { return (rights() & R_FILES) ? ['files'] : []; },
    mount: function (tileEl, tile) {
      tileEl.setAttribute('role', 'button');
      tileEl.classList.add('entry');
      var led = h('i', 'led');
      tileEl.appendChild(led);
      tileEl.appendChild(icon('i-files', 'ic'));
      var row = h('div', 'tx');
      row.appendChild(h('div', 'nm', (tile.opt && tile.opt.label) || t('tile')));
      var hint = h('div', 'hint', '');
      row.appendChild(hint);
      tileEl.appendChild(row);
      mounted.push({ el: tileEl, led: led, hint: hint });
      tileEl.addEventListener('click', function () { if (can()) open(); else K.gate({ type: 'files' }); });
      tiles();
    },
    update: function () { },
    unmount: function (tileEl) { mounted = mounted.filter(function (m) { return m.el !== tileEl; }); },
  });

  window.FilesScreen = {
    open: open, close: function () { close(false); }, isOpen: function () { return opened; }, t: t, upload: upload,
    uploads: function () { return ups.map(function (u) { return { name: u.name, state: u.state, sent: u.sent, size: u.size, error: u.error }; }); },
    offers: function () { return (info && info.offers) || []; },
    clip: function () { return clipText; },
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (x) { return b.indexOf(x) < 0; }).concat(b.filter(function (x) { return a.indexOf(x) < 0; }));
    },
  };
})();
