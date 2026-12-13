"use strict";
/* Lanppart Vocal — interface. Toute la logique audio/réseau est côté C# ;
   ici on affiche l'état reçu ~15 fois par seconde et on envoie des commandes. */

const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const host = window.chrome && window.chrome.webview;
const send = (o) => host && host.postMessage(JSON.stringify(o));

let S = null;          // réglages
let ST = null;         // état moteur
let devices = { inputs: [], outputs: [] };
let chats = {};          // salon textuel -> messages
let unread = new Set();  // salons textuels avec des messages non lus
let imgRev = {};         // image -> compteur (recharge après récupération)
let chatStats = null;
let view = { type: "text", ch: "general" };
let settingsOpen = false, settingsTab = "voice";
let recKey = false;
let lastKey = "";
let version = "";
let upd = null;        // mise à jour disponible (infos de la release GitHub)
let updState = null;   // { status, percent, message } pendant vérification / téléchargement
let updDismissed = false;
let wz = null;         // assistant de premier lancement : { step, name, team, preset }
let teams = [];        // [{ id, name, color }]
let dragUser = null;   // id du joueur en cours de glisser-déposer
let dialogOk = null;
let closeHintQuit = null;

/* ---------------- Icônes ---------------- */
const I = {
  hash: '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><path d="M10.99 3.16A1 1 0 1 0 9 2.84L8.15 8H4a1 1 0 0 0 0 2h3.82l-.67 4H3a1 1 0 1 0 0 2h3.82l-.8 4.84a1 1 0 0 0 1.97.32L8.85 16h4.97l-.8 4.84a1 1 0 0 0 1.97.32l.86-5.16H20a1 1 0 1 0 0-2h-3.82l.67-4H21a1 1 0 1 0 0-2h-3.82l.8-4.84a1 1 0 1 0-1.97-.32L15.15 8h-4.97l.8-4.84ZM14.15 14l.67-4H9.85l-.67 4h4.97Z"/></svg>',
  speaker: '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><path d="M12 3a1 1 0 0 0-1-1h-.06a1 1 0 0 0-.74.32L5.92 7H3a1 1 0 0 0-1 1v8a1 1 0 0 0 1 1h2.92l4.28 4.68a1 1 0 0 0 .74.32H11a1 1 0 0 0 1-1V3ZM15.1 20.75c-.58.14-1.1-.33-1.1-.92v-.03c0-.5.37-.92.85-1.05a7 7 0 0 0 0-13.5A1.11 1.11 0 0 1 14 4.2v-.03c0-.6.52-1.06 1.1-.92a9 9 0 0 1 0 17.5Z"/><path d="M15.16 16.51c-.57.28-1.16-.2-1.16-.83v-.14c0-.43.28-.8.63-1.02a3 3 0 0 0 0-5.04c-.35-.23-.63-.6-.63-1.02v-.14c0-.63.59-1.1 1.16-.83a5 5 0 0 1 0 9.02Z"/></svg>',
  mic: '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><path d="M12 2a4 4 0 0 0-4 4v4a4 4 0 0 0 8 0V6a4 4 0 0 0-4-4Z"/><path d="M6 10a1 1 0 0 0-2 0 8 8 0 0 0 7 7.94V21H8a1 1 0 1 0 0 2h8a1 1 0 1 0 0-2h-3v-3.06A8 8 0 0 0 20 10a1 1 0 1 0-2 0 6 6 0 0 1-12 0Z"/></svg>',
  micOff: '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><path d="m2.7 22.7 20-20a1 1 0 0 0-1.4-1.4l-20 20a1 1 0 1 0 1.4 1.4ZM10.8 17.32c-.21.21-.1.58.2.62V21H8a1 1 0 1 0 0 2h8a1 1 0 1 0 0-2h-3v-3.06A8 8 0 0 0 20 10a1 1 0 0 0-2 0c0 1.45-.52 2.79-1.38 3.83l-.02.02A5.99 5.99 0 0 1 12.32 16a.52.52 0 0 0-.34.15l-1.18 1.18ZM15.36 4.52c.15-.15.19-.38.08-.56A4 4 0 0 0 8 6v4c0 .3.03.6.1.88.04.16.24.2.35.09l6.91-6.45ZM5.06 13.98c.16.28.53.31.75.09l.75-.75c.16-.16.19-.4.08-.61A5.97 5.97 0 0 1 6 10a1 1 0 0 0-2 0c0 1.45.39 2.81 1.06 3.98Z"/></svg>',
  head: '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><path d="M12 3a9 9 0 0 0-9 9v7c0 1.1.9 2 2 2h1a2 2 0 0 0 2-2v-4a2 2 0 0 0-2-2H5a7 7 0 0 1 14 0h-1a2 2 0 0 0-2 2v4c0 1.1.9 2 2 2h1a2 2 0 0 0 2-2v-7a9 9 0 0 0-9-9Z"/></svg>',
  headOff: '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><path d="M22.7 2.7a1 1 0 0 0-1.4-1.4l-20 20a1 1 0 1 0 1.4 1.4l20-20Z"/><path d="M18.36 6.05c.2-.2.2-.53-.01-.72A9 9 0 0 0 3 12v7c0 1.1.9 2 2 2h1a2 2 0 0 0 2-2v-4a2 2 0 0 0-2-2H5a7 7 0 0 1 11.95-4.95c.19.2.52.2.71.01l.7-.71ZM19.52 9.24c.12-.12.33-.1.4.06.05.12.08.25.08.38V13h-1a2 2 0 0 0-2 2v4c0 1.1.9 2 2 2h1a2 2 0 0 0 2-2v-7c0-1.03-.17-2.02-.5-2.94a.5.5 0 0 0-.82-.18l-1.16 1.16-.01.02Z"/></svg>',
  gear: '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><path fill-rule="evenodd" d="M10.56 1.1c-.46.05-.7.53-.64.98.18 1.16-.19 2.2-.98 2.53-.8.33-1.79-.15-2.49-1.1-.27-.36-.78-.52-1.14-.24-.77.59-1.45 1.27-2.04 2.04-.28.36-.12.87.24 1.14.96.7 1.43 1.7 1.1 2.49-.33.8-1.37 1.16-2.53.98-.45-.07-.93.18-.99.64a11.1 11.1 0 0 0 0 2.88c.06.46.54.7.99.64 1.16-.18 2.2.19 2.53.98.33.8-.14 1.79-1.1 2.49-.36.27-.52.78-.24 1.14.59.77 1.27 1.45 2.04 2.04.36.28.87.12 1.14-.24.7-.95 1.7-1.43 2.49-1.1.8.33 1.16 1.37.98 2.53-.07.45.18.93.64.99a11.1 11.1 0 0 0 2.88 0c.46-.06.7-.54.64-.99-.18-1.16.19-2.2.98-2.53.8-.33 1.79.14 2.49 1.1.27.36.78.52 1.14.24.77-.59 1.45-1.27 2.04-2.04.28-.36.12-.87-.24-1.14-.96-.7-1.43-1.7-1.1-2.49.33-.8 1.37-1.16 2.53-.98.45.07.93-.18.99-.64a11.1 11.1 0 0 0 0-2.88c-.06-.46-.54-.7-.99-.64-1.16.18-2.2-.19-2.53-.98-.33-.8.14-1.79 1.1-2.49.36-.27.52-.78.24-1.14a11.07 11.07 0 0 0-2.04-2.04c-.36-.28-.87-.12-1.14.24-.7.96-1.7 1.43-2.49 1.1-.8-.33-1.16-1.37-.98-2.53.07-.45-.18-.93-.64-.99a11.1 11.1 0 0 0-2.88 0ZM16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z" clip-rule="evenodd"/></svg>',
  hang: '<svg width="24" height="24" viewBox="0 0 24 24" fill="currentColor"><path d="M21.1 13.9c.6.6.6 1.5 0 2.1l-1.4 1.4c-.6.6-1.5.6-2.1 0l-2.1-2.1c-.4-.4-.5-1-.3-1.5l.5-1.3a12 12 0 0 0-7.4 0l.5 1.3c.2.5.1 1.1-.3 1.5l-2.1 2.1c-.6.6-1.5.6-2.1 0L2.9 16c-.6-.6-.6-1.5 0-2.1a12.9 12.9 0 0 1 18.2 0Z"/></svg>',
  hangSm: '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><path d="M21.1 13.9c.6.6.6 1.5 0 2.1l-1.4 1.4c-.6.6-1.5.6-2.1 0l-2.1-2.1c-.4-.4-.5-1-.3-1.5l.5-1.3a12 12 0 0 0-7.4 0l.5 1.3c.2.5.1 1.1-.3 1.5l-2.1 2.1c-.6.6-1.5.6-2.1 0L2.9 16c-.6-.6-.6-1.5 0-2.1a12.9 12.9 0 0 1 18.2 0Z"/></svg>',
  lock: '<svg width="14" height="14" viewBox="0 0 24 24" fill="currentColor"><path fill-rule="evenodd" d="M6 9V7.25a6 6 0 0 1 12 0V9h1a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-9c0-1.1.9-2 2-2h1Zm2-1.75V9h8V7.25a4 4 0 0 0-8 0Z" clip-rule="evenodd"/></svg>',
  img: '<svg width="22" height="22" viewBox="0 0 24 24" fill="currentColor"><path fill-rule="evenodd" d="M2 5a3 3 0 0 1 3-3h14a3 3 0 0 1 3 3v14a3 3 0 0 1-3 3H5a3 3 0 0 1-3-3V5Zm13 4.5a2 2 0 1 0 0-4 2 2 0 0 0 0 4Zm-7.3.37a1 1 0 0 1 1.6 0l4.08 5.44 1.5-1.8a1 1 0 0 1 1.54 0L20 18.4V19a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1v-.73l3.7-8.4Z" clip-rule="evenodd"/></svg>',
  plus: '<svg width="18" height="18" viewBox="0 0 24 24" fill="currentColor"><path d="M13 5a1 1 0 1 0-2 0v6H5a1 1 0 1 0 0 2h6v6a1 1 0 1 0 2 0v-6h6a1 1 0 1 0 0-2h-6V5Z"/></svg>',
  signal: '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><rect x="3" y="15" width="4" height="6" rx="1"/><rect x="10" y="9" width="4" height="12" rx="1"/><rect x="17" y="3" width="4" height="18" rx="1"/></svg>',
  close: '<svg width="18" height="18" viewBox="0 0 24 24" fill="currentColor"><path d="M17.3 18.7a1 1 0 0 0 1.4-1.4L13.42 12l5.3-5.3a1 1 0 0 0-1.42-1.4L12 10.58l-5.3-5.3a1 1 0 0 0-1.4 1.42L10.58 12l-5.3 5.3a1 1 0 1 0 1.42 1.4L12 13.42l5.3 5.3Z"/></svg>',
  micSm: '<svg width="16" height="16" viewBox="0 0 24 24" fill="currentColor"><path d="m2.7 22.7 20-20a1 1 0 0 0-1.4-1.4l-20 20a1 1 0 1 0 1.4 1.4ZM10.8 17.32c-.21.21-.1.58.2.62V21H8a1 1 0 1 0 0 2h8a1 1 0 1 0 0-2h-3v-3.06A8 8 0 0 0 20 10a1 1 0 0 0-2 0c0 1.45-.52 2.79-1.38 3.83A5.99 5.99 0 0 1 12.32 16a.52.52 0 0 0-.34.15l-1.18 1.18ZM15.36 4.52c.15-.15.19-.38.08-.56A4 4 0 0 0 8 6v4c0 .3.03.6.1.88.04.16.24.2.35.09l6.91-6.45Z"/></svg>',
  headSm: '<svg width="16" height="16" viewBox="0 0 24 24" fill="currentColor"><path d="M22.7 2.7a1 1 0 0 0-1.4-1.4l-20 20a1 1 0 1 0 1.4 1.4l20-20Z"/><path d="M18.36 6.05c.2-.2.2-.53-.01-.72A9 9 0 0 0 3 12v7c0 1.1.9 2 2 2h1a2 2 0 0 0 2-2v-4a2 2 0 0 0-2-2H5a7 7 0 0 1 11.95-4.95c.19.2.52.2.71.01l.7-.71Z"/></svg>',
};

