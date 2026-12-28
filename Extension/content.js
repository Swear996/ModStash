// ModStash 3.8.5
// Marks mods on sp-mod.com that ModStash has installed.
let byId = new Map(), byName = new Map(), timer = null, loaded = false;
const norm = s => (s || "").toLowerCase().replace(/[^\p{L}\p{N}]/gu, "");

// One status line under the name: badge (if installed) and Install/Update button.
const jobs = new Map(); // mod id -> { text, busy, error }

function child(parent, cls, tag) {
  let e = parent.querySelector(":scope > ." + cls);
  if (!e) { e = document.createElement(tag); e.className = cls; parent.append(e); }
  return e;
}

function set(e, prop, value) { if (e[prop] !== value) e[prop] = value; }

function badge(heading, mod, id, noButton) {
  const job = jobs.get(id);
  const row = child(heading, "modstash-row", "span");
  if (mod) {
    const b = child(row, "modstash-badge", "span");
    set(b, "className", `modstash-badge modstash-${mod.newVersion ? "update" : "ok"}`);
    set(b, "textContent", mod.newVersion
      ? `⬆ Update: ${mod.version || "?"} → ${mod.newVersion}`
      : `✔ Installed ${mod.version || ""}${mod.enabled ? "" : " (disabled)"}`);
  }
  if ((mod && !mod.newVersion && !job) || noButton) {
    row.querySelector(":scope > .modstash-btn")?.remove();
    return;
  }
  let btn = row.querySelector(":scope > .modstash-btn");
  if (!btn) row.append(btn = newButton("modstash-btn"));
  btn.dataset.id = id;
  set(btn, "textContent", job ? job.text : mod ? "⬆ Update" : "⬇ Install");
  set(btn, "disabled", !!job?.busy);
  set(btn, "title", job?.error || "Download and install with ModStash");
}

function newButton(cls) {
  const btn = document.createElement("button");
  btn.className = cls;
  btn.type = "button";
  // It can sit inside the card link: keep the site from opening the mod page.
  for (const type of ["pointerdown", "mousedown", "mouseup", "pointerup"])
    btn.addEventListener(type, e => e.stopPropagation());
  btn.addEventListener("click", e => {
    e.preventDefault();
    e.stopPropagation();
    if (e.isTrusted) start(Number(btn.dataset.id)); // real clicks only
  });
  return btn;
}

// Mod page: a second big button under the site's own download button.
function bigButtons(mod, id) {
  const job = jobs.get(id);
  const wanted = !mod || !!mod.newVersion || !!job;
  for (const download of document.querySelectorAll("button")) {
    if (!download.textContent.includes("Download Latest Version")) continue;
    const box = (download.closest("[data-flux-modal-trigger]") || download).parentElement;
    let btn = box.nextElementSibling?.matches(".modstash-big") ? box.nextElementSibling : null;
    if (!wanted) { btn?.remove(); continue; }
    if (!btn) box.after(btn = newButton("modstash-big"));
    btn.dataset.id = id;
    btn.classList.toggle("modstash-big-update", !!mod?.newVersion);
    set(btn, "textContent", job ? job.text : mod ? `⬆ Update with ModStash (${mod.newVersion})` : "⬇ Install with ModStash");
    set(btn, "disabled", !!job?.busy);
    set(btn, "title", job?.error || "Download and install with ModStash");
  }
}

function show(id, job) { jobs.set(id, job); mark(); }

async function start(id) {
  if (jobs.get(id)?.busy) return;
  show(id, { text: "Starting…", busy: true });
  let job = await chrome.runtime.sendMessage({ type: "install", id }).catch(() => null);
  while (job && !job.error) {
    if (job.state === "done") { jobs.delete(id); return refresh(); }
    if (job.state === "failed" || job.state === "cancelled") { job = { error: job.message || job.state }; break; }
    if (job.state === "manual") return show(id, { text: "Finish in ModStash", busy: true });
    show(id, { text: job.state === "confirm" ? "Confirm in ModStash" : `${job.state}…`, busy: true });
    await new Promise(r => setTimeout(r, 1000));
    job = await chrome.runtime.sendMessage({ type: "job", id: job.id }).catch(() => null);
  }
  const error = job?.error || "Extension error, reload the page";
  show(id, { text: `✖ ${error.slice(0, 60)} (retry)`, error });
}

function find(href, heading) {
  const id = Number(href.match(/\/mod\/(\d+)/)?.[1]);
  if (byId.has(id)) return byId.get(id);
  // Mods installed by hand may have no site ID: compare the title instead.
  const title = heading.cloneNode(true);
  title.querySelectorAll("span.text-nowrap, .modstash-row").forEach(x => x.remove());
  return byName.get(norm(title.textContent));
}

function decorate(href, heading, detail) {
  const id = Number(href.match(/\/mod\/(\d+)/)?.[1]);
  if (!loaded || !id) return;
  const mod = find(href, heading);
  badge(heading, mod, id, detail);
  if (detail) bigButtons(mod, id);
}

function mark() {
  // List and search cards: the whole card is one link with an h3 inside.
  for (const a of document.querySelectorAll('a[href*="/mod/"]')) {
    const h = a.querySelector("h3");
    if (h) decorate(a.href, h);
  }
  // Mod detail page: the title is the h2 that carries the version number.
  if (location.pathname.startsWith("/mod/")) {
    const h = [...document.querySelectorAll("h2")].find(x => x.querySelector(":scope > span.text-nowrap"));
    if (h) decorate(location.href, h, true);
  }
}

async function refresh() {
  const data = await chrome.runtime.sendMessage({ type: "mods" }).catch(() => null);
  if (!data) return;
  loaded = true;
  byId = new Map();
  for (const m of data.mods.filter(m => m.id > 0))
    if (!byId.has(m.id) || m.newVersion) byId.set(m.id, m);
  byName = new Map();
  for (const m of data.mods.filter(m => !(m.id > 0)))
    for (const n of [m.name, m.siteName]) if (n) byName.set(norm(n), m);
  document.querySelectorAll(".modstash-row, .modstash-big").forEach(b => b.remove());
  mark();
}

// The site swaps pages without reloading, so watch for new content.
new MutationObserver(() => { clearTimeout(timer); timer = setTimeout(mark, 200); })
  .observe(document.documentElement, { childList: true, subtree: true });
document.addEventListener("visibilitychange", () => { if (!document.hidden) refresh(); });
refresh();
