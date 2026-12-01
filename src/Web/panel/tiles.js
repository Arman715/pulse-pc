/* Пульс ПК — реестр плиток страницы панели (по макету «Стойки»: плитки.html, страницы.html). ES2019, без библиотек.
 *
 * API для задач 4–6 — объект window.Tiles (файлы плиток подключаются в index.html ПОСЛЕ tiles.js и ДО grid.js):
 *   Tiles.register(type, def)   вид плитки; повторная регистрация заменяет прежнюю (действует со следующей перестройки).
 *     def.mount(el, tile, ctx)    построить содержимое. el — пустая плашка <div class="m <группа>" data-id data-type>,
 *                                 место в сетке уже задано (grid-area из x, y, w, h). Только DOM, без innerHTML с данными.
 *     def.update(el, data, ctx)   новые данные темы ctx.topic (patch). Зовётся и сразу после mount — с последними
 *                                 данными каждой темы плитки, если они уже приходили. Только менять текст/классы, не перестраивать.
 *     def.unmount(el, ctx)        (не обязательно) перед перестройкой: снять таймеры, слушатели вне el.
 *     def.topics(tile)            (не обязательно) нужные темы; по умолчанию: показатели (fps gpu cpu ram net disk) — ['pc'],
 *                                 звук (vol output) — ['audio'], микрофон — ['audio', 'level:' + (opt.ch || 'mic')], прочие — [].
 *                                 Подписка складывается только из плиток видимой страницы (бюджет ПК).
 *     def.group(tile)             (не обязательно) цвет плашки: sys snd run mus live obs etc; по умолчанию — Tiles.group(tile).
 *     def.sizes                   (не обязательно) [[w, h], …] — для редактора; по умолчанию — Tiles.SIZES[type].
 *   ctx (у каждой плитки свой): { tile, page (страница раскладки), orient ('p' | 'l'), topic (тема текущего update),
 *     link (Link), app (App), t(key) (строка tiles.js), visible() — плитка на видимой странице }.
 *   Плитки, у которых свои жесты по горизонтали (ползунки), ставят на элемент атрибут data-noswipe: тогда страница
 *   не листается, если палец начал движение на нём.
 *   Tiles.get(type) → def или null; Tiles.label(tile) — подпись по умолчанию (opt.label, цель громкости или вид);
 *   Tiles.group(tile), Tiles.topics(tile) — по умолчанию (с учётом def); Tiles.t(key) — строка на языке App.lang;
 *   Tiles.placeholder — заглушка для видов, которых ещё нет (плашка цвета группы с подписью вида);
 *   Tiles.missing() — ключи строк, которых нет в одном из языков (для теста).
 */