/* ---------------- Utilitaires ---------------- */
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const initial = (n) => esc((n || "?").trim().charAt(0).toUpperCase() || "?");
const lum = (hex) => {
  const m = /^#?([0-9a-f]{6})$/i.exec(hex || "");
  if (!m) return 0.3;
  const n = parseInt(m[1], 16);
  return (0.299 * (n >> 16) + 0.587 * ((n >> 8) & 255) + 0.114 * (n & 255)) / 255;
};
const RAINBOW_HEX = "#b14dff";
const RAINBOW = "linear-gradient(135deg,#ff3b3b,#ff9f1a,#ffe11a,#2bd96b,#2b9bff,#8b5cf6,#ff3bd4)";
const isRainbow = (c) => String(c || "").toLowerCase() === RAINBOW_HEX;
const paint = (c) => (isRainbow(c) ? `background:${RAINBOW}` : `background:${esc(c)}`);
const avStyle = (c) => isRainbow(c) ? `background:${RAINBOW};text-shadow:0 1px 2px rgba(0,0,0,.45);` : `background:${esc(c)};${lum(c) > 0.62 ? "color:#1e1f22;" : ""}${lum(c) < 0.12 ? "outline:1px solid rgba(255,255,255,.35);outline-offset:-1px;" : ""}`;
const DEFAULT_AVATARS = Array.from({ length: 10 }, (_, i) => "d" + String(i + 1).padStart(2, "0"));
const isDefaultAvatar = (a) => DEFAULT_AVATARS.includes(a);
const avatarUrl = (a) => (isDefaultAvatar(a) ? `img/avatars/${a}.jpg` : /^[0-9a-f]{64}\.(jpg|png)$/.test(a || "") ? `https://av.lanppart.local/${a}` : "");
const av = (p, size, extra = "") => {
  const url = p.avatar ? avatarUrl(p.avatar) : "";
  const dot = extra.includes("dot") ? '<span class="status-dot"></span>' : "";
  if (url) return `<div class="av s${size} photo ${extra}" data-sp="${p.id}"><img src="${esc(url)}" alt="" draggable="false">${dot}</div>`;
  return `<div class="av s${size} ${extra}" style="${avStyle(p.color)}" data-sp="${p.id}">${initial(p.name)}${dot}</div>`;
};
/** Photo actuelle d'un joueur (pour les messages, qui ne gardent que le nom et la couleur). */
function avatarOf(id) {
  if (!ST) return null;
  if (String(ST.self.id) === String(id)) return ST.self.avatar;
  const p = ST.peers.find((q) => String(q.id) === String(id));
  return p ? p.avatar : null;
}
const fmtMs = (v) => (v < 0 || v == null ? "—" : v < 10 ? v.toFixed(1) + " ms" : Math.round(v) + " ms");
const latClass = (v) => (v < 0 ? "" : v <= 12 ? "" : v <= 30 ? "mid" : "high");

function toast(msg, err) {
  const t = $("#toast");
  t.textContent = msg;
  t.className = "toast" + (err ? " err" : "");
  clearTimeout(toast._t);
  toast._t = setTimeout(() => t.classList.add("hidden"), 3500);
}

function me() { return ST ? ST.self : null; }
const chById = (id) => (ST ? ST.channels.find((c) => c.id === id) : null);
const chName = (id) => { const c = chById(id); return c ? c.name : String(id || "").startsWith("legacy:") ? id.slice(7) + " (ancienne version)" : "?"; };
const teamOf = (id) => teams.find((t) => t.id === id) || null;
const hiddenCh = (c) => !!c && c.lockTeam === "admins" && (S && S.team) !== "admins";
const canJoin = (c) => !!c && (!c.lockTeam || c.lockTeam === (S && S.team));
const userById = (id) => { const s = me(); return String(s.id) === String(id) ? s : ST.peers.find((p) => String(p.id) === String(id)); };
function textChannels() {
  const l = [{ id: "general", name: "général" }];
  const t = S && teamOf(S.team);
  if (t) l.push({ id: "team-" + t.id, name: t.name.toLowerCase(), team: t });
  return l;
}
const textName = (id) => (textChannels().find((c) => c.id === id) || { name: id }).name;
function addMessages(ch, list) {
  const arr = chats[ch] || (chats[ch] = []);
  const ids = new Set(arr.map((m) => m.id));
  for (const m of list) if (!ids.has(m.id)) { arr.push(m); ids.add(m.id); }
  arr.sort((a, b) => a.ts - b.ts);
  if (arr.length > 3000) arr.splice(0, arr.length - 3000);
}
const tdot = (t) => (t ? `<span class="tdot" style="${paint(t.color)}" title="Équipe ${esc(t.name)}"></span>` : "");
function teamPicker(sel, attr) {
  return `<div class="teams">${teams.map((t) => `<div class="team ${sel === t.id ? "on" : ""}" ${attr}="${t.id}"><span class="dot" style="${avStyle(t.color)}"></span>${esc(t.name)}</div>`).join("")}</div>`;
}
function peersIn(ch) { return ST ? ST.peers.filter((p) => p.channel === ch) : []; }
function allIn(ch) {
  const list = peersIn(ch);
  const s = me();
  if (s && s.channel === ch) list.unshift({ ...s, isMe: true });
  return list;
}
function avgLatency() {
  const s = me();
  if (!s || !s.channel) return -1;
  const l = peersIn(s.channel).map((p) => p.latencyMs).filter((v) => v >= 0);
  return l.length ? l.reduce((a, b) => a + b, 0) / l.length : -1;
}

/* ---------------- Rendu structurel ---------------- */
function structKey() {
  const s = me();
  return JSON.stringify([
    view, ST.channels, s.name, s.color, s.channel, s.muted, s.deafened, s.team, s.avatar,
    ST.peers.map((p) => [p.id, p.name, p.color, p.channel, p.muted, p.deafened, p.localMute, p.team, p.avatar]),
  ]);
}

function renderAll() {
  if (!ST || !S) return;
  if (view.type === "text" && !textChannels().some((c) => c.id === view.ch)) view = { type: "text", ch: "general" };
  const vk = view.type === "text" ? view.ch : null;
  if (vk) unread.delete(vk);
  if (vk !== renderAll._v) { renderAll._v = vk; send({ cmd: "view", ch: vk }); }
  const comp = $("#composer");
  const draft = comp ? comp.value : null, hadFocus = comp && document.activeElement === comp;
  renderChannels();
  renderUserPanel();
  renderVoicePanel();
  renderMain();
  const comp2 = $("#composer");
  if (comp2 && draft != null) { comp2.value = draft; if (hadFocus) comp2.focus(); }
  renderMembers();
  updateDynamic();
}

function renderChannels() {
  const s = me();
  let h = `<div class="cat"><span>Salons textuels</span></div>
    ${textChannels().map((c) => `<div class="ch ${view.type === "text" && view.ch === c.id ? "selected" : ""} ${unread.has(c.id) ? "unread" : ""}" data-text="${c.id}">${I.hash}${tdot(c.team)}<span class="name">${esc(c.name)}</span></div>`).join("")}
    <div class="cat"><span>Salons vocaux</span><button title="Créer un salon" data-act="newch">${I.plus}</button></div>`;
  for (const c of ST.channels) {
    if (hiddenCh(c)) continue; // salon Admin : invisible pour les autres équipes
    const members = allIn(c.id);
    const sel = view.type === "voice" && view.ch === c.id;
    const lt = teamOf(c.lockTeam);
    const lock = lt ? `<span class="lock" style="color:${isRainbow(lt.color) ? "#c58cff" : lum(lt.color) < 0.12 ? "var(--muted)" : lt.color}" title="Réservé à l'équipe ${esc(lt.name)}">${I.lock}</span>` : "";
    h += `<div class="ch ${sel ? "selected" : ""} ${canJoin(c) ? "" : "locked"}" data-voice="${esc(c.id)}" data-drop-ch="${esc(c.id)}" title="Clic droit : renommer, verrouiller, supprimer">${I.speaker}${tdot(teamOf(c.team))}<span class="name">${esc(c.name)}</span>${lock}${members.length ? `<span class="count">${members.length}</span>` : ""}</div>`;
    if (members.length) {
      h += `<div class="vmembers">`;
      for (const m of members) {
        h += `<div class="vm ${m.isMe ? "me" : ""}" draggable="true" data-drag-user="${m.id}" data-user="${m.id}" data-spw="${m.id}">${av(m, 20)}<span class="name">${esc(m.name)}</span><span class="icons">${m.muted ? I.micSm : ""}${m.deafened ? I.headSm : ""}</span></div>`;
      }
      h += `</div>`;
    }
  }
  $("#channels").innerHTML = h;
}

function renderUserPanel() {
  const s = me();
  $("#userPanel").innerHTML = `
    <div class="who" data-act="settings" data-tab="profile">${av(s, 32, "dot")}<div style="min-width:0"><div class="nm">${esc(s.name)}</div><div class="st" id="selfStatus">En ligne</div></div></div>
    <button class="ibtn ${s.muted ? "off" : ""}" data-act="mute" title="${s.muted ? "Réactiver le micro" : "Couper le micro"}">${s.muted ? I.micOff : I.mic}</button>
    <button class="ibtn ${s.deafened ? "off" : ""}" data-act="deafen" title="${s.deafened ? "Réactiver le son" : "Mode sourdine"}">${s.deafened ? I.headOff : I.head}</button>
    <button class="ibtn" data-act="settings" title="Paramètres">${I.gear}</button>`;
}

function renderVoicePanel() {
  const s = me();
  const vp = $("#voicePanel");
  if (!s.channel) { vp.classList.add("hidden"); return; }
  vp.classList.remove("hidden");
  vp.innerHTML = `
    <div class="info" data-act="settings" data-tab="latency" title="Détails de latence">
      <div class="state">${I.signal}<span>Voix connectée</span></div>
      <div class="sub"><b>${esc(chName(s.channel))}</b> / Lanppart · <span id="vpLat">—</span></div>
    </div>
    <button class="ibtn danger" data-act="leave" title="Se déconnecter">${I.hangSm}</button>`;
}

