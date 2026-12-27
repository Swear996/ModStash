"use strict";
const TOKEN = new URLSearchParams(location.search).get("t") || "";
const $ = (s, el = document) => el.querySelector(s);
const $$ = (s, el = document) => [...el.querySelectorAll(s)];
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const fmtN = n => n >= 1e6 ? (n / 1e6).toFixed(1) + "M" : n >= 1e3 ? (n / 1e3).toFixed(1).replace(".0", "") + "k" : String(n ?? 0);
const fmtSize = b => !b ? "" : b >= 1073741824 ? (b / 1073741824).toFixed(1) + " GB" : b >= 1048576 ? (b / 1048576).toFixed(1) + " MB" : Math.round(b / 1024) + " KB";
const fmtDate = d => d ? new Date(d).toLocaleDateString("en-GB") : "";
const fmtTime = d => d ? new Date(d).toLocaleString("en-GB") : "";

const ICONS = {
  folder: '<path d="M3 6.5A1.5 1.5 0 0 1 4.5 5h4l2 2h9A1.5 1.5 0 0 1 21 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z"/>',
  play: '<path d="M7 5v14l11-7z" fill="currentColor"/>',
  puzzle: '<path d="M10 3a2 2 0 0 1 4 0v2h4v4h-2a2 2 0 0 0 0 4h2v4h-4v-2a2 2 0 0 0-4 0v2H6v-4H4a2 2 0 0 1 0-4h2V5h4z"/>',
  undo: '<path d="M9 14 4 9l5-5"/><path d="M4 9h10a6 6 0 0 1 0 12h-3"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/>',
  refresh: '<path d="M20 11a8 8 0 1 0-2.3 5.7"/><path d="M20 4v7h-7"/>',
  dl: '<path d="M12 4v11m0 0-4.5-4.5M12 15l4.5-4.5"/><path d="M5 19h14"/>',
  thumb: '<path d="M7 11v9H4v-9h3z"/><path d="M7 11l4-7c1.5 0 2.5 1 2.5 2.5V10h5a2 2 0 0 1 2 2.3l-1.2 6A2 2 0 0 1 17.3 20H7"/>',
  heart: '<path d="M12 20s-7-4.4-9-8.6C1.6 8.4 3.5 5 7 5c2 0 3.3 1 5 3 1.7-2 3-3 5-3 3.5 0 5.4 3.4 4 6.4C19 15.6 12 20 12 20z"/>',
  left: '<path d="m15 18-6-6 6-6"/>', right: '<path d="m9 18 6-6-6-6"/>',
  upload: '<path d="M12 16V4"/><path d="m6 10 6-6 6 6"/><path d="M4 20h16"/>',
  download: '<path d="M12 4v12"/><path d="m6 10 6 6 6-6"/><path d="M4 20h16"/>',
  sparkle: '<path d="M12 3v4M12 17v4M3 12h4M17 12h4M6 6l2.5 2.5M15.5 15.5 18 18M6 18l2.5-2.5M15.5 8.5 18 6"/>',
  x: '<path d="M6 6l12 12M18 6 6 18"/>',
  "check-circle": '<circle cx="12" cy="12" r="9"/><path d="m8 12 3 3 5-6"/>',
  "x-circle": '<circle cx="12" cy="12" r="9"/><path d="m9 9 6 6M15 9l-6 6"/>',
  up: '<circle cx="12" cy="12" r="9"/><path d="m8 12 4-4 4 4M12 8v8"/>',
  trash: '<path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13"/>',
  link: '<path d="M14 4h6v6M20 4l-9 9"/><path d="M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5"/>',
  info: '<circle cx="12" cy="12" r="9"/><path d="M12 11v6M12 7.5v.5"/>',
  warn: '<path d="M12 3 2 20h20z"/><path d="M12 10v4M12 17v.5"/>',
  edit: '<path d="M4 20h4L19 9l-4-4L4 16z"/><path d="m13 7 4 4"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  check: '<path d="m5 12 5 5 9-10"/>',
  chain: '<path d="M10 14a4 4 0 0 0 5.66 0l3-3a4 4 0 0 0-5.66-5.66l-1 1"/><path d="M14 10a4 4 0 0 0-5.66 0l-3 3a4 4 0 0 0 5.66 5.66l1-1"/>',
  cards: '<rect x="4" y="4" width="7" height="7" rx="1"/><rect x="13" y="4" width="7" height="7" rx="1"/><rect x="4" y="13" width="7" height="7" rx="1"/><rect x="13" y="13" width="7" height="7" rx="1"/>',
  list: '<path d="M4 6h16M4 12h16M4 18h16"/>',
  layers: '<path d="m12 3 9 5-9 5-9-5z"/><path d="m3 13 9 5 9-5"/>',
  chat: '<path d="M4 5h16v11H9l-5 4z"/><path d="M8 9h8M8 12h5"/>',
  sliders: '<path d="M4 6h10M18 6h2M4 12h4M12 12h8M4 18h12M20 18h0"/><circle cx="16" cy="6" r="2"/><circle cx="10" cy="12" r="2"/><circle cx="18" cy="18" r="2"/>',
  cloud: '<path d="M7 18h10.5a4.5 4.5 0 0 0 .6-8.96A6 6 0 0 0 6.4 10.1 4 4 0 0 0 7 18z"/>',
  stop: '<rect x="6" y="6" width="12" height="12" rx="2.5" fill="currentColor" stroke="none"/>',
  sync: '<path d="M20 11a8 8 0 0 0-14.6-4.4L4 8m0-4v4h4M4 13a8 8 0 0 0 14.6 4.4L20 16m0 4v-4h-4"/>',
  game: '<path d="M6.5 8h11a4 4 0 0 1 3.9 4.9l-1 4.4a2.3 2.3 0 0 1-3.9 1.1L14 16h-4l-2.5 2.4a2.3 2.3 0 0 1-3.9-1.1l-1-4.4A4 4 0 0 1 6.5 8zM8 11v3M6.5 12.5h3M15.5 12h.01M17.5 14h.01"/>',
  server: '<rect x="4" y="4" width="16" height="7" rx="1.5"/><rect x="4" y="13" width="16" height="7" rx="1.5"/><path d="M8 7.5h.01M8 16.5h.01"/>',
  doc: '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5M9 13h6M9 17h6"/>',
  shield: '<path d="M12 3l7 3v5c0 4.5-3 8.3-7 10-4-1.7-7-5.5-7-10V6z"/><path d="M9 12l2 2 4-4"/>',
  swap: '<path d="M7 7h12l-3-3M17 17H5l3 3"/>',
  key: '<circle cx="8" cy="15" r="4"/><path d="M11 12l9-9M17 6l3 3M14 9l2 2"/>',
  disk: '<ellipse cx="12" cy="6" rx="8" ry="3"/><path d="M4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3"/>',
  copy: '<rect x="8" y="8" width="12" height="12" rx="2"/><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2"/>',
  lifebuoy: '<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="4"/><path d="m5.6 5.6 3.6 3.6M14.8 14.8l3.6 3.6M18.4 5.6l-3.6 3.6M9.2 14.8l-3.6 3.6"/>',
};
const icon = n => `<i data-i="${n}"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${ICONS[n] || ""}</svg></i>`;
function hydrateIcons(root = document) {
  $$("i[data-i]", root).forEach(el => { if (!el.firstChild) el.outerHTML = icon(el.dataset.i); });
}

// Pictures from sp-mod.com come from ModStash's own store, which the browser extension fills.
function sitePic(url) {
  return /^https:\/\/files\.sp-mod\.com\/(mods|addons)\//.test(url || "") ? `/api/img?t=${TOKEN}&u=${encodeURIComponent(url)}` : url;
}

async function api(path, opt = {}) {
  const init = { method: opt.method || (opt.body !== undefined ? "POST" : "GET"), headers: { "X-Token": TOKEN } };
  if (opt.body !== undefined) {
    if (opt.raw) init.body = opt.body;
    else { init.body = JSON.stringify(opt.body); init.headers["Content-Type"] = "application/json"; }
  }
  const r = await fetch("/api/" + path, init);
  let data = null;
  try { data = JSON.parse(await r.text(), (k, v) => k === "thumbnail" ? sitePic(v) : v); } catch { }
  if (!r.ok) { const e = new Error(data?.error || ("HTTP " + r.status)); e.url = data?.url; e.code = r.status; throw e; }
  return data;
}

function toast(msg, kind = "", onClick = null) {
  const t = document.createElement("div");
  t.className = "toast " + kind;
  t.textContent = msg;
  if (onClick) { t.style.cursor = "pointer"; t.onclick = () => { t.remove(); onClick(); }; }
  $("#toasts").appendChild(t);
  setTimeout(() => t.remove(), kind === "bad" ? 9000 : 4500);
}
function status(text) { $("#statusText").textContent = text; }
function fail(e) { console.error(e); toast(e.message || String(e), "bad"); status("Error: " + (e.message || e)); }

function thumbHtml(url, name, badgeTL = "", badgeBL = "", onclick = "") {
  const initials = (name || "?").replace(/[^A-Za-z0-9 ]/g, " ").trim().split(/\s+/).slice(0, 2).map(w => w[0]).join("").toUpperCase() || "?";
  let h = 0; for (const c of name || "") h = (h * 31 + c.charCodeAt(0)) % 360;
  const ph = `<div class="ph" style="background:linear-gradient(135deg,hsl(${h},35%,24%),hsl(${(h + 40) % 360},30%,12%))">${esc(initials)}</div>`;
  const img = url ? `<img loading="lazy" referrerpolicy="no-referrer" src="${esc(url)}" alt="" data-ini="${esc(initials)}" data-h="${h}">` : "";
  return `<div class="thumb" ${onclick}>${url ? img : ""}${url ? "" : ph}${badgeTL ? `<span class="badge-tl">${badgeTL}</span>` : ""}${badgeBL ? `<span class="badge-bl">${badgeBL}</span>` : ""}</div>`;
}
document.addEventListener("error", e => {
  const img = e.target;
  if (img.tagName !== "IMG" || !img.closest(".thumb, .cover, .tool-quick")) return;
  if (!img.dataset.viaProxy && /^https:/.test(img.src)) { img.dataset.viaProxy = "1"; img.src = `/api/img?t=${TOKEN}&u=${encodeURIComponent(img.src)}`; return; }
  const src = img.getAttribute("src") || "", later = src.startsWith("/api/img?") ? ` data-pic="${esc(src)}"` : "";
  if (img.closest(".tool-quick")) { img.outerHTML = `<span class="ti-ph"${later}>${icon("play")}</span>`; return; }
  const box = img.parentElement;
  img.remove();
  const h = +img.dataset.h || 210;
  if (!box.querySelector(".ph")) box.insertAdjacentHTML("afterbegin", `<div class="ph"${later} data-ini="${esc(img.dataset.ini || "")}" data-h="${h}" style="background:linear-gradient(135deg,hsl(${h},35%,24%),hsl(${(h + 40) % 360},30%,12%))">${box.classList.contains("cover") ? icon("puzzle") : esc(img.dataset.ini || "?")}</div>`);
}, true);

// New pictures from the extension: fill in the tiles that are still waiting for one.
let picRev = 0;
setInterval(async () => {
  const waiting = document.querySelectorAll("[data-pic]");
  if (!waiting.length || document.hidden) return;
  try {
    const { rev } = await api("pics");
    if (rev === picRev) return;
    picRev = rev;
    waiting.forEach(ph => {
      const img = new Image();
      img.alt = ""; img.dataset.ini = ph.dataset.ini || ""; img.dataset.h = ph.dataset.h || "";
      img.onload = () => ph.replaceWith(img);
      img.src = ph.dataset.pic;
    });
  } catch { }
}, 4000);

