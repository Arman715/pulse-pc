namespace PulsePC.Services;

/// <summary>
/// Страница пульта в браузере телефона (iPhone; её же открывает приложение на Android). Стиль «Б — тёмная панель»
/// (решение владельца 29.11). Всё в одном файле: без внешних шрифтов и скриптов — сервер отдаёт её с запретом всего чужого.
/// Ключ телефона хранится в localStorage этой страницы и уходит только заголовком X-Pulse-Token на тот же компьютер.
/// </summary>
public static class RemoteHtml
{
    public static string Html() => Page;

    private const string Page = """
<!doctype html>
<html lang="ru">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="theme-color" content="#121110">
<title>Пульт Пульс ПК</title>
<style>
:root { --bg:#121110; --tile:#2D2A26; --tile2:#1C1A18; --line:#3A3631; --ink:#EDE7DB; --ink2:#B8B0A2; --ink3:#A39B8D; --glow:#E8735C; --glow2:#F29A86;
  --blue:#2F4B6E; --teal:#2E6B62; --ochre:#95580F; --red:#B23A22;
  --num:"Bahnschrift","Roboto Condensed","Arial Narrow",system-ui,sans-serif; --text:system-ui,-apple-system,"Segoe UI",Roboto,sans-serif; color-scheme: dark; }
* { box-sizing: border-box; }
html, body { margin: 0; height: 100%; background: var(--bg); color: var(--ink); font: 15px/1.35 var(--text); -webkit-tap-highlight-color: transparent; }
body { background: radial-gradient(120% 50% at 50% 0%, #262320 0%, var(--bg) 70%) fixed; }
.wrap { max-width: 560px; margin: 0 auto; min-height: 100%; display: flex; flex-direction: column; gap: 12px;
  padding: max(14px, env(safe-area-inset-top)) max(14px, env(safe-area-inset-right)) max(12px, env(safe-area-inset-bottom)) max(14px, env(safe-area-inset-left)); }
.head { display: flex; justify-content: space-between; align-items: center; border-bottom: 1px solid var(--line); padding-bottom: 8px; gap: 8px; }
.kicker { font: 600 11px/14px var(--num); letter-spacing: .14em; text-transform: uppercase; color: var(--ink2); display: flex; align-items: center; gap: 8px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.dot { width: 7px; height: 7px; background: var(--glow); box-shadow: 0 0 8px var(--glow); flex: none; }
.off .dot { background: none; box-shadow: none; border: 1px solid var(--ink3); }
.figs { font: 700 13px/14px var(--num); font-variant-numeric: tabular-nums; white-space: nowrap; }
.titlerow { display: flex; justify-content: space-between; align-items: baseline; gap: 8px; }
h1 { margin: 0; font: 700 22px/26px var(--num); text-transform: uppercase; letter-spacing: .02em; }
.hint { font-size: 12px; color: var(--ink3); }
.grid { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 10px; align-content: start; }
@media (min-width: 480px) { .grid { grid-template-columns: repeat(4, minmax(0, 1fr)); } }
.tile { min-height: 104px; border-radius: 16px; border: 1px solid var(--line); background: linear-gradient(180deg, var(--tile) 0%, var(--tile2) 100%);
  box-shadow: inset 0 1px 0 rgba(255,255,255,.07), 0 8px 16px rgba(0,0,0,.55); color: var(--ink); display: flex; flex-direction: column; align-items: center; justify-content: center;
  gap: 6px; padding: 10px 6px; font: inherit; cursor: pointer; position: relative; transition: transform .06s, box-shadow .06s; touch-action: manipulation; }
.tile:active { transform: translateY(2px) scale(.98); box-shadow: inset 0 1px 0 rgba(255,255,255,.05), 0 3px 8px rgba(0,0,0,.5); }
.tile .ic { display: flex; } .tile svg { width: 26px; height: 26px; }
.tile .lb { font: 600 13px/16px var(--text); text-align: center; overflow-wrap: anywhere; }
.tile .st { font: 500 11px/13px var(--num); letter-spacing: .06em; text-transform: uppercase; color: var(--ink3); text-align: center; }
.tile .big { font: 700 28px/30px var(--num); font-variant-numeric: tabular-nums; }
.tile.on { border-color: var(--glow); box-shadow: 0 0 0 1px rgba(232,115,92,.35), 0 0 22px rgba(232,115,92,.28), inset 0 1px 0 rgba(255,255,255,.08), 0 8px 16px rgba(0,0,0,.55); }
.tile.on .ic { color: var(--glow2); filter: drop-shadow(0 0 6px rgba(232,115,92,.7)); } .tile.on .st { color: var(--glow2); }
.tile.c-blue { background: linear-gradient(180deg, #34506F 0%, #1F2F44 100%); } .tile.c-teal { background: linear-gradient(180deg, #2F6A61 0%, #1B3F39 100%); }
.tile.c-ochre { background: linear-gradient(180deg, #8A5414 0%, #4E2E08 100%); } .tile.c-red { background: linear-gradient(180deg, #8E2E1C 0%, #4F190F 100%); }
.tile.busy::after { content: ""; position: absolute; inset: 0; border-radius: 16px; background: rgba(255,255,255,.06); }
.tile.edit { animation: wob .35s ease-in-out infinite alternate; }
.tile .x { position: absolute; top: -7px; right: -7px; width: 24px; height: 24px; border-radius: 12px; background: var(--ink); color: var(--bg); font: 700 15px/24px var(--text); }
.add { border-style: dashed; background: transparent; box-shadow: none; color: var(--ink2); }
@keyframes wob { from { transform: rotate(-.7deg); } to { transform: rotate(.7deg); } }
@media (prefers-reduced-motion: reduce) { .tile.edit { animation: none; } .tile { transition: none; } }
nav { margin-top: auto; display: flex; flex-wrap: wrap; justify-content: center; gap: 8px; padding-top: 6px; }
nav button, .btn { min-height: 44px; padding: 0 14px; border-radius: 22px; border: 1px solid var(--line); background: transparent; color: var(--ink2);
  font: 600 12px/14px var(--num); letter-spacing: .12em; text-transform: uppercase; cursor: pointer; }
nav button[aria-current="page"], .btn.main { background: var(--ink); color: var(--bg); border-color: var(--ink); }
.btn.warn { border-color: var(--glow); color: var(--glow2); }
.toast { position: fixed; left: 50%; bottom: max(18px, env(safe-area-inset-bottom)); transform: translateX(-50%); background: var(--ink); color: var(--bg); padding: 10px 14px;
  border-radius: 12px; font-size: 14px; max-width: 92vw; box-shadow: 0 8px 24px rgba(0,0,0,.5); opacity: 0; transition: opacity .2s; pointer-events: none; }
.toast.show { opacity: 1; }
.sheet { position: fixed; inset: 0; background: rgba(0,0,0,.55); display: flex; align-items: flex-end; justify-content: center; z-index: 5; }
.sheet .box { width: 100%; max-width: 560px; max-height: 88vh; overflow: auto; background: #1C1A18; border-top: 1px solid var(--line); border-radius: 18px 18px 0 0;
  padding: 12px max(16px, env(safe-area-inset-right)) max(16px, env(safe-area-inset-bottom)) max(16px, env(safe-area-inset-left)); display: flex; flex-direction: column; gap: 12px; }
.sheet h2 { margin: 0; font: 700 20px/24px var(--num); text-transform: uppercase; }
label.f { display: flex; flex-direction: column; gap: 4px; font: 600 11px/13px var(--num); letter-spacing: .12em; text-transform: uppercase; color: var(--ink3); }
input, select { min-height: 44px; border-radius: 10px; border: 1px solid var(--line); background: #121110; color: var(--ink); padding: 0 10px; font: 15px var(--text); width: 100%; }
.row { display: flex; gap: 8px; flex-wrap: wrap; } .row > * { flex: 1; }
.swatch { width: 40px; height: 40px; flex: none; border-radius: 10px; border: 2px solid transparent; cursor: pointer; }
.swatch[aria-pressed="true"] { border-color: var(--ink); }
.steps { display: flex; flex-direction: column; gap: 6px; }
.pair { display: flex; flex-direction: column; gap: 14px; padding-top: 10vh; }
.pair p { margin: 0; color: var(--ink2); line-height: 1.45; }
.big1 { font: 700 34px/36px var(--num); text-transform: uppercase; }
.note { font-size: 12px; color: var(--ink3); }
</style>
</head>
<body>
<div class="wrap" id="app">
  <div class="head off" id="head"><span class="kicker"><span class="dot"></span><span id="who">Пульт</span></span><span class="figs" id="figs"></span></div>
  <div id="main"></div>
</div>
<div class="toast" id="toast" role="status" aria-live="polite"></div>
<script>
"use strict";
const base = location.pathname.replace(/r\/?$/, "");
let token = null; try { token = localStorage.getItem("pulse.remote.token"); } catch (e) {}
// Ключ после «#t=» (приложение на Android, проверка): запомнить и убрать из адреса. Часть после «#» на сервер не уходит.
if (location.hash.startsWith("#t=")) { token = decodeURIComponent(location.hash.slice(3)); try { localStorage.setItem("pulse.remote.token", token); } catch (e) {} history.replaceState(null, "", location.pathname); }
let st = null, page = null, editing = false, apps = null, pairing = null, userPicked = false, lastGame = "";
const $ = (id) => document.getElementById(id);
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const I = {
  broom: "M4 20l7-7M14 4l6 6-6 6-6-6zM4 20h6", layers: "M12 3l9 5-9 5-9-5 9-5zM3 13l9 5 9-5",
  rec: "M12 12m-4 0a4 4 0 1 0 8 0a4 4 0 1 0 -8 0M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0", chip: "M7 7h10v10H7zM9 3v4M15 3v4M9 17v4M15 17v4M3 9h4M3 15h4M17 9h4M17 15h4",
  bolt: "M13 3L5 14h6l-1 7 8-11h-6z", mic: "M12 3a3 3 0 0 1 3 3v5a3 3 0 0 1 -6 0V6a3 3 0 0 1 3 -3zM5 11a7 7 0 0 0 14 0M12 18v3",
  mute: "M4 9h4l5-4v14l-5-4H4zM17 9l4 6M21 9l-4 6", vdown: "M4 9h4l5-4v14l-5-4H4zM17 12h4", vup: "M4 9h4l5-4v14l-5-4H4zM17 12h4M19 10v4",
  phones: "M4 15v-3a8 8 0 0 1 16 0v3M4 15h3v5H4zM17 15h3v5h-3z", play: "M7 5v14M17 5v14", next: "M6 5l9 7-9 7zM18 5v14",
  lock: "M6 11h12v9H6zM8 11V8a4 4 0 0 1 8 0v3", moon: "M20 14a8 8 0 1 1 -10 -10a6 6 0 0 0 10 10z", power: "M12 3v8M7 6a8 8 0 1 0 10 0",
  timer: "M12 13m-8 0a8 8 0 1 0 16 0a8 8 0 1 0 -16 0M12 9v4l3 2M9 2h6", game: "M6 9h12a3 3 0 0 1 3 3v2a3 3 0 0 1 -5 2l-1-1H9l-1 1a3 3 0 0 1 -5 -2v-2a3 3 0 0 1 3 -3z",
  chat: "M4 5h16v11H9l-5 4z", gauge: "M4 18a8 8 0 1 1 16 0M12 14l4-5", temp: "M10 14V5a2 2 0 0 1 4 0v9a4 4 0 1 1 -4 0z", batt: "M3 8h15v8H3zM20 11v2M6 11h6",
  keys: "M3 7h18v10H3zM7 11h.01M11 11h.01M15 11h.01M8 14h8", link: "M10 14a4 4 0 0 0 6 0l3-3a4 4 0 0 0 -6-6l-1 1M14 10a4 4 0 0 0 -6 0l-3 3a4 4 0 0 0 6 6l1-1",
  folder: "M3 6h6l2 2h10v11H3z", chain: "M4 12h4M10 12h4M16 12h4M8 8l2 4-2 4M14 8l2 4-2 4", app: "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z",
};
const icon = (n) => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${I[n] || I.app}"></path></svg>`;

function toast(t) { if (!t) return; const e = $("toast"); e.textContent = t; e.classList.add("show"); clearTimeout(e._t); e._t = setTimeout(() => e.classList.remove("show"), 2400); }

async function call(method, sub, body) {
  const r = await fetch(base + sub, { method, headers: { "X-Pulse-Token": token || "", "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined, cache: "no-store" });
  let j = {}; try { j = await r.json(); } catch (e) {}
  return { code: r.status, j };
}

// ---------------------------------------------------------------- подключение
function showPair(msg) {
  $("head").classList.add("off"); $("who").textContent = "Пульт · не подключён"; $("figs").textContent = "";
  $("main").innerHTML = `<div class="pair"><div class="big1">Подключить<br>компьютер</div>
    <p>${esc(msg || "Нажмите «Подключить», затем подтвердите на компьютере: «Пульс ПК» спросит, разрешить ли этому телефону управление.")}</p>
    <label class="f">Как назвать телефон<input id="pname" value="${esc(guessName())}" maxlength="40"></label>
    <button class="btn main" id="pgo">Подключить</button>
    <span class="note">Только в домашней сети. Без подтверждения на компьютере телефон ничего не может.</span></div>`;
  $("pgo").onclick = startPair;
}
function guessName() { const u = navigator.userAgent; return /iPhone/.test(u) ? "iPhone" : /iPad/.test(u) ? "iPad" : /Android/.test(u) ? "Android" : "Телефон"; }
async function startPair() {
  const r = await call("POST", "pair", { name: $("pname").value, kind: window.PulseAndroid ? "android" : "browser" });
  if (r.code !== 200) { showPair(r.j.error || "Компьютер не ответил."); return; }
  pairing = r.j.id;
  $("main").innerHTML = `<div class="pair"><div class="big1">Ждём<br>компьютер</div><p>Подтвердите на компьютере: «Разрешить телефону управлять?» → «Разрешить». Запрос живёт 2 минуты.</p></div>`;
  pollPair();
}
async function pollPair() {
  if (!pairing) return;
  const r = await call("GET", "pair/" + pairing);
  if (r.j.state === "ok" && r.j.token) {
    token = r.j.token; pairing = null; try { localStorage.setItem("pulse.remote.token", token); } catch (e) {}
    if (window.PulseAndroid) try { window.PulseAndroid.saveToken(token); } catch (e) {}
    toast("Подключено"); tick(); return;
  }
  if (r.j.state === "wait") { setTimeout(pollPair, 1500); return; }
  pairing = null; showPair(r.j.state === "no" ? "На компьютере отказали." : "Запрос устарел. Попробуйте ещё раз.");
}

// ---------------------------------------------------------------- пульт
function tabs() { return st.board.pages.filter((p) => !p.folder); }
function curPage() { return st.board.pages.find((p) => p.id === page) || tabs()[0] || st.board.pages[0]; }
function liveText(b) {
  const L = st.live || {}; const v = b.live;
  if (v === "fps") return L.fps == null ? "—" : Math.round(L.fps);
  if (v === "gpu") return L.gpu == null ? "—" : Math.round(L.gpu) + "%";
  if (v === "cpu") return L.cpu == null ? "—" : Math.round(L.cpu) + "%";
  if (v === "gputemp") return L.gputemp == null ? "—" : Math.round(L.gputemp) + "°";
  if (v && v.startsWith("battery:")) { const d = (L.batteries || []).find((x) => x.name === v.slice(8)); return d ? d.pct + "%" : "—"; }
  return "";
}
function stateKey(b) { return b.do && (b.do.kind + ":" + b.do.name); }
function render() {
  const p = curPage(); if (!p) return;
  const L = st.live || {};
  $("head").classList.remove("off");
  $("who").textContent = "Пульт · " + (st.game ? st.game : "компьютер");
  $("figs").textContent = [L.fps != null ? Math.round(L.fps) + " FPS" : "", L.gputemp != null ? Math.round(L.gputemp) + " °C" : ""].filter(Boolean).join(" · ");
  const on = st.on || {};
  let html = `<div class="titlerow"><h1>${esc(p.title)}</h1><span class="hint">${editing ? "Нажмите кнопку, чтобы настроить" : st.timer ? "Выключение через " + st.timer + " мин" : ""}</span></div><div class="grid">`;
  p.buttons.forEach((b, i) => {
    const k = stateKey(b); const lit = on[k] === true; const live = b.live ? liveText(b) : "";
    const sub = live ? "" : b.do.kind === "pulse" || k === "sound:mic" || k === "sound:mute" ? (k in on ? (lit ? "вкл." : "выкл.") : "") : b.do.kind === "keys" ? (b.do.keys || []).join("+") : b.do.kind === "folder" ? "папка" : b.do.kind === "macro" ? (b.do.steps || []).length + " шаг." : "";
    html += `<button class="tile c-${esc(b.color)}${lit ? " on" : ""}${editing ? " edit" : ""}" data-i="${i}" aria-pressed="${lit}">`
      + (live ? `<span class="big">${esc(live)}</span>` : `<span class="ic">${icon(b.icon)}</span>`)
      + `<span class="lb">${esc(b.label)}</span>${sub ? `<span class="st">${esc(sub)}</span>` : ""}${editing ? '<span class="x" data-del="' + i + '" aria-label="Удалить">×</span>' : ""}</button>`;
  });
  if (editing) html += `<button class="tile add" id="addb"><span class="ic">${icon("app")}</span><span class="lb">Добавить</span></button>`;
  html += `</div>`;
  if (editing) html += `<div class="row"><button class="btn" id="pgset">Страница</button><button class="btn" id="pgadd">+ Страница</button><button class="btn main" id="done">Готово</button></div>`;
  html += `<nav aria-label="Страницы">` + tabs().map((t) => `<button data-p="${esc(t.id)}" aria-current="${t.id === p.id ? "page" : "false"}">${esc(t.title)}</button>`).join("")
    + (p.folder ? `<button data-p="${esc(tabs()[0].id)}">← Назад</button>` : "") + `<button id="ed" aria-label="Настроить">${editing ? "✓" : "✎"}</button></nav>`;
  $("main").innerHTML = html;
  document.querySelectorAll(".tile[data-i]").forEach((el) => el.onclick = (e) => {
    const i = +el.dataset.i;
    if (editing) { if (e.target.dataset.del !== undefined) { p.buttons.splice(i, 1); save(); } else editButton(p, i); return; }
    press(p.buttons[i], el);
  });
  document.querySelectorAll("nav [data-p]").forEach((el) => el.onclick = () => { page = el.dataset.p; userPicked = true; render(); });
  $("ed").onclick = () => { editing = !editing; render(); };
  if (editing) {
    $("addb").onclick = () => editButton(p, -1);
    $("done").onclick = () => { editing = false; render(); };
    $("pgset").onclick = () => editPage(p);
    $("pgadd").onclick = () => { const id = "p" + Date.now().toString(36).slice(-6); st.board.pages.push({ id, title: "Страница", game: "", folder: false, buttons: [] }); page = id; save(); };
  }
}
async function press(b, el, confirm) {
  if (b.do.kind === "folder") { page = b.do.page; userPicked = true; render(); return; }
  if (b.do.kind === "none") return;
  el && el.classList.add("busy");
  if (navigator.vibrate) navigator.vibrate(12);
  const r = await call("POST", "a", { button: b.id, confirm: !!confirm });
  el && el.classList.remove("busy");
  if (r.code === 401) { token = null; showPair("Компьютер больше не узнаёт этот телефон — подключите заново."); return; }
  if (r.j.confirm) { ask(r.j.text, () => press(b, el, true)); return; }
  toast(r.j.text || (r.j.error ?? ""));
  tick(true);
}
function ask(text, yes) {
  const s = document.createElement("div"); s.className = "sheet";
  s.innerHTML = `<div class="box" role="dialog" aria-label="${esc(text)}"><h2>${esc(text)}</h2><p class="note">Несохранённое в играх и программах пропадёт. На компьютере будет 30 секунд, чтобы отменить.</p>
    <div class="row"><button class="btn" id="no">Отмена</button><button class="btn warn" id="yes">Да</button></div></div>`;
  document.body.appendChild(s);
  s.querySelector("#no").onclick = () => s.remove(); s.querySelector("#yes").onclick = () => { s.remove(); yes(); };
}

// ---------------------------------------------------------------- правка
const PULSE = [["overlay", "Оверлей"], ["record", "Запись FPS"], ["beforegame", "Перед игрой"], ["freemem", "Освободить память"], ["powermax", "Питание: максимум"]];
const SOUND = [["mic", "Микрофон"], ["mute", "Без звука"], ["volup", "Громче"], ["voldown", "Тише"], ["output", "Устройство вывода"], ["play", "Пауза / продолжить"], ["next", "Следующий трек"], ["prev", "Предыдущий трек"], ["appvol", "Громкость программы"]];
const PC = [["lock", "Заблокировать"], ["sleep", "Сон"], ["off", "Выключить"], ["timer", "Выключить через…"], ["timercancel", "Отменить таймер"]];
const KINDS = [["pulse", "Функция Пульс ПК"], ["app", "Запустить программу"], ["keys", "Сочетание клавиш"], ["url", "Открыть сайт"], ["sound", "Звук и медиа"], ["pc", "Компьютер"], ["macro", "Несколько действий"], ["folder", "Папка"], ["none", "Только показывать"]];
const COLORS = [["ink", "#2D2A26"], ["blue", "#34506F"], ["teal", "#2F6A61"], ["ochre", "#8A5414"], ["red", "#8E2E1C"]];
const ICONS = Object.keys(I);
const opt = (list, v) => list.map(([k, t]) => `<option value="${esc(k)}"${k === v ? " selected" : ""}>${esc(t)}</option>`).join("");

async function loadApps() { if (!apps) { const r = await call("GET", "apps"); apps = r.code === 200 ? r.j : []; } return apps; }
async function editButton(p, i) {
  await loadApps();
  const b = i >= 0 ? JSON.parse(JSON.stringify(p.buttons[i])) : { id: "b" + Date.now().toString(36).slice(-6), label: "Кнопка", color: "ink", icon: "app", do: { kind: "pulse", name: "overlay", keys: [], steps: [] }, live: "" };
  b.do.keys = b.do.keys || []; b.do.steps = b.do.steps || [];
  const s = document.createElement("div"); s.className = "sheet"; document.body.appendChild(s);
  const stepOpts = () => [...PULSE.map(([k, t]) => ["pulse:" + k, t]), ...SOUND.filter(([k]) => k !== "appvol").map(([k, t]) => ["sound:" + k, t]), ...apps.map((a) => ["app:" + a.id, "Запустить " + a.name])];
  const draw = () => {
    const d = b.do;
    let f = "";
    if (d.kind === "pulse") f = `<label class="f">Функция<select id="nm">${opt(PULSE, d.name)}</select></label>`;
    if (d.kind === "sound") f = `<label class="f">Действие<select id="nm">${opt(SOUND, d.name)}</select></label>` + (d.name === "appvol" ? `<div class="row"><label class="f">Программа (имя процесса)<input id="ap" value="${esc(d.app)}" placeholder="Discord"></label><label class="f">Громкость, %<input id="lv" type="number" min="0" max="100" value="${d.level || 50}"></label></div>` : "");
    if (d.kind === "pc") f = `<label class="f">Действие<select id="nm">${opt(PC, d.name)}</select></label>` + (d.name === "timer" ? `<label class="f">Через сколько минут<input id="mn" type="number" min="1" max="600" value="${d.minutes || 60}"></label>` : "");
    if (d.kind === "app") f = `<label class="f">Программа на компьютере<select id="ap">${apps.map((a) => `<option value="${esc(a.id)}"${a.id === d.app ? " selected" : ""}>${esc(a.name)}${a.from === "game" ? " — игра" : ""}</option>`).join("")}</select></label><span class="note">Список присылает компьютер: меню «Пуск» и игры. Путь к файлу с телефона ввести нельзя.</span>`;
    if (d.kind === "keys") f = `<label class="f">Клавиши через «+»<input id="ks" value="${esc(d.keys.join("+"))}" placeholder="ctrl+shift+f9"></label><span class="note">Ctrl, Alt, Shift, Win, F1–F24, буквы, цифры, PrtScr, Space, стрелки. Игры с античитом могут не принять.</span>`;
    if (d.kind === "url") f = `<label class="f">Адрес сайта<input id="ur" value="${esc(d.url)}" placeholder="https://"></label>`;
    if (d.kind === "folder") f = `<label class="f">Открыть страницу<select id="pg">${opt(st.board.pages.filter((x) => x.id !== p.id).map((x) => [x.id, x.title + (x.folder ? " (папка)" : "")]), d.page)}</select></label><button class="btn" id="newf">Новая папка</button>`;
    if (d.kind === "macro") f = `<div class="steps">${d.steps.map((x, k) => `<div class="row"><select data-s="${k}">${opt(stepOpts(), x.kind + ":" + (x.kind === "app" ? x.app : x.name))}</select><button class="btn" data-rm="${k}" aria-label="Убрать шаг">×</button></div>`).join("")}</div><button class="btn" id="adds">+ Шаг</button><span class="note">До 8 шагов по очереди. Выключение в цепочку не ставится.</span>`;
    const live = [["", "нет"], ["fps", "FPS"], ["gpu", "Загрузка видеокарты"], ["cpu", "Загрузка процессора"], ["gputemp", "Температура видеокарты"], ...((st.live && st.live.batteries) || []).map((x) => ["battery:" + x.name, "Заряд: " + x.name])];
    s.innerHTML = `<div class="box" role="dialog" aria-label="Настройка кнопки"><h2>Кнопка</h2>
      <label class="f">Название<input id="lb" value="${esc(b.label)}" maxlength="40"></label>
      <label class="f">Что делает<select id="kd">${opt(KINDS, d.kind)}</select></label>${f}
      <label class="f">Показывать на кнопке<select id="lvv">${opt(live, b.live || "")}</select></label>
      <div class="f">Цвет<div class="row">${COLORS.map(([k, c]) => `<button class="swatch" data-c="${k}" style="background:${c}" aria-label="${k}" aria-pressed="${b.color === k}"></button>`).join("")}</div></div>
      <label class="f">Значок<select id="ic">${ICONS.map((k) => `<option${k === b.icon ? " selected" : ""}>${k}</option>`).join("")}</select></label>
      <div class="row">${i >= 0 ? '<button class="btn warn" id="del">Удалить</button>' : ""}<button class="btn" id="cn">Отмена</button><button class="btn main" id="ok">Сохранить</button></div></div>`;
    const q = (x) => s.querySelector(x);
    q("#lb").oninput = (e) => b.label = e.target.value;
    q("#kd").onchange = (e) => { b.do = { kind: e.target.value, name: { pulse: "overlay", sound: "mic", pc: "lock" }[e.target.value] || "", app: e.target.value === "app" && apps[0] ? apps[0].id : "", keys: [], url: "", steps: [], page: "" }; draw(); };
    if (q("#nm")) q("#nm").onchange = (e) => { d.name = e.target.value; draw(); };
    if (q("#ap")) q("#ap").onchange = q("#ap").oninput = (e) => d.app = e.target.value;
    if (q("#lv")) q("#lv").oninput = (e) => d.level = +e.target.value;
    if (q("#mn")) q("#mn").oninput = (e) => d.minutes = +e.target.value;
    if (q("#ks")) q("#ks").oninput = (e) => d.keys = e.target.value.toLowerCase().split("+").map((x) => x.trim()).filter(Boolean);
    if (q("#ur")) q("#ur").oninput = (e) => d.url = e.target.value.trim();
    if (q("#pg")) q("#pg").onchange = (e) => d.page = e.target.value;
    if (q("#newf")) q("#newf").onclick = () => { const id = "f" + Date.now().toString(36).slice(-6); st.board.pages.push({ id, title: b.label || "Папка", folder: true, game: "", buttons: [] }); d.page = id; draw(); };
    if (q("#adds")) q("#adds").onclick = () => { if (d.steps.length < 8) d.steps.push({ kind: "pulse", name: "overlay" }); draw(); };
    s.querySelectorAll("[data-s]").forEach((el) => el.onchange = () => { const [k, v] = el.value.split(/:(.*)/); d.steps[+el.dataset.s] = k === "app" ? { kind: "app", app: v } : { kind: k, name: v }; });
    s.querySelectorAll("[data-rm]").forEach((el) => el.onclick = () => { d.steps.splice(+el.dataset.rm, 1); draw(); });
    q("#lvv").onchange = (e) => b.live = e.target.value;
    q("#ic").onchange = (e) => b.icon = e.target.value;
    s.querySelectorAll("[data-c]").forEach((el) => el.onclick = () => { b.color = el.dataset.c; draw(); });
    q("#cn").onclick = () => s.remove();
    if (q("#del")) q("#del").onclick = () => { p.buttons.splice(i, 1); s.remove(); save(); };
    q("#ok").onclick = () => { if (d.kind === "folder" && !d.page) { toast("Выберите страницу"); return; } if (i >= 0) p.buttons[i] = b; else p.buttons.push(b); s.remove(); save(); };
  };
  draw();
}
async function editPage(p) {
  await loadApps();
  const s = document.createElement("div"); s.className = "sheet"; document.body.appendChild(s);
  const games = [["", "нет"], ...apps.filter((a) => a.from === "game").map((a) => [a.name, a.name])];
  s.innerHTML = `<div class="box" role="dialog" aria-label="Страница"><h2>Страница</h2><label class="f">Название<input id="t" value="${esc(p.title)}" maxlength="24"></label>
    <label class="f">Открывать сама, когда идёт игра<select id="g">${opt(games, p.game || "")}</select></label>
    <div class="row">${st.board.pages.length > 1 ? '<button class="btn warn" id="del">Удалить страницу</button>' : ""}<button class="btn" id="cn">Отмена</button><button class="btn main" id="ok">Сохранить</button></div></div>`;
  s.querySelector("#cn").onclick = () => s.remove();
  const del = s.querySelector("#del"); if (del) del.onclick = () => { st.board.pages = st.board.pages.filter((x) => x.id !== p.id); page = null; s.remove(); save(); };
  s.querySelector("#ok").onclick = () => { p.title = s.querySelector("#t").value.trim() || p.title; p.game = s.querySelector("#g").value; s.remove(); save(); };
}
async function save() {
  const r = await call("POST", "b", st.board);
  if (r.code !== 200) toast(r.j.error || "Не сохранилось"); else toast("Сохранено");
  await tick(true);
}

// ---------------------------------------------------------------- опрос
let ticking = false;
async function tick(once) {
  if (!token) { if (!pairing) showPair(); return; }
  if (ticking && !once) return;
  ticking = true;
  try {
    const r = await call("GET", "b");
    if (r.code === 401 || r.code === 403) { if (r.code === 401) { token = null; try { localStorage.removeItem("pulse.remote.token"); } catch (e) {} } showPair(r.j.error); return; }
    if (r.code === 200 && !document.querySelector(".sheet") && (!editing || once)) {
      st = r.j;
      if (window.PulseAndroid && st.wol) try { window.PulseAndroid.wake(JSON.stringify(st.wol)); } catch (e) {}
      // Страница под игру: игра началась — открыть её страницу (если человек сам не выбрал другую).
      if (st.game !== lastGame) { lastGame = st.game; userPicked = false; }
      const gp = st.board.pages.find((x) => x.game && x.game === st.game);
      if (gp && !userPicked && !editing) page = gp.id;
      render();
    }
  } catch (e) { $("head").classList.add("off"); $("who").textContent = "Пульт · нет связи с компьютером"; }
  finally { ticking = false; }
}
tick(); setInterval(() => { if (!document.hidden) tick(); }, 1500);
</script>
</body>
</html>
""";
}
