/* Пульс ПК — редактор раскладки телефона на ПК (план 3, задача 2): вкладка «Раскладка» раздела «Телефон» (макет программа.html).
 * ES2019, без библиотек; CSP без встроенных скриптов и стилей: стили — editor.css и CSSOM, тексты — только textContent.
 *
 * Вход (договор — шапка Services\Panel\PanelEditor.cs): ключ редактора берётся из адреса #e=<ключ>, адрес сразу очищается
 * (history.replaceState); ключ живёт только в памяти этой страницы (не в localStorage) — для переподключений.
 * WebSocket /<ключ панели>/ws: hello{editor} → state{editor, devices}; sub layout:<телефон> → patch с раскладкой;
 * patch devices — список телефонов изменился (удалённый телефон — переключиться на другой или «телефонов нет»).
 *
 * Вид (три карточки, цвета обвязки — из темы программы): слева плитки со значками, поиском и группами (Компьютер и игра ·
 * Управление · Звук · Ещё); в центре — телефон на чертёжной сетке (фрейм phone.html: настоящие grid.js и плитки, вид «Стойки»)
 * со свойствами страницы и страницами-метками под ним; справа — свойства выбранной плитки (вид, программа, размер, подпись,
 * касание, долгое нажатие, проверка, «Убрать плитку»). Выбор телефона и поворот: в браузере — свои (сверху и «Повернуть»),
 * в окне программы — строка WPF над редактором (мост: device / orient → shown, тема — theme).
 * Мышью: строка списка → на сетку (добавить; щелчок — в первое свободное место), плитка → другое место (перенос),
 * красный квадрат в углу выбранной → размер (ближайший допустимый). Delete — убрать выбранную (с подтверждением, как кнопка).
 * Каждая правка — одна команда layout.op {device, rev, op}; правки идут по одной. «stale» — раскладка из отказа, сообщение
 * «Раскладка обновилась», очередь сбрасывается. Прочие отказы — текстом в шапке.
 * «Добавить свою программу…» — мост WPF window.chrome.webview.postMessage({t:'addApp'}); в браузере — «доступно в программе».
 * 1.6.1: «Убрать страницу» под названием страницы (page.remove, второе нажатие подтверждает; после — соседняя страница);
 *   в списке «Клавиши» (сочетание ловится с клавиатуры ПК, Win — галочкой) и «Выключить ПК» (удержание 1 с на телефоне);
 *   у настроенной кнопки без программы — «Значок» (opt.icon, те же имена, что у плитки телефона).
 *   У «Цепочки» — «Шаги» (do = {kind:'macro', steps}, до 8; клавиши, программа, сайт, звук, OBS, Пульс; порядок — вверх/вниз).
 *
 * API для тестов — window.Editor: state() → {device, page, orient, sel, layout, devices, status, busy}; cellPoint(x, y) — середина
 *   клетки видимой страницы в координатах окна; pause(on) — не принимать patch раскладки (проверка «stale»); t(key); missing();
 *   theme(vars, scheme) — цвета обвязки, как от программы (снимок светлой темы).
 */