function sanitize(html) {
  const doc = new DOMParser().parseFromString(html || "", "text/html");
  doc.querySelectorAll("script,style,iframe,object,embed,form,link,meta").forEach(n => n.remove());
  doc.querySelectorAll("*").forEach(n => {
    [...n.attributes].forEach(a => {
      const v = a.value.trim().toLowerCase();
      if (a.name.startsWith("on") || ((a.name === "href" || a.name === "src") && v.startsWith("javascript:"))) n.removeAttribute(a.name);
    });
    if (n.tagName === "A") { n.setAttribute("data-url", n.getAttribute("href") || ""); n.setAttribute("href", "#"); }
  });
  return doc.body.innerHTML;
}
document.addEventListener("click", e => {
  const a = e.target.closest("[data-url]");
  if (!a) return;
  e.preventDefault();
  const url = a.dataset.url;
  if (/^https?:\/\//.test(url)) api("open", { body: { url } }).catch(fail);
});

const S = {
  state: null, tab: "browse",
  browse: { page: 1, lastPage: 1, total: 0, loading: false },
  addons: { page: 1, lastPage: 1 },
  installed: [], checked: false, recs: null, recFilter: "",
  jobs: [], confirmShown: null,
};

async function loadState() {
  const st = await api("state");
  S.state = st;
  $("#appVersion").textContent = "v" + st.version;
  $("#gamePath").value = st.gamePath || "";
  $("#sptVersion").value = st.settings.sptVersionOverride || "";
  $("#sptVersion").placeholder = st.sptVersion || "unknown";
  $("#instCount").textContent = st.installedCount;
  $("#updBadge").hidden = !st.updates; $("#updBadge").textContent = "↑ " + st.updates;
  if (st.ready && st.checkedUpdates && !S.updNotified) {
    S.updNotified = true;
    if (st.updates) toast(`${st.updates} mod update${st.updates > 1 ? "s" : ""} available – see Installed`, "", () => showTab("installed"));
  }
  if (st.ready && S.installed && !S.instReloading && st.updates !== S.installed.filter(i => i.update).length) {
    S.instReloading = true; loadInstalled().finally(() => S.instReloading = false);
  }
  $("#setupBanner").hidden = !!st.ready;
  renderApp(st.app);
  $("#aboutServer").textContent = (st.serverMods || "").replaceAll("/", "\\");
  const pill = $("#runPill");
  const r = st.running;
  pill.textContent = r.game && r.server ? "● Game and server running" : r.game ? "● Game running" : r.server ? "● Server running" : "● Ready";
  pill.classList.toggle("warn", r.game || r.server);
  $("#favCount").textContent = (st.settings.favorites || []).length;
  $("#sDeps").checked = st.settings.installDependencies;
  $("#sKeepCfg").checked = st.settings.keepConfigs;
  $("#sAuto").checked = st.settings.autoConfirm;
  $("#sKeepDl").checked = st.settings.keepDownloads;
  $("#sBackups").value = st.settings.keepBackups;
  $("#sMakeBak").checked = st.settings.makeBackups !== false;
  $("#sAppUpd").checked = st.settings.checkAppUpdates !== false;
  $("#sBakRow").style.opacity = st.settings.makeBackups === false ? .5 : 1; $("#sBakOff").hidden = st.settings.makeBackups !== false;
  return st;
}

async function saveSettings(patch) {
  const s = Object.assign({}, S.state.settings, patch);
  await api("settings", { body: s });
  await loadState();
}

function showTab(name) {
  S.tab = name;
  $$("#tabs button").forEach(b => b.classList.toggle("active", b.dataset.tab === name));
  $$(".page").forEach(p => p.hidden = p.id !== "page-" + name);
  if (name === "browse") refreshStale();
  if (name === "installed") renderInstalled();
  if (name === "addons" && !$("#aGrid").children.length) loadAddons();
  if (name === "history") loadHistory();
  if (name === "settings") loadLog();
  cloudShown(name === "cloud");
}
$$("#tabs button").forEach(b => b.onclick = () => showTab(b.dataset.tab));

function sptTag(constraint, compatibleHint) {
  if (!constraint) return "";
  const mine = S.state?.sptVersion;
  const ok = compatibleHint ?? (mine ? matchesSpt(constraint, mine) : true);
  const label = ok && mine ? "SPT " + mine : "SPT " + constraint.replace(/[~^>=<\s]+/g, " ").trim().split(" ")[0];
  return `<span class="tag spt ${ok ? "" : "old"}" title="Made for SPT ${esc(constraint)}">${esc(label)}</span>`;
}
function matchesSpt(c, v) {
  const n = s => s.split(".").map(x => parseInt(x) || 0);
  const [a, b, p] = n(v);
  const parts = c.trim().split(/\s+/);
  return parts.every(part => {
    const m = part.match(/^(~|\^|>=|<=|>|<|=)?\s*(\d+)(?:\.(\d+|x))?(?:\.(\d+|x))?/);
    if (!m) return true;
    const op = m[1] || "~", A = +m[2], B = m[3] === undefined || m[3] === "x" ? null : +m[3], P = m[4] === undefined || m[4] === "x" ? null : +m[4];
    const cmp = (A - a) || ((B ?? 0) - b) || ((P ?? 0) - p);
    switch (op) {
      case "~": return A === a && (B === null || B === b) && (P === null || p >= P);
      case "^": return A === a && (B === null || b > B || (b === B && (P === null || p >= P)));
      case ">=": return cmp <= 0; case ">": return cmp < 0; case "<=": return cmp >= 0; case "<": return cmp > 0;
      default: return A === a && (B === null || B === b) && (P === null || P === p);
    }
  });
}

function depChips(needs, requiredBy) {
  const n = (needs || []), r = (requiredBy || []);
  if (!n.length && !r.length) return "";
  const st = { on: ["✓", "installed and enabled"], off: ["off", "installed but disabled – click to enable"], missing: ["missing", "not installed"] };
  const chip = d => `<span class="dchip ${d.state}" ${d.state === "off" && d.key ? `data-denable="${esc(d.key)}"` : ""} title="${esc(d.name)}: ${st[d.state][1]}">${esc(d.name)}<b>${st[d.state][0]}</b></span>`;
  const shown = r.slice(0, 3).map(x => `<span class="${x.enabled ? "" : "muted"}">${esc(x.name)}</span>`).join(", ") + (r.length > 3 ? ` <span class="muted" title="${esc(r.slice(3).map(x => x.name).join(", "))}">+${r.length - 3} more</span>` : "");
  return `<div class="deps">${n.length ? `<span class="dl">${icon("chain")}Needs</span>${n.map(chip).join("")}` : ""}${r.length ? `<span class="dl rb" title="Mods that need this one">Required by</span><span class="rbl">${shown}</span>` : ""}</div>`;
}

function modCard(m, opts = {}) {
  const favs = S.state?.settings.favorites || [];
  const fav = favs.includes(m.id);
  const inst = m.installed;
  let btn;
  if (inst?.update) btn = `<button class="btn btn-accent btn-sm" data-act="install" data-id="${m.id}">${icon("up")}Update ${esc(inst.update)}</button>`;
  else if (inst) btn = `<button class="btn btn-ok btn-sm" data-act="details" data-id="${m.id}">${icon("check-circle")}Installed ${esc(inst.version || "")}</button>`;
  else btn = `<button class="btn btn-accent btn-sm" data-act="install" data-id="${m.id}">${icon("download")}Install</button>`;
  const tags = [sptTag(m.latestSpt), m.category ? `<span class="tag">${esc(m.category)}</span>` : "", m.fika ? `<span class="tag fika">Fika</span>` : "",
    m.featured ? `<span class="tag featured">Featured</span>` : "", m.cheat ? `<span class="tag warn">Cheat</span>` : ""].join("");
  const inner = `
    ${thumbHtml(m.thumbnail, m.name, "", m.fika && !opts.compact ? '<span class="tag fika">Fika Compatible</span>' : "", `data-act="details" data-id="${m.id}"`)}
    <div class="body">
      ${opts.reason ? `<span class="reason">${esc(opts.reason)}</span>` : ""}
      <div class="title"><h3 data-act="details" data-id="${m.id}" title="${esc(m.name)}">${esc(m.name)}</h3>${m.latest ? `<span class="ver">v${esc(m.latest)}</span>` : ""}</div>
      <div class="by">by <b>${esc(m.author)}</b></div>
      <div class="tags">${tags}</div>
      ${opts.compact ? "" : `<div class="teaser">${esc(m.teaser)}</div>`}
      ${depChips(m.deps)}
      <div class="foot"><span class="stat" title="${m.updated ? "updated " + fmtDate(m.updated) : ""}"><span class="st" title="${(m.downloads || 0).toLocaleString()} downloads">${icon("dl")}${fmtN(m.downloads)}</span><span class="st" title="${(m.endorsements || 0).toLocaleString()} endorsements">${icon("thumb")}${fmtN(m.endorsements || 0)}</span></span>
        <button class="btn btn-sm" data-act="details" data-id="${m.id}">Versions</button>${btn}</div>
    </div>
    ${opts.compact ? "" : `<button class="fav ${fav ? "on" : ""}" data-act="fav" data-id="${m.id}" title="Favorite">${icon("heart")}</button>`}`;
  return opts.compact ? `<div class="rec-card">${inner}</div>` : `<div class="card">${inner}</div>`;
}

function bCols() {
  const t = getComputedStyle($("#bGrid")).gridTemplateColumns;
  return $("#bGrid").offsetWidth && /^[\d.]+px/.test(t) ? t.split(" ").length : S.cols || 1;
}
function bPerPage() {
  const v = +$("#bPer").value, c = S.cols = bCols(), o = S.per;
  let n = Math.ceil(v / c) * c;
  if (n > 60) n = Math.floor(60 / c) * c;
  if (o && o !== n && S.browse.page > 1) S.browse.page = Math.min(Math.round((S.browse.page - 1) * o / n) + 1, Math.max(1, Math.ceil(S.browse.total / n)));
  return S.per = n;
}
let colTimer;
new ResizeObserver(() => {
  clearTimeout(colTimer);
  if (S.per && bCols() !== S.cols) colTimer = setTimeout(() => { if (bCols() !== S.cols) loadBrowse(1); }, 300);
}).observe($("#bGrid"));
function browseParams() {
  const p = new URLSearchParams();
  p.set("q", $("#bQuery").value.trim());
  p.set("spt", $("#bSpt").value);
  p.set("category", $("#bCat").value);
  p.set("sort", $("#bSort").value);
  p.set("perPage", bPerPage());
  p.set("page", S.browse.page);
  if ($("#bHideInst").checked) p.set("hideInstalled", "1");
  if ($("#bFika").checked) p.set("fika", "1");
  if ($("#bFav").checked) p.set("ids", (S.state.settings.favorites || []).join(","));
  if (S.browseFresh) { p.set("fresh", "1"); S.browseFresh = false; }
  return p;
}

// Back in ModStash after a few minutes: reload the list quietly, keeping the place.
function refreshStale() {
  if (S.tab !== "browse" || document.hidden || !S.browseAt || Date.now() - S.browseAt < 3 * 60000 || !$("#modalBack").hidden) return;
  S.browseAt = Date.now(); // one try, also when offline
  S.browseFresh = true;
  loadBrowse(1);
}
window.addEventListener("focus", () => setTimeout(refreshStale, 800)); // let the click that brought you back finish first
document.addEventListener("visibilitychange", refreshStale);

let browseSeq = 0;
async function loadBrowse(resetPage) {
  if (!S.state?.ready) { $("#bGrid").innerHTML = ""; $("#bEmpty").hidden = false; $("#bEmpty").textContent = "Choose your SPT game folder above (with EscapeFromTarkov.exe)."; return; }
  if(resetPage===true)S.browse.page = 1;
  const seq = ++browseSeq;
  if(resetPage!==1)$("#bGrid").innerHTML = '<div class="skeleton"></div>'.repeat(6);
  $("#bEmpty").hidden = true;
  status("Loading mods from sp-mod.com …");
  try {
    if ($("#bFav").checked && !(S.state.settings.favorites || []).length) {
      $("#bGrid").innerHTML = ""; $("#bEmpty").hidden = false; $("#bEmpty").textContent = "No favorites yet – click the heart on a mod."; status("Ready"); return;
    }
    const r = await api("mods?" + browseParams());
    if (seq !== browseSeq) return;
    S.browse.lastPage = r.lastPage; S.browse.total = r.total; S.browseAt = Date.now();
    $("#bGrid").innerHTML = r.items.map(m => modCard(m)).join("");
    $("#bEmpty").hidden = r.items.length > 0;
    $("#bEmpty").textContent = "No mods found.";
    $("#bShowing").textContent = `Showing ${r.items.length} of ${r.total} mods`;
    $("#bPage").textContent = `Page ${r.page} of ${Math.max(1, r.lastPage)}`;
    $("#bPrev").disabled = r.page <= 1;
    $("#bNext").disabled = r.page >= r.lastPage;
    status("Ready");
  } catch (e) { if (seq === browseSeq) { if(resetPage!==1)$("#bGrid").innerHTML = ""; fail(e); } }
}    

async function initBrowseFilters() {
  const spt = S.state?.sptVersion;
  const sel = $("#bSpt");
  sel.innerHTML = (spt ? `<option value="installed">Your version (SPT ${esc(spt)})</option>` : "") + `<option value="">All SPT Versions</option>`;
  try {
    const [vers, cats] = await Promise.all([api("spt-versions"), api("categories")]);
    sel.insertAdjacentHTML("beforeend", vers.filter(v => v !== spt).slice(0, 30).map(v => `<option value="${esc(v)}">SPT ${esc(v)}</option>`).join(""));
    $("#bCat").innerHTML = `<option value="0">All Categories</option>` + cats.map(c => `<option value="${c.id}">${esc(c.title)}</option>`).join("");
  } catch (e) { console.warn(e); }
}

["#bSpt", "#bCat", "#bSort", "#bPer", "#bHideInst", "#bFika", "#bFav"].forEach(s => $(s).addEventListener("change", () => loadBrowse(true)));
$("#bQuery").addEventListener("keydown", e => { if (e.key === "Enter") loadBrowse(true); });
let qTimer; $("#bQuery").addEventListener("input", () => { clearTimeout(qTimer); qTimer = setTimeout(() => loadBrowse(true), 450); });
$("#bClear").onclick = () => { $("#bQuery").value = ""; loadBrowse(true); };
$("#bRefresh").onclick = () => { S.browseFresh = true; loadBrowse(false); };
$("#bPrev").onclick = () => { if (S.browse.page > 1) { S.browse.page--; loadBrowse(false); $("main").scrollTop = 0; } };
$("#bNext").onclick = () => { if (S.browse.page < S.browse.lastPage) { S.browse.page++; loadBrowse(false); $("main").scrollTop = 0; } };
document.addEventListener("click", async e => {
  const el = e.target.closest("[data-act]");
  if (!el) return;
  const id = +el.dataset.id;
  switch (el.dataset.act) {
    case "details": openMod(id); break;
    case "addon": openAddon(id); break;
    case "install": installMod(id, 0); break;
    case "fav": {
      const favs = new Set(S.state.settings.favorites || []);
      favs.has(id) ? favs.delete(id) : favs.add(id);
      await saveSettings({ favorites: [...favs] }).catch(fail);
      el.classList.toggle("on", favs.has(id));
      if ($("#bFav").checked) loadBrowse(false);
      break;
    }
  }
});

function detailsAttr(i) {
  const am = /^addon:(\d+)$/.exec(i.key || "");
  if (am) return `data-act="addon" data-id="${am[1]}"`;
  return i.modId ? `data-act="details" data-id="${i.modId}"` : "";
}

function cmpVer(a, b) {
  const p = s => String(s || "").replace(/^v/i, "").split(/[.\-+]/).map(x => /^\d+$/.test(x) ? +x : x);
  const x = p(a), y = p(b);
  for (let i = 0; i < Math.max(x.length, y.length); i++) {
    const u = x[i] ?? 0, v = y[i] ?? 0;
    if (u === v) continue;
    if (typeof u === "number" && typeof v === "number") return u - v;
    return String(u).localeCompare(String(v));
  }
  return 0;
}

async function installMod(modId, versionId, name) {
  try {
    const job = await api("install", { body: { modId, versionId, name } });
    toast(`"${name || job.title}" added to the queue`, "");
    pollJobs(true);
  } catch (e) { fail(e); }
}

function openModal(html) {
  $("#modal").innerHTML = html;
  hydrateIcons($("#modal"));
  $("#modalBack").hidden = false;
}
function closeModal() { $("#modal").classList.remove("wide"); S.cfg = null; $("#modal").onclick = null; $("#modalBack").hidden = true; $("#modal").innerHTML = ""; S.modalJob = null; }
$("#modalBack").addEventListener("mousedown", e => { if (e.target.id === "modalBack" && !S.modalJob) closeModal(); });
document.addEventListener("keydown", e => { if (e.key === "Escape" && !$("#modalBack").hidden && !S.modalJob) closeModal(); });

async function openMod(id) {
  openModal(`<div class="mbody" style="padding:30px"><div class="skeleton" style="min-height:300px"></div></div>`);
  try {
    const m = await api("mod/" + id);
    const inst = m.installed;
    const tags = [m.category ? `<span class="tag">${esc(m.category)}</span>` : "", m.fika ? `<span class="tag fika">Fika Compatible</span>` : "",
      inst ? `<span class="tag fika">Installed ${esc(inst.version || "")}${inst.enabled ? "" : " (disabled)"}</span>` : "", inst?.update ? `<span class="tag accent">Update ${esc(inst.update)}</span>` : (inst && m.versions.find(v => v.compatible) && cmpVer(m.versions.find(v => v.compatible).version, inst.version) > 0 ? `<span class="tag accent">Update ${esc(m.versions.find(v => v.compatible).version)}</span>` : ""),
      m.cheat ? `<span class="tag warn">Cheat mod</span>` : ""].join("");
    const best = m.versions.find(v => v.compatible);
    const newer = inst && best && cmpVer(best.version, inst.version) > 0;
    const vrows = m.versions.map(v => `
      <div class="vrow">
        <span class="v">${esc(v.version)}</span>
        <span class="tag spt ${v.compatible ? "" : "old"}"${v.nearMatch ? ` title="Made for an older ${esc(S.state?.sptVersion || "")} patch of the same SPT line - usually works"` : ""}>SPT ${esc(v.sptConstraint || "?")}${v.nearMatch ? " ~" : ""}</span>
        <details><summary>${fmtDate(v.publishedAt)} · <span class="st">${icon("dl")}${fmtN(v.downloads)}</span>${v.contentLength ? " · " + fmtSize(v.contentLength) : ""}</summary><div class="desc">${sanitize(v.description)}</div></details>
        <button class="btn btn-sm ${v.compatible ? "btn-accent" : ""}" data-iv="${v.id}" data-compat="${v.compatible ? 1 : 0}" data-v="${esc(v.version)}">${icon("download")}${inst && inst.version === v.version ? "Reinstall" : "Install"}</button>
      </div>`).join("");
    openModal(`
      <div class="mhead">
        ${thumbHtml(m.thumbnail, m.name)}
        <div style="flex:1;min-width:0">
          <h2>${esc(m.name)}</h2>
          <div class="by">by <b>${esc(m.author)}</b> · <span class="st">${icon("dl")}${fmtN(m.downloads)}</span> <span class="st">${icon("thumb")}${fmtN(m.endorsements || 0)}</span> · <span class="mono">${esc(m.guid || "")}</span></div>
          <div class="tags" style="margin-top:8px">${tags}</div>
          <div class="teaser" style="margin-top:8px">${esc(m.teaser)}</div>
        </div>
        <button class="icon-btn" id="mClose">${icon("x")}</button>
      </div>
      <div class="mtabs"><button class="on" data-mt="desc">Description</button><button data-mt="vers">Versions (${m.versions.length})</button></div>
      <div class="mbody">
        <div id="mt-desc" class="desc">${sanitize(m.description || m.teaser)}</div>
        <div id="mt-vers" class="vlist" hidden>${vrows || '<div class="muted">No versions.</div>'}</div>
      </div>
      <div class="mfoot">
        ${best ? "" : `<span class="note">No version for your SPT ${esc(S.state.sptVersion || "")}</span>`}
        <span class="grow"></span>
        <button class="btn" data-url="${esc(m.page)}">${icon("link")}Open on sp-mod.com</button>
        ${best ? `<button class="btn btn-accent" id="mInstall">${icon("download")}${inst?.update || newer ? "Update to " + esc(best.version) : inst ? "Reinstall (" + esc(best.version) + ")" : "Install (" + esc(best.version) + ")"}</button>` : ""}
      </div>`);
    $("#mClose").onclick = closeModal;
    $$(".mtabs button").forEach(b => b.onclick = () => {
      $$(".mtabs button").forEach(x => x.classList.toggle("on", x === b));
      $("#mt-desc").hidden = b.dataset.mt !== "desc"; $("#mt-vers").hidden = b.dataset.mt !== "vers";
    });
    if (best) $("#mInstall").onclick = () => { closeModal(); installMod(m.id, best.id, m.name); };
    $$("[data-iv]").forEach(b => b.onclick = async () => {
      if (b.dataset.compat !== "1" && !await ask(`Version ${b.dataset.v} is not made for your SPT version. Install anyway?`)) return;
      closeModal(); installMod(m.id, +b.dataset.iv, m.name + " " + b.dataset.v);
    });
  } catch (e) { closeModal(); fail(e); }
}

async function installAddon(id, versionId, name, parent) {
  if (parent && !parent.ready) {
    if (await ask(`This needs "${parent.name}", which is not installed (or disabled).\n\nInstall "${parent.name}" first?`)) { installMod(parent.id, 0, parent.name); return; }
    if (!await ask("Install the addon anyway?")) return;
  }
  try { await api("install", { body: { addonId: id, versionId, name } }); toast(`"${name}" added to the queue`); pollJobs(true); } catch (err) { fail(err); }
}

async function openAddon(id) {
  openModal(`<div class="mbody" style="padding:30px"><div class="skeleton" style="min-height:300px"></div></div>`);
  try {
    const a = await api("addondetail/" + id);
    const inst = a.installed, best = a.versions[0];
    const tags = [`<span class="tag">Addon</span>`,
      inst ? `<span class="tag fika">Installed ${esc(inst.version || "")}${inst.enabled ? "" : " (disabled)"}</span>` : "",
      inst && best && inst.version !== best.version ? `<span class="tag accent">Newer: ${esc(best.version)}</span>` : "",
      a.ads ? `<span class="tag warn">Contains ads</span>` : ""].join("");
    const parent = a.parent ? `<div class="parent ${a.parent.ready ? "ready" : "missing"}" style="margin-top:8px">${icon(a.parent.ready ? "check-circle" : "warn")}<span>Parent:</span><span class="name" data-act="details" data-id="${a.parent.id}" style="cursor:pointer">${esc(a.parent.name)}</span><span class="state">${a.parent.ready ? "READY" : "MISSING"}</span></div>` : "";
    const vrows = a.versions.map(v => `
      <div class="vrow">
        <span class="v">${esc(v.version)}</span>
        ${v.modConstraint ? `<span class="tag spt" title="Version of the parent mod it is made for">Mod ${esc(v.modConstraint)}</span>` : ""}
        <details><summary>${fmtDate(v.publishedAt)}${v.contentLength ? " · " + fmtSize(v.contentLength) : ""}</summary><div class="desc">${sanitize(v.description)}</div></details>
        <button class="btn btn-sm ${v === best ? "btn-accent" : ""}" data-av="${v.id}" data-v="${esc(v.version)}">${icon("download")}${inst && inst.version === v.version ? "Reinstall" : "Install"}</button>
      </div>`).join("");
    openModal(`
      <div class="mhead">
        ${thumbHtml(a.thumbnail, a.name)}
        <div style="flex:1;min-width:0">
          <h2>${esc(a.name)}</h2>
          <div class="by">by <b>${esc(a.author || "?")}</b> · <span class="st">${icon("dl")}${fmtN(a.downloads)}</span>${a.updated ? " · updated " + fmtDate(a.updated) : ""}</div>
          <div class="tags" style="margin-top:8px">${tags}</div>
          ${parent}
          <div class="teaser" style="margin-top:8px">${esc(a.teaser || "")}</div>
        </div>
        <button class="icon-btn" id="mClose">${icon("x")}</button>
      </div>
      <div class="mtabs"><button class="on" data-mt="desc">Description</button><button data-mt="vers">Versions (${a.versions.length})</button></div>
      <div class="mbody">
        <div id="mt-desc" class="desc">${sanitize(a.description || a.teaser || "")}</div>
        <div id="mt-vers" class="vlist" hidden>${vrows || '<div class="muted">No versions.</div>'}</div>
      </div>
      <div class="mfoot">
        <span class="grow"></span>
        <button class="btn" data-url="${esc(a.page)}">${icon("link")}Open on sp-mod.com</button>
        ${best ? `<button class="btn btn-accent" id="mInstall">${icon("download")}${inst ? (inst.version === best.version ? "Reinstall (" : "Update to (") : "Install ("}${esc(best.version)})</button>` : ""}
      </div>`);
    $("#mClose").onclick = closeModal;
    $$(".mtabs button").forEach(b => b.onclick = () => {
      $$(".mtabs button").forEach(x => x.classList.toggle("on", x === b));
      $("#mt-desc").hidden = b.dataset.mt !== "desc"; $("#mt-vers").hidden = b.dataset.mt !== "vers";
    });
    if (best) $("#mInstall").onclick = () => { closeModal(); installAddon(a.id, best.id, a.name, a.parent); };
    $$("[data-av]").forEach(b => b.onclick = () => { closeModal(); installAddon(a.id, +b.dataset.av, a.name, a.parent); });
  } catch (e) { closeModal(); fail(e); }
}

