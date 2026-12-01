/* Пульс ПК — вид телефона в редакторе раскладки на ПК (план 3). ES2019, без библиотек.
 * Фрейм editor/phone.html: настоящие grid.js, tiles.js и плитки страницы телефона, но без связи с ПК — App и Link здесь
 * заглушки (до tiles.js и grid.js). Данных тем нет (редактор подписан только на layout:*), поэтому показатели — «—».
 * Права в виде — все (замков нет: в редакторе плитки не нажимаются, нажатия до фрейма не доходят).
 *
 * API — window.Preview (зовёт editor.js из окна редактора):
 *   Preview.show(layout, pageId, lang)  показать раскладку и страницу (перестройка — только если раскладка другая).
 *   Preview.ghost(cell | null)          пунктирное место на видимой странице: {x, y, w, h, text, bad}.
 *   Preview.mark(selId, liftId)         выбранная плитка — красная рамка (selt), переносимая — бледная (lift).
 */
(function () {
  'use strict';
  var fns = {}, started = false, ghostEl = null, sel = '', lift = '';

  window.App = {
    preview: true, lang: 'ru', rack: document.getElementById('rack'),
    readOnly: function () { return true; }, askControl: function () { },
  };
  function emit(ev) {
    var args = Array.prototype.slice.call(arguments, 1);
    (fns[ev] || []).forEach(function (f) { try { f.apply(null, args); } catch (e) { setTimeout(function () { throw e; }); } });
  }
  window.Link = {
    state: null, status: 'online', mode: 'paired',
    on: function (ev, fn) { (fns[ev] = fns[ev] || []).push(fn); return function () { fns[ev] = fns[ev].filter(function (f) { return f !== fn; }); }; },
    sub: function () { },
    cmd: function () { var e = new Error('preview'); e.code = 'offline'; return Promise.reject(e); },
    set: function () { return false; },
    hasToken: function () { return true; },
  };

  function page() { return document.querySelector('.pg.on'); }
  function tileEl(id) {
    var pg = page(), l = pg ? pg.querySelectorAll('.m[data-id]') : [];
    for (var i = 0; i < l.length; i++) if (l[i].getAttribute('data-id') === id) return l[i];
    return null;
  }
  function applyMarks() {
    var all = document.querySelectorAll('.m.selt, .m.lift');
    for (var i = 0; i < all.length; i++) all[i].classList.remove('selt', 'lift');
    var s = sel && tileEl(sel), l = lift && tileEl(lift);
    if (s) s.classList.add('selt');
    if (l) l.classList.add('lift');
  }

  window.Preview = {
    show: function (layout, pageId, lang) {
      App.lang = lang === 'en' ? 'en' : 'ru';
      if (!started) {
        started = true;
        Grid.onChange(applyMarks);
        Link.state = { guest: false, rights: 255, layout: layout, lang: App.lang };
        emit('state', Link.state);
      } else Grid.apply(layout);
      if (pageId && Grid.page() !== pageId) Grid.go(pageId);
      applyMarks();
    },
    // Место, куда тянут: один элемент на странице; клетка — transform (переезд 120 мс), размер — width/height по сетке.
    ghost: function (c) {
      var pg = page();
      if (!c || !pg) {
        if (ghostEl && ghostEl.parentNode) ghostEl.parentNode.removeChild(ghostEl);
        ghostEl = null;
        return;
      }
      var lay = Grid.layout, cols = Math.max(1, (lay && lay.cols) || 3) * (Grid.orient() === 'l' ? 2 : 1), gap = 6;
      var cw = (pg.clientWidth - (cols - 1) * gap) / cols, rh = Grid.rowHeight() || 116;
      var fresh = !ghostEl || ghostEl.parentNode !== pg;
      if (!ghostEl || ghostEl.parentNode !== pg) {
        if (ghostEl && ghostEl.parentNode) ghostEl.parentNode.removeChild(ghostEl);
        ghostEl = document.createElement('div');
        pg.appendChild(ghostEl);
      }
      ghostEl.className = 'm ghost' + (c.bad ? ' bad' : '') + (fresh ? ' still' : '');
      ghostEl.style.width = (c.w * cw + (c.w - 1) * gap) + 'px';
      ghostEl.style.height = (c.h * rh + (c.h - 1) * gap) + 'px';
      ghostEl.style.transform = 'translate3d(' + c.x * (cw + gap) + 'px,' + c.y * (rh + gap) + 'px,0)';
      if (ghostEl.textContent !== (c.text || '')) ghostEl.textContent = c.text || '';
      if (fresh) { void ghostEl.offsetWidth; ghostEl.classList.remove('still'); }
    },
    mark: function (selId, liftId) { sel = selId || ''; lift = liftId || ''; applyMarks(); },
  };
})();
