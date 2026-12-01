/* Пульс ПК — выбор программы для кнопки: лист снизу (макет «Стойки», подключение.html, «Выбор программы»). ES2019, без библиотек.
 * Поиск по всем программам компьютера (команда apps {q, group, skip}: ё = е, регистр не важен), группы «Игры · Открыто · Все»,
 * постраничная подгрузка по 50 при прокрутке. Пока каталог на ПК не собран (первая страница «Все» без поиска пуста) —
 * «Список готовится…» и повтор через 2 с. Огонёк у программы — она сейчас открыта; «сейчас на кнопке» — выбранная раньше.
 * Пока лист открыт, сетка не перестраивается при повороте и смене размера окна (на Android клавиатура меняет размер окна и
 * может «перевернуть» экран): Grid.freeze(true).
 *
 * API — window.AppPicker:
 *   AppPicker.open({current, onPick})  открыть; current — номер программы на кнопке сейчас; onPick({id, name}) — выбрана строка.
 *   AppPicker.close(); AppPicker.isOpen(); AppPicker.t(key); AppPicker.missing() — ключи, которых нет в одном из языков.
 */
(function () {
  'use strict';
  var S = {
    ru: {
      title: 'Программа для кнопки', close: 'Закрыть', search: 'Поиск по программам', searchN: 'Поиск по {0} программам',
      games: 'Игры', open: 'Открыто', all: 'Все', preparing: 'Список готовится…', empty: 'Ничего не найдено',
      emptyOpen: 'Сейчас ничего не открыто', loading: 'Загружаю…', retry: 'Не получилось. Нажмите, чтобы повторить.',
      current: 'сейчас на кнопке', running: 'открыта', pcOnly: 'Сайт, сочетание клавиш или цепочку можно сделать только на ПК.',
    },
    en: {
      title: 'Program for the button', close: 'Close', search: 'Search programs', searchN: 'Search {0} programs',
      games: 'Games', open: 'Open', all: 'All', preparing: 'Preparing the list…', empty: 'Nothing found',
      emptyOpen: 'Nothing is open right now', loading: 'Loading…', retry: 'Failed. Tap to try again.',
      current: 'on the button now', running: 'running', pcOnly: 'A website, a key combination or a chain can only be set up on the PC.',
    },
  };
  var GROUPS = [['games', 'games'], ['open', 'open'], ['', 'all']];       // [группа в команде apps, ключ подписи]
  var LOAD_AT = 80, PREP_MS = 2000, PREP_TRIES = 30, FIND_MS = 250;
  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k, a) { var v = S[lang()][k]; if (v === undefined) v = S.ru[k]; if (v === undefined) return k; return a === undefined ? v : v.replace('{0}', a); }
  var NS = 'http://www.w3.org/2000/svg';
  function h(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = text; return e; }
  function icon(id, cls) {
    var s = document.createElementNS(NS, 'svg'), u = document.createElementNS(NS, 'use');
    if (cls) s.setAttribute('class', cls);
    s.setAttribute('aria-hidden', 'true');
    u.setAttribute('href', '#' + id);
    s.appendChild(u);
    return s;
  }

  var ui = null, opened = false, st = null, finder = 0, prep = 0, icons = [];

  function build() {
    var scrim = h('div', 'scrim'), sheet = h('div', 'sheet pick'), top = h('div', 'ptop'), x = h('button', 'pclose'), field = h('div', 'field');
    scrim.id = 'pick-scrim'; scrim.hidden = true;
    sheet.id = 'pick'; sheet.hidden = true;
    sheet.setAttribute('role', 'dialog');
    var grab = h('div', 'grab');
    var ttl = h('p', 'ttl');
    x.type = 'button'; x.id = 'pick-x';
    x.appendChild(icon('i-x'));
    top.appendChild(ttl); top.appendChild(x);
    var q = document.createElement('input');
    q.id = 'pick-q'; q.type = 'text'; q.maxLength = 100; q.autocomplete = 'off'; q.spellcheck = false;
    q.setAttribute('autocorrect', 'off'); q.setAttribute('autocapitalize', 'off'); q.setAttribute('enterkeyhint', 'search');
    field.appendChild(icon('i-search')); field.appendChild(q);
    var tabs = h('div', 'tabs'), tb = [];
    GROUPS.forEach(function (g) {
      var b = h('button');
      b.type = 'button';
      b.setAttribute('data-g', g[0]);
      tabs.appendChild(b);
      tb.push({ el: b, g: g[0], key: g[1] });
      b.addEventListener('click', function () { if (st.group === g[0]) return; st.group = g[0]; mark(); load(true); });
    });
    var list = h('div', 'plist'), status = h('p', 'sub pstat'), note = h('p', 'sub pnote');
    list.id = 'pick-list'; status.id = 'pick-status'; status.hidden = true;
    sheet.appendChild(grab); sheet.appendChild(top); sheet.appendChild(field); sheet.appendChild(tabs);
    sheet.appendChild(list); sheet.appendChild(status); sheet.appendChild(note);
    document.body.appendChild(scrim); document.body.appendChild(sheet);
    ui = { scrim: scrim, sheet: sheet, ttl: ttl, x: x, q: q, tabs: tb, list: list, status: status, note: note };
    x.addEventListener('click', close);
    scrim.addEventListener('click', close);
    grab.addEventListener('click', close);
    q.addEventListener('input', function () {
      clearTimeout(finder);
      finder = setTimeout(function () { finder = 0; st.q = q.value.trim(); load(true); }, FIND_MS);
    });
    q.addEventListener('keydown', function (e) { if (e.key === 'Enter') { clearTimeout(finder); finder = 0; st.q = q.value.trim(); load(true); q.blur(); } });
    list.addEventListener('scroll', function () { more(); });
    status.addEventListener('click', function () { if (st.failed) { st.failed = false; load(false); } });
    document.addEventListener('keydown', function (e) { if (opened && e.key === 'Escape') close(); });
  }

  function mark() {
    ui.tabs.forEach(function (b) { b.el.classList.toggle('on', b.g === st.group); b.el.textContent = t(b.key); });
  }
  function say(text) { ui.status.hidden = !text; ui.status.textContent = text || ''; }
  function more() {
    if (!opened || st.loading || st.done || st.failed) return;
    var l = ui.list;
    if (l.scrollTop + l.clientHeight >= l.scrollHeight - LOAD_AT) load(false);
  }

  function row(it) {
    var b = h('button', 'prow' + (st.cur && it.id === st.cur ? ' sel' : '')), tx = h('div', 'tx');
    b.type = 'button';
    b.setAttribute('data-id', it.id);
    var ic = window.Controls && Controls.kit ? Controls.kit.appIcon(it.id, 'ap') : icon('i-folder', 'ap');
    if (ic.stop) icons.push(ic);
    b.appendChild(ic);
    tx.appendChild(h('div', 'nm', it.name));
    if (st.cur && it.id === st.cur) tx.appendChild(h('div', 'hint', t('current')));
    else if (it.open) tx.appendChild(h('div', 'hint', t('running')));
    b.appendChild(tx);
    if (it.open) b.appendChild(h('span', 'led g'));
    b.addEventListener('click', function () {
      var pick = st.onPick;
      close();
      if (pick) pick({ id: it.id, name: it.name });
    });
    return b;
  }

  function stopIcons() { icons.forEach(function (i) { try { i.stop(); } catch (e) { /* уже снят */ } }); icons = []; }

  function load(reset) {
    if (reset) {
      st.seq++; st.skip = 0; st.tries = 0; st.done = false; st.failed = false; st.loading = false;
      clearTimeout(prep); prep = 0;
      stopIcons();
      ui.list.textContent = '';
      ui.list.scrollTop = 0;
      say('');
    }
    if (st.loading || st.done) return;
    st.loading = true;
    var my = st.seq, skip = st.skip;
    if (skip > 0) say(t('loading'));
    Link.cmd('apps', { q: st.q, group: st.group, skip: skip }).then(function (v) {
      if (my !== st.seq || !opened) return;
      st.loading = false;
      var items = (v && v.items) || [], total = (v && v.total) || 0;
      items.forEach(function (it) { ui.list.appendChild(row(it)); });
      st.skip = skip + items.length;
      st.done = !items.length || st.skip >= total;
      if (skip === 0 && !st.q && !st.group && total > 0) ui.q.placeholder = t('searchN', total);
      if (skip === 0 && total === 0) {
        st.done = true;
        if (!st.q && !st.group) {                                    // каталог ещё не собран: ждём и спрашиваем снова
          say(t('preparing'));
          if (++st.tries <= PREP_TRIES) prep = setTimeout(function () { prep = 0; if (my === st.seq && opened) { st.done = false; load(false); } }, PREP_MS);
          return;
        }
        say(st.group === 'open' && !st.q ? t('emptyOpen') : t('empty'));
        return;
      }
      say('');
      if (!st.done) setTimeout(more, 0);                            // список короче окна — дозагрузить без прокрутки
    }, function (e) {
      if (my !== st.seq || !opened) return;
      st.loading = false;
      st.failed = true;
      say((e && e.message) || t('retry'));
    });
  }

  function open(o) {
    o = o || {};
    if (!ui) build();
    if (opened) return;
    opened = true;
    st = { q: '', group: '', skip: 0, done: false, failed: false, loading: false, seq: (st ? st.seq : 0) + 1, tries: 0, cur: o.current || '', onPick: o.onPick || null };
    ui.ttl.textContent = t('title');
    ui.x.setAttribute('aria-label', t('close'));
    ui.q.value = '';
    ui.q.placeholder = t('search');
    ui.note.textContent = t('pcOnly');
    mark();
    ui.scrim.hidden = false;
    ui.sheet.hidden = false;
    if (window.Grid && Grid.freeze) Grid.freeze(true);
    load(true);
  }

  function close() {
    if (!opened) return;
    opened = false;
    clearTimeout(finder); finder = 0;
    clearTimeout(prep); prep = 0;
    st.seq++;
    stopIcons();
    ui.list.textContent = '';
    try { ui.q.blur(); } catch (e) { /* нет фокуса */ }
    ui.scrim.hidden = true;
    ui.sheet.hidden = true;
    if (window.Grid && Grid.freeze) Grid.freeze(false);
  }

  window.AppPicker = {
    open: open, close: close, isOpen: function () { return opened; }, t: t,
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
    },
  };
})();