async function loadAddons(q) {
  if (!S.state?.ready) return;
  if (q !== 1) $("#aGrid").innerHTML = '<div class="skeleton" style="min-height:330px"></div>'.repeat(4);
  try {
    const p = new URLSearchParams({ q: $("#aQuery").value.trim(), sort: $("#aSort").value, filter: $("#aFilter").value, page: S.addons.page, perPage: 24 });
    if (S.addons.reload) { p.set("reload", "1"); S.addons.reload = false; }
    const r = await api("addons?" + p);
    S.addons.lastPage = r.lastPage;
    const items = r.items;
    $("#aTotal").textContent = r.total + " Addons";
    $("#aPage").textContent = `Page ${r.page} of ${Math.max(1, r.lastPage)}`;
    $("#aPrev").disabled = r.page <= 1; $("#aNext").disabled = r.page >= r.lastPage;
    $("#aGrid").innerHTML = items.map(a => `
      <div class="acard">
        <div class="cover" data-act="addon" data-id="${a.id}" style="cursor:pointer">${a.thumbnail ? `<img loading="lazy" referrerpolicy="no-referrer" src="${esc(a.thumbnail)}" alt="">` : `<div class="ph">${icon("puzzle")}</div>`}
          ${a.installed ? `<span class="tag fika inst">✓ Installed ${esc(a.installed.version || "")}</span>` : ""}</div>
        <div class="abody">
          <h3 title="${esc(a.name)}" data-act="addon" data-id="${a.id}" style="cursor:pointer">${esc(a.name)}</h3>
          <div class="by">by ${esc(a.author || "?")} · <span class="mono st">${icon("dl")}${fmtN(a.downloads)}</span>${a.updated ? " · " + fmtDate(a.updated) : ""}</div>
          <div class="teaser">${esc(a.teaser)}</div>
          ${a.parent ? `<div class="parent ${a.parent.ready ? "ready" : "missing"}">${icon(a.parent.ready ? "check-circle" : "warn")}<span>Parent:</span><span class="name" data-act="details" data-id="${a.parent.id}" style="cursor:pointer">${esc(a.parent.name)}</span><span class="state">${a.parent.ready ? "READY" : "MISSING"}</span></div>` : `<div class="parent missing">${icon("info")}<span>No parent mod given</span></div>`}
          <div class="foot">
            <button class="btn ${a.parent?.ready ? "btn-accent" : ""}" style="flex:1;justify-content:center" data-addon="${a.id}" data-name="${esc(a.name)}" data-ready="${a.parent?.ready ? 1 : 0}" data-parent="${esc(a.parent?.name || "")}" data-pid="${a.parent?.id || 0}">${icon("download")}${a.installed ? "Reinstall" : "Install Addon"}</button>
            <button class="icon-btn" data-url="${esc(a.page)}" title="Open on sp-mod.com">${icon("link")}</button>
          </div>
        </div>
      </div>`).join("") || '<div class="empty">No addons found.</div>';
  } catch (e) { if (q !== 1) $("#aGrid").innerHTML = ""; fail(e); }
}     
$("#aGrid").addEventListener("click", async e => {
  const b = e.target.closest("[data-addon]");
  if (!b) return;
  if (b.dataset.ready !== "1" && b.dataset.parent) {
    if (await ask(`This needs "${b.dataset.parent}", which is not installed (or disabled).\n\nInstall "${b.dataset.parent}" first?`)) { installMod(+b.dataset.pid, 0, b.dataset.parent); return; }
    if (!await ask("Install the addon anyway?")) return;
  }
  try { await api("install", { body: { addonId: +b.dataset.addon, name: b.dataset.name } }); toast(`"${b.dataset.name}" added to the queue`); pollJobs(true); } catch (err) { fail(err); }
});
let aTimer; $("#aQuery").addEventListener("input", () => { clearTimeout(aTimer); aTimer = setTimeout(() => { S.addons.page = 1; loadAddons(); }, 450); });
["#aSort", "#aFilter"].forEach(s => $(s).addEventListener("change", () => { S.addons.page = 1; loadAddons(); }));
$("#aRefresh").onclick = () => { S.addons.reload = true; loadAddons(); };
$("#aPrev").onclick = () => { if (S.addons.page > 1) { S.addons.page--; loadAddons(); } };
$("#aNext").onclick = () => { if (S.addons.page < S.addons.lastPage) { S.addons.page++; loadAddons(); } };

// ================= installed =================
async function loadInstalled(mode = "") {
  if (!S.state?.ready) return;
  if (mode === "check") status("Asking sp-mod.com for updates …");
  if (mode === "rescan") status("Scanning installed mods …");
  try {
    const r = await api("installed" + (mode ? "?" + mode + "=1" : ""));
    S.installed = r.items; S.checked = r.checkedUpdates; S.doctor = r.doctor; S.updateError = r.updateError;
    renderToolBar();
    renderInstalled();
    loadProfiles();
    const ups = S.installed.filter(i => i.update).length;
    if (mode === "check") { status(ups ? `${ups} update(s) available` : "Everything is up to date"); toast(ups ? `${ups} update(s) available` : "All mods are up to date", "good"); }
    loadState();
  } catch (e) { fail(e); }
}

function renderInstalled() {
  const q = $("#iQuery").value.trim().toLowerCase();
  const type = $("#iType").value, sort = $("#iSort").value;
  let list = S.installed.filter(i =>
    (!$("#iHideCore").checked || !i.core) && (S.iState === "all" || (S.iState === "prob" ? hasProb(i) : S.iState === "on" ? i.enabled : !i.enabled)) && (!type || i.kind === type) &&
    (!q || i.name.toLowerCase().includes(q) || (i.guids || []).some(g => g.toLowerCase().includes(q)) || (i.category || "").toLowerCase().includes(q) || (i.author || "").toLowerCase().includes(q)));
  const t = x => x.installedAt ? Date.parse(x.installedAt) : 0;
  const by = { installed: (a, b) => (t(b) - t(a)) || a.name.localeCompare(b.name), "installed-old": (a, b) => (t(a) - t(b)) || a.name.localeCompare(b.name), name: (a, b) => a.name.localeCompare(b.name), updates: (a, b) => (!!b.update - !!a.update) || a.name.localeCompare(b.name), kind: (a, b) => a.kind.localeCompare(b.kind) || a.name.localeCompare(b.name), source: (a, b) => a.source.localeCompare(b.source) || a.name.localeCompare(b.name) }[sort];
  list.sort((a, b) => ($("#iUpdFirst").checked ? (!!b.update - !!a.update) : 0) || by(a, b));
  const all = S.installed.filter(i => !i.core);
  const ups = all.filter(i => i.update).length, on = all.filter(i => i.enabled).length;
  $("#iSummary").innerHTML = `${all.length} installed (${on} active, ${all.length - on} disabled)` + (ups ? ` · <span style="color:var(--accent2)">${ups} update${ups > 1 ? "s" : ""} available</span>` : S.checked ? " · all up to date" : "") + (S.updateError ? ` · <span style="color:var(--bad)" title="${esc(S.updateError)}">⚠ ${esc(S.updateError)}</span>` : "");
  $("#iUpdateAll").innerHTML = `${icon("up")}Update All (${ups})`;
  const probs = all.filter(hasProb).length, errs = all.filter(i => (i.problems || []).some(p => p.severity === "error")).length;
  $("#cProb").textContent = probs; $("#cProb").classList.toggle("bad", errs > 0);
  const d = S.doctor;
  if (probs) $("#iSummary").innerHTML += ` · <span style="color:var(${errs ? "--bad" : "--warn"});cursor:pointer" id="iProbLink">${probs} with problems</span>`;
  const tidy = all.filter(i => (i.problems || []).some(p => p.action === "tidy" || p.action === "tidy-folder"));
  if (tidy.length) $("#iSummary").innerHTML += ` · <button class="btn btn-accent btn-xs" id="iTidyAll" title="Disabled mods that still have files in user\\mods or BepInEx\\plugins: move those files to the disabled copy">Clean up ${tidy.length} disabled mod folder${tidy.length > 1 ? "s" : ""}</button>`;
  if (d && (d.logTime || d.playerLogTime)) $("#iSummary").innerHTML += ` <span class="muted" title="Problems from the logs are from the last game start">(last game start ${fmtDate(d.logTime || d.playerLogTime)})</span>`;
  $("#cAll").textContent = all.length; $("#cOn").textContent = on; $("#cOff").textContent = all.length - on;
  $("#iUpdateAll").disabled = !ups;
  $("#instCount").textContent = all.length;
  $("#iEmpty").hidden = list.length > 0;
  $("#iEmpty").textContent = !S.installed.length ? "No mods found." : S.iState === "off" && !q && !type ? "No disabled mods." : S.iState === "prob" && !q && !type ? "No problems found. 👍" : "Nothing matches the filter.";
  S.iList = list.map(i => i.key);
  for (const k of [...S.sel]) if (!S.installed.some(i => i.key === k)) S.sel.delete(k);
  const listView = S.view === "list";
  $("#iGrid").classList.toggle("list", listView);
  if (listView) { $("#iGrid").innerHTML = list.map(rowHtml).join(""); renderBulk(); return; }
  $("#iGrid").innerHTML = list.map(i => {
    const site = i.update ? `<span class="tag accent">Update → ${esc(i.update.newVersion)}</span>` : i.incompatible ? `<span class="tag spt old">not for your SPT</span>` : i.modId ? (S.checked ? `<span class="tag fika">up to date</span>` : "") : (S.checked && !i.core ? `<span class="tag" title="Not found on sp-mod.com">local</span>` : "");
    const tags = [i.author ? `<span class="tag accent">${esc(i.author)}</span>` : "", i.category ? `<span class="tag">${esc(i.category)}</span>` : "", `<span class="tag">${esc(i.kind)}</span>`, site].join("");
    return `
    <div class="icard ${i.enabled ? "" : "off"} ${i.update ? "upd" : ""} ${i.core ? "core" : ""} ${(i.problems || []).some(p => p.severity === "error") ? "perr" : ""} ${S.sel.has(i.key) ? "selected" : ""}">
      ${selBox(i)}
      ${thumbHtml(i.thumbnail, i.name, "", i.fika ? '<span class="tag fika">Fika</span>' : "", detailsAttr(i))}
      <div class="body">
        <div class="title"><h3 ${detailsAttr(i)} title="${esc(i.name)}">${esc(i.name)}</h3></div>
        <div class="guid" title="${esc((i.guids || []).join(", "))}">${esc((i.guids || []).join(" · ") || "no GUID found")}</div>
        <div class="tags">${tags}</div>
        <div class="meta"><b>v${esc(i.version || "?")}</b> · ${esc(i.source)}${i.installedAt ? " · installed " + fmtDate(i.installedAt) : ""} · <span class="mono" title="${esc(i.roots.join("\n"))}">${esc(i.roots.join(", "))}</span></div>
        ${depChips(i.needs, i.requiredBy)}
        ${probLine(i) || (i.notes ? `<div class="meta" style="color:var(--warn)">${esc(i.notes)}</div>` : "")}
        <div class="foot">
          ${i.core ? `<span class="tag" title="Part of SPT">SPT core</span>` : `<span class="swrap"><span class="sw ${i.enabled ? "on" : ""}" data-toggle="${esc(i.key)}" data-on="${i.enabled ? 1 : 0}" title="Click to ${i.enabled ? "disable" : "enable"}"></span><span class="swl ${i.enabled ? "on" : ""}" data-toggle="${esc(i.key)}" data-on="${i.enabled ? 1 : 0}">${i.enabled ? "Enabled" : "Disabled"}</span></span>`}
          <span class="grow"></span>
          ${i.update ? `<button class="btn btn-accent btn-sm" data-upd="${esc(i.key)}">${icon("up")}Update${i.update.size ? " · " + fmtSize(i.update.size) : ""}</button>` : ""}
          ${(i.tools || []).map(t => `<button class="btn btn-sm tool-btn" data-run="${esc(i.key)}" data-path="${esc(t.path)}" title="Start ${esc(t.path.replace(/\//g, "\\"))}">${icon("play")}${esc(t.name)}</button>`).join("")}
          ${i.page ? `<button class="icon-btn" data-url="${esc(i.page)}" title="Open on sp-mod.com">${icon("link")}</button>` : ""}
          ${i.configs ? `<button class="icon-btn lbl" data-cfg="${esc(i.key)}" title="Edit this mod's settings files">${icon("sliders")}<span>Config</span></button>` : ""}
          ${i.hasClient && i.hasServer
            ? `<button class="icon-btn lbl" data-folder="${esc(i.key)}" data-part="client" title="Open client folder (BepInEx)">${icon("folder")}<span>Client</span></button><button class="icon-btn lbl" data-folder="${esc(i.key)}" data-part="server" title="Open server folder (user\\mods)">${icon("folder")}<span>Server</span></button>`
            : `<button class="icon-btn lbl" data-folder="${esc(i.key)}" title="Open folder">${icon("folder")}<span>${i.hasServer ? "Server" : i.hasClient ? "Client" : "Folder"}</span></button>`}
          ${i.core ? "" : `<button class="icon-btn danger" data-del="${esc(i.key)}" data-name="${esc(i.name)}" title="Uninstall">${icon("trash")}</button>`}
        </div>
      </div>
    </div>`;
  }).join("");
  renderBulk();
}

// ---- selection, compact list ----
S.sel = new Set();
try { S.view = localStorage.getItem("sptmm.view") || "cards"; } catch { S.view = "cards"; }
function selBox(i) { return i.core ? "" : `<label class="selbox" title="Select (Shift = range)"><input type="checkbox" data-sel="${esc(i.key)}" ${S.sel.has(i.key) ? "checked" : ""}><span></span></label>`; }
function rowHtml(i) {
  const ps = (i.problems || []).filter(p => p.severity !== "info");
  const sev = ps.some(p => p.severity === "error") ? "error" : ps.length ? "warn" : "";
  return `<div class="irow ${i.enabled ? "" : "off"} ${i.update ? "upd" : ""} ${sev === "error" ? "perr" : ""} ${S.sel.has(i.key) ? "selected" : ""}">
    ${selBox(i) || '<span class="selbox"></span>'}
    ${i.core ? `<span class="tag" title="Part of SPT" style="height:18px;font-size:10.5px;padding:0 5px">core</span>` : `<span class="sw sm ${i.enabled ? "on" : ""}" data-toggle="${esc(i.key)}" data-on="${i.enabled ? 1 : 0}" title="Click to ${i.enabled ? "disable" : "enable"}"></span>`}
    <span class="rn" ${i.modId ? `data-act="details" data-id="${i.modId}"` : ""} title="${esc(i.name)}\n${esc(i.roots.join("\n"))}">${esc(i.name)}</span>
    <span class="rv mono">${esc(i.version || "?")}</span>
    <span class="rk">${esc(i.kind)}</span>
    <span class="rs">${esc(i.source)}</span>
    <span class="rd">${i.installedAt ? fmtDate(i.installedAt) : ""}</span>
    <span class="rp">${sev ? `<span class="prob ${sev}" data-prob="${esc(i.key)}" title="${esc(ps.map(p => p.title).join("\n"))}">${icon("warn")}${ps.length}</span>` : ""}</span>
    <span class="ru">${i.update ? `<button class="btn btn-accent btn-xs" data-upd="${esc(i.key)}" title="Update to ${esc(i.update.newVersion)}${i.update.size ? " · " + fmtSize(i.update.size) : ""}">${icon("up")}${esc(i.update.newVersion)}</button>` : ""}</span>
    <span class="ra">
      ${(i.tools || []).map(t => `<button class="icon-btn xs" data-run="${esc(i.key)}" data-path="${esc(t.path)}" title="Start ${esc(t.name)}">${icon("play")}</button>`).join("")}
      ${i.page ? `<button class="icon-btn xs" data-url="${esc(i.page)}" title="Open on sp-mod.com">${icon("link")}</button>` : ""}
      ${i.configs ? `<button class="icon-btn xs" data-cfg="${esc(i.key)}" title="Edit settings">${icon("sliders")}</button>` : ""}
      ${i.hasClient && i.hasServer
        ? `<button class="icon-btn xs" data-folder="${esc(i.key)}" data-part="client" title="Open client folder">${icon("folder")}</button><button class="icon-btn xs srv" data-folder="${esc(i.key)}" data-part="server" title="Open server folder">${icon("folder")}</button>`
        : `<button class="icon-btn xs ${i.hasServer ? "srv" : ""}" data-folder="${esc(i.key)}" title="Open ${i.hasServer ? "server" : i.hasClient ? "client" : ""} folder">${icon("folder")}</button>`}
      ${i.core ? "" : `<button class="icon-btn xs danger" data-del="${esc(i.key)}" data-name="${esc(i.name)}" title="Uninstall">${icon("trash")}</button>`}
    </span>
  </div>`;
}
function selected() { return S.installed.filter(i => S.sel.has(i.key)); }
function renderBulk() {
  const n = S.sel.size;
  $("#bulkBar").hidden = !n;
  if (!n) return;
  const sel = selected();
  $("#bulkN").textContent = `${n} selected`;
  const ups = sel.filter(i => i.update).length, on = sel.filter(i => i.enabled).length;
  $("#bUpd").innerHTML = `${icon("up")}Update${ups ? ` (${ups})` : ""}`; $("#bUpd").disabled = !ups;
  $("#bOn").disabled = on === n; $("#bOff").disabled = on === 0;
}
function syncSel() {
  $$("#iGrid [data-sel]").forEach(cb => { cb.checked = S.sel.has(cb.dataset.sel); cb.closest(".icard,.irow")?.classList.toggle("selected", cb.checked); });
  renderBulk();
}
$("#iGrid").addEventListener("click", e => {
  const box = e.target.closest(".selbox");
  if (!box) return;
  e.preventDefault(); e.stopPropagation();          // toggled here, so Shift works the same everywhere
  const cb = box.querySelector("[data-sel]");
  if (!cb) return;
  const key = cb.dataset.sel, on = !S.sel.has(key);
  if (e.shiftKey && S.lastSel && S.iList.includes(S.lastSel)) {
    const a = S.iList.indexOf(S.lastSel), b = S.iList.indexOf(key);
    for (const k of S.iList.slice(Math.min(a, b), Math.max(a, b) + 1)) {
      const it = S.installed.find(i => i.key === k);
      if (it && !it.core) on ? S.sel.add(k) : S.sel.delete(k);
    }
  } else on ? S.sel.add(key) : S.sel.delete(key);
  S.lastSel = key;
  syncSel();
}, true);
$("#iGrid").addEventListener("mousedown", e => { if (e.shiftKey && e.target.closest(".selbox")) e.preventDefault(); });
$("#bAll").onclick = () => { S.iList.forEach(k => { const it = S.installed.find(i => i.key === k); if (it && !it.core) S.sel.add(k); }); syncSel(); };
$("#selNone").onclick = () => { S.sel.clear(); syncSel(); };
document.addEventListener("keydown", e => { if (e.key === "Escape" && S.sel.size && $("#modalBack").hidden && S.tab === "installed") { S.sel.clear(); syncSel(); } });
$("#bOn").onclick = async () => { const k = selected().filter(i => !i.enabled).map(i => i.key); await enableWithDeps(k); };
$("#bOff").onclick = async () => { const k = selected().filter(i => i.enabled).map(i => i.key); await instAction("disable", k, "Disabled"); };
$("#bUpd").onclick = async () => {
  const k = selected().filter(i => i.update).map(i => i.key);
  if (!k.length) return;
  try { await api("update", { body: { keys: k } }); toast(`${k.length} update(s) added to the queue`); S.sel.clear(); syncSel(); pollJobs(true); } catch (e) { fail(e); }
};
$("#bDel").onclick = async () => {
  const sel = selected();
  if (!sel.length || !await ask(`Uninstall ${sel.length} mod${sel.length > 1 ? "s" : ""}?\n\n${sel.slice(0, 15).map(i => "• " + i.name).join("\n")}${sel.length > 15 ? "\n…" : ""}\n\nThe files go into the backup – you can bring them back under "History".`)) return;
  await instAction("uninstall", sel.map(i => i.key), "Removed"); S.sel.clear(); syncSel();
};
$("#iView").onclick = e => {
  const b = e.target.closest("[data-view]");
  if (!b) return;
  S.view = b.dataset.view;
  try { localStorage.setItem("sptmm.view", S.view); } catch { }
  $$("#iView button").forEach(x => x.classList.toggle("on", x === b));
  renderInstalled();
};
$$("#iView button").forEach(x => x.classList.toggle("on", x.dataset.view === S.view));
// programs of enabled mods (Greed.exe of SVM, …) as quick-start buttons in the toolbar
function renderToolBar() {
  const seen = new Set();
  const list = (S.installed || []).filter(i => i.enabled).flatMap(i => (i.tools || []).map(t => ({ i, t })))
    .filter(x => !seen.has(x.t.path.toLowerCase()) && seen.add(x.t.path.toLowerCase()));
  $("#iTools").innerHTML = list.map(({ i, t }) => {
    const ini = (i.name || "?").replace(/[^A-Za-z0-9 ]/g, " ").trim().split(/\s+/).slice(0, 2).map(w => w[0]).join("").toUpperCase();
    const pic = i.thumbnail ? `<img src="${esc(i.thumbnail)}" referrerpolicy="no-referrer" alt="">` : `<span class="ti-ph">${esc(ini)}</span>`;
    return `<button class="btn tool-quick" data-run="${esc(i.key)}" data-path="${esc(t.path)}" title="Start ${esc(t.name)} (${esc(i.name)})">${pic}<span>${esc(t.name)}</span>${icon("play")}</button>`;
  }).join("");
}
$("#iTools").addEventListener("click", async e => {
  const run = e.target.closest("[data-run]");
  if (!run) return;
  try { await api("run", { body: { key: run.dataset.run, path: run.dataset.path } }); toast(`Started ${run.textContent.trim()}`); } catch (err) { fail(err); }
});