(function () {
  'use strict';
  var S = {
    ru: {
      fps: 'FPS', gpu: 'Видеокарта', cpu: 'Процессор', ram: 'Память', net: 'Сеть и пинг', disk: 'Диски',
      button: 'Кнопка', folder: 'Папка', vol: 'Громкость', mic: 'Микрофон', output: 'Вывод звука', now: 'Музыка',
      tasks: 'Диспетчер', 'obs.live': 'Эфир', 'obs.rec': 'Запись', 'obs.scenes': 'Сцены OBS', 'obs.audio': 'Звук OBS',
      clock: 'Часы', weather: 'Погода', touchpad: 'Тачпад', files: 'Файлы', system: 'Система', unknown: 'Плитка',
    },
    en: {
      fps: 'FPS', gpu: 'Graphics card', cpu: 'Processor', ram: 'Memory', net: 'Network and ping', disk: 'Disks',
      button: 'Button', folder: 'Folder', vol: 'Volume', mic: 'Microphone', output: 'Sound output', now: 'Music',
      tasks: 'Task manager', 'obs.live': 'Live', 'obs.rec': 'Recording', 'obs.scenes': 'OBS scenes', 'obs.audio': 'OBS audio',
      clock: 'Clock', weather: 'Weather', touchpad: 'Touchpad', files: 'Files', system: 'System', unknown: 'Tile',
    },
  };
  // Цвет плашки по виду — как на макетах «стойка/плитки» и «стойка/страницы».
  var GROUP = {
    fps: 'sys', gpu: 'sys', cpu: 'sys', ram: 'sys', net: 'sys', disk: 'sys', tasks: 'sys',
    vol: 'snd', output: 'snd', mic: 'live', now: 'mus',
    button: 'run', folder: 'run', touchpad: 'run', files: 'run',
    'obs.live': 'live', 'obs.rec': 'live', 'obs.scenes': 'obs', 'obs.audio': 'obs',
    clock: 'etc', weather: 'etc',
  };
  var METRIC = { fps: 1, gpu: 1, cpu: 1, ram: 1, net: 1, disk: 1 };
  var SOUND = { vol: 1, output: 1 };
  // Допустимые размеры — как PanelLayouts.Sizes на компьютере.
  var SIZES = {
    fps: [[1, 1], [2, 1], [2, 2], [3, 2]], gpu: [[1, 1], [2, 1], [2, 2]], cpu: [[1, 1], [2, 1], [2, 2]], ram: [[1, 1], [2, 1], [2, 2]],
    net: [[1, 1], [2, 1]], disk: [[1, 1], [2, 1]], button: [[1, 1], [2, 1]], folder: [[1, 1]],
    vol: [[1, 1], [1, 2], [2, 1], [3, 1]], mic: [[1, 1], [2, 1]], output: [[1, 1], [2, 1]],
    now: [[2, 1], [3, 1], [2, 2], [3, 2]], tasks: [[2, 2], [3, 2]],
    'obs.live': [[1, 1], [2, 1]], 'obs.rec': [[1, 1]], 'obs.scenes': [[3, 1], [2, 2]], 'obs.audio': [[2, 2], [3, 2]],
    clock: [[1, 1], [2, 1]], weather: [[1, 1], [2, 1]], touchpad: [[1, 1]], files: [[1, 1], [2, 1]],
  };
  var defs = {};

  function lang() { return window.App && App.lang === 'en' ? 'en' : 'ru'; }
  function t(k) { var v = S[lang()][k]; return v === undefined ? (S.ru[k] === undefined ? k : S.ru[k]) : v; }

  function label(tile) {
    var o = tile.opt || {};
    if (o.label) return o.label;
    if ((tile.type === 'vol' || tile.type === 'output') && o.target) return o.target === 'system' ? t('system') : o.target;
    return S.ru[tile.type] !== undefined ? t(tile.type) : t('unknown');
  }
  function group(tile) {
    var d = defs[tile.type];
    if (d && typeof d.group === 'function') { var g = d.group(tile); if (g) return g; }
    return GROUP[tile.type] || 'etc';
  }
  function topics(tile) {
    var d = defs[tile.type];
    if (d && typeof d.topics === 'function') return d.topics(tile) || [];
    if (METRIC[tile.type]) return ['pc'];
    if (SOUND[tile.type]) return ['audio'];
    if (tile.type === 'mic') return ['audio', 'level:' + ((tile.opt && tile.opt.ch) || 'mic')];
    return [];
  }

  // Заглушка: плашка цвета группы с подписью вида (задачи 4–6 заменяют своими видами).
  var placeholder = {
    mount: function (el, tile) {
      var s = document.createElement('span');
      s.className = 'lab';
      s.textContent = label(tile);
      el.appendChild(s);
      el.classList.add('stub');
    },
    update: function () { },
  };

  window.Tiles = {
    SIZES: SIZES,
    placeholder: placeholder,
    register: function (type, def) { if (type && def && typeof def.mount === 'function') defs[type] = def; },
    get: function (type) { return defs[type] || null; },
    label: label,
    group: group,
    topics: topics,
    t: t,
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
    },
  };
})();
