// Все тесты страницы панели подряд (link, grid, metrics, controls, edit, control5, tiles5b, editor, rotate, perf).
// Каждый — во фрейме этой страницы, следующий — когда предыдущий выставил TEST.done. Итог — window.ALL = {done, results}.
(function () {
  'use strict';
  var NAMES = ['link', 'grid', 'metrics', 'controls', 'edit', 'control5', 'tiles5b', 'editor', 'rotate', 'perf'];
  var only = /[?&]only=([\w,]+)/.exec(location.search);
  var list = only ? only[1].split(',') : NAMES;
  var out = document.getElementById('out'), sum = document.getElementById('sum'), box = document.getElementById('box');
  var ALL = window.ALL = { done: false, results: [] };
  function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }
  async function one(name) {
    var f = document.createElement('iframe'), t0 = Date.now();
    f.style.width = '1300px'; f.style.height = '1000px'; f.style.border = '0';
    var loaded = new Promise(function (r) { f.onload = r; });
    f.src = name + '.html';
    box.appendChild(f);
    await loaded;
    var w = f.contentWindow;
    while (!(w.TEST && w.TEST.done) && Date.now() - t0 < 300000) await sleep(300);
    var T = w.TEST || { results: [] };
    var fails = T.results.filter(function (r) { return !r.ok; }).map(function (r) { return r.name + ' — ' + r.error; });
    var r = { name: name, ok: !!T.done && !fails.length, total: T.results.length, fails: fails, ms: Date.now() - t0, perf: T.perf || null };
    f.remove();
    return r;
  }
  (async function () {
    for (var i = 0; i < list.length; i++) {
      var r;
      try { r = await one(list[i]); } catch (e) { r = { name: list[i], ok: false, fails: [String(e)] }; }
      ALL.results.push(r);
      out.textContent += (r.ok ? 'OK   ' : 'FAIL ') + r.name + ' (' + r.total + ', ' + r.ms + ' мс)' + (r.fails.length ? '\n  ' + r.fails.join('\n  ') : '') +
        (r.perf && Object.keys(r.perf).length ? '\n  числа: ' + JSON.stringify(r.perf) : '') + '\n';
    }
    var bad = ALL.results.filter(function (r) { return !r.ok; }).length;
    ALL.done = true;
    sum.textContent = bad ? 'FAIL ' + bad + ' из ' + list.length : 'OK ' + list.length;
    sum.className = bad ? 'bad' : 'ok';
    document.title = sum.textContent;
  })();
})();