function hasProb(i) { return (i.problems || []).some(p => p.severity !== "info"); }
function probLine(i) {
  const ps = i.problems || [];
  if (!ps.length) return "";
  const sev = ps[0].severity, more = ps.length - 1;
  return `<div class="prob ${sev}" data-prob="${esc(i.key)}" title="Show details">${icon(sev === "info" ? "info" : "warn")}<span class="pt">${esc(ps[0].title)}${ps[0].count > 1 ? ` (${ps[0].count}×)` : ""}</span>${more ? `<span class="pm">+${more} more</span>` : ""}</div>`;
}
const SEV_TXT = { error: "Error", warn: "Warning", info: "Info" };
function openProblems(key) {
  const i = S.installed.find(x => x.key === key);
  if (!i) return;
  openModal(`<div class="phead"><div class="h2">${esc(i.name)} – problems</div><span class="grow"></span><button class="icon-btn" data-mclose>${icon("x")}</button></div>
    <div class="mbody probs">${(i.problems || []).map((p, n) => `
      <div class="pcard ${p.severity}">
        <div class="pc-h"><span class="sev">${SEV_TXT[p.severity]}</span><b>${esc(p.title)}</b>${p.count > 1 ? `<span class="muted">${p.count}×</span>` : ""}<span class="grow"></span><span class="src">${esc(p.source === "Log" ? "last game start" : p.source === "ModDoctor" ? "ModDoctor" : p.source === "sp-mod.com" ? "sp-mod.com" : "files")}</span></div>
        <div class="pc-d">${esc(p.detail || "")}</div>
        ${p.fix ? `<div class="pc-f">${icon("info")}${esc(p.fix)}</div>` : ""}
        ${p.action ? `<div class="pc-a"><button class="btn btn-accent btn-sm" data-fix="${n}">${esc(p.actionLabel || "Fix")}</button></div>` : ""}
      </div>`).join("")}
      <div class="muted" style="font-size:12px;margin-top:4px">Problems from the logs disappear after the next game start once fixed. Mods installed or changed after that start are not blamed for it.</div>
    </div>`);
  $("#modal").onclick = async e => {
    if (e.target.closest("[data-mclose]")) { closeModal(); return; }
    const b = e.target.closest("[data-fix]");
    if (!b) return;
    const p = i.problems[+b.dataset.fix];
    b.disabled = true;
    try {
      const r = await api("fix", { body: { action: p.action, arg: p.actionArg } });
      closeModal();
      if (r && r.id) { toast("Added to the queue"); pollJobs(true); }
      else { toast(r?.failed?.length ? "Failed: " + r.failed.join("; ") : "Done", r?.failed?.length ? "bad" : "good"); await loadInstalled(); }
    } catch (err) { b.disabled = false; fail(err); }
  };
}
$("#iSummary").addEventListener("click", async e => {
  if (e.target.id === "iProbLink") $("#iState [data-st=prob]").click();
  const t = e.target.closest("#iTidyAll");
  if (!t) return;
  t.disabled = true;
  const jobs = S.installed.flatMap(i => (i.problems || []).filter(p => p.action === "tidy" || p.action === "tidy-folder").map(p => ({ name: i.name, action: p.action, arg: p.actionArg })));
  let ok = 0; const bad = [];
  for (const j of jobs) { try { status(`Cleaning up ${j.name} …`); await api("fix", { body: { action: j.action, arg: j.arg } }); ok++; } catch (err) { bad.push(j.name + ": " + (err.message || err)); } }
  status("Ready");
  toast(bad.length ? `Cleaned ${ok}, failed: ${bad.join("; ")}` : `Cleaned up ${ok} mod folder${ok > 1 ? "s" : ""}`, bad.length ? "bad" : "good");
  await loadInstalled();
});
["#iType", "#iSort", "#iUpdFirst", "#iHideCore"].forEach(s => $(s).addEventListener("change", renderInstalled));
S.iState = "all";
$("#iState").onclick = e => {
  const b = e.target.closest("[data-st]");
  if (!b) return;
  S.iState = b.dataset.st;
  $$("#iState button").forEach(x => x.classList.toggle("on", x === b));
  renderInstalled();
};
let iqTimer; $("#iQuery").addEventListener("input", () => { clearTimeout(iqTimer); iqTimer = setTimeout(renderInstalled, 120); });
$("#iClear").onclick = () => { $("#iQuery").value = ""; renderInstalled(); };
$("#iCheck").onclick = () => loadInstalled("check");
$("#iPlugins").onclick = () => api("open", { body: { folder: "plugins" } }).catch(fail);
$("#iServer").onclick = () => api("open", { body: { folder: "server" } }).catch(fail);
$("#iUpdateAll").onclick = async () => {
  const ups = S.installed.filter(i => i.update);
  if (!ups.length) return;
  try { await api("update", { body: { keys: ups.map(i => i.key) } }); toast(`${ups.length} update(s) added to the queue`); pollJobs(true); } catch (e) { fail(e); }
};
async function instAction(action, keys, label) {
  try {
    status(label + " …");
    const r = await api("installed/" + action, { body: { keys } });
    if (r.failed?.length) toast("Failed: " + r.failed.join("; "), "bad");
    else if (r.done?.length) toast(`${label}: ${r.done.length > 3 ? r.done.length + " mods" : r.done.join(", ")}`, "good");
    await loadInstalled();
    status("Ready");
  } catch (e) { fail(e); }
}
$("#iEnableAll").onclick = () => instAction("enable-all", [], "Enabled");
$("#iDisableAll").onclick = async () => { if (await ask("Disable all mods? (They are moved to plugins.disabled / mods.disabled and come back when you enable them.)")) instAction("disable-all", [], "Disabled"); };

// enabling: first look for dependencies that are off or missing, and offer to bring them along
async function enableWithDeps(keys) {
  if (!keys.length) return;
  let items = [];
  try { status("Checking dependencies …"); items = (await api("installed/deps", { body: { keys } })).items || []; } catch { }
  status("Ready");
  if (!items.length) return instAction("enable", keys, "Enabled");
  const names = keys.map(k => S.installed.find(i => i.key === k)?.name).filter(Boolean);
  const off = items.filter(d => d.state === "disabled"), miss = items.filter(d => d.state === "missing");
  openModal(`<div class="phead"><div class="h2" style="color:var(--warn)">${icon("warn")}Dependencies needed</div><span class="grow"></span><button class="icon-btn" data-mclose>${icon("x")}</button></div>
    <div class="mbody probs">
      <div class="pc-d"><b>${esc(names.length > 3 ? names.length + " mods" : names.join(", "))}</b> ${names.length === 1 ? "needs" : "need"} other mods to work:</div>
      ${off.length ? `<div class="pcard warn"><div class="pc-h"><b>Disabled – enable too?</b></div>${off.map(d => `
        <label class="deprow"><input type="checkbox" data-dkey="${esc(d.key)}" checked><span><b>${esc(d.name)}</b> <span class="muted">needed by ${esc(d.neededBy)}</span></span></label>`).join("")}</div>` : ""}
      ${miss.length ? `<div class="pcard error"><div class="pc-h"><b>Not installed</b></div>${miss.map(d => `
        <label class="deprow"><input type="checkbox" ${d.modId ? `data-dmod="${d.modId}" data-dname="${esc(d.name)}" checked` : "disabled"}><span><b>${esc(d.name)}</b> <span class="muted">needed by ${esc(d.neededBy)}${d.modId ? " · install from sp-mod.com" : " · not on sp-mod.com, install it yourself"}</span></span></label>`).join("")}</div>` : ""}
      <div class="row" style="gap:8px;justify-content:flex-end;margin-top:4px">
        <button class="btn" data-mclose>Cancel</button>
        <button class="btn" id="depOnly">Enable only</button>
        <button class="btn btn-accent" id="depAll">${icon("check")}Enable with dependencies</button>
      </div>
    </div>`);
  $("#modal").onclick = async e => {
    if (e.target.closest("[data-mclose]")) { closeModal(); return; }
    if (e.target.closest("#depOnly")) { closeModal(); return instAction("enable", keys, "Enabled"); }
    if (e.target.closest("#depAll")) {
      const extra = $$("#modal [data-dkey]:checked").map(x => x.dataset.dkey);
      const inst = $$("#modal [data-dmod]:checked").map(x => ({ id: +x.dataset.dmod, name: x.dataset.dname }));
      closeModal();
      await instAction("enable", [...new Set([...keys, ...extra])], "Enabled");
      for (const m of inst) { try { await api("install", { body: { modId: m.id, versionId: 0, name: m.name } }); } catch (err) { fail(err); } }
      if (inst.length) { toast(`${inst.length} missing mod${inst.length > 1 ? "s" : ""} added to the queue`); pollJobs(true); }
    }
  };
}
$("#iGrid").addEventListener("click", async e => {
  const cfgBtn = e.target.closest("[data-cfg]");
  if (cfgBtn) { openConfigs(cfgBtn.dataset.cfg); return; }
  const dc = e.target.closest("[data-denable]");
  if (dc) { enableWithDeps([dc.dataset.denable]); return; }
  const run = e.target.closest("[data-run]");
  if (run) { try { await api("run", { body: { key: run.dataset.run, path: run.dataset.path } }); toast(`Started ${run.textContent.trim()}`); } catch (err) { fail(err); } return; }
  const t = e.target.closest("[data-toggle],[data-upd],[data-folder],[data-del],[data-prob]");
  if (!t) return;
  if (t.dataset.prob) { openProblems(t.dataset.prob); return; }
  if (t.dataset.toggle && !t.classList.contains("core")) { if (t.dataset.on === "1") instAction("disable", [t.dataset.toggle], "Disabled"); else enableWithDeps([t.dataset.toggle]); }
  else if (t.dataset.upd) { try { await api("update", { body: { keys: [t.dataset.upd] } }); toast("Update added to the queue"); pollJobs(true); } catch (err) { fail(err); } }
  else if (t.dataset.folder) api("open", { body: { folder: t.dataset.folder, part: t.dataset.part || null } }).catch(fail);
  else if (t.dataset.del && await ask(`Uninstall "${t.dataset.name}"?\n\nThe files go into the backup – you can bring them back under "History".`)) instAction("uninstall", [t.dataset.del], "Removed");
});
$("#iExport").onclick = async () => {
  try {
    const r = await api("export?format=text");
    const blob = new Blob([r.text], { type: "text/plain" });
    const a = document.createElement("a");
    a.href = URL.createObjectURL(blob); a.download = `mod-list-${new Date().toISOString().slice(0, 10)}.txt`; a.click();
    try { await navigator.clipboard.writeText(r.text); toast("List saved and copied to the clipboard", "good"); } catch { toast("List saved", "good"); }
  } catch (e) { fail(e); }
};

// ================= profiles =================
S.profiles = { profiles: [], current: null };
async function loadProfiles() {
  try { S.profiles = await api("profiles"); } catch { return; }
  const cur = S.profiles.profiles.find(p => p.name === S.profiles.current);
  $("#profName").textContent = cur ? cur.name : "none";
  $("#profDot").hidden = !cur || cur.active;
  if (!$("#modalBack").hidden && $("#modal .profs")) renderProfiles();
}
const plural = (n, w) => `${n} ${w}${n === 1 ? "" : "s"}`;
function renderProfiles(confirmName) {
  const P = S.profiles.profiles;
  const list = P.map(p => {
    const isCur = p.name === S.profiles.current;
    const changes = p.enable.length + p.disable.length;
    const state = p.active ? `<span class="tag fika">${icon("check")}active now</span>`
      : `<span class="muted">switching: ${[p.enable.length ? `<span style="color:var(--good)">+${p.enable.length} on</span>` : "", p.disable.length ? `<span style="color:var(--bad)">−${p.disable.length} off</span>` : ""].filter(Boolean).join(" · ") || "no changes"}${p.missing.length ? ` · <span style="color:var(--warn)">${p.missing.length} not installed</span>` : ""}</span>`;
    const conf = confirmName === p.name ? `
      <div class="pconf">
        ${p.enable.length ? `<div><b style="color:var(--good)">Enable ${p.enable.length}:</b> ${p.enable.map(esc).join(", ")}</div>` : ""}
        ${p.disable.length ? `<div><b style="color:var(--bad)">Disable ${p.disable.length}:</b> ${p.disable.map(esc).join(", ")}</div>` : ""}
        ${p.missing.length ? `<div><b style="color:var(--warn)">Not installed (skipped):</b> ${p.missing.map(esc).join(", ")}</div>` : ""}
        ${p.notInProfile.length ? `<div class="muted">Installed after the profile was saved, left as they are: ${p.notInProfile.map(esc).join(", ")}</div>` : ""}
        <div class="row" style="gap:6px;margin-top:8px"><button class="btn btn-accent btn-sm" data-pgo="${esc(p.name)}">${changes ? `Switch (${plural(changes, "change")})` : "Mark as active"}</button><button class="btn btn-sm" data-pcancel>Cancel</button></div>
      </div>` : "";
    return `<div class="prow ${isCur ? "cur" : ""}">
      <div class="pr-main">
        <div class="pr-name">${esc(p.name)}${isCur ? ' <span class="muted" style="font-weight:400">(current)</span>' : ""}</div>
        <div class="pr-meta">${p.on} on · ${p.off} off · saved ${fmtDate(p.updated)} · ${state}</div>
      </div>
      <div class="pr-act">
        <button class="btn btn-accent btn-sm" data-papply="${esc(p.name)}" ${p.active && isCur ? "disabled" : ""}>Switch</button>
        <button class="icon-btn" data-psave="${esc(p.name)}" title="Overwrite with the current mods">${icon("download")}</button>
        <button class="icon-btn" data-pren="${esc(p.name)}" title="Rename">${icon("edit")}</button>
        <button class="icon-btn danger" data-pdel="${esc(p.name)}" title="Delete profile (mods stay as they are)">${icon("trash")}</button>
      </div>
      ${conf}
    </div>`;
  }).join("");
  openModal(`<div class="phead"><div class="h2">${icon("layers")}Profiles</div><span class="grow"></span><button class="icon-btn" data-mclose>${icon("x")}</button></div>
    <div class="mbody profs">
      <div class="muted" style="font-size:12.5px">A profile remembers which mods are on and which are off. Switching moves mods between plugins / mods and plugins.disabled / mods.disabled in one step – it shows up in History and can be undone.</div>
      <div class="row" style="gap:8px"><input class="input" id="pNew" placeholder="Name, e.g. Hardcore, Fika with friends, Vanilla+" maxlength="60" style="flex:1"><button class="btn btn-accent" id="pSaveNew">${icon("plus")}Save current as profile</button></div>
      <div class="plist">${list || '<div class="muted" style="padding:10px 2px">No profiles yet. Set up your mods, then save them as a profile.</div>'}</div>
    </div>`);
  const inp = $("#pNew"); inp.onkeydown = e => { if (e.key === "Enter") $("#pSaveNew").click(); };
  $("#modal").onclick = async e => {
    if (e.target.closest("[data-mclose]")) { closeModal(); return; }
    const b = e.target.closest("button");
    if (!b || b.disabled) return;
    try {
      if (b.id === "pSaveNew") {
        const name = inp.value.trim();
        if (!name) { inp.focus(); return; }
        if (S.profiles.profiles.some(p => p.name.toLowerCase() === name.toLowerCase()) && !await ask(`Overwrite profile "${name}" with the current mods?`)) return;
        S.profiles = await api("profiles/save", { body: { name } }); toast(`Profile "${name}" saved`, "good"); await loadProfiles(); renderProfiles();
      } else if (b.dataset.papply) renderProfiles(b.dataset.papply);
      else if (b.dataset.pcancel !== undefined) renderProfiles();
      else if (b.dataset.pgo) {
        b.disabled = true; status("Switching profile …");
        const r = await api("profiles/apply", { body: { name: b.dataset.pgo } });
        toast(`Profile "${b.dataset.pgo}": ${r.enabled} enabled, ${r.disabled} disabled${r.missing.length ? `, ${r.missing.length} not installed` : ""}`, "good");
        status("Ready"); closeModal(); await loadInstalled();
      } else if (b.dataset.psave) {
        if (!await ask(`Overwrite profile "${b.dataset.psave}" with the mods as they are now?`)) return;
        S.profiles = await api("profiles/save", { body: { name: b.dataset.psave } }); toast("Profile updated", "good"); await loadProfiles(); renderProfiles();
      } else if (b.dataset.pren) {
        const nn = await askText("New name:", b.dataset.pren);
        if (!nn || nn.trim() === b.dataset.pren) return;
        S.profiles = await api("profiles/rename", { body: { name: b.dataset.pren, newName: nn } }); await loadProfiles(); renderProfiles();
      } else if (b.dataset.pdel) {
        if (!await ask(`Delete profile "${b.dataset.pdel}"? Your mods stay as they are.`)) return;
        S.profiles = await api("profiles/delete", { body: { name: b.dataset.pdel } }); await loadProfiles(); renderProfiles();
      }
    } catch (err) { b.disabled = false; status("Ready"); fail(err); }
  };
}
$("#iProfiles").onclick = async () => { await loadProfiles(); renderProfiles(); };