function renderMain() {
  const header = $("#mainHeader");
  const body = $("#mainBody");
  if (view.type === "text") {
    const name = textName(view.ch);
    const topic = view.ch === "general" ? "Tout le réseau local" : "Réservé à ton équipe";
    header.innerHTML = `<span class="muted">${I.hash}</span><span>${esc(name)}</span><span class="topic">${topic} — historique gardé sur chaque PC et resynchronisé automatiquement</span>`;
    body.innerHTML = `<div class="messages" id="messages"></div>
      <div class="composer"><button class="attach" id="attachBtn" title="Envoyer une image (ou colle / glisse-la ici)">${I.img}</button>
      <input id="composer" maxlength="2000" placeholder="Envoyer un message dans #${esc(name)}" autocomplete="off">
      <input type="file" id="fileIn" accept="image/png,image/jpeg,image/gif,image/webp" hidden></div>`;
    renderMessages._first = true;
    renderMessages();
    const ch = view.ch;
    $("#composer").addEventListener("keydown", (e) => {
      if (e.key === "Enter" && !e.shiftKey) {
        const v = e.target.value.trim();
        if (v) send({ cmd: "chat", text: v, ch });
        e.target.value = "";
        e.preventDefault();
      }
    });
    $("#composer").addEventListener("paste", (e) => {
      const f = [...(e.clipboardData ? e.clipboardData.files : [])].find((x) => x.type.startsWith("image/"));
      if (f) { e.preventDefault(); sendImageFile(f, ch); }
    });
    $("#attachBtn").addEventListener("click", () => $("#fileIn").click());
    $("#fileIn").addEventListener("change", (e) => { if (e.target.files[0]) sendImageFile(e.target.files[0], ch); e.target.value = ""; });
    return;
  }

  const s = me();
  const ch = view.ch;
  const c = chById(ch);
  const lt = c && teamOf(c.lockTeam);
  header.innerHTML = `<span class="muted">${I.speaker}</span><span>${esc(chName(ch))}</span>${lt ? `<span class="topic">${I.lock} Réservé à l'équipe ${esc(lt.name)}</span>` : ""}<span class="topic" id="hdrLat"></span>`;
  if (s.channel !== ch) {
    const n = allIn(ch).length;
    const ok = canJoin(c);
    body.innerHTML = `<div class="join-card"><div class="inner">
      <div class="av s80" style="background:var(--bg-input);margin:0 auto">${ok ? I.speaker : I.lock}</div>
      <h2>${esc(chName(ch))}</h2><p>${n ? n + " personne" + (n > 1 ? "s" : "") + " dans le salon" : "Personne n'est dans le salon pour l'instant."}</p>
      ${ok ? `<button class="btn green" data-voice-join="${esc(ch)}">Rejoindre le vocal</button>` : `<p class="note warn">Salon réservé à l'équipe ${esc(lt ? lt.name : "")}.</p>`}</div></div>`;
    return;
  }
  const members = allIn(ch);
  let tiles = "";
  for (const m of members) {
    tiles += `<div class="tile" data-user="${m.id}" data-spt="${m.id}">
      ${av(m, 80)}
      ${m.isMe ? "" : `<span class="lat" data-lat="${m.id}">—</span>`}
      <div class="label">${m.muted ? I.micSm : ""}${m.deafened ? I.headSm : ""}<span>${esc(m.name)}${m.isMe ? " (toi)" : ""}</span></div></div>`;
  }
  body.innerHTML = `<div class="stage"><div class="tiles">${tiles}</div>
    <div class="controls">
      <button class="cbtn ${s.muted ? "off" : ""}" data-act="mute" title="Micro">${s.muted ? I.micOff : I.mic}</button>
      <button class="cbtn ${s.deafened ? "off" : ""}" data-act="deafen" title="Son">${s.deafened ? I.headOff : I.head}</button>
      <button class="cbtn" data-act="settings" data-tab="voice" title="Paramètres voix">${I.gear}</button>
      <button class="cbtn hang" data-act="leave" title="Se déconnecter">${I.hang}</button>
    </div></div>`;
}

function renderMessages() {
  const box = $("#messages");
  if (!box) return;
  const atBottom = box.scrollHeight - box.scrollTop - box.clientHeight < 60;
  const name = textName(view.ch);
  const intro = view.ch === "general"
    ? "Salon textuel de tout le réseau local. Aucun serveur, aucun internet : les messages vont directement de PC à PC."
    : "Salon textuel de ton équipe : les autres équipes ne le voient pas.";
  let h = `<div class="welcome"><div class="big">${I.hash}</div><h1>Bienvenue dans #${esc(name)}</h1><p>${intro} L'historique est enregistré sur chaque PC et se resynchronise tout seul quand quelqu'un revient.</p></div>`;
  let prev = null;
  for (const m of chats[view.ch] || []) {
    const d = new Date(m.ts);
    const time = d.toLocaleTimeString("fr-FR", { hour: "2-digit", minute: "2-digit" });
    const cont = prev && prev.from === m.from && m.ts - prev.ts < 5 * 60 * 1000;
    const day = new Date().toDateString() === d.toDateString() ? "Aujourd'hui" : d.toLocaleDateString("fr-FR", { day: "numeric", month: "short" });
    const body = (m.text ? `<div class="text">${esc(m.text)}</div>` : "") +
      (m.img ? `<div class="img-wrap"><img class="chat-img" src="https://img.lanppart.local/${esc(m.img)}?r=${imgRev[m.img] || 0}" loading="lazy" decoding="async" data-img="${esc(m.img)}" onerror="this.classList.add('missing')" alt=""></div>` : "");
    if (cont) {
      h += `<div class="msg cont"><div class="gut">${time}</div><div>${body}</div></div>`;
    } else {
      h += `<div class="msg"><div class="gut">${av({ id: m.from, name: m.name, color: m.color, avatar: avatarOf(m.from) }, 40)}</div><div><div class="head"><span class="author">${esc(m.name)}</span><span class="time">${day} à ${time}</span></div>${body}</div></div>`;
    }
    prev = m;
  }
  box.innerHTML = h;
  if (atBottom || renderMessages._first !== false) box.scrollTop = box.scrollHeight;
  renderMessages._first = false;
}

function renderMembers() {
  const s = me();
  const list = [{ ...s, isMe: true }, ...ST.peers];
  let h = `<div class="cat"><span>En ligne sur le LAN — ${list.length}</span></div>`;
  for (const p of list) {
    const t = teamOf(p.team);
    const where = (t ? `${tdot(t)}${esc(t.name)} · ` : "") + (p.channel ? (hiddenCh(chById(p.channel)) ? "En vocal" : `🔊 ${esc(chName(p.channel))}`) : "Pas en vocal");
    h += `<div class="mem" draggable="true" data-drag-user="${p.id}" data-user="${p.id}">${av(p, 32, "dot")}<div class="col"><div class="nm">${esc(p.name)}${p.isMe ? " (toi)" : ""}</div><div class="sub">${where}</div></div></div>`;
  }
  if (!ST.peers.length) {
    h += `<div class="empty-hint">Personne d'autre détecté pour l'instant. Lance Lanppart Vocal sur les autres PC du même réseau : ils apparaissent ici automatiquement.</div>`;
  }
  $("#members").innerHTML = h;
}

/* ---------------- Mises à jour rapides ---------------- */
function updateDynamic() {
  const s = me();
  const speaking = new Set();
  if (s.speaking) speaking.add(String(s.id));
  for (const p of ST.peers) if (p.speaking) speaking.add(String(p.id));
  $$("[data-sp]").forEach((el) => el.classList.toggle("speaking", speaking.has(el.dataset.sp)));
  $$("[data-spt]").forEach((el) => el.classList.toggle("speaking", speaking.has(el.dataset.spt)));
  $$(".tile [data-sp]").forEach((el) => el.classList.remove("speaking"));

  for (const p of ST.peers) {
    $$(`[data-lat="${p.id}"]`).forEach((el) => (el.textContent = fmtMs(p.latencyMs)));
  }
  const avg = avgLatency();
  const vpLat = $("#vpLat");
  if (vpLat) vpLat.textContent = avg >= 0 ? "≈ " + fmtMs(avg) : "seul dans le salon";
  const hdr = $("#hdrLat");
  if (hdr) hdr.textContent = avg >= 0 ? `Latence moyenne bouche → oreille ≈ ${fmtMs(avg)}` : "En attente d'autres participants";
  const st = $("#selfStatus");
  if (st) st.textContent = s.channel ? (s.transmitting ? "Parle…" : "En vocal") : "En ligne";

  if (settingsOpen) updateSettingsDynamic();
  if (wz) updateWizardDynamic();
}

/* ---------------- Paramètres ---------------- */
const PRESETS = {
  compet: { label: "Compétitif", target: "~15 ms", rec: true, desc: "Son brut, micro exclusif. Le son du jeu reste actif. Le réglage choisi pour la LAN.", v: { codec: "pcm", noiseSuppression: false, exclusiveCapture: true, exclusiveRender: false, jitterBaseMs: 1 } },
  ultra: { label: "Ultra", target: "< 10 ms", desc: "Son brut + micro et sortie en exclusif. Le son des autres applis est coupé sur ce casque.", v: { codec: "pcm", noiseSuppression: false, exclusiveCapture: true, exclusiveRender: true, jitterBaseMs: 1 } },
  quality: { label: "Qualité", target: "~25 ms", desc: "Comme Compétitif + réduction de bruit IA (clavier, ventilos…).", v: { codec: "pcm", noiseSuppression: true, exclusiveCapture: true, exclusiveRender: false, jitterBaseMs: 1 } },
  wifi: { label: "Wi-Fi", target: "~35 ms", desc: "Compressé (Opus) + réduction de bruit + marge anti-coupures.", v: { codec: "opus", noiseSuppression: true, exclusiveCapture: false, exclusiveRender: false, jitterBaseMs: 8 } },
};

const REC_BADGE = `<div class="rec-badge">★ Conseillé par les admins</div>`;
function presetCards(isOn, attr) {
  return `<div class="presets">${Object.entries(PRESETS).map(([k, p]) => `<div class="preset ${p.rec ? "rec" : ""} ${isOn(k, p) ? "on" : ""}" ${attr}="${k}">${p.rec ? REC_BADGE : ""}<div class="t">${p.label}<em>${p.target}</em></div><div class="d">${p.desc}</div></div>`).join("")}</div>`;
}

function setS(values) {
  Object.assign(S, values);
  send({ cmd: "settings", values });
}

function openSettings(tab) {
  settingsOpen = true;
  if (tab) settingsTab = tab;
  if (settingsTab === "text") send({ cmd: "chatStats" });
  send({ cmd: "devices" });
  renderSettings();
  $("#settings").classList.remove("hidden");
}
function closeSettings() {
  settingsOpen = false;
  recKey = false;
  if (me() && me().loopback) send({ cmd: "loopback", value: false });
  $("#settings").classList.add("hidden");
}