(function () {
  'use strict';
  var S = {
    ru: {
      title: 'Пульс ПК — раскладка телефона', phone: 'Телефон', phoneView: 'Вид телефона', findTile: 'Найти плитку',
      gPc: 'Компьютер и игра', gCtl: 'Управление', gSnd: 'Звук', gMore: 'Ещё', nothing: 'Ничего не найдено',
      fps: 'FPS и игра', gpu: 'Видеокарта', cpu: 'Процессор', ram: 'Память', netdisk: 'Сеть, пинг, диски', net: 'Сеть и пинг', disk: 'Диски',
      button: 'Кнопка', chain: 'Цепочка', timer: 'Таймер выключения', folder: 'Папка кнопок', vol: 'Громкость', mic: 'Микрофон',
      output: 'Вывод звука', now: 'Сейчас играет', tasks: 'Диспетчер задач', obs: 'OBS', 'obs.live': 'Эфир', 'obs.rec': 'Запись',
      'obs.scenes': 'Сцены', 'obs.audio': 'Звук OBS', clockw: 'Часы, погода', clock: 'Часы', weather: 'Погода',
      padfiles: 'Тачпад, файлы', touchpad: 'Тачпад', files: 'Файлы',
      volApp: 'Громкость программы', volSys: 'Громкость системы', here: '{0}\nсюда',
      rotate: 'Повернуть', page: 'Страница', autoOpen: 'Открывать сама', noGame: 'не открывать', whileGame: 'пока идёт эта игра',
      landscape: 'Горизонтально', landAuto: 'Те же плитки, места — по вертикальной. Поправить — «Повернуть».', landOwn: 'Те же плитки; переставленные в ней стоят на своих местах.',
      reAuto: 'Собрать из вертикальной', grid: 'Сетка', gridText: '{0}, занято {1} из {2}', newPage: 'Страница',
      live: 'Изменения уходят на телефон сразу.', addPage: 'Добавить страницу',
      selTile: 'Выбранная плитка', noSel: 'Нажмите плитку на телефоне, чтобы поправить её, или перетащите новую из списка слева.',
      kind: 'Вид', program: 'Программа', size: 'Размер', label: 'Подпись', tap: 'Касание', long: 'Долгое нажатие', check: 'Проверка',
      remove: 'Убрать плитку', sure: 'Точно убрать?', noProgram: 'не выбрана', system: 'Система', searchApps: 'Найти программу',
      addApp: 'Добавить свою программу…', inApp: 'доступно в программе', appsWait: 'Список программ готовится…', loading: 'Загружаю…',
      found: 'Программа есть на компьютере', missing: 'Программы нет на компьютере — выберите другую',
      tapApp: 'Открыть программу', tapHold: 'Удержать 1 с — выполнить', tapFolder: 'Открыть страницу «{0}»', tapNone: 'Ничего',
      tapMute: 'Без звука', tapSlider: 'Двигать громкость', tapMic: 'Выключить микрофон', tapOut: 'Следующее устройство',
      tapOuts: 'Выбрать устройство', tapAct: 'Выполнить', tapMedia: 'Пауза, треки', longEdit: 'Правка страницы на телефоне',
      longHold: 'Это и есть нажатие (1 с)',
      gsys: 'компьютер, графит', gsnd: 'звук, олива', grun: 'управление, умбра', gmus: 'музыка, табак', glive: 'эфир, кирпич',
      gobs: 'OBS, вишня', getc: 'прочее, сталь',
      verd: 'Раскладка телефона «{0}». Телефонов: {1}.', stale: 'Раскладка обновилась', often: 'Слишком часто — подождите секунду',
      noPlace: 'Здесь нет места', noFolderPage: 'Сначала добавьте ещё одну страницу — папка открывает её',
      noPhones: 'Телефонов нет', noPhonesText: 'Подключите телефон на вкладке «Подключение» — его раскладка появится здесь.',
      connecting: 'Подключаюсь к программе…', offline: 'Нет связи с программой', offlineText: 'Пульс ПК закрыт или панель выключена. Повторяю сам.',
      badKey: 'Ключ редактора не подошёл', badKeyText: 'Откройте редактор заново из программы: «Система» → «Телефон» → «Раскладка».',
      replaced: 'Редактор открыт в другом окне', replacedText: 'Здесь он остановлен, чтобы правки не путались.', retry: 'Открыть здесь',
      keyMissing: 'Нет ключа редактора',
      tiles: 'Плитки', dragHint: 'перетащите на телефон', addPageShort: 'страница',
      landAutoHost: 'Те же плитки, места — по вертикальной. Поправить — «горизонтально» над редактором.',
      delPage: 'Убрать страницу', pcOff: 'Выключить ПК', keys: 'Клавиши', keysHint: 'Нажмите сочетание клавиш',
      keysWin: 'вместе с Win', keysNeed: 'Нужна обычная клавиша, не только Ctrl, Alt, Shift', keysMax: 'Не больше 4 клавиш',
      icon: 'Значок', tapKeys: 'Нажать {0}', tapEmpty: 'Пока ничего: выберите программу',
      keysUnsupported: 'Эту клавишу назначить нельзя: подойдут буквы, цифры, F1–F24, стрелки, Space, Enter, Esc, Tab и цифровой блок',
      ic_keys: 'Клавиатура', ic_power: 'Питание', ic_moon: 'Сон', ic_lock: 'Замок', ic_timer: 'Таймер', ic_globe: 'Сайт', ic_live: 'Эфир',
      ic_rec: 'Запись', ic_replay: 'Повтор', ic_shot: 'Снимок экрана', ic_mic: 'Микрофон', ic_spk: 'Звук', ic_gear: 'Настройки',
      ic_monitor: 'Монитор', ic_folder: 'Папка', ic_pad: 'Тачпад', ic_files: 'Загрузка файла', ic_pulse: 'Пульс',
      steps: 'Шаги', stepAdd: 'Добавить шаг', stepUp: 'Выше', stepDown: 'Ниже', stepDel: 'Убрать шаг',
      stepsNone: 'Шагов пока нет — добавьте первый ниже.', stepsMax: 'В цепочке не больше {0} шагов',
      stepsNote: 'Шаги идут по очереди, между ними 0,6 с. Выключение, сон и папки в цепочку не ставятся.',
      skSite: 'Сайт', skSound: 'Звук', skPulse: 'Пульс', pickProgram: 'Выбрать программу…', urlHint: 'https://…', urlAdd: 'Добавить',
      urlBad: 'Адрес сайта — http:// или https://, до 300 знаков',
      stKeys: 'Клавиши {0}', stApp: 'Программа {0}', stUrl: 'Сайт {0}', stSound: 'Звук: {0}', stObs: 'OBS: {0}', stPulse: 'Пульс: {0}', stNone: 'Пустой шаг',
      snd_mic: 'выключить или включить микрофон', snd_mute: 'выключить или включить звук', snd_volup: 'громче', snd_voldown: 'тише',
      snd_output: 'следующее устройство вывода', snd_play: 'пауза или продолжить', snd_next: 'следующий трек', snd_prev: 'предыдущий трек',
      snd_appvol: 'громкость «{0}» {1} %',
      obs_stream: 'начать или остановить эфир', obs_record: 'начать или остановить запись', obs_clip: 'сохранить клип', obs_scene: 'сцена «{0}»',
      pl_overlay: 'оверлей', pl_record: 'запись FPS', pl_beforegame: 'перед игрой', pl_freemem: 'освободить память', pl_powermax: 'питание: максимум',
      tapChain: 'Выполнит {0} по очереди', tapChainEmpty: 'Пока ничего: добавьте шаги', step1: 'шаг', step2: 'шага', step5: 'шагов',
      chainFound: 'Программы цепочки есть на компьютере', chainMissing: 'Одной из программ цепочки нет на компьютере — уберите этот шаг',
    },
    en: {
      title: 'Pulse PC — phone layout', phone: 'Phone', phoneView: 'Phone view', findTile: 'Find a tile',
      gPc: 'PC and game', gCtl: 'Controls', gSnd: 'Sound', gMore: 'More', nothing: 'Nothing found',
      fps: 'FPS and game', gpu: 'Graphics card', cpu: 'Processor', ram: 'Memory', netdisk: 'Network, ping, disks', net: 'Network and ping', disk: 'Disks',
      button: 'Button', chain: 'Chain', timer: 'Shutdown timer', folder: 'Button folder', vol: 'Volume', mic: 'Microphone',
      output: 'Sound output', now: 'Now playing', tasks: 'Task manager', obs: 'OBS', 'obs.live': 'Live', 'obs.rec': 'Recording',
      'obs.scenes': 'Scenes', 'obs.audio': 'OBS audio', clockw: 'Clock, weather', clock: 'Clock', weather: 'Weather',
      padfiles: 'Touchpad, files', touchpad: 'Touchpad', files: 'Files',
      volApp: 'Program volume', volSys: 'System volume', here: '{0}\nhere',
      rotate: 'Rotate', page: 'Page', autoOpen: 'Opens by itself', noGame: 'never', whileGame: 'while this game runs',
      landscape: 'Landscape', landAuto: 'Same tiles, placed after portrait. To adjust — «Rotate».', landOwn: 'Same tiles; the ones moved here keep their places.',
      reAuto: 'Rebuild from portrait', grid: 'Grid', gridText: '{0}, {1} of {2} taken', newPage: 'Page',
      live: 'Changes reach the phone right away.', addPage: 'Add a page',
      selTile: 'Selected tile', noSel: 'Click a tile on the phone to adjust it, or drag a new one from the list on the left.',
      kind: 'Kind', program: 'Program', size: 'Size', label: 'Label', tap: 'Tap', long: 'Long press', check: 'Check',
      remove: 'Remove tile', sure: 'Remove for sure?', noProgram: 'not chosen', system: 'System', searchApps: 'Find a program',
      addApp: 'Add your own program…', inApp: 'available in the app', appsWait: 'Preparing the program list…', loading: 'Loading…',
      found: 'The program is on the PC', missing: 'The program is gone from the PC — pick another',
      tapApp: 'Open the program', tapHold: 'Hold 1 s to run', tapFolder: 'Open page «{0}»', tapNone: 'Nothing',
      tapMute: 'Mute', tapSlider: 'Move the volume', tapMic: 'Mute the microphone', tapOut: 'Next device',
      tapOuts: 'Pick a device', tapAct: 'Run', tapMedia: 'Pause, tracks', longEdit: 'Edit the page on the phone',
      longHold: 'That is the press itself (1 s)',
      gsys: 'PC, graphite', gsnd: 'sound, olive', grun: 'controls, umber', gmus: 'music, tobacco', glive: 'live, brick',
      gobs: 'OBS, cherry', getc: 'other, steel',
      verd: 'Layout of the phone «{0}». Phones: {1}.', stale: 'The layout was updated', often: 'Too often — wait a second',
      noPlace: 'No room there', noFolderPage: 'Add another page first — the folder opens it',
      noPhones: 'No phones', noPhonesText: 'Connect a phone on the «Connection» tab — its layout will show up here.',
      connecting: 'Connecting to the app…', offline: 'No connection to the app', offlineText: 'Pulse PC is closed or the panel is off. Retrying by itself.',
      badKey: 'The editor key did not fit', badKeyText: 'Open the editor again from the app: «System» → «Phone» → «Layout».',
      replaced: 'The editor is open in another window', replacedText: 'It is stopped here so edits do not get mixed up.', retry: 'Open here',
      keyMissing: 'No editor key',
      tiles: 'Tiles', dragHint: 'drag onto the phone', addPageShort: 'page',
      landAutoHost: 'Same tiles, placed after portrait. To adjust — «landscape» above the editor.',
      delPage: 'Remove page', pcOff: 'Turn off PC', keys: 'Keys', keysHint: 'Press a key combination',
      keysWin: 'together with Win', keysNeed: 'Needs a regular key, not only Ctrl, Alt, Shift', keysMax: 'At most 4 keys',
      icon: 'Icon', tapKeys: 'Press {0}', tapEmpty: 'Nothing yet: pick a program',
      keysUnsupported: "This key can't be assigned: use letters, digits, F1–F24, arrows, Space, Enter, Esc, Tab or the numeric keypad",
      ic_keys: 'Keyboard', ic_power: 'Power', ic_moon: 'Sleep', ic_lock: 'Lock', ic_timer: 'Timer', ic_globe: 'Website', ic_live: 'Live',
      ic_rec: 'Recording', ic_replay: 'Replay', ic_shot: 'Screenshot', ic_mic: 'Microphone', ic_spk: 'Sound', ic_gear: 'Settings',
      ic_monitor: 'Monitor', ic_folder: 'Folder', ic_pad: 'Touchpad', ic_files: 'File download', ic_pulse: 'Pulse',
      steps: 'Steps', stepAdd: 'Add a step', stepUp: 'Up', stepDown: 'Down', stepDel: 'Remove step',
      stepsNone: 'No steps yet — add the first one below.', stepsMax: 'A chain holds at most {0} steps',
      stepsNote: 'Steps run in order, 0.6 s apart. Shutdown, sleep and folders cannot go into a chain.',
      skSite: 'Website', skSound: 'Sound', skPulse: 'Pulse', pickProgram: 'Pick a program…', urlHint: 'https://…', urlAdd: 'Add',
      urlBad: 'Website address — http:// or https://, up to 300 characters',
      stKeys: 'Keys {0}', stApp: 'Program {0}', stUrl: 'Website {0}', stSound: 'Sound: {0}', stObs: 'OBS: {0}', stPulse: 'Pulse: {0}', stNone: 'Empty step',
      snd_mic: 'mute or unmute the microphone', snd_mute: 'mute or unmute sound', snd_volup: 'louder', snd_voldown: 'quieter',
      snd_output: 'next output device', snd_play: 'pause or resume', snd_next: 'next track', snd_prev: 'previous track',
      snd_appvol: 'volume of «{0}» {1} %',
      obs_stream: 'start or stop the stream', obs_record: 'start or stop recording', obs_clip: 'save a clip', obs_scene: 'scene «{0}»',
      pl_overlay: 'overlay', pl_record: 'FPS recording', pl_beforegame: 'before the game', pl_freemem: 'free memory', pl_powermax: 'power: maximum',
      tapChain: 'Runs {0} in order', tapChainEmpty: 'Nothing yet: add steps', step1: 'step', step2: 'steps', step5: 'steps',
      chainFound: 'The chain programs are on the PC', chainMissing: 'One of the chain programs is gone from the PC — remove that step',
    },
  };
  var lang = 'ru';
  function t(k, a, b, c) {
    var v = S[lang][k];
    if (v === undefined) v = S.ru[k];
    if (v === undefined) return k;
    return v.replace('{0}', a === undefined ? '' : a).replace('{1}', b === undefined ? '' : b).replace('{2}', c === undefined ? '' : c);
  }

  // Плитки списка: группы и семейства (у семейства из нескольких видов — выбор «Вид» в свойствах). Размеры — как PanelLayouts.Sizes.
  var SIZES = {
    fps: [[1, 1], [2, 1], [2, 2], [3, 2]], gpu: [[1, 1], [2, 1], [2, 2]], cpu: [[1, 1], [2, 1], [2, 2]], ram: [[1, 1], [2, 1], [2, 2]],
    net: [[1, 1], [2, 1]], disk: [[1, 1], [2, 1]], button: [[1, 1], [2, 1]], folder: [[1, 1]],
    vol: [[1, 1], [1, 2], [2, 1], [3, 1]], mic: [[1, 1], [2, 1]], output: [[1, 1], [2, 1]],
    now: [[2, 1], [3, 1], [2, 2], [3, 2]], tasks: [[2, 2], [3, 2]],
    'obs.live': [[1, 1], [2, 1]], 'obs.rec': [[1, 1]], 'obs.scenes': [[3, 1], [2, 2]], 'obs.audio': [[2, 2], [3, 2]],
    clock: [[1, 1], [2, 1]], weather: [[1, 1], [2, 1]], touchpad: [[1, 1]], files: [[1, 1], [2, 1]],
  };
  var GROUP = {
    fps: 'sys', gpu: 'sys', cpu: 'sys', ram: 'sys', net: 'sys', disk: 'sys', tasks: 'sys',
    vol: 'snd', output: 'snd', mic: 'snd', now: 'mus', button: 'run', folder: 'run', touchpad: 'run', files: 'run',
    'obs.live': 'obs', 'obs.rec': 'obs', 'obs.scenes': 'obs', 'obs.audio': 'obs', clock: 'etc', weather: 'etc',
  };
  var LIB = [
    { g: 'gPc', items: [{ k: 'fps', types: ['fps'] }, { k: 'gpu', types: ['gpu'] }, { k: 'cpu', types: ['cpu'] }, { k: 'ram', types: ['ram'] }, { k: 'netdisk', types: ['net', 'disk'] }] },
    { g: 'gCtl', items: [{ k: 'button', types: ['button'] }, { k: 'keys', types: ['button'] }, { k: 'chain', types: ['button'] }, { k: 'timer', types: ['button'] },
      { k: 'pcOff', types: ['button'] }, { k: 'folder', types: ['folder'] }] },
    { g: 'gSnd', items: [{ k: 'vol', types: ['vol'] }, { k: 'mic', types: ['mic'] }, { k: 'output', types: ['output'] }] },
    { g: 'gMore', items: [{ k: 'now', types: ['now'] }, { k: 'tasks', types: ['tasks'] }, { k: 'obs', types: ['obs.live', 'obs.rec', 'obs.scenes', 'obs.audio'] },
      { k: 'clockw', types: ['clock', 'weather'] }, { k: 'padfiles', types: ['touchpad', 'files'] }] },
  ];
  // Значки строк списка и карточки «Выбранная плитка» (символы index.html).
  var ICON = {
    fps: 'i-fps', gpu: 'i-gpu', cpu: 'i-cpu', ram: 'i-ram', netdisk: 'i-net', net: 'i-net', disk: 'i-disk',
    button: 'i-btn', keys: 'i-kbd', pcOff: 'i-power', chain: 'i-chain', timer: 'i-timer', folder: 'i-folder', vol: 'i-spk', mic: 'i-mic', output: 'i-head',
    now: 'i-note', tasks: 'i-tasks', obs: 'i-live', 'obs.live': 'i-live', 'obs.rec': 'i-rec', 'obs.scenes': 'i-scenes', 'obs.audio': 'i-spk',
    clockw: 'i-clock', clock: 'i-clock', weather: 'i-sun', padfiles: 'i-pad', touchpad: 'i-pad', files: 'i-files',
  };
  // «Значок» у кнопки (не у кнопки-программы: у неё значок программы): имя opt.icon → символ. Те же имена понимает
  // плитка телефона (tiles/controls.js: SYM). «Цепочку» здесь не выбрать: по этому значку редактор узнаёт цепочку.
  var BTN_ICONS = [['keys', 'i-kbd'], ['power', 'i-power'], ['moon', 'i-moon'], ['lock', 'i-lock'], ['timer', 'i-timer'], ['globe', 'i-globe'],
    ['live', 'i-live'], ['rec', 'i-rec'], ['replay', 'i-replay'], ['shot', 'i-shot'], ['mic', 'i-mic'], ['spk', 'i-spk'], ['gear', 'i-gear'],
    ['monitor', 'i-monitor'], ['folder', 'i-folder'], ['pad', 'i-pad'], ['files', 'i-files'], ['pulse', 'i-mark']];
  var BTN_SYM = { broom: 'i-mark', kbd: 'i-kbd', url: 'i-globe', sleep: 'i-moon', off: 'i-power', clip: 'i-replay', sound: 'i-spk', chain: 'i-chain', macro: 'i-chain' };
  BTN_ICONS.forEach(function (x) { BTN_SYM[x[0]] = x[1]; });
  // Клавиши: KeyboardEvent.code → обозначение программы (Remote.KeyCodes; регистр не важен).
  var CODE_KEY = { Space: 'space', Tab: 'tab', Escape: 'esc', Enter: 'enter', NumpadEnter: 'enter', Home: 'home', End: 'end', PageUp: 'pgup',
    PageDown: 'pgdn', Insert: 'ins', Delete: 'del', ArrowLeft: 'left', ArrowUp: 'up', ArrowRight: 'right', ArrowDown: 'down', PrintScreen: 'prtscr',
    Pause: 'pause', NumpadMultiply: 'nummul', NumpadAdd: 'numadd', NumpadSubtract: 'numsub', NumpadDivide: 'numdiv' };
  var MODS = ['ctrl', 'alt', 'shift', 'win'];
  var KEY_NAME = { ctrl: 'Ctrl', alt: 'Alt', shift: 'Shift', win: 'Win', esc: 'Esc', enter: 'Enter', space: 'Space', tab: 'Tab', del: 'Del', ins: 'Ins',
    pgup: 'PgUp', pgdn: 'PgDn', prtscr: 'PrtScr', left: '←', up: '↑', right: '→', down: '↓', nummul: 'Num *', numadd: 'Num +', numsub: 'Num −', numdiv: 'Num /' };
  function keyFromCode(code) {
    var c = String(code || ''), m;
    if ((m = /^Key([A-Z])$/.exec(c))) return m[1].toLowerCase();
    if ((m = /^Digit([0-9])$/.exec(c))) return m[1];
    if ((m = /^F([0-9]{1,2})$/.exec(c)) && +m[1] >= 1 && +m[1] <= 24) return 'f' + m[1];
    if ((m = /^Numpad([0-9])$/.exec(c))) return 'num' + m[1];
    return CODE_KEY[c] || '';
  }
  function keyName(k) {
    k = String(k || '').toLowerCase();
    if (KEY_NAME[k]) return KEY_NAME[k];
    if (/^num[0-9]$/.test(k)) return 'Num ' + k.slice(3);
    return k.length === 1 ? k.toUpperCase() : k.charAt(0).toUpperCase() + k.slice(1);
  }
  function keysText(keys) { return (keys || []).map(keyName).join(' + '); }
  // Сочетание из нажатия: модификаторы по порядку Ctrl, Alt, Shift, Win, потом обычная клавиша. '' — только модификаторы.
  // Нажата сама клавиша-модификатор (Ctrl, Alt, Shift, Win) — сочетание ещё набирается.
  function isModKey(e) {
    return /^(Control|Alt|Shift|Meta|OS|AltGraph)/.test(String(e.key || '')) || /^(Control|Alt|Shift|Meta|OS)(Left|Right)$/.test(String(e.code || ''));
  }
  function comboOf(e, win) {
    var main = keyFromCode(e.code);
    if (!main) return null;
    var l = [];
    if (e.ctrlKey) l.push('ctrl');
    if (e.altKey) l.push('alt');
    if (e.shiftKey) l.push('shift');
    if (e.metaKey || win) l.push('win');
    l.push(main);
    return l;
  }
  var FAMILY = {};          // вид → виды того же семейства (для «Вид»)
  LIB.forEach(function (g) { g.items.forEach(function (it) { if (it.types.length > 1) it.types.forEach(function (ty) { FAMILY[ty] = it.types; }); }); });
  var ROWS = { p: 6, l: 12 }, GAP = 6, MOVE = 4, MSG_MS = 4000, SURE_MS = 3000, WAIT_MS = 600, ACK_MS = 8000;
  var DELAYS = [500, 1000, 2000, 4000, 8000];

  // ───── мелочи DOM ─────
  var NS = 'http://www.w3.org/2000/svg';
  function $(id) { return document.getElementById(id); }
  function h(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined && text !== null) e.textContent = text; return e; }
  function icon(id, cls) {
    var s = document.createElementNS(NS, 'svg'), u = document.createElementNS(NS, 'use');
    if (cls) s.setAttribute('class', cls);
    s.setAttribute('aria-hidden', 'true');
    u.setAttribute('href', '#' + id);
    s.appendChild(u);
    return s;
  }
  function btn(cls, text) { var b = h('button', cls, text); b.type = 'button'; return b; }
  function norm(s) { return String(s || '').trim().toLowerCase().replace(/ё/g, 'е'); }
  function clone(o) { return JSON.parse(JSON.stringify(o)); }
  function iconUrl(id) {
    var i = String(id).indexOf(':');
    var enc = function (s) { return encodeURIComponent(s).replace(/[!'()*~]/g, function (c) { return '%' + c.charCodeAt(0).toString(16).toUpperCase(); }); };
    return 'ic/' + (i < 0 ? enc(id) : id.slice(0, i) + ':' + enc(id.slice(i + 1)));
  }
  function appImg(id) {
    var img = document.createElement('img');
    img.className = 'ap'; img.alt = ''; img.draggable = false;
    img.onerror = function () { img.hidden = true; };
    img.src = iconUrl(id);
    return img;
  }

  // ───── ключ: из адреса — в память, адрес очистить ─────
  var key = '', keyWait = false, started = false;
  (function () {
    var m = /(?:^#|&)e=([^&]+)/.exec(location.hash || '');
    if (m) { try { key = decodeURIComponent(m[1]); } catch (e) { key = ''; } }
    if (location.hash) { try { history.replaceState(null, '', location.pathname + location.search); } catch (e) { /* адрес не менять */ } }
    // В окне программы адрес без ключа (он не должен лежать ни в адресе, ни в данных WebView2): ключ выдаёт программа по мосту.
    var wv = window.chrome && window.chrome.webview;
    if (!key && wv && typeof wv.postMessage === 'function' && typeof wv.addEventListener === 'function') {
      keyWait = true;
      wv.addEventListener('message', function (e) {
        var d = e && e.data;
        if (!keyWait || !d || d.t !== 'key' || typeof d.key !== 'string' || !d.key) return;
        key = d.key; keyWait = false;
        if (started) connect();
      });
      setTimeout(function () { if (keyWait) { keyWait = false; if (started) connect(); } }, 8000);
      wv.postMessage({ t: 'key?' });
    }
  })();
  // ───── окно программы: тема, выбор телефона и поворот ─────
  // В WebView2 программы (есть window.chrome.webview) выбор телефона и «вертикально / горизонтально» — строка WPF над
  // редактором: своих здесь нет (класс hosted), программа шлёт {t:'device', id} и {t:'orient', o:'p'|'l'}, страница отвечает
  // {t:'shown', device, orient} — что показано сейчас. Цвета обвязки — {t:'theme', vars:{base:'#1C1B19', …}, scheme}: при
  // открытии (ещё до первой отрисовки — window.__pulseTheme от программы) и при смене темы или стиля. В браузере — тёмные
  // цвета editor.css по умолчанию.
  var THEME_KEYS = ['base', 'raised', 'line', 'ink1', 'ink2', 'ink3', 'ink4', 'accent', 'good', 'warn', 'bad'];
  function theme(vars, scheme) {
    if (!vars || typeof vars !== 'object') return false;
    var st = document.documentElement.style, n = 0;
    THEME_KEYS.forEach(function (k) {
      var v = vars[k];
      if (typeof v === 'string' && /^#[0-9a-fA-F]{6}$/.test(v)) { st.setProperty('--' + k, v); n++; }
    });
    if (scheme === 'light' || scheme === 'dark') document.documentElement.classList.toggle('light', scheme === 'light');
    return n > 0;
  }
  var hostWv = window.chrome && window.chrome.webview && typeof window.chrome.webview.postMessage === 'function'
    && typeof window.chrome.webview.addEventListener === 'function' ? window.chrome.webview : null;
  var wantDev = '', told = '';
  if (hostWv) {
    document.documentElement.classList.add('hosted');
    try { var pre = window.__pulseTheme; if (pre) theme(pre.vars, pre.scheme); } catch (e) { /* без темы — цвета по умолчанию */ }
    hostWv.addEventListener('message', function (e) {
      var d = e && e.data;
      if (!d || typeof d !== 'object') return;
      if (d.t === 'theme') theme(d.vars, d.scheme);
      else if (d.t === 'device' && typeof d.id === 'string') pickDevice(d.id);
      else if (d.t === 'orient' && (d.o === 'p' || d.o === 'l')) setOrient(d.o);
    });
  }
  // Программе — какой телефон и поворот показаны (её строка над редактором отмечает их).
  function tell() {
    if (!hostWv) return;
    var now = dev + '|' + orient;
    if (now === told) return;
    told = now;
    try { hostWv.postMessage({ t: 'shown', device: dev, orient: orient }); } catch (e) { told = ''; }
  }

  var base = location.pathname.replace(/editor\/[^/]*$/, '');                 // /<ключ панели>/
  var wsUrl = 'ws://' + location.host + base + 'ws';

  // ───── состояние ─────
  var ws = null, status = 'connecting', fatal = '', attempt = 0, retryT = 0, nextId = 1, pend = {};
  var devices = [], dev = '', layout = null, pageId = '', orient = 'p', sel = '';
  var queue = [], busy = false, msgT = 0, names = {}, frameReady = false, sureT = 0, sure = false, pageSure = false, pageSureT = 0;
  var ui = {}, paused = false;

  // ───── связь ─────
  function send(o) { if (ws && ws.readyState === 1) { ws.send(JSON.stringify(o)); return true; } return false; }
  function connect() {
    clearTimeout(retryT);
    if (keyWait) return;                                    // ключ ещё в пути от программы
    if (!key) { fail('keyMissing', 'badKeyText'); return; }
    try { ws = new WebSocket(wsUrl); } catch (e) { later(); return; }
    var me = ws;
    ws.onopen = function () { if (me === ws) send({ t: 'hello', editor: key }); };
    ws.onmessage = function (e) { if (me !== ws) return; var m; try { m = JSON.parse(e.data); } catch (x) { return; } onMessage(m); };
    ws.onclose = function (e) {
      if (me !== ws) return;
      ws = null;
      Object.keys(pend).forEach(function (id) { var p = pend[id]; delete pend[id]; clearTimeout(p.t); var er = new Error('lost'); er.code = 'lost'; p.no(er); });
      if (e.code === 4401) { fail('badKey', 'badKeyText'); return; }
      if (e.code === 4409) { fail('replaced', 'replacedText', true); return; }
      later();
    };
  }
  function later() {
    status = attempt === 0 ? 'connecting' : 'offline';
    var d = DELAYS[Math.min(attempt, DELAYS.length - 1)];
    attempt++;
    render();
    retryT = setTimeout(connect, d);
  }
  function fail(title, text, retry) { fatal = title; status = 'fatal'; ui.fatalText = text; ui.fatalRetry = !!retry; render(); }
  function cmd(op, args) {
    return new Promise(function (ok, no) {
      var id = nextId++;
      if (!send({ t: 'cmd', id: id, op: op, args: args || {} })) { var e = new Error('offline'); e.code = 'offline'; no(e); return; }
      pend[id] = { ok: ok, no: no, t: setTimeout(function () { delete pend[id]; var e = new Error('timeout'); e.code = 'timeout'; no(e); }, ACK_MS) };
    });
  }
  function onMessage(m) {
    if (m.t === 'state') {
      if (!m.editor) return;
      attempt = 0; status = 'online'; fatal = '';
      lang = m.lang === 'en' ? 'en' : 'ru';
      setDevices(m.devices || [], true);
      return;
    }
    if (m.t === 'patch') {
      if (m.topic === 'devices') { setDevices(m.data || [], false); return; }
      if (m.topic === 'layout:' + dev) { if (!paused) setLayout(m.data); return; }
      return;
    }
    if (m.t === 'ack') {
      var p = pend[m.id];
      if (!p) return;
      delete pend[m.id];
      clearTimeout(p.t);
      if (m.ok) p.ok(m.value);
      else { var e = new Error(m.error || ''); e.code = 'server'; e.value = m.value; p.no(e); }
    }
  }
  function setDevices(list, fresh) {
    devices = Array.isArray(list) ? list : [];
    var still = devices.some(function (d) { return d.id === dev; });
    // Программа уже выбрала телефон в своей строке, а список ещё не пришёл — выбрать его, как только он есть.
    if (wantDev && devices.some(function (d) { return d.id === wantDev; })) {
      var w = wantDev;
      wantDev = '';
      if (w !== dev || fresh) { choose(w, true); return; }
    }
    if (!still || fresh) {
      var next = still ? dev : devices.length ? devices[0].id : '';
      choose(next, true);
    } else render();
  }
  // Строка программы над редактором: показать раскладку другого телефона.
  function pickDevice(id) {
    if (!id) return;
    if (status === 'online' && devices.some(function (d) { return d.id === id; })) { wantDev = ''; choose(id, false); tell(); }
    else wantDev = id;
  }
  // Строка программы над редактором: «вертикально / горизонтально» (как «Повернуть» в браузере).
  function setOrient(o) {
    if (o === orient) { tell(); return; }
    orient = o;
    if (sel && !tileOf(sel)) sel = '';
    render();
  }
  function choose(id, force) {
    if (id === dev && !force) return;
    dev = id || '';
    layout = null; sel = ''; pageId = ''; queue = [];
    if (dev) send({ t: 'sub', topics: ['layout:' + dev] });
    else send({ t: 'sub', topics: [] });
    render();
  }
  function setLayout(l) {
    if (!l || !Array.isArray(l.pages)) return;
    var at = -1;
    if (layout) layout.pages.forEach(function (p, k) { if (p.id === pageId) at = k; });
    layout = l;
    // Открытой страницы больше нет (её убрали здесь или с телефона) — соседняя: та, что встала на её место, или последняя.
    if (!pageOf(pageId)) { pageId = l.pages.length ? l.pages[Math.max(0, Math.min(at, l.pages.length - 1))].id : ''; pageSure = false; }
    if (sel && !tileOf(sel)) sel = '';
    render();
  }

  // ───── раскладка ─────
  function pageOf(id) { return layout ? layout.pages.filter(function (p) { return p.id === id; })[0] || null : null; }
  function curPage() { return pageOf(pageId); }
  function tilesOf(pg) { return pg ? (orient === 'l' ? pg.landscape : pg.portrait) || [] : []; }
  function tileOf(id) { return tilesOf(curPage()).filter(function (x) { return x.id === id; })[0] || null; }
  function cols() { return Math.max(1, (layout && layout.cols) || 3) * (orient === 'l' ? 2 : 1); }
  function rows() { return ROWS[orient]; }
  function sizesOf(type) { return SIZES[type] || [[1, 1]]; }
  function fits(x, y, w, hh, skip) {
    if (x < 0 || y < 0 || x + w > cols() || y + hh > rows()) return false;
    return !tilesOf(curPage()).some(function (o) {
      return o.id !== skip && x < o.x + o.w && o.x < x + w && y < o.y + o.h && o.y < y + hh;
    });
  }
  // Размер на месте: горизонтально плитку, не переставленную вручную (lPinned), ставит сама программа — важен только размер
  // (место в вертикальной проверит компьютер); иначе — помещается ли на своём месте.
  function sizeFits(tl, w, hh) { return orient === 'l' && !tl.lPinned ? w <= cols() : fits(tl.x, tl.y, w, hh, tl.id); }
  function freeSpot(w, hh) {
    for (var y = 0; y < rows(); y++) for (var x = 0; x < cols(); x++) if (fits(x, y, w, hh)) return { x: x, y: y };
    return null;
  }
  function tileAt(x, y) {
    return tilesOf(curPage()).filter(function (o) { return x >= o.x && x < o.x + o.w && y >= o.y && y < o.y + o.h; })[0] || null;
  }
  function devName(id) { var d = devices.filter(function (x) { return x.id === id; })[0]; return d ? d.name || id : id; }

  // ───── сообщения ─────
  function msg(text, bad) {
    clearTimeout(msgT);
    ui.msg.textContent = text || '';
    ui.msg.hidden = !text;
    ui.msg.classList.toggle('bad', !!bad);
    if (text) msgT = setTimeout(function () { ui.msg.hidden = true; }, MSG_MS);
  }

  // ───── правки: одна команда layout.op {device, rev, op}, по одной ─────
  function waitRev(rev) {
    return new Promise(function (res) {
      var t0 = Date.now();
      (function poll() { if (!layout || (layout.rev || 0) >= rev || Date.now() - t0 > WAIT_MS) res(); else setTimeout(poll, 15); })();
    });
  }
  function fault(e) {
    queue = [];
    var m = (e && e.message) || '';
    if (m === 'stale') {
      var l = e.value && e.value.layout;
      if (l) setLayout(l);
      msg(t('stale'), false);
      return;
    }
    if (/слишком часто|too often|too many/i.test(m)) { msg(t('often'), true); return; }
    var te = e && e.value && e.value.tileErrors, first = te ? Object.keys(te).map(function (k) { return te[k]; })[0] : '';
    msg(first || m, true);
  }
  function op(build) { queue.push(build); pump(); }
  function pump() {
    if (busy) return;
    var build = queue.shift();
    if (!build) return;
    var o = null;
    try { o = build(); } catch (e) { o = null; }
    if (!o || !layout || !dev) { pump(); return; }
    busy = true;
    var d = dev;
    cmd('layout.op', { device: d, rev: layout.rev || 0, op: o }).then(function (v) {
      return d === dev ? waitRev((v && v.rev) || 0) : null;
    }, fault).then(function () { busy = false; pump(); });
  }
  function tileOp(kind, tile) { return { op: kind, page: pageId, orient: orient, tile: tile }; }
  function plain(tl) {
    var o = { id: tl.id, type: tl.type, x: tl.x, y: tl.y, w: tl.w, h: tl.h, opt: clone(tl.opt || {}) };
    if (tl.do) o.do = clone(tl.do);
    return o;
  }

  // Новая плитка из строки списка.
  function fresh(item, type) {
    var o = { id: '', type: type, x: 0, y: 0, w: 1, h: 1, opt: {} };
    if (item.k === 'button') { o.do = { kind: 'none' }; o.opt.label = t('button'); }
    else if (item.k === 'chain') { o.do = { kind: 'none' }; o.opt.label = t('chain'); o.opt.icon = 'chain'; }
    else if (item.k === 'keys') { o.do = { kind: 'none' }; o.opt.label = t('keys'); o.opt.icon = 'keys'; }
    else if (item.k === 'pcOff') { o.do = { kind: 'pc', name: 'off' }; o.opt.label = t('pcOff'); o.opt.icon = 'power'; }
    else if (item.k === 'timer') { o.do = { kind: 'pc', name: 'timer', minutes: 60 }; o.opt.label = t('timer'); o.opt.icon = 'timer'; }
    else if (item.k === 'folder') {
      var other = layout.pages.filter(function (p) { return p.id !== pageId; })[0];
      if (!other) return null;
      o.do = { kind: 'folder', page: other.id };
      o.opt.label = other.title;
    } else if (type === 'vol') o.opt.target = 'system';
    return o;
  }
  // Размер новой плитки на месте (x, y): первый допустимый, что помещается; не помещается ни один — первый (место «нет места»).
  function sizeAt(type, x, y, skip) {
    var ss = sizesOf(type);
    for (var i = 0; i < ss.length; i++) if (fits(x, y, ss[i][0], ss[i][1], skip)) return { w: ss[i][0], h: ss[i][1], ok: true };
    return { w: ss[0][0], h: ss[0][1], ok: false };
  }
  function addTile(item, at) {
    if (!layout) return;
    var o = fresh(item, item.types[0]);
    if (!o) { msg(t('noFolderPage'), true); return; }
    if (at) {
      var s = sizeAt(o.type, at.x, at.y);
      if (!s.ok) { msg(t('noPlace'), true); return; }
      o.x = at.x; o.y = at.y; o.w = s.w; o.h = s.h;
    } else {
      var ss = sizesOf(o.type), spot = null;
      for (var i = 0; i < ss.length && !spot; i++) { spot = freeSpot(ss[i][0], ss[i][1]); if (spot) { o.w = ss[i][0]; o.h = ss[i][1]; } }
      if (!spot) { msg(t('noPlace'), true); return; }
      o.x = spot.x; o.y = spot.y;
    }
    var before = tilesOf(curPage()).map(function (x) { return x.id; });
    op(function () { return tileOp('tile.add', o); });
    // выбрать новую плитку, когда раскладка с ней придёт
    var pg = pageId, t0 = Date.now();
    (function pick() {
      if (pg !== pageId || Date.now() - t0 > 3000) return;
      var nw = tilesOf(curPage()).filter(function (x) { return before.indexOf(x.id) < 0; })[0];
      if (nw) { select(nw.id); return; }
      setTimeout(pick, 30);
    })();
  }
  function moveTile(id, x, y, w, hh) {
    op(function () { return tileOf(id) ? tileOp('tile.move', { id: id, x: x, y: y, w: w, h: hh }) : null; });
  }
  function updateTile(id, change) {
    op(function () {
      var tl = tileOf(id);
      if (!tl) return null;
      var o = plain(tl);
      change(o);
      return tileOp('tile.update', o);
    });
  }
  function removeTile(id) {
    op(function () { return tileOf(id) ? tileOp('tile.remove', { id: id }) : null; });
    if (sel === id) select('');
  }

  // ───── вид телефона (фрейм) ─────
  function fwin() { try { return frameReady ? ui.frame.contentWindow : null; } catch (e) { return null; } }
  // Телефон целиком в высоту центрального столбца (на низком окне — меньше), не больше обычного размера.
  function fitPreview() {
    var st = ui.stage;
    if (!st || !st.clientHeight) return;
    var l = orient === 'l', bw = l ? 518 : 246, bh = l ? 246 : 518;
    // рядом с телефоном — свойства страницы (.side): ширина телефона — то, что остаётся
    var sw = ui.side && ui.side.offsetWidth ? ui.side.offsetWidth + 18 : 0;
    // не больше 1,2 обычного размера: на высоком окне телефон занимает сетку, как на макете
    var k = Math.max(.3, Math.min(1.2, (st.clientHeight - 2) / bh, (st.clientWidth - sw) / bw));
    ui.preview.style.setProperty('--k', k.toFixed(3));
  }
  function showPreview() {
    var w = fwin();
    ui.preview.classList.toggle('l', orient === 'l');
    fitPreview();
    if (!w || !w.Preview || !layout) return;
    w.Preview.show(layout, pageId, lang);
    w.Preview.mark(sel, drag && drag.on && drag.kind === 'move' ? drag.id : '');
    placeHandle();
  }
  // Геометрия сетки видимой страницы — в координатах окна редактора.
  function geom() {
    var w = fwin();
    if (!w || !w.Grid) return null;
    var pg = w.document.querySelector('.pg.on');
    if (!pg) return null;
    var fr = ui.frame.getBoundingClientRect(), s = fr.width / (ui.frame.offsetWidth || 1);
    var pr = pg.getBoundingClientRect(), c = cols(), rh = w.Grid.rowHeight() || 116;
    return { fr: fr, s: s, pr: pr, pg: pg, cw: (pr.width - (c - 1) * GAP) / c, rh: rh };
  }
  function cellAt(cx, cy, g) {
    g = g || geom();
    if (!g) return null;
    var ix = (cx - g.fr.left) / g.s, iy = (cy - g.fr.top) / g.s;
    var inside = ix >= g.pr.left && ix <= g.pr.right && iy >= g.pr.top && iy <= g.pr.bottom;
    return { x: Math.floor((ix - g.pr.left) / (g.cw + GAP)), y: Math.floor((iy - g.pr.top + g.pg.scrollTop) / (g.rh + GAP)), inside: inside };
  }
  // Точка в окне редактора по клетке (для тестов и угла размера).
  function cellPoint(x, y) {
    var g = geom();
    if (!g) return null;
    var ix = g.pr.left + x * (g.cw + GAP) + g.cw / 2, iy = g.pr.top - g.pg.scrollTop + y * (g.rh + GAP) + g.rh / 2;
    return { x: g.fr.left + ix * g.s, y: g.fr.top + iy * g.s };
  }
  function placeHandle() {
    var tl = sel && tileOf(sel), g = tl && geom();
    if (!tl || !g || sizesOf(tl.type).length < 2) { ui.rh.hidden = true; return; }
    var pv = ui.preview.getBoundingClientRect();
    var ix = g.pr.left + (tl.x + tl.w) * (g.cw + GAP) - GAP, iy = g.pr.top - g.pg.scrollTop + (tl.y + tl.h) * (g.rh + GAP) - GAP;
    var x = g.fr.left + ix * g.s - pv.left, y = g.fr.top + iy * g.s - pv.top;
    var inView = iy >= g.pr.top - 1 && iy <= g.pr.bottom + 1;
    ui.rh.hidden = !inView;
    ui.rh.style.left = Math.round(x - 9) + 'px';
    ui.rh.style.top = Math.round(y - 9) + 'px';
  }
  function ghost(c) { var w = fwin(); if (w && w.Preview) w.Preview.ghost(c); }

  // ───── мышь: из списка на сетку, перенос, размер ─────
  var drag = null;
  function startDrag(e, d) {
    if (e.button > 0) return;
    d.x0 = e.clientX; d.y0 = e.clientY; d.on = false; d.pid = e.pointerId;
    drag = d;
    e.preventDefault();
  }
  function nearestSize(type, x, y, wantW, wantH, skip) {
    var best = null, bd = 1e9;
    sizesOf(type).forEach(function (s) {
      var ok = fits(x, y, s[0], s[1], skip), d = Math.abs(s[0] - wantW) + Math.abs(s[1] - wantH) + (ok ? 0 : 100);
      if (d < bd) { bd = d; best = { w: s[0], h: s[1], ok: ok }; }
    });
    return best;
  }
  // Мышь двигает перенос не чаще кадра: ярлык — transform, место — только когда сменилась клетка; размеры сетки
  // во фрейме снимаются один раз за перенос (раньше — getBoundingClientRect фрейма и страницы на каждом движении).
  function dragMove(e) {
    if (!drag || e.pointerId !== drag.pid) return;
    if (!drag.on) {
      if (Math.abs(e.clientX - drag.x0) + Math.abs(e.clientY - drag.y0) < MOVE) return;
      drag.on = true;
      drag.g = null; drag.key = '';
      document.body.classList.add('dragging');
      if (drag.kind === 'new') { ui.floating.textContent = t(drag.item.k); ui.floating.hidden = false; }
      if (drag.kind === 'move') showPreview();
    }
    drag.cx = e.clientX; drag.cy = e.clientY;
    if (!drag.raf) drag.raf = requestAnimationFrame(dragFrame);
  }
  function dragFrame() {
    if (!drag || !drag.on) return;
    drag.raf = 0;
    if (drag.kind === 'new') ui.floating.style.transform = 'translate3d(' + (drag.cx + 12) + 'px,' + (drag.cy + 10) + 'px,0)';
    var c = cellAt(drag.cx, drag.cy, drag.g || (drag.g = geom()));
    drag.target = null;
    if (!c || !c.inside) { setGhost(null); return; }
    var tl = drag.id ? tileOf(drag.id) : null, g;
    if (drag.kind === 'new') {
      var s = sizeAt(drag.item.types[0], c.x, c.y);
      g = { x: c.x, y: c.y, w: s.w, h: s.h, ok: s.ok, text: t('here', t(drag.item.k)) };
    } else if (drag.kind === 'move' && tl) {
      var nx = Math.max(0, Math.min(cols() - tl.w, c.x - drag.dx)), ny = Math.max(0, Math.min(rows() - tl.h, c.y - drag.dy));
      g = { x: nx, y: ny, w: tl.w, h: tl.h, ok: fits(nx, ny, tl.w, tl.h, tl.id) };
    } else if (drag.kind === 'size' && tl) {
      var b = nearestSize(tl.type, tl.x, tl.y, Math.max(1, c.x - tl.x + 1), Math.max(1, c.y - tl.y + 1), tl.id);
      g = { x: tl.x, y: tl.y, w: b.w, h: b.h, ok: b.ok };
    }
    if (!g) { setGhost(null); return; }
    drag.target = g;
    setGhost({ x: g.x, y: g.y, w: g.w, h: g.h, text: g.text || '', bad: !g.ok });
  }
  function setGhost(c) {
    var key = c ? [c.x, c.y, c.w, c.h, c.bad ? 1 : 0, c.text].join('|') : '';
    if (drag && drag.key === key) return;
    if (drag) drag.key = key;
    ghost(c);
  }
  function dragEnd(e, cancel) {
    if (!drag || e.pointerId !== drag.pid) return;
    if (drag.raf) { cancelAnimationFrame(drag.raf); drag.raf = 0; }
    if (drag.on && !cancel && drag.cx !== undefined) dragFrame();      // последнее положение мыши — даже если кадр не успел
    var d = drag;
    drag = null;
    document.body.classList.remove('dragging');
    ui.floating.hidden = true;
    ghost(null);
    var g = d.target;
    if (!d.on) {
      if (d.kind === 'new' && !cancel) addTile(d.item, null);           // щелчок по строке — в первое свободное место
      showPreview();
      return;
    }
    showPreview();
    if (cancel || !g) return;
    if (!g.ok) { msg(t('noPlace'), true); return; }
    if (d.kind === 'new') addTile(d.item, { x: g.x, y: g.y });
    else {
      var tl = tileOf(d.id);
      if (tl && (tl.x !== g.x || tl.y !== g.y || tl.w !== g.w || tl.h !== g.h)) moveTile(d.id, g.x, g.y, g.w, g.h);
    }
  }
  window.addEventListener('pointermove', dragMove);
  window.addEventListener('pointerup', function (e) { dragEnd(e, false); });
  window.addEventListener('pointercancel', function (e) { dragEnd(e, true); });
  window.addEventListener('keydown', function (e) {
    if (e.key === 'Escape' && drag) { var d = drag; dragEnd({ pointerId: d.pid }, true); return; }
    var tag = e.target && e.target.tagName;
    if ((e.key === 'Delete' || e.key === 'Del') && sel && tag !== 'INPUT' && tag !== 'SELECT') { askRemove(); e.preventDefault(); }
  });

  function select(id) {
    if (sel !== id) { sure = false; clearTimeout(sureT); }
    sel = id || '';
    var w = fwin();
    if (w && w.Preview) w.Preview.mark(sel, '');
    placeHandle();
    renderProps();
  }

  // ───── отрисовка ─────
  function applyTexts() {
    document.documentElement.lang = lang;
    document.title = t('title');
    Array.prototype.forEach.call(document.querySelectorAll('[data-t]'), function (e) { e.textContent = t(e.getAttribute('data-t')); });
    Array.prototype.forEach.call(document.querySelectorAll('[data-tp]'), function (e) { e.placeholder = t(e.getAttribute('data-tp')); });
    Array.prototype.forEach.call(document.querySelectorAll('[data-ta]'), function (e) { e.setAttribute(e.tagName === 'IFRAME' ? 'title' : 'aria-label', t(e.getAttribute('data-ta'))); });
  }
  function render() {
    applyTexts();
    var ok = status === 'online' && devices.length > 0;
    ui.cols.hidden = !ok;
    ui.devBox.hidden = !(status === 'online' && devices.length > 0);
    var emp = '', txt = '';
    if (status === 'fatal') { emp = t(fatal); txt = t(ui.fatalText); }
    else if (status === 'offline') { emp = t('offline'); txt = t('offlineText'); }
    else if (status === 'connecting') { emp = t('connecting'); }
    else if (!devices.length) { emp = t('noPhones'); txt = t('noPhonesText'); }
    ui.empty.hidden = ok;
    ui.emptyLbl.textContent = emp;
    ui.emptyTxt.textContent = txt;
    ui.emptyTxt.hidden = !txt;
    ui.retry.hidden = !(status === 'fatal' && ui.fatalRetry);
    ui.verd.textContent = '';
    if (ok) {
      var parts = t('verd', '\u0001', devices.length).split('\u0001');
      ui.verd.appendChild(document.createTextNode(parts[0]));
      ui.verd.appendChild(h('b', '', devName(dev)));
      ui.verd.appendChild(document.createTextNode(parts[1] || ''));
    }
    renderDevices();
    if (!ok) { tell(); return; }
    renderLib();
    renderPages();
    renderSide();
    renderProps();
    showPreview();
    tell();
  }
  function renderDevices() {
    var s = ui.dev, want = devices.map(function (d) { return d.id + '\u0001' + (d.name || d.id); }).join('\u0002');
    if (s._k !== want) {
      s._k = want;
      s.textContent = '';
      devices.forEach(function (d) { var o = h('option', '', d.name || d.id); o.value = d.id; s.appendChild(o); });
    }
    s.value = dev;
  }
  function renderLib() {
    var q = norm(ui.find.value), key2 = q + '|' + lang;
    if (ui.lib._k === key2) return;
    ui.lib._k = key2;
    ui.lib.textContent = '';
    var any = false;
    LIB.forEach(function (g) {
      var items = g.items.filter(function (it) {
        if (!q) return true;
        return norm(t(it.k)).indexOf(q) >= 0 || it.types.some(function (ty) { return norm(t(ty)).indexOf(q) >= 0; });
      });
      if (!items.length) return;
      any = true;
      ui.lib.appendChild(h('div', 'lbl', t(g.g)));
      items.forEach(function (it) {
        var r = h('div', 'trow2');
        r.setAttribute('data-k', it.k);
        r.setAttribute('role', 'button');
        r.appendChild(icon(ICON[it.k] || 'i-btn'));
        r.appendChild(h('span', '', t(it.k)));
        var seen = {}, sz = [];
        it.types.forEach(function (ty) { sizesOf(ty).forEach(function (s) { var k = s[0] + '×' + s[1]; if (!seen[k]) { seen[k] = 1; sz.push(k); } }); });
        r.appendChild(h('span', 'sz', sz.join(' ')));
        r.title = t(it.k) + ' · ' + sz.join(' ');
        r.addEventListener('pointerdown', function (e) { startDrag(e, { kind: 'new', item: it }); });
        ui.lib.appendChild(r);
      });
    });
    if (!any) ui.lib.appendChild(h('p', 'none', t('nothing')));
  }
  function renderPages() {
    ui.ptabs.textContent = '';
    if (!layout) return;
    layout.pages.forEach(function (p, k) {
      var b = btn(p.id === pageId ? 'on' : '', p.title || String(k + 1));
      b.setAttribute('data-page', p.id);
      b.addEventListener('click', function () { if (pageId !== p.id) { pageId = p.id; pageSure = false; select(''); render(); } });
      ui.ptabs.appendChild(b);
    });
    var add = btn('add');
    add.setAttribute('aria-label', t('addPage'));
    add.title = t('addPage');
    add.appendChild(icon('i-plus'));
    add.appendChild(h('span', '', t('addPageShort')));
    add.addEventListener('click', addPage);
    ui.ptabs.appendChild(add);
  }
  function addPage() {
    if (!layout) return;
    var ids = layout.pages.map(function (p) { return p.id; });
    var title = (t('newPage') + ' ' + (layout.pages.length + 1)).slice(0, 24);
    op(function () { return { op: 'page.add', pageData: { id: '', title: title, game: '', portrait: [], landscape: [], landscapeAuto: true } }; });
    var t0 = Date.now();
    (function pick() {
      if (!layout || Date.now() - t0 > 3000) return;
      var nw = layout.pages.filter(function (p) { return ids.indexOf(p.id) < 0; })[0];
      if (nw) { pageId = nw.id; pageSure = false; select(''); render(); return; }
      setTimeout(pick, 30);
    })();
  }
  // «Убрать страницу»: первое нажатие — «Точно убрать?» на 3 с, второе — page.remove. Отказ программы (последняя страница,
  // страницу открывает кнопка-папка) — текстом в шапке, как есть. После удаления открыта соседняя (setLayout).
  function askRemovePage() {
    if (!layout || !curPage()) return;
    if (!pageSure) {
      pageSure = true;
      clearTimeout(pageSureT);
      pageSureT = setTimeout(function () { pageSure = false; renderSide(); }, SURE_MS);
      renderSide();
      return;
    }
    pageSure = false; clearTimeout(pageSureT);
    var id = pageId;
    op(function () { return pageOf(id) ? { op: 'page.remove', page: id } : null; });
    renderSide();
  }
  function pageUpdate(change) {
    var id = pageId;
    op(function () {
      var p = pageOf(id);
      if (!p) return null;
      var d = { id: p.id, title: p.title, game: p.game || '', landscapeAuto: !!p.landscapeAuto };
      change(d);
      return { op: 'page.update', page: id, pageData: d };
    });
  }
  function renderSide() {
    var p = curPage();
    if (!p) return;
    if (document.activeElement !== ui.pgTitle) ui.pgTitle.value = p.title || '';
    if (document.activeElement !== ui.pgGame) ui.pgGame.value = p.game || '';
    ui.pgLand.textContent = p.landscapeAuto ? t(hostWv ? 'landAutoHost' : 'landAuto') : t('landOwn');
    ui.pgAuto.hidden = !!p.landscapeAuto;
    var used = 0;
    tilesOf(p).forEach(function (x) { used += x.w * x.h; });
    ui.pgGrid.textContent = t('gridText', cols() + ' × ' + rows(), used, cols() * rows());
    ui.pgDelT.textContent = pageSure ? t('sure') : t('delPage');
    ui.pgDel.title = t('delPage');
    ui.pgDel.classList.toggle('sure', pageSure);
  }

  // ───── свойства выбранной плитки ─────
  // Кнопка-клавиши: действие keys или новая из списка (ещё без сочетания: пустое действие и значок «клавиши»).
  function isKeysBtn(tl) { var d = tl.do || {}; return tl.type === 'button' && (d.kind === 'keys' || (d.kind === 'none' && !!tl.opt && tl.opt.icon === 'keys')); }
  function titleOf(tl) {
    if (tl.type === 'vol') return (tl.opt && tl.opt.target && tl.opt.target !== 'system') ? t('volApp') : t('volSys');
    if (tl.type === 'button') {
      var d = tl.do || {};
      if (d.kind === 'macro' || (tl.opt && tl.opt.icon === 'chain')) return t('chain');
      if (d.kind === 'pc' && d.name === 'timer') return t('timer');
      if (d.kind === 'pc' && d.name === 'off') return t('pcOff');
      if (isKeysBtn(tl)) return t('keys');
    }
    if (tl.type === 'folder') return t('folder');
    return t(tl.type);
  }
  function iconOf(tl) {
    if (tl.type === 'button') {
      var d = tl.do || {};
      if (d.kind === 'macro' || (tl.opt && tl.opt.icon === 'chain')) return 'i-chain';
      if (d.kind === 'pc' && d.name === 'timer') return 'i-timer';
      if (d.kind === 'pc' && d.name === 'off') return 'i-power';
      if (d.kind !== 'app' && tl.opt && BTN_SYM[tl.opt.icon]) return BTN_SYM[tl.opt.icon];
      if (d.kind === 'keys') return 'i-kbd';
      return 'i-btn';
    }
    return ICON[tl.type] || 'i-btn';
  }
  function defLabel(tl) {
    var o = tl.opt || {};
    if ((tl.type === 'vol' || tl.type === 'output') && o.target) return o.target === 'system' ? t('system') : o.target;
    return t(tl.type);
  }
  function isHold(d) { return !!d && ((d.kind === 'pc' && (d.name === 'sleep' || d.name === 'off')) || (d.kind === 'obs' && d.name === 'stream')); }
  function tapText(tl) {
    var d = tl.do || {};
    switch (tl.type) {
      case 'button':
        if (isChainBtn(tl)) { var n = stepsOf(d).length; return n ? t('tapChain', stepsN(n)) : t('tapChainEmpty'); }
        if (isHold(d)) return t('tapHold');
        if (d.kind === 'app') return t('tapApp');
        if (d.kind === 'keys' && d.keys && d.keys.length) return t('tapKeys', keysText(d.keys));
        if (d.kind === 'none' && !(tl.opt && tl.opt.icon === 'chain')) return isKeysBtn(tl) ? t('keysHint') : t('tapEmpty');
        return d.kind === 'none' ? t('tapNone') : t('tapAct');
      case 'folder': var p = pageOf(d.page); return t('tapFolder', p ? p.title : '');
      case 'vol': return tl.w === 1 && tl.h === 1 ? t('tapMute') : t('tapSlider');
      case 'mic': return t('tapMic');
      case 'output': return tl.w >= 2 ? t('tapOuts') : t('tapOut');
      case 'now': return t('tapMedia');
      case 'obs.live': case 'obs.rec': case 'obs.scenes': case 'obs.audio': return tl.type === 'obs.live' ? t('tapHold') : t('tapAct');
      default: return t('tapNone');
    }
  }
  function prop(label) { var p = h('div', 'prop'); p.appendChild(h('span', 'lbl', label)); return p; }
  function renderProps() {
    var box = ui.props;
    if (box.contains(document.activeElement) && document.activeElement.tagName === 'INPUT') return;      // не сбивать ввод
    box.textContent = '';
    var top = h('div', 'hd');
    top.appendChild(h('span', 'h1', t('selTile')));
    box.appendChild(top);
    var live = h('p', 'note live', t('live'));
    var tl = sel && tileOf(sel);
    if (!tl) { box.appendChild(h('p', 'note', t('noSel'))); box.appendChild(live); return; }
    var hd = h('div', 'selhd'), tx = h('div'), ic = h('span', 'ico'), gn = h('div', 'note');
    ic.appendChild(icon(iconOf(tl)));
    hd.appendChild(ic);
    tx.appendChild(h('div', 't1', titleOf(tl)));
    gn.appendChild(h('i', 'g-' + (GROUP[tl.type] || 'etc')));
    gn.appendChild(h('span', '', t('g' + (GROUP[tl.type] || 'etc'))));
    tx.appendChild(gn);
    hd.appendChild(tx);
    box.appendChild(hd);

    // Вид (семейство из нескольких видов)
    var fam = FAMILY[tl.type];
    if (fam) {
      var pk = prop(t('kind')), sk = h('div', 'seg2');
      fam.forEach(function (ty) {
        var b = btn(ty === tl.type ? 'on' : '', t(ty));
        var s = sizeFor(ty, tl);
        b.disabled = ty !== tl.type && !s;
        b.addEventListener('click', function () {
          if (ty === tl.type || !s) return;
          updateTile(tl.id, function (o) { o.type = ty; o.w = s.w; o.h = s.h; delete o.do; });
        });
        sk.appendChild(b);
      });
      pk.appendChild(sk);
      box.appendChild(pk);
    }

    // Программа: кнопка (программа или пустая) и громкость (система или программа по имени)
    var d = tl.do || {};
    var isProgBtn = tl.type === 'button' && !isKeysBtn(tl) && (d.kind === 'app' || (d.kind === 'none' && !(tl.opt && tl.opt.icon === 'chain')));
    if (isProgBtn || tl.type === 'vol') box.appendChild(programProp(tl));
    // Клавиши — у кнопки-клавиш; значок — у настроенной кнопки без программы (у кнопки-программы — значок самой программы).
    // У пустой кнопки значка нет: на телефоне она — «Добавить», а у новых «Клавиш» и «Цепочки» значок и есть их вид
    // (смена значка превратила бы их в обычную пустую кнопку, и поле «Клавиши» пропало бы). У цепочки вместо значка — «Шаги»:
    // её значок всегда «цепочка» (по нему редактор узнаёт цепочку, когда шагов не осталось).
    if (isKeysBtn(tl)) box.appendChild(keysProp(tl));
    if (isChainBtn(tl)) box.appendChild(stepsProp(tl));
    else if (tl.type === 'button' && d.kind !== 'app' && (d.kind !== 'none' || (tl.opt && tl.opt.live))) box.appendChild(iconProp(tl));

    // Размер
    var ps = prop(t('size')), sg = h('div', 'seg2');
    sizesOf(tl.type).forEach(function (s) {
      var cur = s[0] === tl.w && s[1] === tl.h, b = btn(cur ? 'on' : '', s[0] + '×' + s[1]);
      b.setAttribute('data-size', s[0] + 'x' + s[1]);
      b.disabled = !cur && !sizeFits(tl, s[0], s[1]);
      b.addEventListener('click', function () { if (!cur) moveTile(tl.id, tl.x, tl.y, s[0], s[1]); });
      sg.appendChild(b);
    });
    ps.appendChild(sg);
    box.appendChild(ps);

    // Подпись
    var pl = prop(t('label')), inp = h('input', 'fld');
    inp.id = 'tile-label';
    inp.maxLength = 40; inp.autocomplete = 'off'; inp.spellcheck = false;
    inp.value = (tl.opt && tl.opt.label) || '';
    inp.placeholder = defLabel(tl);
    function saveLabel() {
      var v = inp.value.trim(), now = (tl.opt && tl.opt.label) || '';
      if (v === now) return;
      updateTile(tl.id, function (o) { if (v) o.opt.label = v; else delete o.opt.label; });
    }
    inp.addEventListener('keydown', function (e) { if (e.key === 'Enter') { inp.blur(); } else if (e.key === 'Escape') { inp.value = (tl.opt && tl.opt.label) || ''; inp.blur(); } });
    inp.addEventListener('blur', function () { saveLabel(); setTimeout(renderProps, 0); });
    pl.querySelector('.lbl').setAttribute('id', 'tile-label-l');
    inp.setAttribute('aria-labelledby', 'tile-label-l');
    pl.appendChild(inp);
    box.appendChild(pl);

    // Касание и долгое нажатие — как ведёт себя плитка на телефоне
    var pt = prop(t('tap'));
    pt.appendChild(h('div', 'fld ro', tapText(tl)));
    box.appendChild(pt);
    var pg = prop(t('long'));
    pg.appendChild(h('div', 'fld ro', isHold(d) || tl.type === 'obs.live' ? t('longHold') : t('longEdit')));
    box.appendChild(pg);

    // Проверка — у кнопки-программы и у цепочки с программами (missing программа ставит и за пропавшую программу в шаге)
    var chainApps = isChainBtn(tl) && stepsOf(d).some(function (s) { return s.kind === 'app'; });
    if ((tl.type === 'button' && d.kind === 'app') || chainApps) {
      var rr = h('div', 'rrow'), rx = h('div', 'tx');
      rx.appendChild(h('div', 't1', t('check')));
      rx.appendChild(h('div', 't2' + (tl.missing ? ' bad' : ''), chainApps ? (tl.missing ? t('chainMissing') : t('chainFound')) : tl.missing ? t('missing') : t('found')));
      rr.appendChild(rx);
      box.appendChild(rr);
    }

    var del = btn('pbtn bad del' + (sure ? ' sure' : ''));
    del.id = 'tile-remove';
    del.appendChild(icon('i-trash'));
    del.appendChild(h('span', '', sure ? t('sure') : t('remove')));
    del.addEventListener('click', askRemove);
    var wrap = h('div', 'del');
    wrap.appendChild(del);
    box.appendChild(wrap);
    box.appendChild(live);
  }
  // Клавиши: поле ловит нажатие на клавиатуре ПК (Ctrl, Alt, Shift — с ним вместе); Win перехватывает Windows, поэтому
  // он — отдельной галочкой. Сочетание уходит сразу: действие keys {keys}. Проверку (до 4 клавиш, есть обычная) делает и программа.
  function keysProp(tl) {
    var p = prop(t('keys')), d = tl.do || {};
    var f = keysField(d.kind === 'keys' && d.keys ? d.keys.slice() : [], 'tile-keys', function (keys) {
      updateTile(tl.id, function (o) { o.do = { kind: 'keys', keys: keys }; if (!o.opt.icon) o.opt.icon = 'keys'; });
    });
    p.appendChild(f.inp);
    p.appendChild(f.win);
    return p;
  }
  // Поле сочетания (у «Клавиш» и у шага цепочки): id — поля, id + '-win' — галочки Win; done(keys) получает сочетание,
  // уже проверенное так же, как в программе (есть обычная клавиша, всего не больше 4).
  function keysField(cur, id, done) {
    var inp = h('input', 'fld keys');
    inp.id = id;
    inp.readOnly = true; inp.autocomplete = 'off'; inp.spellcheck = false;
    inp.value = keysText(cur);
    inp.placeholder = t('keysHint');
    inp.setAttribute('aria-label', t('keys'));
    var win = h('label', 'chk'), cb = h('input');
    cb.type = 'checkbox'; cb.id = id + '-win';
    cb.checked = cur.indexOf('win') >= 0;
    win.appendChild(cb); win.appendChild(h('span', '', t('keysWin')));
    function save(keys) {
      var main = keys.filter(function (k) { return MODS.indexOf(k) < 0; });
      if (!main.length) { msg(t('keysNeed'), true); return; }
      if (keys.length > 4) { msg(t('keysMax'), true); return; }
      done(keys);
    }
    inp.addEventListener('keydown', function (e) {
      if (e.key === 'Tab' && !e.ctrlKey && !e.altKey && !e.shiftKey) return;           // Tab — уйти с поля, как везде
      e.preventDefault();
      var combo = comboOf(e, cb.checked);
      if (!combo && !isModKey(e)) {                                                   // клавиша, которую назначить нельзя (/, -, Backspace…)
        msg(t('keysUnsupported'), true);
        inp.value = keysText(cur);
        return;
      }
      if (!combo) {                                                                   // пока зажаты только Ctrl, Alt, Shift
        var l = [];
        if (e.ctrlKey) l.push('ctrl'); if (e.altKey) l.push('alt'); if (e.shiftKey) l.push('shift'); if (cb.checked) l.push('win');
        inp.value = l.length ? keysText(l) + ' + …' : keysText(cur);
        return;
      }
      inp.value = keysText(combo);
      cur = combo;
      save(combo);
      inp.blur();
    });
    inp.addEventListener('keyup', function () { if (document.activeElement === inp) inp.value = keysText(cur); });
    inp.addEventListener('blur', function () { setTimeout(renderProps, 0); });
    cb.addEventListener('change', function () {
      cb.blur();                                                                      // иначе свойства не обновятся (поле в фокусе)
      if (!cur.length) return;                                                        // сочетания ещё нет — Win добавится к нему
      var rest = cur.filter(function (k) { return MODS.indexOf(k) < 0; });
      var l = MODS.filter(function (k) { return k === 'win' ? cb.checked : cur.indexOf(k) >= 0; }).concat(rest);
      cur = l;
      save(l);
    });
    return { inp: inp, win: win };
  }

  // ───── цепочка: шаги по очереди ─────
  // Кнопка-цепочка: do = {kind:'macro', steps:[…]}; без шагов — {kind:'none'} со значком «цепочка» (как новая из списка).
  // Ограничения — как у программы (Remote.CheckDo с top:false): от 1 до 8 шагов; в шаге нельзя pc (выключение, сон, замок,
  // таймер), folder и вложенную цепочку; остальное — те же проверки, что у кнопки (клавиши, программа из списка, сайт http/https
  // до 300 знаков, звук, OBS, функции Пульса). Программа выполняет шаги с паузой 600 мс (RemoteActions.Run).
  var MAX_STEPS = 8;
  var STEP_KINDS = [['keys', 'keys'], ['app', 'program'], ['url', 'skSite'], ['sound', 'skSound'], ['obs', 'obs'], ['pulse', 'skPulse']];
  // Имена действий без дополнительных полей (Remote.SoundNames без appvol, ObsNames без scene, PulseNames).
  var STEP_NAMES = {
    sound: ['mic', 'mute', 'volup', 'voldown', 'output', 'play', 'next', 'prev'],
    obs: ['stream', 'record', 'clip'],
    pulse: ['overlay', 'beforegame', 'freemem', 'powermax', 'record'],
  };
  var STEP_PFX = { sound: 'snd_', obs: 'obs_', pulse: 'pl_' };
  var STEP_ICON = { keys: 'i-kbd', url: 'i-globe', sound: 'i-spk', obs: 'i-live', pulse: 'i-mark', app: 'i-monitor' };
  // Открытый выбор «Добавить шаг»: у какой плитки, какой вид и недописанный адрес — переживает перерисовку свойств.
  var chainAdd = { id: '', kind: '', url: '' };
  var namesAsked = false;
  function isChainBtn(tl) { var d = tl.do || {}; return tl.type === 'button' && (d.kind === 'macro' || (!!tl.opt && tl.opt.icon === 'chain')); }
  function stepsOf(d) { return d && d.kind === 'macro' && Array.isArray(d.steps) ? clone(d.steps) : []; }
  // «3 шага», «5 шагов», «1 step».
  function stepsN(n) {
    if (lang === 'en') return n + ' ' + (n === 1 ? t('step1') : t('step5'));
    var a = n % 10, b = n % 100;
    return n + ' ' + (a === 1 && b !== 11 ? t('step1') : a >= 2 && a <= 4 && (b < 12 || b > 14) ? t('step2') : t('step5'));
  }
  function has(k) { return S.ru[k] !== undefined; }
  function cap(s) { s = String(s || ''); return s.charAt(0).toUpperCase() + s.slice(1); }
  function urlShort(u) {
    try {
      var x = new URL(u), s = x.host.replace(/^www\./, '') + (x.pathname === '/' ? '' : x.pathname);
      return s.length > 40 ? s.slice(0, 39) + '…' : s;
    } catch (e) { return String(u || ''); }
  }
  // Адрес шага: без схемы — https://; null — не подходит (та же проверка, что Remote.CheckDo: абсолютный http/https, до 300).
  function stepUrl(v) {
    v = String(v || '').trim();
    if (!v) return null;
    if (!/^[a-z][a-z0-9+.-]*:/i.test(v)) v = 'https://' + v;
    if (v.length > 300) return null;
    try { var x = new URL(v); return (x.protocol === 'http:' || x.protocol === 'https:') && x.hostname ? v : null; } catch (e) { return null; }
  }
  function stepText(s) {
    s = s || {};
    var nm = function (pfx) { return has(pfx + s.name) ? t(pfx + s.name) : String(s.name || ''); };
    switch (s.kind) {
      case 'keys': return t('stKeys', keysText(s.keys));
      case 'app': return t('stApp', names[s.app] || s.app || '');
      case 'url': return t('stUrl', urlShort(s.url));
      case 'sound': return t('stSound', s.name === 'appvol' ? t('snd_appvol', s.app || '', s.level || 0) : nm('snd_'));
      case 'obs': return t('stObs', s.name === 'scene' ? t('obs_scene', s.scene || '') : nm('obs_'));
      case 'pulse': return t('stPulse', nm('pl_'));
      case 'none': return t('stNone');
      default: return String(s.kind || '?');
    }
  }
  // Шаги уходят одной правкой tile.update; список берётся из плитки в момент отправки (правки идут по очереди).
  function setSteps(o, steps) {
    if (steps.length) { o.do = { kind: 'macro', steps: steps }; if (!o.opt.icon) o.opt.icon = 'chain'; }
    else { o.do = { kind: 'none' }; o.opt.icon = 'chain'; }
  }
  function editSteps(id, fn) { updateTile(id, function (o) { var l = stepsOf(o.do); fn(l); setSteps(o, l); }); }
  function addStep(id, step) {
    var tl = tileOf(id);
    if (tl && stepsOf(tl.do).length >= MAX_STEPS) { msg(t('stepsMax', MAX_STEPS), true); return; }
    chainAdd = { id: id, kind: '', url: '' };
    editSteps(id, function (l) { if (l.length < MAX_STEPS) l.push(step); });
    renderProps();
  }
  // snap — шаг, каким он был при отрисовке: второй щелчок по уже сдвинутому списку (двойной щелчок по корзине) ничего не делает.
  function sameStep(l, i, snap) { return i >= 0 && i < l.length && (snap === undefined || JSON.stringify(l[i]) === snap); }
  function moveStep(id, i, dir, snap) {
    editSteps(id, function (l) { var j = i + dir; if (sameStep(l, i, snap) && j >= 0 && j < l.length) { var x = l[i]; l[i] = l[j]; l[j] = x; } });
  }
  function dropStep(id, i, snap) { editSteps(id, function (l) { if (sameStep(l, i, snap)) l.splice(i, 1); }); }
  function pickStep(id) { return function (item) { addStep(id, { kind: 'app', app: item.id }); }; }
  // Имена программ в шагах: первая страница списка программ (остальные узнаются, когда их выбирают здесь же).
  function askNames() {
    if (namesAsked) return;
    namesAsked = true;
    cmd('apps', { q: '', group: '', skip: 0 }).then(function (v) {
      ((v && v.items) || []).forEach(function (it) { names[it.id] = it.name; });
      renderProps();
    }, function () { namesAsked = false; });
  }
  function stepsProp(tl) {
    var p = prop(t('steps')), id = tl.id, steps = stepsOf(tl.do);
    p.id = 'tile-steps';
    if (steps.some(function (s) { return s.kind === 'app' && !names[s.app]; })) askNames();
    if (!steps.length) p.appendChild(h('p', 'note', t('stepsNone')));
    else {
      var list = h('ol', 'steps');
      steps.forEach(function (s, i) {
        var li = h('li', 'step'), txt = stepText(s), snap = JSON.stringify(s);
        li.setAttribute('data-step', String(i));
        li.title = txt;
        li.appendChild(h('span', 'n', String(i + 1)));
        li.appendChild(s.kind === 'app' && s.app ? appImg(s.app) : icon(s.kind === 'sound' && s.name === 'mic' ? 'i-mic' : STEP_ICON[s.kind] || 'i-btn'));
        li.appendChild(h('span', 'tx', txt));
        [['up', 'i-chev', 'stepUp', -1], ['down', 'i-chev', 'stepDown', 1], ['x', 'i-trash', 'stepDel', 0]].forEach(function (a) {
          var b = btn(a[0]);
          b.setAttribute('aria-label', t(a[2]));
          b.title = t(a[2]);
          b.appendChild(icon(a[1]));
          b.disabled = (a[3] < 0 && i === 0) || (a[3] > 0 && i === steps.length - 1);
          b.addEventListener('click', function () {
            var row = li.querySelectorAll('button');
            for (var k = 0; k < row.length; k++) row[k].disabled = true;      // до перерисовки строка больше не нажимается
            if (a[3]) moveStep(id, i, a[3], snap); else dropStep(id, i, snap);
          });
          li.appendChild(b);
        });
        list.appendChild(li);
      });
      p.appendChild(list);
    }
    p.appendChild(h('p', 'note', t('stepsNote')));
    if (steps.length >= MAX_STEPS) { p.appendChild(h('p', 'note ink', t('stepsMax', MAX_STEPS))); return p; }

    // Добавить шаг: вид, потом его поле
    var kind = chainAdd.id === id ? chainAdd.kind : '', add = h('div', 'sadd');
    add.appendChild(h('span', 'lbl', t('stepAdd')));
    var kinds = h('div', 'skinds');
    kinds.setAttribute('role', 'group');
    kinds.setAttribute('aria-label', t('stepAdd'));
    STEP_KINDS.forEach(function (k) {
      var b = btn(k[0] === kind ? 'on' : '', t(k[1]));
      b.id = 'step-kind-' + k[0];
      b.setAttribute('aria-pressed', k[0] === kind ? 'true' : 'false');
      b.addEventListener('click', function () {
        closePick();
        chainAdd = { id: id, kind: k[0] === kind ? '' : k[0], url: '' };
        renderProps();
        // сразу к делу: сочетание ловится без лишнего щелчка, список программ открыт
        if (chainAdd.kind === 'keys') { var ki = $('step-keys'); if (ki) ki.focus(); }
        else if (chainAdd.kind === 'app') { var pb = $('step-app'), cur = tileOf(id); if (pb && cur) openPick(pb.parentNode, cur, pickStep(id)); }
      });
      kinds.appendChild(b);
    });
    add.appendChild(kinds);

    if (kind === 'keys') {
      var kf = keysField([], 'step-keys', function (keys) { addStep(id, { kind: 'keys', keys: keys }); });
      add.appendChild(kf.inp);
      add.appendChild(kf.win);
    } else if (kind === 'app') {
      var pw = h('div', 'pickw'), pf = btn('fld pick');
      pf.id = 'step-app';
      pf.appendChild(icon('i-monitor'));
      pf.appendChild(h('span', 'nm', t('pickProgram')));
      pf.appendChild(icon('i-chev', 'chev'));
      pf.addEventListener('click', function () { if (pickOpen) closePick(); else openPick(pw, tl, pickStep(id)); });
      pw.appendChild(pf);
      add.appendChild(pw);
    } else if (kind === 'url') {
      var row = h('div', 'row'), ui2 = h('input', 'fld'), ub = btn('pbtn', t('urlAdd'));
      ui2.id = 'step-url'; ui2.type = 'text'; ui2.inputMode = 'url';
      ui2.maxLength = 300; ui2.autocomplete = 'off'; ui2.spellcheck = false;
      ui2.placeholder = t('urlHint');
      ui2.value = chainAdd.url || '';
      ui2.setAttribute('aria-label', t('skSite'));
      ub.id = 'step-url-add';
      var addUrl = function () {
        var u = stepUrl(ui2.value);
        if (!u) { msg(t('urlBad'), true); ui2.focus(); return; }
        ui2.blur();
        addStep(id, { kind: 'url', url: u });
      };
      ui2.addEventListener('input', function () { chainAdd.url = ui2.value; });
      ui2.addEventListener('keydown', function (e) {
        if (e.key === 'Enter') addUrl();
        else if (e.key === 'Escape') { chainAdd = { id: id, kind: '', url: '' }; ui2.blur(); }
      });
      // уход с поля — свойства догоняют раскладку; на «Добавить» — нет: иначе кнопка пропадёт до щелчка
      ui2.addEventListener('blur', function (e) { if (e.relatedTarget !== ub) setTimeout(renderProps, 0); });
      ub.addEventListener('click', addUrl);
      row.appendChild(ui2);
      row.appendChild(ub);
      add.appendChild(row);
    } else if (STEP_NAMES[kind]) {
      var ob = h('div', 'optbox');
      STEP_NAMES[kind].forEach(function (nm) {
        var o = btn('opt');
        o.setAttribute('data-step-name', nm);
        o.appendChild(icon(kind === 'sound' && nm === 'mic' ? 'i-mic' : STEP_ICON[kind]));
        o.appendChild(h('span', '', cap(t(STEP_PFX[kind] + nm))));
        o.addEventListener('click', function () { addStep(id, { kind: kind, name: nm }); });
        ob.appendChild(o);
      });
      add.appendChild(ob);
    }
    p.appendChild(add);
    return p;
  }
  // Значок кнопки: opt.icon из списка BTN_ICONS (его же понимает плитка телефона).
  function iconProp(tl) {
    var p = prop(t('icon')), g = h('div', 'icons'), now = (tl.opt && tl.opt.icon) || '';
    g.id = 'tile-icons';
    g.setAttribute('role', 'group');
    g.setAttribute('aria-label', t('icon'));
    BTN_ICONS.forEach(function (x) {
      var b = btn(x[0] === now ? 'on' : '');
      b.setAttribute('data-icon', x[0]);
      b.setAttribute('aria-pressed', x[0] === now ? 'true' : 'false');
      b.setAttribute('aria-label', t('ic_' + x[0]));
      b.title = t('ic_' + x[0]);
      b.appendChild(icon(x[1]));
      b.addEventListener('click', function () { if (x[0] !== now) updateTile(tl.id, function (o) { o.opt.icon = x[0]; }); });
      g.appendChild(b);
    });
    p.appendChild(g);
    return p;
  }
  function sizeFor(type, tl) {
    var ss = sizesOf(type);
    for (var i = 0; i < ss.length; i++) if (ss[i][0] === tl.w && ss[i][1] === tl.h) return { w: tl.w, h: tl.h };
    for (i = 0; i < ss.length; i++) if (fits(tl.x, tl.y, ss[i][0], ss[i][1], tl.id)) return { w: ss[i][0], h: ss[i][1] };
    return null;
  }
  function askRemove() {
    if (!sel) return;
    if (!sure) {
      sure = true;
      renderProps();
      clearTimeout(sureT);
      sureT = setTimeout(function () { sure = false; renderProps(); }, SURE_MS);
      return;
    }
    sure = false; clearTimeout(sureT);
    removeTile(sel);
  }

  // Программа: поле с выпадающим списком apps {q, group, skip} и поиском.
  var pickOpen = false;
  function programProp(tl) {
    var p = prop(t('program')), d = tl.do || {}, isVol = tl.type === 'vol';
    var f = btn('fld pick' + (tl.missing ? ' miss' : ''));
    f.id = 'tile-program';
    var nameText;
    if (isVol) {
      var tg = (tl.opt && tl.opt.target) || 'system';
      if (tg === 'system') { f.appendChild(icon('i-spk')); nameText = t('system'); }
      else { f.appendChild(icon('i-monitor')); nameText = tg; }
    } else if (d.kind === 'app' && d.app) {
      f.appendChild(appImg(d.app));
      nameText = names[d.app] || (tl.opt && tl.opt.label) || d.app;
    } else nameText = t('noProgram');
    f.appendChild(h('span', 'nm', nameText));
    f.appendChild(icon('i-chev', 'chev'));
    f.addEventListener('click', function () { if (pickOpen) closePick(); else openPick(p, tl); });
    p.appendChild(f);
    return p;
  }
  var pickEl = null, pickQ = '', pickT = 0, pickSeq = 0;
  // «Добавить свою программу…»: окно программы выбирает файл и отвечает {t:'appAdded', id, name} — программа ставится
  // на ту плитку, для которой её добавляли (если телефон и страница те же и плитка ещё есть).
  var addFor = null;
  (function () {
    var wv = window.chrome && window.chrome.webview;
    if (!wv || typeof wv.addEventListener !== 'function') return;
    wv.addEventListener('message', function (e) {
      var m = e && e.data, f = addFor;
      if (!m || m.t !== 'appAdded' || typeof m.id !== 'string' || !f) return;
      addFor = null;
      if (f.dev !== dev || f.page !== pageId) return;
      var nm = typeof m.name === 'string' && m.name ? m.name : (names[m.id] || m.id);
      names[m.id] = nm;
      if (f.step) { addStep(f.id, { kind: 'app', app: m.id }); return; }        // программа для шага цепочки
      updateTile(f.id, function (o) {
        var was = o.do && o.do.kind === 'app' ? names[o.do.app] : '';
        o.do = { kind: 'app', app: m.id };
        if (!o.opt.label || o.opt.label === t('button') || (was && o.opt.label === was)) o.opt.label = nm.slice(0, 40);
      });
    });
  })();
  function closePick() { pickOpen = false; if (pickEl && pickEl.parentNode) pickEl.parentNode.removeChild(pickEl); pickEl = null; }
  // onPick — выбор для шага цепочки: программа уходит в него, а не в саму плитку.
  function openPick(holder, tl, onPick) {
    closePick();
    pickOpen = true;
    var dd = h('div', 'drop'), fl = h('label', 'fld'), q = h('input'), opts = h('div', 'opts'), add = btn('opt add'), hint = h('p', 'note', t('inApp'));
    dd.id = 'pick';
    fl.appendChild(icon('i-search'));
    q.placeholder = t('searchApps'); q.autocomplete = 'off'; q.spellcheck = false; q.id = 'pick-q';
    fl.appendChild(q);
    dd.appendChild(fl);
    dd.appendChild(opts);
    add.id = 'pick-add';
    add.appendChild(icon('i-plus'));
    add.appendChild(h('span', '', t('addApp')));
    hint.hidden = true;
    hint.id = 'pick-hint';
    add.addEventListener('click', function () {
      var wv = window.chrome && window.chrome.webview;
      if (wv && typeof wv.postMessage === 'function') { addFor = isVol ? null : { id: id, dev: dev, page: pageId, step: !!onPick }; wv.postMessage({ t: 'addApp' }); closePick(); }
      else hint.hidden = false;
    });
    dd.appendChild(add);
    dd.appendChild(hint);
    holder.appendChild(dd);
    pickEl = dd;
    var id = tl.id, isVol = !onPick && tl.type === 'vol';
    function choose2(item) {
      closePick();
      if (onPick) { if (item) { names[item.id] = item.name; onPick(item); } return; }
      if (isVol) {
        updateTile(id, function (o) { o.opt.target = item ? item.name : 'system'; });
        return;
      }
      names[item.id] = item.name;
      updateTile(id, function (o) {
        var was = o.do && o.do.kind === 'app' ? names[o.do.app] : '';
        o.do = { kind: 'app', app: item.id };
        if (!o.opt.label || o.opt.label === t('button') || (was && o.opt.label === was)) o.opt.label = item.name.slice(0, 40);
      });
    }
    function load() {
      var my = ++pickSeq;
      opts.textContent = '';
      opts.appendChild(h('p', 'note', t('loading')));
      cmd('apps', { q: pickQ, group: '', skip: 0 }).then(function (v) {
        if (my !== pickSeq || !pickEl) return;
        opts.textContent = '';
        var items = (v && v.items) || [];
        if (isVol && !pickQ) {
          var so = btn('opt' + ((tl.opt && tl.opt.target || 'system') === 'system' ? ' cur' : ''));
          so.appendChild(icon('i-spk'));
          so.appendChild(h('span', '', t('system')));
          so.addEventListener('click', function () { choose2(null); });
          opts.appendChild(so);
        }
        items.forEach(function (it) {
          names[it.id] = it.name;
          var cur = onPick ? false : isVol ? (tl.opt && tl.opt.target) === it.name : (tl.do && tl.do.app === it.id);
          var o = btn('opt' + (cur ? ' cur' : ''));
          o.setAttribute('data-app', it.id);
          o.appendChild(it.icon ? appImg(it.id) : icon('i-monitor'));
          o.appendChild(h('span', '', it.name));
          o.addEventListener('click', function () { choose2(it); });
          opts.appendChild(o);
        });
        if (!items.length) {
          opts.appendChild(h('p', 'note', pickQ ? t('nothing') : t('appsWait')));
          if (!pickQ) pickT = setTimeout(load, 2000);
        }
      }, function (e) { if (my === pickSeq && pickEl) { opts.textContent = ''; opts.appendChild(h('p', 'note', (e && e.message) || '')); } });
    }
    pickQ = '';
    q.addEventListener('input', function () { clearTimeout(pickT); pickT = setTimeout(function () { pickQ = q.value.trim(); load(); }, 200); });
    q.addEventListener('keydown', function (e) { if (e.key === 'Escape') closePick(); });
    load();
    q.focus();
  }
  document.addEventListener('pointerdown', function (e) {
    if (pickEl && !pickEl.contains(e.target) && !(e.target.closest && e.target.closest('#tile-program, #step-app'))) closePick();
  });

  // ───── сборка ─────
  function init() {
    ['msg', 'verd', 'cols', 'lib', 'find', 'ptabs', 'preview', 'stage', 'frame', 'rh', 'props', 'floating'].forEach(function (k) { ui[k] = $(k); });
    ui.devBox = $('dev-box'); ui.dev = $('dev'); ui.hit = $('hit'); ui.rotate = $('rotate');
    ui.empty = $('empty'); ui.emptyLbl = $('empty-lbl'); ui.emptyTxt = $('empty-txt'); ui.retry = $('empty-retry');
    ui.side = document.querySelector('.side');
    ui.pgTitle = $('pg-title'); ui.pgGame = $('pg-game'); ui.pgLand = $('pg-land'); ui.pgAuto = $('pg-auto'); ui.pgGrid = $('pg-grid');
    ui.pgDel = $('pg-del'); ui.pgDelT = $('pg-del-t');

    ui.dev.addEventListener('change', function () { choose(ui.dev.value, false); });
    ui.find.addEventListener('input', renderLib);
    ui.rotate.addEventListener('click', function () { setOrient(orient === 'p' ? 'l' : 'p'); });
    ui.retry.addEventListener('click', function () { status = 'connecting'; fatal = ''; attempt = 0; render(); connect(); });
    function saveTitle() { var v = ui.pgTitle.value.trim(), p = curPage(); if (p && v && v !== p.title) pageUpdate(function (d) { d.title = v; }); else if (p) ui.pgTitle.value = p.title; }
    function saveGame() { var v = ui.pgGame.value.trim(), p = curPage(); if (p && v !== (p.game || '')) pageUpdate(function (d) { d.game = v; }); }
    ui.pgTitle.addEventListener('blur', saveTitle);
    ui.pgGame.addEventListener('blur', saveGame);
    [ui.pgTitle, ui.pgGame].forEach(function (inp) { inp.addEventListener('keydown', function (e) { if (e.key === 'Enter') inp.blur(); }); });
    ui.pgAuto.addEventListener('click', function () { pageUpdate(function (d) { d.landscapeAuto = true; }); });
    ui.pgDel.addEventListener('click', askRemovePage);

    ui.hit.addEventListener('pointerdown', function (e) {
      var c = cellAt(e.clientX, e.clientY), tl = c && c.inside ? tileAt(c.x, c.y) : null;
      if (!tl) { select(''); return; }
      select(tl.id);
      startDrag(e, { kind: 'move', id: tl.id, dx: c.x - tl.x, dy: c.y - tl.y });
    });
    ui.hit.addEventListener('pointermove', function (e) {
      if (drag) return;
      var c = cellAt(e.clientX, e.clientY);
      ui.hit.classList.toggle('on-tile', !!(c && c.inside && tileAt(c.x, c.y)));
    });
    ui.hit.addEventListener('wheel', function (e) {
      var g = geom();
      if (!g) return;
      g.pg.scrollTop += e.deltaY;
      placeHandle();
      e.preventDefault();
    }, { passive: false });
    ui.rh.addEventListener('pointerdown', function (e) { if (sel) startDrag(e, { kind: 'size', id: sel }); });
    ui.frame.addEventListener('load', function () {
      frameReady = true;
      var w = fwin();
      if (w && w.Grid) w.Grid.onChange(function () { placeHandle(); });
      showPreview();
    });
    window.addEventListener('resize', function () { fitPreview(); placeHandle(); });
    render();
    started = true;
    fitPreview();
    connect();
  }

  window.Editor = {
    state: function () { return { device: dev, page: pageId, orient: orient, sel: sel, layout: layout, devices: devices, status: status, busy: busy || queue.length > 0 }; },
    cellPoint: cellPoint,
    pause: function (on) { paused = !!on; },          // только для теста «stale»: не принимать patch раскладки
    theme: theme,                                     // те же цвета, что шлёт программа (снимок светлой темы в тесте)
    t: t,
    missing: function () {
      var a = Object.keys(S.ru), b = Object.keys(S.en);
      return a.filter(function (k) { return b.indexOf(k) < 0; }).concat(b.filter(function (k) { return a.indexOf(k) < 0; }));
    },
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
})();