// ================= history =================
async function loadHistory() {
  if (!S.state?.ready) return;
  try {
    const list = await api("history");
    $("#hList").innerHTML = list.map(h => `
      <div class="hrow ${h.undone || !h.done ? "undone" : ""}">
        <span class="t">${fmtTime(h.time)}</span>
        <span class="a" title="${esc(h.title)}">${esc(h.title)}</span>
        <span class="s">${esc(h.summary)}${h.backupBytes ? " · backup " + fmtSize(h.backupBytes) : ""}</span>
        <span class="state ${h.undone ? "cancelled" : h.done ? "done" : "failed"}">${h.undone ? "undone" : h.done ? "active" : "aborted"}</span>
        ${h.done && !h.undone && h.undoable ? `<button class="btn btn-sm" data-undo="${esc(h.id)}" data-title="${esc(h.title)}">${icon("undo")}Undo to here</button>` : h.done && !h.undone && !h.undoable ? '<span class="muted" style="width:150px;font-size:12px" title="Made with backups switched off">no backup</span>' : '<span style="width:150px"></span>'}
      </div>`).join("") || '<div class="empty">No changes yet.</div>';
  } catch (e) { fail(e); }
}
$("#hList").addEventListener("click", async e => {
  const b = e.target.closest("[data-undo]");
  if (!b || !await ask(`Undo "${b.dataset.title}" and every newer change?`)) return;
  try {
    status("Undoing …");
    const r = await api("history/" + b.dataset.undo, { body: {} });
    toast(r.problems?.length ? "Almost everything reverted: " + r.problems.slice(0, 3).join("; ") : "Undone", r.problems?.length ? "bad" : "good");
    await loadHistory(); await loadInstalled(); status("Ready");
  } catch (err) { fail(err); }
});
$("#hReload").onclick = loadHistory;
$("#hBackups").onclick = () => api("open", { body: { folder: "backups" } }).catch(fail);

// ================= settings =================
$("#sDeps").onchange = e => saveSettings({ installDependencies: e.target.checked }).catch(fail);
$("#sKeepCfg").onchange = e => saveSettings({ keepConfigs: e.target.checked }).catch(fail);
$("#sAuto").onchange = e => saveSettings({ autoConfirm: e.target.checked }).catch(fail);
$("#sKeepDl").onchange = e => saveSettings({ keepDownloads: e.target.checked }).catch(fail);
async function loadBackupSize() {
  try { const r = await api("backups"); $("#sBakSize").textContent = r.count ? `${r.count} change${r.count > 1 ? "s" : ""} · ${fmtSize(r.bytes)}` : "No backups"; $("#sDelBak").disabled = !r.count; } catch { }
}
$("#sDelBak").onclick = async () => {
  if (!await ask("Delete all backups?\n\nThe History is emptied too – nothing can be undone afterwards. Your mods stay as they are.")) return;
  try { await api("backups/delete", { body: {} }); toast("All backups deleted", "good"); loadBackupSize(); } catch (e) { fail(e); }
};
document.querySelector('[data-tab="settings"]').addEventListener("click", () => loadBackupSize());
$("#sMakeBak").onchange = e => saveSettings({ makeBackups: e.target.checked }).catch(fail);
$("#sBackups").onchange = e => saveSettings({ keepBackups: +e.target.value || 30 }).catch(fail);
$$("[data-open]").forEach(b => b.onclick = () => api("open", { body: { folder: b.dataset.open } }).catch(fail));
async function loadLog() { try { $("#logBox").textContent = (await api("log")).slice(-150).join("\n"); $("#logBox").scrollTop = 1e9; } catch { } }

// ================= header =================
async function chooseDir() {
  try {
    let st = await api("game", { body: {} });
    if (!st.ready) {
      const p = await askText("Path to the game folder (with EscapeFromTarkov.exe):", $("#gamePath").value);
      if (!p) return;
      st = await api("game", { body: { path: p } });
    }
    await afterGameChange();
  } catch (e) { fail(e); }
}
$("#btnSetDir").onclick = chooseDir;
document.addEventListener("click", e => { if (e.target.closest("[data-setdir]")) chooseDir(); });
$("#gamePath").onclick = chooseDir;
$("#sptVersion").addEventListener("change", async e => { await saveSettings({ sptVersionOverride: e.target.value.trim() || null }).catch(fail); await afterGameChange(); });
$("#btnLaunch").onclick = async () => {
  try {
    const r = await api("launch", { body: {} });
    if (r.cloud) { toast("Starting the cloud server, the tunnel and the launcher – see Cloud", "good"); showTab("cloud"); cloudView("control"); cloudPoll(true); }
    else toast(r.server ? "Starting the SPT server and launcher" : "Starting the launcher", "good");
  } catch (e) { fail(e); }
};
async function afterGameChange() {
  await loadState();
  await initBrowseFilters();
  S.recs = null;
  loadBrowse(true);
  setTimeout(async () => { await loadInstalled(); }, 300);
}

// ================= upload / drag & drop =================
$("#bFile").onclick = () => $("#fileInput").click();
$("#fileInput").onchange = e => { uploadFiles([...e.target.files]); e.target.value = ""; };
let dragDepth = 0;
window.addEventListener("dragenter", e => { if (e.dataTransfer?.types?.includes("Files")) { dragDepth++; $("#drop").hidden = false; } });
window.addEventListener("dragleave", () => { if (--dragDepth <= 0) { dragDepth = 0; $("#drop").hidden = true; } });
window.addEventListener("dragover", e => e.preventDefault());
window.addEventListener("drop", e => { e.preventDefault(); dragDepth = 0; $("#drop").hidden = true; uploadFiles([...(e.dataTransfer?.files || [])]); });
async function uploadFiles(files) {
  for (const f of files) {
    try {
      status(`Uploading ${f.name} …`);
      await api("upload?name=" + encodeURIComponent(f.name), { body: f, raw: true });
      toast(`"${f.name}" added to the queue`);
    } catch (e) { fail(e); }
  }
  pollJobs(true);
}

// Jobs can also be started by the browser extension: pick those up.
setInterval(async () => {
  try {
    const jobs = await api("jobs");
    if (!jobs.some(j => !S.jobs.some(o => o.id === j.id))) return;
    await pollJobs(true);
    await loadInstalled();
  } catch (e) { console.warn(e); }
}, 3000);

// ================= queue =================
const STATE_TXT = { queued: "queued", downloading: "downloading", preparing: "preparing", confirm: "confirm", installing: "installing", done: "done", manual: "install by hand", failed: "failed", cancelled: "cancelled" };
let pollTimer = null;
async function pollJobs(open) {
  clearTimeout(pollTimer);
  try {
    const jobs = await api("jobs");
    const wasActive = S.jobs.some(j => ["queued", "downloading", "preparing", "installing", "confirm"].includes(j.state));
    const finished = jobs.filter(j => j.state === "done" && S.jobs.find(o => o.id === j.id && o.state !== "done"));
    S.jobs = jobs;
    renderJobs();
    if (open) $("#drawer").hidden = false;
    const active = jobs.filter(j => ["queued", "downloading", "preparing", "installing", "confirm"].includes(j.state));
    S.manualShown ??= new Set();
    const man = jobs.find(j => j.state === "manual" && !S.manualShown.has(j.id));
    if (man && $("#modalBack").hidden) { S.manualShown.add(man.id); showManual(man); }
    const conf = jobs.find(j => j.state === "confirm");
    if (conf && S.confirmShown !== conf.id) showConfirm(conf);
    const failed = jobs.filter(j => j.state === "failed" && S.jobs.length);
    // status bar
    const cur = active.find(j => j.state !== "queued" && j.state !== "confirm") || active[0];
    $("#queueCount").hidden = !active.length; $("#queueCount").textContent = active.length;
    $(".bar").classList.toggle("busy", !!cur);
    $("#barFill").style.width = cur ? Math.max(4, (cur.progress > 0 ? cur.progress : 0.05) * 100) + "%" : "100%";
    if (cur) status(`${cur.title}: ${cur.message || STATE_TXT[cur.state]}`);
    if (finished.length) {
      finished.forEach(j => toast(`✓ ${j.title} installed. Restart the server and the game to use it.`, "good"));
      await loadInstalled();
      if (S.tab === "browse" && !active.length) loadBrowse(1);    
      if (S.tab === "addons" && !active.length)loadAddons(1);
      if (S.tab === "history") loadHistory();
      status("Ready");
    }
    if (active.length) pollTimer = setTimeout(() => pollJobs(false), 600);
    else if (wasActive) { status("Ready"); }
  } catch (e) { console.warn(e); pollTimer = setTimeout(() => pollJobs(false), 2000); }
}
function renderJobs() {
  const ACTIVE = ["queued", "downloading", "preparing", "installing", "confirm"];
  const act = S.jobs.filter(j => ACTIVE.includes(j.state)).length;
  const fin = S.jobs.length - act;
  $("#drawerSum").textContent = S.jobs.length ? `${act ? act + " running" : ""}${act && fin ? " · " : ""}${fin ? fin + " finished" : ""}` : "";
  $("#drawerClear").hidden = !fin;
  $("#jobList").innerHTML = S.jobs.map(j => {
    const finished = !ACTIVE.includes(j.state);
    const mark = j.state === "done" ? "✓" : j.state === "manual" ? "⚠" : finished ? "!" : "•";
    const acts = [
      j.state === "confirm" ? `<button class="btn btn-accent btn-sm" data-jshow="${j.id}">Review &amp; install</button>` : "",
      ["queued", "downloading", "preparing", "confirm"].includes(j.state) ? `<button class="btn btn-sm" data-jcancel="${j.id}">Cancel</button>` : "",
      ...(j.notes || []).filter(n => n.startsWith("browser:")).map(n => `<button class="btn btn-sm" data-url="${esc(n.slice(8))}">${icon("link")}Download in browser</button>`),
      j.state === "manual" ? `<button class="btn btn-accent btn-sm" data-jmanual="${j.id}">How to install</button>` : "",
      ["failed", "cancelled"].includes(j.state) ? `<button class="btn btn-accent btn-sm" data-jretry="${j.id}">${icon("refresh")}Retry</button>` : ""
    ].join("");
    return `<div class="job ${j.state}" title="${esc(j.message || "")}">
      <div class="jt"><span class="ji">${mark}</span><span class="jn">${esc(j.title)}</span>
        ${j.state === "done" ? "" : `<span class="state ${j.state}">${STATE_TXT[j.state] || j.state}</span>`}
        ${finished ? `<button class="jx" data-jdismiss="${j.id}" title="Dismiss">×</button>` : ""}</div>
      ${j.state === "done" ? "" : `<div class="jm">${esc(j.message || "")}</div>`}
      ${finished ? "" : `<div class="jbar"><div style="width:${Math.max(3, (j.progress > 0 ? j.progress : 0.03) * 100)}%"></div></div>`}
      ${acts ? `<div class="jact">${acts}</div>` : ""}
    </div>`;
  }).join("") || '<div class="muted" style="padding:12px 6px;font-size:12.5px">No jobs. Installs and updates show up here.</div>';
}
$("#drawerClear").onclick = async () => {
  const ids = S.jobs.filter(j => ["done", "failed", "cancelled"].includes(j.state)).map(j => j.id);
  for (const id of ids) { try { await api(`jobs/${id}/dismiss`, { body: {} }); } catch { } }
  pollJobs(false);
};
$("#queueBtn").onclick = () => { $("#drawer").hidden = !$("#drawer").hidden; if (!$("#drawer").hidden) pollJobs(false); };
$("#drawerClose").onclick = () => $("#drawer").hidden = true;
$("#jobList").addEventListener("click", async e => {
  const b = e.target.closest("[data-jshow],[data-jcancel],[data-jdismiss],[data-jretry],[data-jmanual]");
  if (!b) return;
  if (b.dataset.jmanual) { const j = S.jobs.find(x => x.id === b.dataset.jmanual); if (j) showManual(j); return; }
  if (b.dataset.jshow) { const j = S.jobs.find(x => x.id === b.dataset.jshow); if (j) showConfirm(j); }
  if (b.dataset.jcancel) await api(`jobs/${b.dataset.jcancel}/cancel`, { body: {} }).catch(fail);
  if (b.dataset.jdismiss) await api(`jobs/${b.dataset.jdismiss}/dismiss`, { body: {} }).catch(fail);
  if (b.dataset.jretry) { S.confirmShown = null; await api(`jobs/${b.dataset.jretry}/retry`, { body: {} }).catch(fail); }
  pollJobs(false);
});

function showManual(j) {
  const items = j.items.filter(it => it.unknown?.length);
  openModal(`<div class="phead"><div class="h2" style="color:var(--warn)">${icon("warn")}Install by hand</div><span class="grow"></span><button class="icon-btn" data-mclose>${icon("x")}</button></div>
    <div class="mbody probs">
      ${items.map(it => `
      <div class="pcard warn">
        <div class="pc-h"><b>${esc(it.name)}</b>${it.version ? `<span class="tag mono">${esc(it.version)}</span>` : ""}${it.parent ? `<span class="muted">addon for <b>${esc(it.parent)}</b></span>` : ""}</div>
        <div class="pc-d">The manager can't tell where these files belong, so <b>nothing was installed</b>:</div>
        <div class="pc-d mono" style="font-size:12px">${it.unknown.map(u => esc(u)).join("<br>")}</div>
        <div class="pc-f">${icon("info")}<span>Usually a preset or config for another mod that goes into a folder of that mod, or is loaded through its own settings. Follow the author's instructions${it.instructions ? " below" : " on the mod page"}.</span></div>
        ${it.instructions ? `<details class="chlog" open><summary>Author's description</summary><div class="cv"><div class="desc">${sanitize(it.instructions)}</div></div></details>` : ""}
        <div class="pc-a row" style="gap:6px">
          ${it.manualFile ? `<button class="btn btn-accent btn-sm" data-mfile="${esc(it.manualFile)}">${icon("folder")}Show downloaded file</button>` : ""}
          ${it.page ? `<button class="btn btn-sm" data-url="${esc(it.page)}">${icon("link")}Open page</button>` : ""}
        </div>
        ${it.manualFile ? `<div class="muted" style="font-size:11.5px;margin-top:6px">Saved as ${esc(it.manualFile)}</div>` : ""}
      </div>`).join("")}
    </div>`);
  $("#modal").onclick = async e => {
    if (e.target.closest("[data-mclose]")) { closeModal(); return; }
    const f = e.target.closest("[data-mfile]");
    if (f) api("open", { body: { file: f.dataset.mfile } }).catch(fail);
  };
}