function renderSettings() {
  const tabs = [["profile", "Mon profil"], ["voice", "Voix et audio"], ["latency", "Latence et réseau"], ["stats", "Statistiques"], ["text", "Salons textuels"], ["notif", "Notifications"], ["window", "Fenêtre"], ["updates", "Mises à jour"]];
  const nav = `<div class="nav"><div class="nav-inner">
      <div class="cat">Paramètres utilisateur</div>
      ${tabs.slice(0, 1).map(([k, l]) => `<div class="item ${settingsTab === k ? "sel" : ""}" data-tab-sel="${k}">${l}</div>`).join("")}
      <div class="sep"></div><div class="cat">Paramètres de l'appli</div>
      ${tabs.slice(1).map(([k, l]) => `<div class="item ${settingsTab === k ? "sel" : ""}" data-tab-sel="${k}">${l}</div>`).join("")}
      <div class="sep"></div><div class="note" style="padding:0 10px;font-size:12px">Lanppart Vocal ${esc(version)} · vocal 100 % local<br>Aucune télémétrie.</div>
    </div></div>`;
  let c = "";
  if (settingsTab === "profile") c = tabProfile();
  else if (settingsTab === "voice") c = tabVoice();
  else if (settingsTab === "latency") c = tabLatency();
  else if (settingsTab === "updates") c = tabUpdates();
  else if (settingsTab === "text") c = tabText();
  else if (settingsTab === "notif") c = tabNotif();
  else if (settingsTab === "window") c = tabWindow();
  else c = tabStats();
  $("#settings").innerHTML = `${nav}<div class="content"><div class="content-inner">${c}</div>
    <div class="close"><button data-act="closeSettings" title="Fermer">${I.close}</button><small>ÉCHAP</small></div></div>`;
  bindSettings();
  updateSettingsDynamic();
}

function tabProfile() {
  const colors = [...(S.team === "admins" ? [RAINBOW_HEX] : []), "#6d5dfc", "#3b82f6", "#06b6d4", "#10b981", "#84cc16", "#eab308", "#f97316", "#ef4444", "#ec4899", "#a855f7", "#64748b", "#78716c"];
  return `<h2>Mon profil</h2>
    <div class="field"><h3>Pseudo</h3><input class="textin" id="sName" maxlength="32" value="${esc(S.name)}"><div class="note">Visible par tout le monde sur le réseau local.</div></div>
    <div class="field"><h3>Équipe</h3>${teamPicker(S.team, "data-team")}<div class="note">Changer d'équipe remet ton avatar à la couleur de l'équipe.</div></div>
    <div class="field"><h3>Photo de profil</h3>${avatarPicker(S.avatar)}<div class="note">Choisis une image ou importe ta photo (recadrage à l'import). Elle remplace l'initiale de ton pseudo chez tout le monde.</div></div>
    <div class="field"><h3>Couleur de l'avatar</h3><div class="swatches">${colors.map((c) => `<div class="sw ${S.color === c ? "on" : ""}" style="${paint(c)}" data-color="${c}"></div>`).join("")}</div></div>
    <div class="field"><h3>Aperçu</h3><div style="display:flex;align-items:center;gap:12px">${av({ id: "pv", name: S.name, color: S.color, avatar: me() ? me().avatar : null }, 80)}<div style="font-size:20px;font-weight:600;color:var(--header)">${esc(S.name)}</div></div></div>`;
}

function tabText() {
  const st = chatStats;
  return `<h2>Salons textuels</h2>
    <div class="field"><h3>Sur ce PC</h3>
      <div style="font-size:16px;color:var(--header)">${st ? `${st.messages} message${st.messages > 1 ? "s" : ""} · ${st.images} image${st.images > 1 ? "s" : ""} (${st.imagesMb} Mo)` : "…"}</div>
      <div class="note">Les messages et images de #général et du salon de ton équipe sont enregistrés sur chaque PC (3000 derniers messages par salon, images de 10 Mo maximum). Quand un joueur revient, son appli récupère auprès des autres ce qu'il a manqué. Tant qu'un PC garde son historique, rien n'est perdu, même si tout le monde éteint.</div></div>
    <div class="hr"></div>
    <div class="field"><button class="btn red" data-act="clearChat">Vider le cache des salons textuels</button>
      <div class="note">Efface les messages et images de ce PC uniquement. Les anciens messages ne sont pas re-téléchargés depuis les autres PC.</div></div>`;
}

function tabNotif() {
  return `<h2>Notifications</h2>
    <div class="switch-row"><div class="txt"><div class="ttl">Bulle quand quelqu'un rejoint mon salon vocal</div>
      <div class="note">Petite bulle en bas à droite, au-dessus des autres applis, seulement quand Lanppart Vocal n'est pas au premier plan.</div></div>
      <button class="switch ${S.notifyJoin ? "on" : ""}" data-sw="notifyJoin"></button></div>
    <div class="switch-row"><div class="txt"><div class="ttl">Bulle pour les messages</div>
      <div class="note">Seulement dans les salons textuels où tu as déjà écrit.</div></div>
      <button class="switch ${S.notifyChat ? "on" : ""}" data-sw="notifyChat"></button></div>
    <div class="switch-row"><div class="txt"><div class="ttl">Sons</div>
      <div class="note">Un son quand quelqu'un rejoint ou quitte ton salon vocal, un pour les messages et un spécial quand un Admin écrit. Joués dans ton casque avec la voix (aussi en sortie exclusive), coupés en mode sourdine.</div></div>
      <button class="switch ${S.notifySounds ? "on" : ""}" data-sw="notifySounds"></button></div>
    <div style="display:flex;gap:8px;flex-wrap:wrap"><button class="btn grey" data-act="testJoin">Tester : arrivée</button><button class="btn grey" data-act="testLeave">Tester : départ</button><button class="btn grey" data-act="testText">Tester : message</button><button class="btn grey" data-act="testAdmin">Tester : message admin</button></div>
    <div class="hr"></div>
    <div class="note">Conçu pour ne rien coûter en jeu : la bulle est une fenêtre Windows classique, sans transparence ni animation, qui ne prend jamais le focus et disparaît au bout de 5 s. Les sons sont chargés une fois au démarrage et mélangés dans le flux audio existant, sans latence ajoutée. Les bulles ne passent pas par-dessus un jeu en plein écran exclusif (limite de Windows) ; en plein écran fenêtré, elles apparaissent.</div>`;
}

function tabWindow() {
  return `<h2>Fenêtre</h2>
    <div class="switch-row"><div class="txt"><div class="ttl">La croix range Lanppart Vocal dans les icônes cachées</div>
      <div class="note">Comme Discord : cliquer sur la croix (ou Alt+F4) ferme la fenêtre et l'enlève de la barre des tâches, mais le vocal continue de tourner. L'appli reste accessible par son icône dans les icônes cachées (flèche ^ à côté de l'horloge) : clic pour la rouvrir, clic droit pour couper le micro ou quitter. Désactivé, la croix quitte l'appli.</div></div>
      <button class="switch ${S.closeToTaskbar ? "on" : ""}" data-sw="closeToTaskbar"></button></div>
    <div class="switch-row ${S.closeToTaskbar ? "" : "dis"}"><div class="txt"><div class="ttl">Prévenir quand la croix ne quitte pas</div>
      <div class="note">Affiche un message quand la croix range l'appli dans les icônes cachées au lieu de la quitter.</div></div>
      <button class="switch ${S.closeHint ? "on" : ""}" data-sw="closeHint" ${S.closeToTaskbar ? "" : "disabled"}></button></div>
    <div class="hr"></div>
    <div class="field"><button class="btn red" data-act="quitApp">Quitter Lanppart Vocal</button>
      <div class="note">Ferme vraiment l'appli et coupe le vocal. Tu peux aussi faire clic droit sur l'icône Lanppart Vocal dans les icônes cachées → « Quitter Lanppart Vocal ».</div></div>`;
}

/* Popup affiché quand la croix réduit au lieu de fermer. */
function openCloseHint() {
  const d = $("#dialog");
  d.innerHTML = `<div class="modal"><div class="body"><h2>Lanppart Vocal reste ouvert</h2>
    <p class="dlg-text">Lanppart Vocal va se ranger dans les <b>icônes cachées</b> (flèche ^ à côté de l'horloge) : le vocal continue de tourner.<br>Clic sur l'icône pour rouvrir, clic droit → <b>Quitter</b> pour fermer vraiment.<br>Tu peux changer ce comportement dans <b>Paramètres → Fenêtre</b>.</p>
    <label class="dlg-chk"><input type="checkbox" id="hintOff"> Ne plus afficher ce message</label></div>
    <div class="foot"><button class="btn link" data-act="quitApp">Quitter quand même</button><div style="flex:1"></div><button class="btn" data-act="dialogOk" id="hintOk">OK</button></div></div>`;
  d.classList.remove("hidden");
  const remember = () => { if ($("#hintOff") && $("#hintOff").checked) setS({ closeHint: false }); };
  dialogOk = () => { remember(); closeDialog(); send({ cmd: "minimize" }); };
  closeHintQuit = () => { remember(); closeDialog(); send({ cmd: "quit" }); };
  $("#hintOk").focus();
}

function updStatusText() {
  const st = updState && updState.status;
  if (st === "checking") return "Vérification…";
  if (st === "none") return "Tu as la dernière version.";
  if (st === "error") return updState.message;
  return "";
}

function tabUpdates() {
  const st = upd && upd.status;
  const busy = (updState && updState.status === "checking") || st === "downloading";
  const err = updState && updState.status === "error";
  let card = "";
  if (st === "downloading") card = `<h3>Version ${esc(upd.version)}</h3><div>Téléchargement en arrière-plan… ${upd.percent} %</div><div class="note">Débit limité pour ne pas gêner les parties.</div>`;
  else if (st === "ready") card = `<h3>Version ${esc(upd.version)} prête</h3><div>Elle s'installe toute seule au prochain lancement de Lanppart Vocal.</div>
      <div style="display:flex;gap:8px;margin-top:12px"><button class="btn green" data-act="restartNow">Redémarrer maintenant</button><button class="btn link" data-act="updPage">Nouveautés</button></div>`;
  else if (st === "next") card = `<h3>Version ${esc(upd.version)} disponible</h3><div>Elle s'installera au prochain lancement de Lanppart Vocal.</div>
      <div style="display:flex;gap:8px;margin-top:12px"><button class="btn green" data-act="restartNow">Redémarrer maintenant</button><button class="btn link" data-act="updPage">Nouveautés</button></div>`;
  return `<h2>Mises à jour</h2>
    <div class="field"><h3>Version installée</h3><div style="font-size:20px;font-weight:600;color:var(--header)">Lanppart Vocal ${esc(version)}</div></div>
    ${card ? `<div class="field upd-card">${card}</div>` : ""}
    <div class="field"><button class="btn grey" data-act="updCheck" ${busy ? "disabled" : ""}>Rechercher une mise à jour</button>
      <div class="note ${err ? "warn" : ""}" id="updStatus">${esc(updStatusText())}</div></div>
    <div class="hr"></div>
    <div class="switch-row"><div class="txt"><div class="ttl">Mises à jour automatiques</div>
      <div class="note">Comme Discord : au lancement, une nouvelle version est téléchargée et installée toute seule, puis l'appli redémarre. Pendant que l'appli tourne, elle vérifie toutes les 30 min et télécharge en arrière-plan à débit limité ; l'installation se fait au lancement suivant, jamais en pleine partie. Sans internet (normal en LAN), rien ne se passe.</div></div>
      <button class="switch ${S.checkUpdates ? "on" : ""}" data-sw="checkUpdates"></button></div>`;
}