function showConfirm(j) {
  S.confirmShown = j.id;
  S.modalJob = j.id;
  const items = j.items.map(it => `
    <div class="pi">
      <h4>${esc(it.name)} <span class="tag mono">${esc(it.version || "?")}</span>${it.dependency ? '<span class="tag accent">required</span>' : ""}${it.replaces ? `<span class="tag">replaces ${esc(it.replaces)}</span>` : ""}</h4>
      ${it.staysDisabled ? `<div class="muted small">${icon("info")} This mod is disabled – the new version goes to plugins.disabled / mods.disabled and stays off.</div>` : ""}
      ${it.changelog?.length ? `<details class="chlog" ${j.items.length <= 2 ? "open" : ""}><summary>What's new${it.changelog.length > 1 ? ` (${it.changelog.length} versions)` : ""}</summary>${it.changelog.map(c => `
        <div class="cv"><div class="cvh"><b>${esc(c.version)}</b>${c.date ? `<span class="muted">${fmtDate(c.date)}</span>` : ""}</div><div class="desc">${c.html ? sanitize(c.html) : '<span class="muted">No notes for this version.</span>'}</div></div>`).join("")}</details>` : ""}
      ${it.targets.map(t => `<div class="tgt">${esc(t)}</div>`).join("")}
      ${it.keptConfigs ? `<div class="muted small">${it.keptConfigs} of your settings file(s) are kept</div>` : ""}
      ${it.warnings.map(w => `<div class="w">⚠ ${esc(w)}</div>`).join("")}
      ${it.skipped.length ? `<div class="muted small">Not copied: ${esc(it.skipped.join(", "))}</div>` : ""}
    </div>`).join("");
  openModal(`
    <div class="mhead"><div class="rec-icon big">${icon("layers")}</div><div style="flex:1"><h2>${j.items.every(it => it.replaces) ? "Review update" : "Review installation"}</h2>
      <div class="muted">${j.items.length > 1 ? `${j.items.length} mods will be installed – required ones first.` : "This is where the mod goes:"}</div></div></div>
    <div class="mbody"><div class="plan">${(j.notes || []).filter(n => !n.startsWith("browser:")).map(n => `<div class="note">${esc(n)}</div>`).join("")}${items}</div></div>
    <div class="mfoot"><span class="muted small">Everything is backed up first – you can revert it under "History".</span><span class="grow"></span>
      <button class="btn" id="cNo">Cancel</button><button class="btn btn-accent" id="cYes">${icon("download")}Install</button></div>`);
  $("#cYes").onclick = async () => { closeModal(); await api(`jobs/${j.id}/confirm`, { body: {} }).catch(fail); pollJobs(false); };
  $("#cNo").onclick = async () => { closeModal(); await api(`jobs/${j.id}/cancel`, { body: {} }).catch(fail); pollJobs(false); };
}

// ================= window bar (inside the app window, no Windows title bar) =================
const host = window.chrome?.webview;
if (host) {
  $("#winBtns").hidden = false;
  $("#winBtns").addEventListener("click", e => { const b = e.target.closest("[data-win]"); if (b) host.postMessage(b.dataset.win); });
  const dragArea = e => e.target.closest(".top") && !e.target.closest("button, input, select, a, .chip, .run-pill");
  document.addEventListener("mousedown", e => { if (e.button === 0 && e.detail === 1 && dragArea(e)) host.postMessage("drag"); });
  document.addEventListener("dblclick", e => { if (dragArea(e)) host.postMessage("max"); });
  host.addEventListener("message", e => {
    if (e.data === "state:max") { $("#wbMax").title = "Restore"; $("#wbMax").innerHTML = '<svg viewBox="0 0 12 12"><rect x="2.5" y="4" width="5.5" height="5.5" fill="none" stroke="currentColor" stroke-width="1.2"/><path d="M4.5 4V2.5h5v5H8" fill="none" stroke="currentColor" stroke-width="1.2"/></svg>'; }
    if (typeof e.data === "string" && e.data.startsWith("askclose:")) { askCloseCloud(JSON.parse(e.data.slice(9))); return; }
    if (e.data === "state:normal") { $("#wbMax").title = "Maximize"; $("#wbMax").innerHTML = '<svg viewBox="0 0 12 12"><rect x="2.5" y="2.5" width="7" height="7" fill="none" stroke="currentColor" stroke-width="1.2"/></svg>'; }
  });
  host.postMessage("hello");
}

// ================= start =================
function boot(step, title, sub) {
  const b = $("#boot"); if (!b) return;
  if (!step) { b.hidden = true; $(".bar").classList.remove("busy", "indet"); return; }
  b.hidden = false; $(".bar").classList.add("busy", "indet");
  $("#bootT").textContent = title; $("#bootS").textContent = sub || "";
  let seen = false;
  $$("#bootSteps span").forEach(x => { const cur = x.dataset.st === step; x.className = cur ? "cur" : seen ? "" : "done"; if (cur) seen = true; });
  status(title);
}
(async function start() {
  hydrateIcons();
  try {
    boot("game", "Reading your game folder …", "Finding SPT and its version.");
    $("#bGrid").innerHTML = Array.from({ length: 6 }, () => '<div class="skeleton"></div>').join("");
    const st = await loadState();
    await initBrowseFilters();
    if (!st.ready) { boot(null); $("#bGrid").innerHTML = ""; status("Please choose your game folder first."); $("#bEmpty").hidden = false; $("#bEmpty").textContent = "Choose your SPT game folder above (the folder with EscapeFromTarkov.exe)."; return; }
    boot("installed", "Scanning your installed mods …", "Looking through BepInEx and the server mods, checking for problems and updates. With many mods this can take a little while.");
    await loadInstalled();
    boot("browse", "Loading mods from sp-mod.com …", `${S.installed?.filter(i => !i.core).length || 0} installed mods found.`);
    await loadBrowse(true);
    boot(null); status("Ready");
    pollJobs(false);
    setInterval(() => loadState().catch(() => { }), 4000);
  } catch (e) { boot(null); fail(e); }
})();

// ---- UI scale (slider in Settings, Ctrl + / Ctrl - / Ctrl 0, Ctrl + mouse wheel, or follow Windows DPI) ----
function lsGet(k) { try { return localStorage.getItem(k); } catch { return null; } }
function lsSet(k, v) { try { localStorage.setItem(k, v); } catch { } }
function dpiScale() { return Math.round(Math.min(1.5, Math.max(0.5, 1 / (window.devicePixelRatio || 1))) * 100) / 100; }
function getScale() { return lsGet("sptmm.scaleAuto") === "1" ? dpiScale() : (parseFloat(lsGet("sptmm.scale")) || 0.9); }
function applyScale(z) {
  document.documentElement.style.zoom = z; document.documentElement.style.setProperty("--z", z);
  const r = $("#uiScale"); if (r) r.value = Math.round(z * 100);
  const v = $("#uiScaleVal"); if (v) v.textContent = Math.round(z * 100) + " %";
}
function setScale(z, manual = true) {
  z = Math.min(1.5, Math.max(0.5, Math.round(z * 20) / 20));
  if (manual) { lsSet("sptmm.scaleAuto", "0"); const a = $("#uiAuto"); if (a) a.checked = false; lsSet("sptmm.scale", z); }
  applyScale(z);
}
function stepScale(dir) { setScale(getScale() + dir * 0.05); }
document.addEventListener("keydown", e => {
  if (!e.ctrlKey) return;
  if (e.key === "+" || e.key === "=") { e.preventDefault(); stepScale(1); }
  else if (e.key === "-") { e.preventDefault(); stepScale(-1); }
  else if (e.key === "0") { e.preventDefault(); setScale(0.9); }
});
window.addEventListener("wheel", e => { if (e.ctrlKey) { e.preventDefault(); stepScale(e.deltaY < 0 ? 1 : -1); } }, { passive: false });
// while dragging only the number changes: zooming live would move the slider under the mouse and make it jump
$("#uiScale").addEventListener("input", e => { $("#uiScaleVal").textContent = e.target.value + " %"; });
$("#uiScale").addEventListener("change", e => setScale(e.target.value / 100));
$("#uiAuto").addEventListener("change", e => { lsSet("sptmm.scaleAuto", e.target.checked ? "1" : "0"); applyScale(getScale()); });
function showDpi() { const d = $("#uiDpi"); if (d) d.textContent = `Windows scaling: ${Math.round((window.devicePixelRatio || 1) * 100)} %`; if (lsGet("sptmm.scaleAuto") === "1") applyScale(dpiScale()); }
matchMedia(`(resolution: ${window.devicePixelRatio}dppx)`).addEventListener?.("change", showDpi);
window.addEventListener("resize", showDpi);
$("#uiAuto").checked = lsGet("sptmm.scaleAuto") === "1";
showDpi();
applyScale(getScale());

// ---- card size (only the tiles) ----
function setCardW(w) {
  w = Math.min(780, Math.max(340, +w || 540));
  // the slider scales the cards like a zoom (text, pictures, buttons); 540 = 100 %
  document.documentElement.style.setProperty("--cz", (w / 540).toFixed(3));
  $$(".cardSize").forEach(x => x.value = w);
  try { localStorage.setItem("sptmm.cardw", w); } catch { }
}
$$(".cardSize").forEach(x => x.addEventListener("input", e => setCardW(e.target.value)));
setCardW((() => { try { return localStorage.getItem("sptmm.cardw"); } catch { return null; } })() || 540);

$("#iRescan").onclick = async () => {
  const b = $("#iRescan"); b.disabled = true;
  try { await loadInstalled("rescan"); toast(`Rescanned: ${S.installed.length} mods`, "good"); } finally { b.disabled = false; status("Ready"); }
};

// ---- browse: cards or compact list ----
function setBView(v) {
  $("#bGrid").classList.toggle("blist", v === "list");
  $$("#bView button").forEach(x => x.classList.toggle("on", x.dataset.view === v));
  lsSet("sptmm.bview", v);
}
$("#bView").onclick = e => { const b = e.target.closest("[data-view]"); if (b) setBView(b.dataset.view); };
setBView(lsGet("sptmm.bview") || "cards");


// ---- themes (stored per viewer; applied before first paint by the snippet in index.html) ----
const THEMES = {
  stash:   { name: "ModStash", sub: "Midnight Blue", v: {} },
  bunker:  { name: "Bunker",  sub: "Graphite + Red", v: { "--bg": "#141414", "--bg2": "#18181a", "--panel": "#1c1c1d", "--panel2": "#242426", "--field": "#232325", "--hover": "#2c2c2f", "--line": "#2c2c2f", "--line2": "#3a3a3e", "--text": "#ececec", "--dim": "#9a9a9e", "--faint": "#6c6c71", "--accent": "#e0453a", "--accent2": "#ff8a80", "--on-accent": "#ffffff", "--radius": "3px", "--radius-lg": "4px" } },
  ember:   { name: "Ember",   sub: "Graphite + Amber", v: { "--bg": "#141414", "--bg2": "#18181a", "--panel": "#1c1c1d", "--panel2": "#242426", "--field": "#232325", "--hover": "#2c2c2f", "--line": "#2c2c2f", "--line2": "#3a3a3e", "--text": "#ececec", "--dim": "#9a9a9e", "--faint": "#6c6c71", "--accent": "#e8912d", "--accent2": "#ffc27a", "--on-accent": "#1a1206", "--radius": "3px", "--radius-lg": "4px" } },
  loadout: { name: "Loadout", sub: "Olive", v: { "--bg": "#13140e", "--bg2": "#171911", "--panel": "#1b1d15", "--panel2": "#23261b", "--field": "#21241a", "--hover": "#2a2e21", "--line": "#2b2f21", "--line2": "#3a3f2e", "--text": "#e8e9df", "--dim": "#a0a38f", "--faint": "#6e725d", "--accent": "#9fae3c", "--accent2": "#cbd870", "--on-accent": "#12140b", "--radius": "5px", "--radius-lg": "7px" } },
  kit:     { name: "Kit", sub: "Light", v: { "--bg": "#f2f2ef", "--bg2": "#e9e9e5", "--panel": "#ffffff", "--panel2": "#f6f6f3", "--field": "#f1f1ee", "--hover": "#e4e4df", "--line": "#dadad4", "--line2": "#c6c6bf", "--text": "#1c1c1e", "--dim": "#5a5a60", "--faint": "#8b8b91", "--accent": "#d4461b", "--accent2": "#b23810", "--on-accent": "#ffffff", "--good": "#1e9a5a", "--warn": "#b5761c", "--bad": "#d13b3b", "--bad-text": "#bd2f2f", "--good-text": "#157d47", "--desc": "#2e2e31", "--shade": "rgba(0,0,0,.16)", "--radius": "6px", "--radius-lg": "8px" } },
};
function themePrefs() { try { return JSON.parse(lsGet("modstash.theme") || "{}"); } catch { return {}; } }
function readableOn(hex) {
  const n = parseInt(hex.slice(1), 16), r = n >> 16 & 255, g = n >> 8 & 255, b = n & 255;
  return (0.299 * r + 0.587 * g + 0.114 * b) > 150 ? "#111111" : "#ffffff";
}
function themeVars(p) {
  const t = THEMES[p.id] || THEMES.stash, v = Object.assign({}, t.v);
  if (p.accent) { v["--accent"] = p.accent; v["--accent2"] = `color-mix(in srgb, ${p.accent} 62%, ${p.id === "kit" ? "#000" : "#fff"})`; v["--on-accent"] = readableOn(p.accent); }
  if (p.radius === "sharp") { v["--radius"] = "2px"; v["--radius-lg"] = "3px"; }
  if (p.radius === "round") { v["--radius"] = "8px"; v["--radius-lg"] = "12px"; }
  return v;
}
function applyTheme(p) {
  const root = document.documentElement;
  for (const k of new Set(Object.values(THEMES).flatMap(t => Object.keys(t.v)).concat(["--accent", "--accent2", "--on-accent", "--radius", "--radius-lg"]))) root.style.removeProperty(k);
  for (const [k, val] of Object.entries(themeVars(p))) root.style.setProperty(k, val);
  root.style.colorScheme = p.id === "kit" ? "light" : "dark";
  lsSet("modstash.theme", JSON.stringify(p));
  lsSet("modstash.themeVars", JSON.stringify(themeVars(p)));
  renderThemes();
}
function renderThemes() {
  const p = themePrefs(), cur = THEMES[p.id] ? p.id : "stash";
  $("#themeList").innerHTML = Object.entries(THEMES).map(([id, t]) => {
    const c = k => (t.v[k] || THEMES.stash.v[k] || getComputedStyle(document.documentElement).getPropertyValue(k) || "").trim();
    const base = { "--bg": "#0d121e", "--bg2": "#101726", "--panel": "#141b2b", "--line2": "#2e3a53", "--accent": "#86a4ea", "--good": "#4cc38a" };
    const g = k => t.v[k] || base[k];
    const acc = id === cur && p.accent ? p.accent : g("--accent");
    return `<button class="theme ${id === cur ? "on" : ""}" data-theme="${id}" title="${esc(t.name)} · ${esc(t.sub)}">
      <div class="tp" style="background:${g("--bg")}"><div class="th" style="background:${g("--bg2")}"><i style="background:${acc}"></i><i style="background:${g("--line2")};width:22px;height:4px"></i></div>
      <div class="tb"><i style="background:${g("--panel")};border-color:${g("--good")}"></i><i style="background:${g("--panel")};border-color:${acc}"></i><i style="background:${g("--panel")};border-color:${g("--line2")}"></i></div></div>
      <div class="tn">${esc(t.name)}<small>${esc(t.sub)}</small></div></button>`;
  }).join("");
  const accNow = p.accent || (THEMES[cur].v["--accent"] || "#86a4ea");
  $("#themeAccent").value = accNow;
  $$("#themeRadius button").forEach(b => b.classList.toggle("on", (b.dataset.r || "") === (p.radius || "")));
}
$("#themeList").addEventListener("click", e => { const b = e.target.closest("[data-theme]"); if (!b) return; const p = themePrefs(); applyTheme({ id: b.dataset.theme, radius: p.radius || "" }); });
$("#themeAccent").addEventListener("input", e => { const p = themePrefs(); p.id = THEMES[p.id] ? p.id : "stash"; p.accent = e.target.value; applyTheme(p); });
$("#themeAccentReset").onclick = () => { const p = themePrefs(); delete p.accent; applyTheme(p); };
$("#themeRadius").addEventListener("click", e => { const b = e.target.closest("[data-r]"); if (!b) return; const p = themePrefs(); p.radius = b.dataset.r; applyTheme(p); });
applyTheme(themePrefs());


// ================= ModStash updates =================
function mdLite(t) {
  const lines = esc(t || "").split(/\r?\n/); let out = "", inList = false;
  const inl = x => x.replace(/`([^`]+)`/g, "<code>$1</code>").replace(/\*\*([^*]+)\*\*/g, "<b>$1</b>").replace(/\[([^\]]+)\]\((https?:[^)\s]+)\)/g, '<a href="#" data-url="$2">$1</a>');
  for (const l of lines) {
    const li = l.match(/^\s*[-*+]\s+(.*)/);
    if (li) { if (!inList) { out += "<ul>"; inList = true; } out += `<li>${inl(li[1])}</li>`; continue; }
    if (inList) { out += "</ul>"; inList = false; }
    const h = l.match(/^(#{1,4})\s+(.*)/);
    if (h) out += `<h3>${inl(h[2])}</h3>`; else if (l.trim()) out += `<p>${inl(l)}</p>`;
  }
  return out + (inList ? "</ul>" : "");
}
function renderApp(a) {
  if (!a) return;
  S.app = a;
  const av = a.available;
  const btn = $("#appUpdBtn");
  btn.hidden = !av; if (av) btn.innerHTML = `${icon("up")}ModStash ${esc(av.version)}`;
  $("#appVer").textContent = "v" + a.current;
  $("#appVariant").textContent = ".NET " + (a.dotnet || "10");
  $("#appInstall").hidden = !av; if (av) $("#appInstall").innerHTML = `${icon("up")}Update to ${esc(av.version)}`;
  $("#appUpdStatus").textContent = !a.configured ? "Update source not set up yet." : av ? `Version ${av.version} is available.` : a.checked ? `Up to date (checked ${new Date(a.checked).toLocaleTimeString()}).` : "";
  $("#appCheck").disabled = !a.configured;
  for (const [id, url, what] of [["#lnkGithub", a.github, "GitHub"], ["#lnkForge", a.forge, "SPT Forge"]]) {
    const b = $(id); b.dataset.url = url || "";
    b.hidden = !url;   // only shown when there is a page to open
  }
  if (av && !S.appNotified) { S.appNotified = true; toast(`ModStash ${av.version} is available – click to update`, "", openAppUpdate); }
}
function openAppUpdate() {
  const av = S.app?.available; if (!av) return;
  openModal(`<div class="mhead"><div><h2>ModStash ${esc(av.version)}</h2><div class="muted">You have ${esc(S.app.current)}${av.published ? " · released " + fmtDate(av.published) : ""}${av.size ? " · " + fmtSize(av.size) : ""}</div></div></div>
    <div class="mbody"><div class="desc">${sanitize(mdLite(av.notes)) || '<p class="muted">No release notes.</p>'}</div>
    <div id="appProg" hidden style="margin-top:12px"><div class="muted" id="appProgText">Downloading …</div><div class="bar busy" style="width:100%;margin-top:6px"><div id="appProgBar"></div></div></div></div>
    <div class="mfoot"><button class="btn btn-ghost" data-url="${esc(av.page)}">${icon("link")}Release page</button><span class="grow"></span><button class="btn" id="appLater">Later</button>
    ${av.canInstall ? `<button class="btn btn-accent" id="appGo">${icon("download")}Update now</button>` : `<span class="muted">No download for your version – use the release page.</span>`}</div>`);
  $("#appLater").onclick = closeModal;
  const go = $("#appGo"); if (go) go.onclick = startAppUpdate;
}
async function startAppUpdate() {
  try {
    await api("appupdate/install", { body: {} });
    S.modalJob = "app";
    $("#appProg").hidden = false; $("#appGo").disabled = true; $("#appLater").disabled = true;
    const tick = async () => {
      let a; try { a = await api("appupdate"); } catch { $("#appProgText").textContent = "Restarting …"; return; }
      $("#appProgBar").style.width = Math.round((a.progress || 0) * 100) + "%";
      if (a.state === "downloading") { $("#appProgText").textContent = `Downloading … ${Math.round((a.progress || 0) * 100)} %`; setTimeout(tick, 400); }
      else if (a.state === "installing") { $("#appProgText").textContent = "Installing – ModStash restarts in a moment …"; setTimeout(tick, 1000); }
      else if (a.state === "failed") { S.modalJob = null; $("#appProgText").textContent = "Update failed: " + a.error; $("#appGo").disabled = false; $("#appLater").disabled = false; }
    };
    tick();
  } catch (e) { fail(e); }
}
$("#appUpdBtn").onclick = openAppUpdate;
$("#appInstall").onclick = () => { showTab("settings"); openAppUpdate(); };
$("#appCheck").onclick = async () => { try { const a = await api("appupdate?check=1"); S.appNotified = true; renderApp(a); if (!a.available) toast("ModStash is up to date"); else openAppUpdate(); } catch (e) { fail(e); } };
$("#sAppUpd").onchange = e => saveSettings({ checkAppUpdates: e.target.checked }).catch(fail);

// ================= support package =================
$("#sSupport").onclick = async () => {
  const b = $("#sSupport"); b.disabled = true; status("Creating support package …");
  try { const r = await api("support", { body: {} }); toast("Support package created – Explorer shows the zip"); status("Support package: " + r.file); }
  catch (e) { fail(e); } finally { b.disabled = false; }
};

// ================= mod settings editor =================
function parseCfg(text) {
  const lines = text.split(/\r?\n/), items = [];
  let sec = "", desc = [], meta = {};
  lines.forEach((l, i) => {
    const t = l.trim();
    if (/^\[.*\]$/.test(t)) { sec = t.slice(1, -1); desc = []; meta = {}; return; }
    if (t.startsWith("##")) { desc.push(t.replace(/^##\s?/, "")); return; }
    if (t.startsWith("#")) { const m = t.match(/^#\s*([^:]+):\s*(.*)$/); if (m) meta[m[1].trim().toLowerCase()] = m[2].trim(); return; }
    const m = l.match(/^\s*([^=]+?)\s*=\s?(.*)$/);
    if (m && t) {
      const range = (meta["acceptable value range"] || "").match(/From\s+(\S+)\s+to\s+(\S+)/i);
      items.push({ line: i, sec, key: m[1].trim(), value: m[2], desc: desc.join(" "), type: (meta["setting type"] || "").toLowerCase(), def: meta["default value"],
        values: meta["acceptable values"] ? meta["acceptable values"].split(/,\s*/) : null, multi: /multiple values/i.test(desc.join(" ") + " " + Object.values(meta).join(" ")),
        min: range ? range[1] : null, max: range ? range[2] : null });
      desc = []; meta = {};
    }
  });
  return { lines, items };
}
function cfgControl(it, idx) {
  const v = it.value;
  if (it.type === "boolean") return `<label class="toggle cfg-ctl"><input type="checkbox" data-ci="${idx}" ${v.trim().toLowerCase() === "true" ? "checked" : ""}><span></span></label>`;
  if (it.values && !it.multi) return `<select class="cfg-ctl" data-ci="${idx}">${it.values.map(o => `<option ${o === v.trim() ? "selected" : ""}>${esc(o)}</option>`).join("")}${it.values.includes(v.trim()) ? "" : `<option selected>${esc(v)}</option>`}</select>`;
  if (/int|single|double|float|decimal|byte|long/.test(it.type)) return `<input class="input cfg-ctl num-in" type="number" step="${/int|byte|long/.test(it.type) ? 1 : "any"}" ${it.min != null ? `min="${esc(it.min)}"` : ""} ${it.max != null ? `max="${esc(it.max)}"` : ""} data-ci="${idx}" value="${esc(v.trim())}">`;
  return `<input class="input cfg-ctl" data-ci="${idx}" value="${esc(v)}">`;
}
async function openConfigs(key) {
  let info;
  try { info = await api("configs?key=" + encodeURIComponent(key)); } catch (e) { return fail(e); }
  if (!info.files.length) return toast("No settings files found for this mod");
  const C = S.cfg = { key, info, file: null, text: "", parsed: null, mode: "form", dirty: false };
  openModal(`<div class="phead"><b>${icon("sliders")} Settings · ${esc(info.name)}</b><span class="grow"></span>
      <div class="seg" id="cfgMode"><button data-m="form" class="on">Form</button><button data-m="text">Text</button></div>
      <button class="icon-btn" id="cfgClose" title="Close">${icon("x")}</button></div>
    <div class="cfg-wrap"><div class="cfg-files">${info.files.map((f, i) => `<button class="cfg-file" data-cf="${i}" title="${esc(f.path.replaceAll("/", "\\"))}"><b>${esc(f.path.split("/").pop())}</b><small>${esc(f.path.split("/").slice(0, -1).join("\\"))}</small></button>`).join("")}</div>
    <div class="cfg-main"><div class="cfg-tools"><div class="search"><i data-i="search"></i><input id="cfgFind" placeholder="Find a setting …"></div><span class="grow"></span><span class="muted" id="cfgNote"></span></div><div id="cfgBody" class="cfg-body"></div></div></div>
    <div class="mfoot"><span class="muted" style="font-size:12.5px">The old version is kept in SPTModManager\\config-backups.</span><span class="grow"></span><button class="btn" id="cfgRevert">Revert</button><button class="btn btn-accent" id="cfgSave">${icon("check")}Save</button></div>`);
  $("#modal").classList.add("wide");
  const close = async () => { if (C.dirty && !await ask("Discard your changes?")) return; $("#modal").classList.remove("wide"); closeModal(); };
  $("#cfgClose").onclick = close;
  $("#cfgMode").onclick = e => { const b = e.target.closest("[data-m]"); if (!b) return; syncCfg(); C.mode = b.dataset.m; $$("#cfgMode button").forEach(x => x.classList.toggle("on", x === b)); drawCfg(); };
  $("#cfgFind").oninput = () => filterCfg();
  $("#cfgRevert").onclick = () => { if (C.file != null) loadCfgFile(C.file, true); };
  $("#cfgSave").onclick = saveCfg;
  $(".cfg-files").onclick = async e => { const b = e.target.closest("[data-cf]"); if (!b) return; if (C.dirty && !await ask("Discard your changes to this file?")) return; loadCfgFile(+b.dataset.cf); };
  loadCfgFile(0);
}
async function loadCfgFile(i, force) {
  const C = S.cfg; const f = C.info.files[i];
  try { const r = await api(`config?key=${encodeURIComponent(C.key)}&path=${encodeURIComponent(f.path)}`); C.text = r.text; }
  catch (e) { return fail(e); }
  C.file = i; C.dirty = false;
  C.isCfg = /\.cfg$/i.test(f.path) && /^\s*\[/m.test(C.text);
  C.parsed = C.isCfg ? parseCfg(C.text) : null;
  if (!C.isCfg && C.mode === "form") C.mode = "text";
  $$(".cfg-file").forEach((b, n) => b.classList.toggle("on", n === i));
  $$("#cfgMode button").forEach(x => { x.classList.toggle("on", x.dataset.m === C.mode); if (x.dataset.m === "form") x.disabled = !C.isCfg; });
  const client = f.path.startsWith("BepInEx/");
  $("#cfgNote").textContent = client ? (C.info.gameRunning ? "⚠ Game running – close it before saving." : "Used at the next game start.") : (C.info.serverRunning ? "⚠ Server running – close it before saving." : "Used at the next server start.");
  drawCfg();
}
function drawCfg() {
  const C = S.cfg, body = $("#cfgBody");
  $("#cfgFind").parentElement.style.visibility = C.mode === "form" ? "" : "hidden";
  if (C.mode === "text" || !C.isCfg) {
    body.innerHTML = `<textarea id="cfgText" class="cfg-text" spellcheck="false"></textarea>`;
    $("#cfgText").value = C.parsed ? C.parsed.lines.join("\n") : C.text;
    $("#cfgText").oninput = () => { C.dirty = true; };
    return;
  }
  let html = "", sec = null;
  C.parsed.items.forEach((it, idx) => {
    if (it.sec !== sec) { if (sec !== null) html += "</div>"; sec = it.sec; html += `<div class="cfg-sec"><div class="cfg-sh">${esc(sec)}</div>`; }
    const changed = it.def != null && it.value.trim() !== it.def;
    html += `<div class="cfg-row" data-row="${idx}" data-find="${esc((it.key + " " + it.desc + " " + it.sec).toLowerCase())}">
      <div class="cfg-l"><b>${esc(it.key)}</b>${it.desc ? `<small>${esc(it.desc)}</small>` : ""}</div>
      <div class="cfg-r">${cfgControl(it, idx)}${it.def != null ? `<button class="icon-btn xs cfg-def" data-def="${idx}" title="Default: ${esc(it.def)}" ${changed ? "" : "hidden"}>${icon("undo")}</button>` : ""}</div></div>`;
  });
  body.innerHTML = html + (sec !== null ? "</div>" : "") || '<div class="empty">No settings in this file.</div>';
  hydrateIcons(body);
  body.oninput = body.onchange = e => {
    const el = e.target.closest("[data-ci]"); if (!el) return;
    const it = C.parsed.items[+el.dataset.ci];
    it.value = el.type === "checkbox" ? (el.checked ? "true" : "false") : el.value;
    C.parsed.lines[it.line] = `${it.key} = ${it.value}`;
    C.dirty = true;
    const d = body.querySelector(`[data-def="${el.dataset.ci}"]`); if (d) d.hidden = it.value.trim() === it.def;
  };
  body.onclick = e => {
    const d = e.target.closest("[data-def]"); if (!d) return;
    const idx = +d.dataset.def, it = C.parsed.items[idx];
    it.value = it.def; C.parsed.lines[it.line] = `${it.key} = ${it.value}`; C.dirty = true;
    const row = body.querySelector(`[data-row="${idx}"] .cfg-r`); row.innerHTML = cfgControl(it, idx) + `<button class="icon-btn xs cfg-def" data-def="${idx}" hidden>${icon("undo")}</button>`; hydrateIcons(row);
  };
  filterCfg();
}
function filterCfg() {
  const q = ($("#cfgFind")?.value || "").trim().toLowerCase();
  $$("#cfgBody .cfg-row").forEach(r => r.hidden = q && !r.dataset.find.includes(q));
  $$("#cfgBody .cfg-sec").forEach(s => s.hidden = ![...s.querySelectorAll(".cfg-row")].some(r => !r.hidden));
}
function syncCfg() {
  const C = S.cfg, t = $("#cfgText");
  if (t) { C.text = t.value; if (C.isCfg) C.parsed = parseCfg(C.text); }
  else if (C.parsed) C.text = C.parsed.lines.join("\n");
}
async function saveCfg() {
  const C = S.cfg; syncCfg();
  const f = C.info.files[C.file];
  if (/\.json$/i.test(f.path) && !/\/\/|\/\*/.test(C.text)) {
    try { JSON.parse(C.text); } catch (e) { if (!await ask(`This is not valid JSON any more:\n${e.message}\n\nThe mod may fail to load it. Save anyway?`)) return; }
  }
  try { await api("config", { body: { key: C.key, path: f.path, text: C.text } }); C.dirty = false; toast("Saved " + f.path.split("/").pop(), "good"); }
  catch (e) { fail(e); }
}

// ================= keyboard =================
document.addEventListener("keydown", e => {
  if (!$("#modalBack").hidden) {
    if (e.ctrlKey && (e.key === "s" || e.key === "S") && S.cfg && $("#cfgSave")) { e.preventDefault(); saveCfg(); }
    if (e.ctrlKey && (e.key === "f" || e.key === "F") && $("#cfgFind")) { e.preventDefault(); $("#cfgFind").focus(); }
    return;
  }
  const tabs = ["browse", "addons", "installed", "history", "settings"];
  if (e.ctrlKey && !e.shiftKey && !e.altKey && /^[1-5]$/.test(e.key)) { e.preventDefault(); showTab(tabs[+e.key - 1]); }
  else if (e.ctrlKey && (e.key === "f" || e.key === "F")) {
    const q = { browse: "#bQuery", addons: "#aQuery", installed: "#iQuery" }[S.tab];
    e.preventDefault();
    if (!q) showTab("installed");
    const el = $(q || "#iQuery"); el.focus(); el.select();
  }
  else if (e.key === "F5") {
    e.preventDefault();
    if (S.tab === "browse") loadBrowse(true); else if (S.tab === "installed") $("#iRescan").click();
    else if (S.tab === "addons") loadAddons(); else if (S.tab === "history") loadHistory(); else loadState();
  }
});


// ================= in-app confirm / input dialogs (instead of the browser's "localhost says") =================
const ASK_OK = [
  [/^Disable all/i, "Disable all"], [/^Uninstall/i, "Uninstall"], [/^Delete all backups/i, "Delete backups"],
  [/^Delete profile/i, "Delete profile"], [/^Undo/i, "Undo"], [/^Discard/i, "Discard"], [/^Overwrite/i, "Overwrite"],
  [/first\?\s*$/i, "Install it first"], [/anyway\?\s*$/i, null], [/Save anyway\?/i, "Save anyway"],
];
let askChain = Promise.resolve();
function askFormat(text) {
  const out = [];
  for (const para of String(text || "").trim().split(/\n\s*\n/)) {
    const lines = para.split("\n").filter(l => l.trim());
    if (!lines.length) continue;
    if (lines.every(l => /^\s*[•…]/.test(l))) out.push("<ul>" + lines.map(l => `<li>${esc(l.replace(/^\s*•\s*/, ""))}</li>`).join("") + "</ul>");
    else out.push("<p>" + lines.map(esc).join("<br>") + "</p>");
  }
  return out.join("");
}
function askOpen({ title, body, ok, danger, input }) {
  const run = () => new Promise(resolve => {
    let back = $("#askBack");
    if (!back) {
      back = document.createElement("div");
      back.id = "askBack"; back.className = "ask-back"; back.hidden = true;
      back.innerHTML = `<div class="ask" role="dialog" aria-modal="true" aria-labelledby="askTitle">
        <div class="ask-head"><span class="ask-ico" id="askIco"></span><h3 id="askTitle"></h3></div>
        <div class="ask-body" id="askBody"></div><input class="input ask-input" id="askInput" hidden spellcheck="false">
        <div class="ask-foot"><button class="btn" id="askNo">Cancel</button><button class="btn" id="askYes">OK</button></div></div>`;
      document.body.appendChild(back);
    }
    $("#askIco").innerHTML = icon(danger ? "warn" : "info");
    $("#askIco").className = "ask-ico" + (danger ? " bad" : "");
    $("#askTitle").textContent = title;
    $("#askBody").innerHTML = askFormat(body);
    $("#askBody").hidden = !body;
    const inp = $("#askInput"); inp.hidden = input == null; inp.value = input ?? "";
    const yes = $("#askYes"); yes.textContent = ok || "OK"; yes.className = "btn " + (danger ? "btn-bad" : "btn-accent");
    const done = v => { back.hidden = true; document.removeEventListener("keydown", key, true); back.onclick = null; resolve(v); };
    const key = e => {
      if (e.key === "Escape") { e.preventDefault(); e.stopImmediatePropagation(); done(input == null ? false : null); }
      else if (e.key === "Enter") { e.preventDefault(); e.stopImmediatePropagation(); done(input == null ? true : inp.value); }
    };
    document.addEventListener("keydown", key, true);
    back.onclick = e => { if (e.target === back) done(input == null ? false : null); };
    $("#askNo").onclick = () => done(input == null ? false : null);
    yes.onclick = () => done(input == null ? true : inp.value);
    back.hidden = false;
    setTimeout(() => (input == null ? (danger ? $("#askNo") : yes) : inp).focus(), 0);
    if (input != null) inp.select();
  });
  const p = askChain.then(run);
  askChain = p.catch(() => { });
  return p;
}
/** Yes/no question. "Title?\n\nDetails" – the first line (up to the first "?") becomes the heading. */
function ask(msg, o = {}) {
  msg = String(msg);
  let title = msg.split("\n")[0], body = msg.slice(title.length).trim();
  const q = title.indexOf("? ");
  if (q > 0) { body = (title.slice(q + 2) + (body ? "\n\n" + body : "")).replace(/^\((.*)\)$/s, "$1"); title = title.slice(0, q + 1); }
  let ok = o.ok;
  if (!ok) for (const [re, label] of ASK_OK) if (re.test(msg)) { ok = label || (/addon/i.test(msg) ? "Install addon" : "Install anyway"); break; }
  const danger = o.danger ?? /^(Disable all|Uninstall|Delete|Undo|Discard|Overwrite)/i.test(title);
  return askOpen({ title, body, ok: ok || "OK", danger });
}
/** Text input; resolves to the text, or null when cancelled. */
function askText(label, value = "") { return askOpen({ title: label, body: "", ok: "OK", danger: false, input: value }); }


// ================= Tarkov Cloud =================
const CL = { seq: 0, busy: false, title: "", view: "control", status: null, cloudMode: false, src: "spt", conLive: false, visible: false, cfg: {}, ready: false, timer: null, outTimer: null, conTimer: null };
const CL_COL = { Cyan: "#5cc8ff", Green: "#4cc38a", Yellow: "#f2c879", Red: "#f58c8c", DarkGray: "#7d869a", Gray: "#b7c0d0", White: "#e5eaf4", DarkYellow: "#d4a72c", Magenta: "#e879f9", Err: "#f58c8c" };
const CL_KEYS = ["Project", "Account", "ProfileId", "GamePath", "LocalHeadless", "Machine", "Zone", "SshKeyFile", "SptPort", "UploadLimitMbit", "IdleMinutes"];

function cloudView(v) {
  CL.view = v;
  $$("#clViews button").forEach(b => b.classList.toggle("on", b.dataset.cv === v));
  $$("#page-cloud .cl-view").forEach(el => el.hidden = !CL.ready || el.dataset.cv !== v);
  if (v === "console" && CL.visible) conConnectCl(); else conStopCl();
}
$("#clViews").onclick = e => { const b = e.target.closest("[data-cv]"); if (b) cloudView(b.dataset.cv); };

function cloudShown(on) {
  CL.visible = on;
  if (on) { cloudPoll(true); if (CL.view === "console") conConnectCl(); }
  else conStopCl();
  cloudSchedule();
}
function cloudSchedule() {
  clearTimeout(CL.timer);
  CL.timer = setTimeout(() => cloudPoll(false), CL.visible ? 3000 : CL.busy ? 5000 : 20000);
  clearInterval(CL.outTimer);
  if (CL.visible || CL.busy) CL.outTimer = setInterval(cloudOut, CL.visible ? 700 : 4000);
}

// ---------- state ----------
async function cloudPoll(force) {
  try { cloudApply(await api(force ? "cloud/status" : "cloud/state", force ? { body: {} } : {})); }
  catch (e) { if (CL.visible) console.warn(e); }
  cloudSchedule();
}
function cdot(el, cls) { el.className = "cdot" + (cls ? " " + cls : ""); }
function cloudApply(st) {
  CL.ready = st.ready;
  $("#clSetup").hidden = st.ready;
  $("#clViews").hidden = !st.ready;
  $("#clHome").textContent = st.home ? "· " + st.home : "";
  $("#clFolder").value = st.home || "";
  $("#clScriptsVer").textContent = st.scripts || "";
  $$("#page-cloud .cl-view").forEach(el => el.hidden = !st.ready || el.dataset.cv !== CL.view);
  const badge = $("#cloudBadge");
  if (!st.ready) { badge.hidden = true; return; }
  if (st.busy !== CL.busy || (st.busy && st.title !== CL.title)) clSetBusy(st.busy, st.title);
  if (st.config && JSON.stringify(st.config) !== JSON.stringify(CL.cfg)) clFillConfig(st.config);
  clSetMode(st.serverInCloud);
  const sd = st.status || {};
  $("#clSpin").hidden = !sd.refreshing;
  if (sd.data) clShowStatus(sd.data, st.tunnel);
  else if (sd.error) { cdot($("#clVmDot"), "bad"); $("#clVmTxt").textContent = "Setup needed"; $("#clVmSub").textContent = sd.error; }
  // changes since the last Update mods
  const ch = st.changes || {};
  const box = $("#clChange");
  if (ch.mods) { box.hidden = false; $("#clChangeTxt").textContent = "Your mods changed since the last Update mods – the headless" + (CL.cloudMode ? " and the cloud SPT server" : "") + " still use" + (CL.cloudMode ? "" : "s") + " the old ones."; $("#clChangeGo").textContent = "Update mods"; $("#clChangeGo").dataset.go = "update"; }
  else if (ch.configs) { box.hidden = false; $("#clChangeTxt").textContent = "Your BepInEx settings changed since they were last sent to the cloud."; $("#clChangeGo").textContent = "Update configs"; $("#clChangeGo").dataset.go = "syncconfigs"; }
  else box.hidden = true;
  const vmOn = sd.data && sd.data.vm === "RUNNING";
  badge.hidden = !(ch.mods || ch.configs || vmOn || st.busy);
  badge.className = "count cl-dot" + (ch.mods || ch.configs ? " chg" : " on");
  badge.textContent = ch.mods || ch.configs ? "!" : st.busy ? "…" : "●";
  badge.title = ch.mods ? "Mods changed – Update mods" : ch.configs ? "Settings changed – Update configs" : vmOn ? "Cloud server running" : st.busy ? st.title : "";
  if (CL.view === "console" && CL.visible && !CL.conLive && vmOn && CL.lastVm !== "RUNNING") conConnectCl();
  CL.lastVm = sd.data && sd.data.vm;
}
function clSetMode(cloud) {
  CL.cloudMode = cloud;
  $("#clMoveTxt").textContent = cloud ? "Move SPT server back to this PC" : "Move SPT server to the cloud";
  $("#clMoveSub").textContent = cloud ? "downloads your profile again" : "frees ~4 GB RAM on your PC – PLAY SPT then starts everything in the cloud";
  $("#clPlaySub").textContent = cloud ? "Cloud server, SPT server and headless – opens the launcher (same as PLAY SPT)" : "Start cloud server, headless and tunnel (start your SPT server first)";
  $("#clBackupSub").textContent = cloud ? "cloud profile to this PC" : "only with the server in the cloud";
  if (!CL.busy) $("#clBackup").disabled = !cloud;
}
function clShowStatus(s, tunnel) {
  CL.status = s;
  const running = s.vm === "RUNNING";
  if (running) { cdot($("#clVmDot"), "warn"); $("#clVmTxt").textContent = "Running"; $("#clVmSub").textContent = `costs per hour · ${s.ip || ""}`; }
  else if (s.vm === "none") { cdot($("#clVmDot")); $("#clVmTxt").textContent = "Not created"; $("#clVmSub").textContent = "Settings › Create cloud server"; }
  else { cdot($("#clVmDot"), "good"); $("#clVmTxt").textContent = "Off"; $("#clVmSub").textContent = `no hourly cost · ${s.zone || ""}`; }
  if (s.mode === "cloud") { $("#clSptTxt").textContent = "In the cloud"; cdot($("#clSptDot"), running ? "good" : ""); $("#clSptSub").textContent = running ? "start the game with PLAY SPT / Play" : "starts with Play"; }
  else { $("#clSptTxt").textContent = "On this PC"; cdot($("#clSptDot"), s.spt === "running" ? "good" : ""); $("#clSptSub").textContent = s.spt === "running" ? "running" : "not running – start it before Play"; }
  const t = tunnel || s.tunnel;
  cdot($("#clTunDot"), t ? "good" : ""); $("#clTunTxt").textContent = t ? "Open" : "Closed";
  $("#clTunSub").textContent = tunnel ? "held by ModStash – keep it open (or in the tray) while playing" : s.tunnel ? "open (another window holds it)" : "";
}
$("#clRefresh").onclick = () => cloudPoll(true);

// ---------- output ----------
const clOut = $("#clOut");
function clLine(text, cls, color) {
  const stick = clOut.scrollTop + clOut.clientHeight >= clOut.scrollHeight - 30;
  const d = document.createElement("div");
  d.textContent = text === "" ? " " : text;
  if (cls) d.className = cls;
  if (color) d.style.color = color;
  clOut.appendChild(d);
  while (clOut.childElementCount > 5000) clOut.firstElementChild.remove();
  if (stick) clOut.scrollTop = clOut.scrollHeight;
}
function clHandle(raw) {
  const t = raw.replace(/\x1B\[[0-9;?]*[A-Za-z]/g, "");
  let m;
  if ((m = /^##P## (\d+)\|(.*)$/.exec(t))) { $("#clProg").hidden = false; $("#clProgBar").style.width = m[1] + "%"; $("#clProgTxt").textContent = `${m[1]} %   ${m[2]}`; return; }
  if ((m = /^##BEGIN## (.*)$/.exec(t))) { clSetBusy(true, m[1]); $("#clProg").hidden = true; $("#clProgBar").style.width = "0"; clLine(""); clLine("› " + m[1] + "   " + new Date().toLocaleTimeString(), "l-head"); return; }
  if ((m = /^##END## (-?\d+)\|(\d+)$/.exec(t))) {
    const code = +m[1], secs = +m[2], mm = Math.floor(secs / 60), ss = String(secs % 60).padStart(2, "0");
    if (code === 0) clLine(`Done (${mm}:${ss} min)`, "l-ok"); else clLine(`Stopped with an error (code ${code}) – see the red lines above.`, "l-err");
    const title = CL.title;
    $("#clProg").hidden = true; clSetBusy(false);
    if (!CL.visible && !CL.replay) toast(`Tarkov Cloud: ${title} – ${code === 0 ? "done" : "failed"}`, code === 0 ? "good" : "bad", () => { showTab("cloud"); cloudView("control"); });
    setTimeout(() => cloudPoll(false), 300);
    return;
  }
  if (t === "##TUNNELOPEN##") { setTimeout(() => cloudPoll(false), 500); return; }
  if ((m = /^##(\w+)## ?(.*)$/.exec(t))) { clLine(m[2], m[1] === "Red" || m[1] === "Err" ? "l-err" : "", CL_COL[m[1]]); return; }
  if (t.startsWith("JSON ")) return;
  clLine(t);
}
let clOutBusy = false;
async function cloudOut() {
  if (clOutBusy || !CL.ready) return;
  clOutBusy = true;
  try {
    const r = await api("cloud/out?since=" + CL.seq);
    if (r.reset) clOut.replaceChildren();
    CL.replay = CL.seq === 0;
    r.lines.forEach(clHandle);
    CL.replay = false;
    CL.seq = r.seq;
  } catch { } finally { clOutBusy = false; }
}
function clSetBusy(b, title) {
  CL.busy = b; CL.title = b ? title : "";
  $$("#page-cloud [data-crun], #clMove, #clGrow, #clSwitch, #clChangeGo").forEach(x => x.disabled = b);
  if (!b) $("#clBackup").disabled = !CL.cloudMode;
  $("#clCancel").hidden = !b;
  $("#clRunTitle").textContent = b ? "Running: " + title : "Output";
  $("#clRunTitle").classList.toggle("running", b);
  cloudSchedule();
}
$("#clClear").onclick = () => clOut.replaceChildren();
$("#clCancel").onclick = async () => {
  if (await ask(`Cancel “${CL.title}”?\n\nUploads can be resumed later – finished parts are kept.`, { ok: "Cancel it", danger: true })) api("cloud/cancel", { body: {} }).then(cloudApply).catch(fail);
};
async function cloudRun(action, title, args = []) {
  if (CL.busy) { toast("Tarkov Cloud is busy: " + CL.title, "bad"); return; }
  cloudView("control");
  try { cloudApply(await api("cloud/run", { body: { action, title, args } })); cloudOut(); }
  catch (e) { fail(e); }
}
$("#page-cloud").addEventListener("click", async e => {
  const b = e.target.closest("[data-crun]");
  if (b) {
    if (b.dataset.confirm && !(await ask(b.dataset.title + "?\n\n" + b.dataset.confirm, { ok: b.dataset.title }))) return;
    cloudRun(b.dataset.crun, b.dataset.title, b.dataset.args ? b.dataset.args.split(" ") : []);
    return;
  }
  const o = e.target.closest("[data-copen]");
  if (o) api("cloud/open", { body: { what: o.dataset.copen } }).catch(fail);
});
$("#clChangeGo").onclick = () => { const go = $("#clChangeGo").dataset.go; cloudRun(go, go === "update" ? "Update mods" : "Update configs"); };
$("#clChangeOk").onclick = async () => {
  if (await ask("Mark the cloud server as up to date?\n\nOnly if you already updated it another way (e.g. with TarkovCloud.exe). The reminder comes back with the next mod change.", { ok: "Mark up to date" }))
    api("cloud/synced", { body: {} }).then(cloudApply).catch(fail);
};
$("#clMove").onclick = async () => {
  if (CL.cloudMode) {
    if (!(await ask("Move the SPT server back to this PC?\n\nThe cloud SPT server is stopped and your profile is downloaded into SPT_Runtime\\user\\profiles.\nAfterwards PLAY SPT starts the server on your PC again.", { ok: "Move back" }))) return;
    cloudRun("tolocal", "Move SPT server back to this PC");
  } else {
    if (!(await ask("Move the SPT server to the cloud?\n\nClose your SPT server first.\n\nYour server, server mods and profiles are uploaded, and the server is started once to check it works (10–30 min). If the cloud disk is too small it grows automatically (about $0.10 per GB per month).\n\nAfterwards PLAY SPT starts everything in the cloud.", { ok: "Move to cloud" }))) return;
    cloudRun("tocloud", "Move SPT server to the cloud", ["-AllowGrow"]);
  }
};
$("#clGrow").onclick = async () => {
  const v = await askText("New disk size in GB (it can only grow; about $0.10 per GB per month)", CL.cfg.DiskGB || "200");
  if (v === null) return;
  if (!/^\d+$/.test(v.trim())) { toast("Please enter a number.", "bad"); return; }
  cloudRun("growdisk", `Grow disk to ${v.trim()} GB`, ["-SizeGB", v.trim()]);
};
$("#clSwitch").onclick = async () => {
  const proj = $("#clSwProject").value.trim(), acc = $("#clSwAccount").value.trim();
  if (!/^[a-z][a-z0-9-]{4,28}[a-z0-9]$/.test(proj)) { $("#clSwMsg").textContent = "Enter a valid project ID (e.g. tarkov-cloud-123456)."; return; }
  if (acc && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(acc)) { $("#clSwMsg").textContent = "That does not look like an e-mail address."; return; }
  $("#clSwMsg").textContent = "";
  const txt = `Switch server to “${proj}”?\n\n` +
    "1. The old server is stopped and your profile is backed up to this PC.\n" +
    "2. The new server gets the same machine type and disk size; the disk is copied into the new project (no upload). If that is not possible, everything is uploaded from this PC (several hours).\n" +
    (acc ? "3. Your browser opens once – sign in with " + acc + ".\n" : "") +
    "\nThe old server is only switched off, never deleted. The new project needs a billing account.";
  if (!(await ask(txt, { ok: "Switch server" }))) return;
  const extra = ["-NewProject", proj]; if (acc) extra.push("-NewAccount", acc);
  cloudRun("switchserver", "Switch server to " + proj, extra);
};
async function clPick() {
  try { const st = await api("cloud/folder", { body: { pick: true } }); cloudApply(st); if (st.ready) toast("Tarkov Cloud folder: " + st.home, "good"); }
  catch (e) { fail(e); }
}
$("#clPick").onclick = clPick; $("#clPick2").onclick = clPick;

// ---------- settings ----------
function clFillConfig(v) {
  CL.cfg = v || {};
  CL_KEYS.forEach(k => { const el = $("#cfg-" + k); if (el && document.activeElement !== el) el.value = CL.cfg[k] ?? ""; });
  if (CL.cfg.DiskGB) $("#clDiskSub").textContent = `configured: ${CL.cfg.DiskGB} GB`;
  $("#clSwFrom").textContent = (CL.cfg.Project || "–") + (CL.cfg.Account ? "  ·  " + CL.cfg.Account : "");
}
$("#clSave").onclick = async () => {
  const values = {}; CL_KEYS.forEach(k => values[k] = $("#cfg-" + k).value);
  try { cloudApply(await api("cloud/config", { body: { values } })); $("#clSaveMsg").textContent = "Saved ✓"; }
  catch (e) { $("#clSaveMsg").textContent = "Could not save: " + e.message; }
  setTimeout(() => $("#clSaveMsg").textContent = "", 3500);
};

// ---------- copy ----------
async function clCopy(container, what) {
  const lines = [...container.children].filter(d => !d.classList.contains("hide")).map(d => d.textContent.replace(/ /g, ""));
  if (!lines.length) { toast("Nothing to copy yet"); return; }
  try { await navigator.clipboard.writeText(lines.join("\r\n")); toast(`${what}: ${lines.length} lines copied – paste with Ctrl+V`, "good"); }
  catch (e) { fail(e); }
}
$("#clCopyOut").onclick = () => clCopy(clOut, "Output");

// ---------- server console ----------
const clCon = $("#clConView");
const CL_ANSI = { 30: "#5b6478", 31: "#f58c8c", 32: "#4cc38a", 33: "#f2c879", 34: "#7aa2f7", 35: "#e08cf0", 36: "#5cc8ff", 37: "#d6dbe4",
                  90: "#7d869a", 91: "#ff9d9d", 92: "#7be3b0", 93: "#ffe08a", 94: "#9ab8ff", 95: "#f1a7ff", 96: "#8fe0ff", 97: "#ffffff" };
function clConLine(raw) {
  const d = document.createElement("div");
  let color = null, bold = false, last = 0, m;
  const re = /\x1B\[([0-9;]*)m/g;
  const push = txt => { if (!txt) return; const sp = document.createElement("span"); sp.textContent = txt; if (color) sp.style.color = color; if (bold) sp.style.fontWeight = 700; d.appendChild(sp); };
  while ((m = re.exec(raw))) {
    push(raw.slice(last, m.index)); last = re.lastIndex;
    for (const c of (m[1] || "0").split(";").map(Number)) { if (c === 0) { color = null; bold = false; } else if (c === 1) bold = true; else if (CL_ANSI[c]) color = CL_ANSI[c]; }
  }
  push(raw.slice(last).replace(/\x1B\[[0-9;?]*[A-Za-z]/g, ""));
  if (!d.childNodes.length) d.textContent = " ";
  if (!color && /\b(error|exception|failed)\b/i.test(raw)) d.style.color = "#f58c8c";
  else if (!color && /\bwarn(ing)?\b/i.test(raw)) d.style.color = "#f2c879";
  const f = $("#clConFilter").value.trim().toLowerCase();
  if (f && !d.textContent.toLowerCase().includes(f)) d.classList.add("hide");
  return d;
}
function clConState(state, text) { cdot($("#clConDot"), state === "live" ? "good" : state === "error" ? "bad" : ""); $("#clConTxt").textContent = text; }
async function conConnectCl() {
  const s = CL.status;
  if (!s || s.vm !== "RUNNING") { clConState("off", "cloud server is off – start it with Play"); conStopCl(); return; }
  if (CL.src === "spt" && s.mode !== "cloud") { clConState("off", "your SPT server runs on this PC – see its own console window"); conStopCl(); return; }
  clCon.replaceChildren(); CL.conLive = true; clConState("wait", "connecting …");
  try {
    const r = await api("cloud/console", { body: { source: CL.src } });
    if (r.state !== "live") { CL.conLive = false; clConState("off", "cloud server is off – start it with Play"); return; }
    clConState("live", (CL.src === "headless" ? "Headless" : "SPT server") + " – live from " + r.ip);
    clearInterval(CL.conTimer);
    CL.conTimer = setInterval(async () => {
      try {
        const d = await api("cloud/console");
        if (d.lines.length) {
          const frag = document.createDocumentFragment(); d.lines.forEach(l => frag.appendChild(clConLine(l)));
          clCon.appendChild(frag);
          while (clCon.childElementCount > 8000) clCon.firstElementChild.remove();
          if ($("#clConFollow").checked) clCon.scrollTop = clCon.scrollHeight;
        }
        if (!d.running && CL.conLive) { CL.conLive = false; clearInterval(CL.conTimer); clConState("error", "connection ended – click Reconnect"); }
      } catch { }
    }, 400);
  } catch (e) { CL.conLive = false; clConState("error", e.message); }
}
function conStopCl() {
  clearInterval(CL.conTimer);
  if (CL.conLive) api("cloud/console", { body: { source: "stop" } }).catch(() => { });
  CL.conLive = false;
}
$("#clSrc").onclick = e => { const b = e.target.closest("[data-src]"); if (!b) return; $$("#clSrc button").forEach(x => x.classList.toggle("on", x === b)); CL.src = b.dataset.src; conConnectCl(); };
$("#clConReconnect").onclick = () => conConnectCl();
$("#clConClear").onclick = () => clCon.replaceChildren();
$("#clConFilter").oninput = () => { const f = $("#clConFilter").value.trim().toLowerCase(); [...clCon.children].forEach(d => d.classList.toggle("hide", !!f && !d.textContent.toLowerCase().includes(f))); };
$("#clConCopy").onclick = () => clCopy(clCon, CL.src === "headless" ? "Headless log" : "SPT server log");

// first look (header badge, finished-job toasts) without opening the tab
setTimeout(() => cloudPoll(false), 1500);


// ---------- closing ModStash while Tarkov Cloud runs ----------
let closeAsking = false;
function askCloseCloud(m) {
  if (closeAsking) return;
  closeAsking = true;
  const back = document.createElement("div");
  back.className = "ask-back";
  const busy = m.busy ? `<p class="cc-busy">${icon("warn")}<span>Still working: <b>${esc(m.title)}</b> – it is cancelled if you close.</span></p>` : "";
  back.innerHTML = `<div class="ask cc" role="dialog" aria-modal="true">
    <div class="ask-head"><span class="ask-ico">${icon("cloud")}</span><h3>Your cloud server is still running</h3></div>
    <div class="ask-body"><p>${m.tunnel ? "ModStash holds the tunnel your game uses to reach the server. " : ""}What should happen?</p>${busy}</div>
    <div class="cc-opts">
      <button class="cc-opt main" data-cc="keep">${icon("play")}<span><b>Keep playing</b><em>ModStash goes to the tray next to the clock – the tunnel stays open.</em></span></button>
      <button class="cc-opt" data-cc="stop">${icon("stop")}<span><b>Stop cloud server and close</b><em>Saves your profile and switches the server off – no hourly cost.</em></span></button>
      <button class="cc-opt" data-cc="now">${icon("x")}<span><b>Close anyway</b><em>The tunnel closes${m.tunnel ? " and your game loses the server" : ""}; the server switches itself off after a while.</em></span></button>
    </div>
    <div class="ask-foot"><button class="btn" data-cc="cancel">Cancel</button></div></div>`;
  document.body.appendChild(back);
  const done = v => {
    back.remove(); closeAsking = false; document.removeEventListener("keydown", key, true);
    if (v && v !== "cancel") host.postMessage("close:" + v);
  };
  const key = e => { if (e.key === "Escape") { e.preventDefault(); e.stopImmediatePropagation(); done("cancel"); } };
  document.addEventListener("keydown", key, true);
  back.onclick = e => { const b = e.target.closest("[data-cc]"); if (b) done(b.dataset.cc); else if (e.target === back) done("cancel"); };
  setTimeout(() => back.querySelector(".cc-opt.main")?.focus(), 0);
}
$$("#page-cloud .cl-tile").forEach(t => { if (!t.title) t.title = [t.querySelector("b")?.textContent, t.querySelector("span")?.textContent].filter(Boolean).join(" – "); });

$("#clMapCheck").onclick = async () => {
  const b = $("#clMapCheck"); if (b.disabled) return;
  b.disabled = true;
  cloudView("control");
  clLine(""); clLine("› Map data check   " + new Date().toLocaleTimeString(), "l-head");
  clLine("Asking the SPT server for the map data the game loads … (can take a minute)", "", CL_COL.Cyan);
  try { const r = await api("cloud/mapcheck", { body: {} }); r.lines.forEach(l => clLine(l, "", /^\S/.test(l) ? CL_COL.Green : CL_COL.Gray)); clLine("Done", "l-ok"); }
  catch (e) { clLine(e.message, "l-err"); }
  finally { b.disabled = CL.busy; }
};
     