function renderUpdateBar() {
  // Plus de bandeau : les mises à jour s'installent toutes seules (Paramètres > Mises à jour).
  $("#updateBar").classList.add("hidden");
}

function onUpdate(m) {
  if (["downloading", "ready", "next"].includes(m.status)) {
    upd = m;
    if (updState && ["checking", "none", "error"].includes(updState.status)) updState = null;
  } else updState = m;
  renderUpdateBar();
  if (settingsOpen && settingsTab === "updates") renderSettings();
}

function deviceOptions(list, sel) {
  const def = list.find((d) => d.isDefault);
  let h = `<option value="">Par défaut${def ? " — " + esc(def.name) : ""}</option>`;
  for (const d of list) h += `<option value="${esc(d.id)}" ${d.id === sel ? "selected" : ""}>${esc(d.name)}</option>`;
  return h;
}

function tabVoice() {
  const s = me();
  const nsOk = ST.audio.noiseAvailable;
  return `<h2>Voix et audio</h2>
    <div class="row">
      <div><h3>Périphérique d'entrée</h3><select class="select" id="sIn">${deviceOptions(devices.inputs, S.inputDeviceId)}</select></div>
      <div><h3>Périphérique de sortie</h3><select class="select" id="sOut">${deviceOptions(devices.outputs, S.outputDeviceId)}</select></div>
    </div>
    <div class="row">
      <div><h3>Volume d'entrée — <span id="lGain">${Math.round(S.inputGain * 100)} %</span></h3><input type="range" id="sGain" min="0" max="400" step="5" value="${Math.round(S.inputGain * 100)}"></div>
      <div><h3>Volume de sortie — <span id="lVol">${Math.round(S.outputVolume * 100)} %</span></h3><input type="range" id="sVol" min="0" max="200" step="5" value="${Math.round(S.outputVolume * 100)}"></div>
    </div>
    <div class="field"><h3>Test du micro</h3>
      <div style="display:flex;align-items:center;gap:12px"><button class="btn" id="sLoop">${s.loopback ? "Arrêter le test" : "Vérifions"}</button><div style="flex:1"><div class="meter"><div class="fill" id="mFill2"></div></div></div></div>
      <div class="note" id="loopNote">Tu t'entends à travers toute la chaîne (capture → encodage → réseau → tampon → sortie), pour juger la latence réelle.</div>
    </div>
    <div class="hr"></div>
    <div class="field"><h3>Mode d'entrée</h3>
      <div class="radio ${S.inputMode === "vad" ? "on" : ""}" data-mode="vad"><span class="dot"></span>Détection de la voix</div>
      <div class="radio ${S.inputMode === "ptt" ? "on" : ""}" data-mode="ptt"><span class="dot"></span>Appuyer pour parler (push-to-talk)</div>
    </div>
    ${S.inputMode === "vad"
      ? `<div class="field"><h3>Sensibilité de l'entrée — <span id="lThr">${Math.round(S.vadThresholdDb)} dB</span></h3>
          <div class="meter" id="vadMeter"><div class="fill" id="mFill"></div><div class="thr" id="mThr"></div></div>
          <input type="range" id="sThr" min="-90" max="-10" step="1" value="${Math.round(S.vadThresholdDb)}">
          <div class="note">La barre devient verte quand ta voix ouvre le micro. Monte le seuil si le clavier déclenche la transmission.</div></div>`
      : `<div class="row"><div><h3>Raccourci</h3><button class="keycap ${recKey ? "rec" : ""}" id="sKey">${recKey ? "Appuie sur une touche…" : esc(S.pttKeyName)}</button><div class="note">Fonctionne même quand l'appli n'est pas au premier plan (en jeu). Touches de souris latérales acceptées.</div></div>
          <div><h3>Délai de relâchement — <span id="lRel">${Math.round(S.pttReleaseMs)} ms</span></h3><input type="range" id="sRel" min="0" max="500" step="10" value="${Math.round(S.pttReleaseMs)}"></div></div>`}
    <div class="hr"></div>
    <div class="switch-row"><div class="txt"><div class="ttl">Réduction de bruit IA (RNNoise)</div>
      <div class="note">Supprime clavier, souris, ventilateurs et bruits de fond grâce à un réseau de neurones local. Ajoute <b>10 ms</b> de latence.${nsOk ? "" : " <span class='warn'>Module indisponible.</span>"}</div></div>
      <button class="switch ${S.noiseSuppression ? "on" : ""}" id="sNs" ${nsOk ? "" : "disabled"}></button></div>`;
}

function tabLatency() {
  const presetOn = (p) => Object.entries(p.v).every(([k, v]) => S[k] === v);
  return `<h2>Latence et réseau</h2>
    <h3>Profil</h3>
    ${presetCards((k, p) => presetOn(p), "data-preset")}
    ${presetOn(PRESETS.compet) ? "" : `<div class="note warn">Les admins de la LAN conseillent le profil <b>Compétitif</b> : meilleur équilibre latence / confort, le son du jeu reste actif.</div>`}
    <div class="note">Cibles indicatives, bouche → oreille, en LAN filaire, hors latence propre du casque.</div>
    <div class="hr"></div>
    <h3>Budget de latence (estimation en direct)</h3>
    <div class="budget" id="budget"></div>
    <div class="note" id="devNote"></div>
    <div class="hr"></div>
    <div class="switch-row"><div class="txt"><div class="ttl">Micro en mode exclusif</div><div class="note">Accès direct au pilote du micro : ~3 ms au lieu de 10 ms. Les autres applis ne peuvent plus utiliser ce micro pendant ce temps.</div></div><button class="switch ${S.exclusiveCapture ? "on" : ""}" data-sw="exclusiveCapture"></button></div>
    <div class="switch-row"><div class="txt"><div class="ttl">Sortie en mode exclusif</div><div class="note warn">Gain de ~8 ms, mais le son du jeu et des autres applis ne passe plus par ce casque. À réserver à un casque dédié au vocal.</div></div><button class="switch ${S.exclusiveRender ? "on" : ""}" data-sw="exclusiveRender"></button></div>
    <div class="switch-row"><div class="txt"><div class="ttl">Moteur basse latence de Windows</div><div class="note">Utilise les petites périodes du mixeur Windows (IAudioClient3) quand le pilote les accepte.</div></div><button class="switch ${S.lowLatencyEngine ? "on" : ""}" data-sw="lowLatencyEngine"></button></div>
    <div class="row">
      <div><h3>Codec</h3><select class="select" id="sCodec"><option value="pcm" ${S.codec === "pcm" ? "selected" : ""}>Son brut (PCM) — 0 ms, ~0,8 Mbit/s</option><option value="opus" ${S.codec === "opus" ? "selected" : ""}>Opus basse latence — +5 ms, pour le Wi-Fi</option></select></div>
      <div><h3>Débit Opus</h3><select class="select" id="sBitrate" ${S.codec === "opus" ? "" : "disabled"}>${[48000, 64000, 96000, 128000].map((b) => `<option value="${b}" ${S.opusBitrate === b ? "selected" : ""}>${b / 1000} kbit/s</option>`).join("")}</select></div>
    </div>
    <div class="field"><h3>Marge du tampon de réception — <span id="lJit">${S.jitterBaseMs} ms</span></h3><input type="range" id="sJit" min="0" max="20" step="0.5" value="${S.jitterBaseMs}"><div class="note">Point de départ ; la marge s'agrandit toute seule si le réseau a des à-coups, puis redescend.</div></div>`;
}

function tabStats() {
  return `<h2>Statistiques</h2><div id="statsBox"></div>`;
}

function budgetHtml() {
  const a = ST.audio, s = me();
  const cap = a.capture ? a.capture.periodMs : null;
  const ns = S.noiseSuppression && a.noiseAvailable ? 10 : 0;
  const codec = S.codec === "opus" ? 5 : 0;
  const ch = s.channel ? peersIn(s.channel) : [];
  const rtts = ch.map((p) => p.rtt).filter((v) => v >= 0);
  const net = rtts.length ? rtts.reduce((x, y) => x + y, 0) / rtts.length / 2 : 0.2;
  const bufs = ch.map((p) => p.bufferMs).filter((v) => v > 0);
  const jit = bufs.length ? bufs.reduce((x, y) => x + y, 0) / bufs.length : S.jitterBaseMs + (cap || 10) / 2;
  const out = s.rxMs;
  const total = (cap || 0) + ns + codec + net + jit + out;
  const line = (l, v, note = "") => `<div class="line"><span>${l}${note ? ` <span style="color:var(--faint)">· ${note}</span>` : ""}</span><b>${fmtMs(v)}</b></div>`;
  return line("Capture micro", cap ?? -1, a.capture ? (a.capture.exclusive ? "exclusif" : a.capture.lowLatencyEngine ? "partagé basse latence" : "partagé") : "indisponible") +
    line("Réduction de bruit", ns, ns ? "RNNoise" : "désactivée") +
    line("Encodage", codec, S.codec === "opus" ? "Opus 2,5 ms" : "PCM brut") +
    line("Réseau (aller)", net, rtts.length ? "ping mesuré / 2" : "estimation LAN filaire") +
    line("Tampon de réception", jit, bufs.length ? "mesuré" : "estimation") +
    line("Sortie casque", out, a.render ? (a.render.exclusive ? "exclusif" : "partagé") : "indisponible") +
    `<div class="line total"><span>Total estimé</span><b class="${latClass(total)}">${fmtMs(total)}</b></div>`;
}

function updateSettingsDynamic() {
  const s = me();
  if (!s) return;
  // Vu-mètres : -90 dB → 0 %, 0 dB → 100 %
  const pct = (db) => Math.max(0, Math.min(100, ((db + 90) / 90) * 100));
  const f = $("#mFill");
  if (f) { f.style.width = pct(s.inputDb) + "%"; f.classList.toggle("open", s.transmitting || s.inputDb > S.vadThresholdDb); }
  const t = $("#mThr");
  if (t) t.style.left = pct(S.vadThresholdDb) + "%";
  const f2 = $("#mFill2");
  if (f2) { f2.style.width = pct(s.inputDb) + "%"; f2.classList.toggle("open", s.transmitting); }
  const ln = $("#loopNote");
  if (ln && s.loopback) ln.innerHTML = `Test en cours : tu t'entends avec <b>≈ ${fmtMs(s.loopbackMs)}</b> de latence (chaîne complète, réseau local compris).`;
  const b = $("#budget");
  if (b) b.innerHTML = budgetHtml();
  const dn = $("#devNote");
  if (dn) {
    const a = ST.audio;
    let n = [];
    if (a.error) n.push(`<span class="warn">${esc(a.error)}</span>`);
    if (a.capture) n.push(`Micro : ${esc(a.capture.deviceName)} — ${esc(a.capture.format)}, période ${a.capture.periodMs.toFixed(2)} ms.`);
    if (a.render) n.push(`Sortie : ${esc(a.render.deviceName)} — ${esc(a.render.format)}, période ${a.render.periodMs.toFixed(2)} ms.`);
    n.push("Les casques sans fil 2,4 GHz / Bluetooth ajoutent leur propre latence radio, non mesurable ici.");
    dn.innerHTML = n.join("<br>");
  }
  const sb = $("#statsBox");
  if (sb) {
    if (!ST.peers.length) sb.innerHTML = `<div class="note">Aucun autre PC détecté sur le réseau.</div>`;
    else sb.innerHTML = `<table class="stats"><tr><th>Utilisateur</th><th>Salon</th><th>Ping</th><th>Tampon</th><th>Latence</th><th>Codec</th><th>Pertes</th><th>Trous</th></tr>${ST.peers.map((p) =>
      `<tr><td>${esc(p.name)}</td><td>${esc(p.channel || "—")}</td><td>${fmtMs(p.rtt)}</td><td>${fmtMs(p.bufferMs)}</td><td><b class="${latClass(p.latencyMs)}">${fmtMs(p.latencyMs)}</b></td><td>${esc(p.codec)}${p.ns ? " + IA" : ""}</td><td>${p.lost}</td><td>${p.underruns}</td></tr>`).join("")}</table>
      <div class="note">« Latence » = émission de l'autre + réseau + tampon + ta sortie. « Trous » = moments où le tampon s'est vidé en pleine phrase (la marge s'adapte alors).</div>`;
  }
  const loopBtn = $("#sLoop");
  if (loopBtn) loopBtn.textContent = s.loopback ? "Arrêter le test" : "Vérifions";
}

/* ---------------- Photo de profil ---------------- */
function avatarPicker(sel) {
  const custom = sel && !isDefaultAvatar(sel);
  return `<div class="avpick">
    <div class="avopt none ${!sel ? "on" : ""}" data-avatar="" title="Aucune : initiale du pseudo" style="${avStyle(S.color)}">${initial(S.name)}</div>
    ${DEFAULT_AVATARS.map((a) => `<div class="avopt ${sel === a ? "on" : ""}" data-avatar="${a}"><img src="img/avatars/${a}.jpg" alt="" draggable="false"></div>`).join("")}
    ${custom ? `<div class="avopt on" title="Ta photo"><img src="${esc(avatarUrl(sel))}" alt="" draggable="false"></div>` : ""}
    <div class="avopt add" data-act="avatarImport" title="Importer ma photo">${I.plus}</div>
  </div>`;
}
function bindAvatarPicker(root) {
  root.querySelectorAll("[data-avatar]").forEach((el) => el.addEventListener("click", () => {
    const a = el.dataset.avatar;
    send(a ? { cmd: "avatar", def: a } : { cmd: "avatar" });
    S.avatar = a || null;
    if (settingsOpen) renderSettings();
    if (wz) renderWizard();
  }));
}
function importAvatar() {
  const inp = document.createElement("input");
  inp.type = "file";
  inp.accept = "image/png,image/jpeg,image/gif,image/webp";
  inp.addEventListener("change", () => {
    const f = inp.files && inp.files[0];
    if (!f) return;
    if (!/^image\/(png|jpeg|gif|webp)$/.test(f.type)) return toast("Formats acceptés : PNG, JPEG, GIF, WebP.", true);
    if (f.size > 20 * 1024 * 1024) return toast("Image trop lourde (20 Mo maximum).", true);
    openCropper(f);
  });
  inp.click();
}
/** Fenêtre de recadrage : glisser pour déplacer, molette ou curseur pour zoomer ; export 256×256 JPEG. */
function openCropper(file) {
  const url = URL.createObjectURL(file);
  const img = new Image();
  img.onerror = () => { URL.revokeObjectURL(url); toast("Image illisible.", true); };
  img.onload = () => {
    const VIEW = 280, OUT = 256;
    const base = Math.max(VIEW / img.naturalWidth, VIEW / img.naturalHeight); // l'image couvre tout le cercle
    let zoom = 1, x = 0, y = 0; // décalage du centre, en px écran
    let ov = document.getElementById("cropper");
    if (!ov) { ov = document.createElement("div"); ov.id = "cropper"; ov.className = "overlay dim"; document.body.appendChild(ov); }
    ov.innerHTML = `<div class="modal crop"><div class="body"><h2>Recadrer ta photo</h2>
      <p class="dlg-text">Fais glisser l'image pour la placer dans le cercle, zoome avec la molette ou le curseur.</p>
      <div class="crop-stage" id="cropStage"><img id="cropImg" src="${url}" alt="" draggable="false"><div class="crop-mask"></div></div>
      <div class="crop-zoom"><span>−</span><input type="range" id="cropZoom" min="1" max="4" step="0.01" value="1"><span>+</span></div></div>
      <div class="foot"><button class="btn link" id="cropCancel">Annuler</button><button class="btn green" id="cropOk">Enregistrer</button></div></div>`;
    ov.classList.remove("hidden");
    const el = $("#cropImg"), stage = $("#cropStage"), zr = $("#cropZoom");
    const clamp = () => {
      const w = img.naturalWidth * base * zoom, h = img.naturalHeight * base * zoom;
      const mx = (w - VIEW) / 2, my = (h - VIEW) / 2;
      x = Math.max(-mx, Math.min(mx, x)); y = Math.max(-my, Math.min(my, y));
      el.style.width = w + "px"; el.style.height = h + "px";
      el.style.transform = `translate(${(VIEW - w) / 2 + x}px, ${(VIEW - h) / 2 + y}px)`;
    };
    const setZoom = (z) => { const k = Math.max(1, Math.min(4, z)) / zoom; zoom *= k; x *= k; y *= k; zr.value = zoom; clamp(); };
    clamp();
    let drag = null;
    stage.addEventListener("pointerdown", (e) => { drag = { px: e.clientX, py: e.clientY, x, y }; stage.setPointerCapture(e.pointerId); });
    stage.addEventListener("pointermove", (e) => { if (!drag) return; x = drag.x + e.clientX - drag.px; y = drag.y + e.clientY - drag.py; clamp(); });
    stage.addEventListener("pointerup", () => { drag = null; });
    stage.addEventListener("wheel", (e) => { e.preventDefault(); setZoom(zoom * (e.deltaY < 0 ? 1.1 : 1 / 1.1)); }, { passive: false });
    zr.addEventListener("input", () => setZoom(+zr.value));
    const close = () => { ov.classList.add("hidden"); ov.innerHTML = ""; URL.revokeObjectURL(url); };
    $("#cropCancel").addEventListener("click", close);
    $("#cropOk").addEventListener("click", () => {
      const scale = base * zoom; // px écran par px image
      const w = img.naturalWidth * scale, h = img.naturalHeight * scale;
      const left = (VIEW - w) / 2 + x, top = (VIEW - h) / 2 + y;
      const c = document.createElement("canvas");
      c.width = c.height = OUT;
      const g = c.getContext("2d");
      g.imageSmoothingQuality = "high";
      g.fillStyle = "#1e1f22";
      g.fillRect(0, 0, OUT, OUT);
      g.drawImage(img, -left / scale, -top / scale, VIEW / scale, VIEW / scale, 0, 0, OUT, OUT);
      let q = 0.9, data = c.toDataURL("image/jpeg", q);
      while (data.length > 330000 && q > 0.5) { q -= 0.1; data = c.toDataURL("image/jpeg", q); }
      send({ cmd: "avatar", data: data.split(",")[1] || "" });
      close();
    });
  };
  img.src = url;
}

function bindSettings() {
  bindAvatarPicker($("#settings"));
  const on = (id, ev, fn) => { const el = $(id); if (el) el.addEventListener(ev, fn); };
  on("#sName", "change", (e) => { setS({ name: e.target.value }); });
  $$("[data-color]").forEach((el) => el.addEventListener("click", () => { setS({ color: el.dataset.color }); renderSettings(); }));
  $$("[data-team]").forEach((el) => el.addEventListener("click", () => { const t = teamOf(el.dataset.team); setS({ team: t.id, color: t.color }); renderSettings(); }));
  on("#sIn", "change", (e) => setS({ inputDeviceId: e.target.value || null }));
  on("#sOut", "change", (e) => setS({ outputDeviceId: e.target.value || null }));
  on("#sGain", "input", (e) => ($("#lGain").textContent = e.target.value + " %"));
  on("#sGain", "change", (e) => setS({ inputGain: e.target.value / 100 }));
  on("#sVol", "input", (e) => ($("#lVol").textContent = e.target.value + " %"));
  on("#sVol", "change", (e) => setS({ outputVolume: e.target.value / 100 }));
  on("#sLoop", "click", () => send({ cmd: "loopback", value: !me().loopback }));
  $$("[data-mode]").forEach((el) => el.addEventListener("click", () => { setS({ inputMode: el.dataset.mode }); renderSettings(); }));
  on("#sThr", "input", (e) => { $("#lThr").textContent = e.target.value + " dB"; S.vadThresholdDb = +e.target.value; });
  on("#sThr", "change", (e) => setS({ vadThresholdDb: +e.target.value }));
  on("#sKey", "click", () => { recKey = true; renderSettings(); });
  on("#sRel", "input", (e) => ($("#lRel").textContent = e.target.value + " ms"));
  on("#sRel", "change", (e) => setS({ pttReleaseMs: +e.target.value }));
  on("#sNs", "click", () => { setS({ noiseSuppression: !S.noiseSuppression }); renderSettings(); });
  $$("[data-sw]").forEach((el) => el.addEventListener("click", () => { setS({ [el.dataset.sw]: !S[el.dataset.sw] }); renderSettings(); }));
  $$("[data-preset]").forEach((el) => el.addEventListener("click", () => { setS({ ...PRESETS[el.dataset.preset].v }); renderSettings(); toast("Profil « " + PRESETS[el.dataset.preset].label + " » appliqué"); }));
  on("#sCodec", "change", (e) => { setS({ codec: e.target.value }); renderSettings(); });
  on("#sBitrate", "change", (e) => setS({ opusBitrate: +e.target.value }));
  on("#sJit", "input", (e) => ($("#lJit").textContent = e.target.value + " ms"));
  on("#sJit", "change", (e) => setS({ jitterBaseMs: +e.target.value }));
}

function keyName(e) {
  if (e.key === " ") return "Espace";
  if (e.key.length === 1) return e.key.toUpperCase();
  const map = { Control: "Ctrl", Shift: "Maj", Alt: "Alt", CapsLock: "Verr. Maj", Tab: "Tab", Enter: "Entrée", Backspace: "Retour" };
  return map[e.key] || e.key;
}

window.addEventListener("keydown", (e) => {
  if (recKey) {
    e.preventDefault();
    e.stopPropagation();
    if (e.key === "Escape") { recKey = false; renderSettings(); return; }
    recKey = false;
    setS({ pttKey: e.keyCode, pttKeyName: keyName(e) });
    renderSettings();
    return;
  }
  if (e.key === "Escape") {
    if (wz) return;
    if (!$("#ctx").classList.contains("hidden")) return hideCtx();
    if (!$("#dialog").classList.contains("hidden")) return closeDialog();
    if (settingsOpen) return closeSettings();
  }
}, true);

window.addEventListener("mousedown", (e) => {
  if (!recKey) return;
  const map = { 1: [0x04, "Clic molette"], 3: [0x05, "Souris 4"], 4: [0x06, "Souris 5"] };
  if (map[e.button]) {
    e.preventDefault();
    recKey = false;
    setS({ pttKey: map[e.button][0], pttKeyName: map[e.button][1] });
    renderSettings();
  }
}, true);

/* ---------------- Assistant de premier lancement ---------------- */
function openWizard() {
  const cur = Object.entries(PRESETS).find(([, p]) => Object.entries(p.v).every(([k, v]) => S[k] === v));
  wz = { step: 1, name: S.name, team: S.team || null, preset: cur ? cur[0] : "compet" };
  renderWizard();
  $("#welcome").classList.remove("hidden");
}

function wizardGo(step) {
  if (wz.step === 1) wz.name = ($("#wzName").value || "").trim() || wz.name;
  if (wz.step === 3 && me() && me().loopback) send({ cmd: "loopback", value: false });
  wz.step = step;
  if (step === 3) send({ cmd: "devices" });
  renderWizard();
}

function finishWizard() {
  if (wz.step === 1) wz.name = ($("#wzName").value || "").trim() || wz.name;
  if (me() && me().loopback) send({ cmd: "loopback", value: false });
  const t = teamOf(wz.team);
  setS({ name: wz.name, team: t.id, color: t.color, ...PRESETS[wz.preset].v, setupDone: true });
  toast(`Profil « ${PRESETS[wz.preset].label} » appliqué. Tout se change dans les paramètres.`);
  wz = null;
  $("#welcome").classList.add("hidden");
}

function renderWizard() {
  const steps = ["Pseudo", "Équipe", "Périphériques", "Latence"];
  const dots = `<div class="wz-steps">${steps.map((l, i) => `<div class="wz-step ${wz.step === i + 1 ? "on" : wz.step > i + 1 ? "done" : ""}"><span>${i + 1}</span>${l}</div>`).join("")}</div>`;
  let body = "";
  if (wz.step === 1) {
    body = `<h2>Bienvenue sur Lanppart Vocal</h2>
      <p class="wz-lead">Trois réglages rapides et tu es prêt à parler. Tout reste modifiable ensuite dans les paramètres.</p>
      <label for="wzName">Ton pseudo</label>
      <input class="textin" id="wzName" maxlength="32" value="${esc(wz.name)}">
      <label style="margin-top:16px">Ta photo de profil</label>
      ${avatarPicker(S.avatar)}
      <div class="note">Visible par tout le monde sur le réseau local.</div>`;
  } else if (wz.step === 2) {
    body = `<h2>Ton équipe</h2>
      <p class="wz-lead">Ta couleur d'avatar sera celle de l'équipe. Chaque équipe a son salon vocal, qu'elle peut réserver à ses membres.</p>
      ${teamPicker(wz.team, "data-wz-team")}`;
  } else if (wz.step === 3) {
    const looping = me() && me().loopback;
    body = `<h2>Micro et casque</h2>
      <label for="wzIn">Micro</label><select class="select" id="wzIn">${deviceOptions(devices.inputs, S.inputDeviceId)}</select>
      <label for="wzOut" style="margin-top:16px">Sortie (casque)</label><select class="select" id="wzOut">${deviceOptions(devices.outputs, S.outputDeviceId)}</select>
      <label style="margin-top:16px">Niveau du micro</label>
      <div class="meter"><div class="fill" id="wzFill"></div></div>
      <div class="note">Parle : la barre doit bouger. Sinon, choisis un autre micro.</div>
      <div style="display:flex;align-items:center;gap:12px;margin-top:12px"><button class="btn grey" id="wzLoop">${looping ? "Arrêter" : "M'écouter"}</button>
      <div class="note" style="margin:0">Tu t'entends dans le casque à travers toute la chaîne.</div></div>`;
  } else {
    body = `<h2>Profil de latence</h2>
      <p class="wz-lead">Les admins de la LAN conseillent <b>Compétitif</b> : c'est le réglage prévu pour la LAN. Ne change que si tu sais pourquoi.</p>
      ${presetCards((k) => wz.preset === k, "data-wz-preset")}
      <div class="note">Prends <b>Wi-Fi</b> seulement si ton PC n'est pas branché en câble.</div>`;
  }
  const back = wz.step > 1 ? `<button class="btn link" id="wzBack">Retour</button>` : "";
  const next = wz.step < 4 ? `<button class="btn" id="wzNext" ${wz.step === 2 && !wz.team ? "disabled" : ""}>Suivant</button>` : `<button class="btn green" id="wzDone">C'est parti</button>`;
  $("#welcome").innerHTML = `<div class="modal wz"><div class="body">${dots}${body}</div><div class="foot">${back}<div style="flex:1"></div>${next}</div></div>`;

  const on = (id, ev, fn) => { const el = $(id); if (el) el.addEventListener(ev, fn); };
  on("#wzNext", "click", () => wizardGo(wz.step + 1));
  on("#wzBack", "click", () => wizardGo(wz.step - 1));
  on("#wzDone", "click", finishWizard);
  on("#wzName", "keydown", (e) => { if (e.key === "Enter") wizardGo(2); });
  on("#wzName", "input", (e) => { wz.name = e.target.value.trim() || wz.name; });
  bindAvatarPicker($("#welcome"));
  on("#wzIn", "change", (e) => setS({ inputDeviceId: e.target.value || null }));
  on("#wzOut", "change", (e) => setS({ outputDeviceId: e.target.value || null }));
  on("#wzLoop", "click", () => send({ cmd: "loopback", value: !(me() && me().loopback) }));
  $$("[data-wz-team]").forEach((el) => el.addEventListener("click", () => { wz.team = el.dataset.wzTeam; renderWizard(); }));
  $$("[data-wz-preset]").forEach((el) => el.addEventListener("click", () => { wz.preset = el.dataset.wzPreset; renderWizard(); }));
  if (wz.step === 1) { const i = $("#wzName"); i.focus(); i.select(); }
  updateWizardDynamic();
}

function updateWizardDynamic() {
  const s = me();
  if (!s) return;
  const f = $("#wzFill");
  if (f) { f.style.width = Math.max(0, Math.min(100, ((s.inputDb + 90) / 90) * 100)) + "%"; f.classList.toggle("open", s.inputDb > S.vadThresholdDb); }
  const b = $("#wzLoop");
  if (b) b.textContent = s.loopback ? "Arrêter" : "M'écouter";
}

/* ---------------- Dialogue "créer un salon" ---------------- */
function openDialog({ title, label, value = "", text, ok, okClass = "", onOk }) {
  const d = $("#dialog");
  d.innerHTML = `<div class="modal"><div class="body"><h2>${esc(title)}</h2>
    ${text ? `<p class="dlg-text">${text}</p>` : ""}
    ${label ? `<label for="dlgIn">${esc(label)}</label><input class="textin" id="dlgIn" maxlength="40" value="${esc(value)}" style="background:var(--bg-rail)">` : ""}</div>
    <div class="foot"><button class="btn link" data-act="closeDialog">Annuler</button><button class="btn ${okClass}" data-act="dialogOk">${esc(ok)}</button></div></div>`;
  d.classList.remove("hidden");
  dialogOk = () => { const i = $("#dlgIn"); closeDialog(); onOk(i ? i.value.trim() : null); };
  const inp = $("#dlgIn");
  if (inp) {
    inp.focus();
    inp.select();
    inp.addEventListener("keydown", (e) => { if (e.key === "Enter") dialogOk(); });
  }
}
function openNewChannel() {
  openDialog({ title: "Créer un salon vocal", label: "Nom du salon", ok: "Créer le salon", onOk: (v) => v && send({ cmd: "createChannel", name: v }) });
}
function closeDialog() { $("#dialog").classList.add("hidden"); dialogOk = null; closeHintQuit = null; }

/* ---------------- Menu contextuel utilisateur ---------------- */
function showCtx(id, x, y) {
  const s = me();
  const ctx = $("#ctx");
  if (String(s.id) === String(id)) {
    ctx.innerHTML = `<div class="ttl">${esc(s.name)}</div>
      <div class="it" data-act="settings" data-tab="profile">Modifier le profil</div>
      <div class="it" data-act="settings" data-tab="voice">Paramètres voix</div>`;
  } else {
    const p = ST.peers.find((q) => String(q.id) === String(id));
    if (!p) return;
    ctx.innerHTML = `<div class="ttl">${esc(p.name)}</div>
      <div class="lbl">Volume de l'utilisateur — <span id="cVolL">${Math.round(p.volume * 100)} %</span></div>
      <div class="range"><input type="range" id="cVol" min="0" max="200" step="5" value="${Math.round(p.volume * 100)}"></div>
      <div class="sep"></div>
      <div class="it" id="cMute">Rendre muet (pour moi) <span class="chk ${p.localMute ? "on" : ""}">${p.localMute ? "✓" : ""}</span></div>
      <div class="sep"></div>
      <div class="lbl">Ping ${fmtMs(p.rtt)} · latence ≈ ${fmtMs(p.latencyMs)}</div>`;
    $("#cVol").addEventListener("input", (e) => { $("#cVolL").textContent = e.target.value + " %"; send({ cmd: "peerVolume", id: p.id, value: e.target.value / 100 }); });
    $("#cMute").addEventListener("click", () => { send({ cmd: "peerMute", id: p.id, value: !p.localMute }); hideCtx(); });
  }
  placeCtx(x, y);
}
function placeCtx(x, y) {
  const ctx = $("#ctx");
  ctx.classList.remove("hidden");
  const w = ctx.offsetWidth, h = ctx.offsetHeight;
  ctx.style.left = Math.min(x, innerWidth - w - 8) + "px";
  ctx.style.top = Math.min(y, innerHeight - h - 8) + "px";
}
function hideCtx() { $("#ctx").classList.add("hidden"); }

/* ---------------- Images des salons textuels ---------------- */
function sendImageFile(file, ch) {
  if (!/^image\/(png|jpeg|gif|webp)$/.test(file.type)) return toast("Formats acceptés : PNG, JPEG, GIF, WebP.", true);
  if (file.size > 10 * 1024 * 1024) return toast("Image trop lourde (10 Mo maximum).", true);
  const r = new FileReader();
  r.onload = () => send({ cmd: "image", ch, data: String(r.result).split(",")[1] || "" });
  r.readAsDataURL(file);
}
function openLightbox(src) {
  const d = $("#dialog");
  d.innerHTML = `<img class="lightbox" src="${esc(src)}" data-act="closeLightbox" alt="">`;
  d.classList.remove("hidden");
  dialogOk = null;
}
// Glisser un fichier image dans un salon textuel ; ailleurs, on bloque l'ouverture du fichier.
document.addEventListener("dragover", (e) => {
  if (dragUser || !e.dataTransfer || ![...e.dataTransfer.types].includes("Files")) return;
  e.preventDefault();
  e.dataTransfer.dropEffect = view.type === "text" ? "copy" : "none";
});
document.addEventListener("drop", (e) => {
  if (dragUser || !e.dataTransfer || !e.dataTransfer.files.length) return;
  e.preventDefault();
  if (view.type !== "text") return;
  const f = [...e.dataTransfer.files].find((x) => x.type.startsWith("image/"));
  if (f) sendImageFile(f, view.ch);
});

/* ---------------- Gestion des salons (clic droit) ---------------- */
function showChCtx(id, x, y) {
  const c = chById(id);
  if (!c) return;
  const myTeam = teamOf(S.team);
  const isGeneral = c.id === "general";
  let lock = "";
  if (c.lockTeam) lock = `<div class="it" data-cact="unlock">Déverrouiller</div>`;
  else if (!isGeneral) lock = `<div class="it" data-cact="lock">${myTeam ? `Réserver à l'équipe ${esc(myTeam.name)}` : "Réserver à mon équipe"}</div>`;
  const ctx = $("#ctx");
  ctx.innerHTML = `<div class="ttl">${esc(c.name)}</div>
    <div class="it" data-cact="rename">Renommer</div>${lock}
    ${isGeneral ? "" : `<div class="sep"></div><div class="it red" data-cact="delete">Supprimer le salon</div>`}`;
  $$("[data-cact]", ctx).forEach((el) => el.addEventListener("click", () => {
    hideCtx();
    const a = el.dataset.cact;
    if (a === "rename") openDialog({ title: "Renommer le salon", label: "Nom du salon", value: c.name, ok: "Renommer", onOk: (v) => v && v !== c.name && send({ cmd: "renameChannel", id: c.id, name: v }) });
    else if (a === "lock") send({ cmd: "lockChannel", id: c.id, value: true });
    else if (a === "unlock") send({ cmd: "lockChannel", id: c.id, value: false });
    else if (a === "delete") openDialog({ title: "Supprimer le salon", text: `Supprimer <b>${esc(c.name)}</b> pour tout le monde ? Les joueurs qui sont dedans retournent dans Général.`, ok: "Supprimer", okClass: "red", onOk: () => send({ cmd: "deleteChannel", id: c.id }) });
  }));
  placeCtx(x, y);
}

/* ---------------- Glisser-déposer des joueurs dans les salons ---------------- */
function clearDrop() { $$(".drop-on").forEach((el) => el.classList.remove("drop-on")); }
document.addEventListener("dragstart", (e) => {
  const u = e.target.closest && e.target.closest("[data-drag-user]");
  if (!u) return;
  dragUser = u.dataset.dragUser;
  e.dataTransfer.setData("text/plain", dragUser);
  e.dataTransfer.effectAllowed = "move";
  hideCtx();
});
document.addEventListener("dragend", () => { dragUser = null; clearDrop(); });
document.addEventListener("dragover", (e) => {
  const t = dragUser && e.target.closest && e.target.closest("[data-drop-ch]");
  $$(".drop-on").forEach((el) => { if (el !== t) el.classList.remove("drop-on"); });
  if (!t) return;
  e.preventDefault();
  e.dataTransfer.dropEffect = "move";
  t.classList.add("drop-on");
});
document.addEventListener("drop", (e) => {
  const t = dragUser && e.target.closest && e.target.closest("[data-drop-ch]");
  if (!t) return;
  e.preventDefault();
  const c = chById(t.dataset.dropCh), u = userById(dragUser);
  dragUser = null;
  clearDrop();
  if (!c || !u || u.channel === c.id) return;
  if (c.lockTeam && c.lockTeam !== u.team) return toast(`${c.name} est réservé à l'équipe ${teamOf(c.lockTeam).name}.`, true);
  if (String(u.id) === String(me().id)) view = { type: "voice", ch: c.id };
  send({ cmd: "move", user: Number(u.id), channel: c.id });
});

/* ---------------- Événements globaux ---------------- */
document.addEventListener("click", (e) => {
  if (!e.target.closest("#ctx")) hideCtx();
  const im = e.target.closest("img[data-img]");
  if (im && !im.classList.contains("missing")) { openLightbox(im.src); return; }
  const t = e.target.closest("[data-act],[data-voice],[data-text],[data-voice-join],[data-tab-sel]");
  if (!t) return;
  if (t.dataset.tabSel) { settingsTab = t.dataset.tabSel; recKey = false; if (settingsTab === "text") send({ cmd: "chatStats" }); renderSettings(); return; }
  if (t.dataset.text) { view = { type: "text", ch: t.dataset.text }; renderAll(); return; }
  if (t.dataset.voice) {
    const ch = t.dataset.voice;
    view = { type: "voice", ch };
    if (me().channel !== ch && canJoin(chById(ch))) send({ cmd: "join", channel: ch });
    renderAll();
    return;
  }
  if (t.dataset.voiceJoin) { send({ cmd: "join", channel: t.dataset.voiceJoin }); return; }
  const s = me();
  switch (t.dataset.act) {
    case "mute": send({ cmd: "mute", value: !s.muted }); break;
    case "deafen": send({ cmd: "deafen", value: !s.deafened }); break;
    case "leave": send({ cmd: "leave" }); break;
    case "settings": hideCtx(); openSettings(t.dataset.tab); break;
    case "closeSettings": closeSettings(); break;
    case "newch": openNewChannel(); break;
    case "dialogOk": if (dialogOk) dialogOk(); break;
    case "clearChat":
      openDialog({ title: "Vider le cache des salons textuels", text: "Efface de <b>ce PC</b> tous les messages et images des salons textuels. Les autres PC gardent les leurs, mais ces anciens messages ne reviendront plus ici.", ok: "Vider le cache", okClass: "red", onOk: () => send({ cmd: "clearChat" }) });
      break;
    case "testJoin": send({ cmd: "testNotify", kind: "join" }); break;
    case "testText": send({ cmd: "testNotify", kind: "message" }); break;
    case "testLeave": send({ cmd: "testNotify", kind: "leave" }); break;
    case "testAdmin": send({ cmd: "testNotify", kind: "admin" }); break;
    case "closeLightbox": closeDialog(); break;
    case "closeDialog": closeDialog(); break;
    case "restartNow": send({ cmd: "restartNow" }); break;
    case "quitApp": if (closeHintQuit) closeHintQuit(); else send({ cmd: "quit" }); break;
    case "avatarImport": importAvatar(); break;
    case "updPage": send({ cmd: "openUpdatePage" }); break;
    case "updCheck": send({ cmd: "checkUpdate" }); break;
    case "updDismiss": updDismissed = true; renderUpdateBar(); break;
  }
});

document.addEventListener("contextmenu", (e) => {
  const u = e.target.closest("[data-user]");
  const ch = e.target.closest("[data-voice]");
  e.preventDefault();
  if (u) showCtx(u.dataset.user, e.clientX, e.clientY);
  else if (ch) showChCtx(ch.dataset.voice, e.clientX, e.clientY);
  else hideCtx();
});

/* ---------------- Messages de l'hôte ---------------- */
function onState(state) {
  const firstState = !ST;
  ST = state;
  if (firstState && ST.self.channel) view = { type: "voice", ch: ST.self.channel };
  if (view.type === "voice" && !chById(view.ch)) view = ST.self.channel ? { type: "voice", ch: ST.self.channel } : { type: "text", ch: "général" };
  const k = structKey();
  if (k !== lastKey) { lastKey = k; renderAll(); }
  else updateDynamic();
}

if (host) {
  host.addEventListener("message", (ev) => {
    let m;
    try { m = JSON.parse(ev.data); } catch { return; }
    switch (m.type) {
      case "init":
        S = m.settings; devices = m.devices; chats = m.chats || {};
        version = m.version || "";
        teams = m.teams || [];
        if (m.updatedFrom) setTimeout(() => toast(`Lanppart Vocal mis à jour : ${m.updatedFrom} → ${version}`), 600);
        lastKey = "";
        onState(m.state);
        if (m.state.audio.error) toast(m.state.audio.error, true);
        if (!S.setupDone || !S.team) {
          openWizard();
          // Diagnostic : --ui-settings=wizard2 ouvre directement l'étape 2.
          if (/^wizard[1-4]$/.test(m.openSettings || "")) { wz.step = +m.openSettings[6]; if (wz.step === 3) send({ cmd: "devices" }); renderWizard(); }
        } else if (/^chan-/.test(m.openSettings || "")) { view = { type: "text", ch: m.openSettings.slice(5) }; renderAll(); } // diagnostic
        else if (m.openSettings === "crop") { openSettings("profile"); fetch("img/avatars/d08.jpg").then((r) => r.blob()).then((b) => openCropper(new File([b], "photo.jpg", { type: "image/jpeg" }))); } // diagnostic
        else if (m.openSettings) openSettings(m.openSettings);
        break;
      case "state": if (S) onState(m.state); break;
      case "chat":
      case "chatBatch": {
        const list = m.type === "chat" ? [m.message] : m.messages;
        const ch = m.type === "chat" ? m.message.ch : m.ch;
        addMessages(ch, list);
        const fromOthers = list.filter((x) => String(x.from) !== String(me().id));
        if (view.type === "text" && view.ch === ch) renderMessages();
        else if (fromOthers.length) {
          unread.add(ch);
          renderChannels();
          const x = fromOthers[fromOthers.length - 1];
          toast(fromOthers.length > 1 ? `${fromOthers.length} nouveaux messages dans #${textName(ch)}` : `#${textName(ch)} — ${x.name} : ${(x.text || "📷 Image").slice(0, 80)}`);
        }
        break;
      }
      case "chats": chats = m.chats || {}; renderAll(); break;
      case "image":
        imgRev[m.name] = (imgRev[m.name] || 0) + 1;
        if (view.type === "text") renderMessages();
        break;
      case "chatStats": chatStats = m; if (settingsOpen && settingsTab === "text") renderSettings(); break;
      case "settings":
        S = m.settings;
        if (settingsOpen && !recKey) {
          const focused = document.activeElement && document.activeElement.id;
          if (focused !== "sName") renderSettings();
        }
        if (ST && ST.audio.error) toast(ST.audio.error, true);
        break;
      case "devices":
        devices = m.devices;
        if (settingsOpen && settingsTab === "voice") renderSettings();
        if (wz && wz.step === 3) renderWizard();
        break;
      case "error": toast(m.message, true); break;
      case "update": onUpdate(m); break;
      case "toast": toast(m.message); break;
      case "closeHint": openCloseHint(); break;
    }
  });
  send({ cmd: "ready" });
}
