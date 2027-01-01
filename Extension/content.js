// ModStash 3.8.12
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
  if (!chrome.runtime?.id) return; // the extension was reloaded, a new script has taken over
  passPictures();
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
  if (!collecting) { settled.clear(); wanted.clear(); } // ask ModStash again, it may have been restarted or emptied
  if (!data) return passPictures();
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

// Pictures you see on the site are cut out of a screenshot for ModStash, each one once.
const settled = new Set(); // ModStash has these
const wanted = new Set();  // ModStash asked for these
const MIN_SIZE = 100; // smaller ones (search box) would look blurry in ModStash
const COVERED = "pictures are covered";
let passing = false, collecting = false, lastScroll = 0, lastPass = 0, retry = null, coveredWait = 5000;
const sleep = ms => new Promise(r => setTimeout(r, ms));
const frame = () => new Promise(r => requestAnimationFrame(r));
const ask = msg => chrome.runtime.sendMessage(msg);
const again = ms => { clearTimeout(retry); retry = setTimeout(passPictures, ms); };

// Every mod picture on the page, on screen or not, each address once.
function allPictures() {
  const seen = new Set();
  return [...document.querySelectorAll('img[src^="https://files.sp-mod.com/mods/"], img[src^="https://files.sp-mod.com/addons/"]')].filter(img => {
    const r = img.getBoundingClientRect();
    if (r.width < MIN_SIZE || r.height < MIN_SIZE || seen.has(img.src)) return false;
    seen.add(img.src);
    return true;
  });
}

// Completely on screen and loaded; the others get their turn when you scroll to them.
function onScreen(img) {
  const r = img.getBoundingClientRect(), page = document.documentElement;
  return img.complete && img.naturalWidth > 0 && r.left >= 0 && r.top >= 0 &&
    r.right <= Math.min(innerWidth, page.clientWidth) && r.bottom <= Math.min(innerHeight, page.clientHeight);
}

// Nothing (menu, dialog, header) may lie on top of the picture.
function uncovered(img) {
  const r = img.getBoundingClientRect();
  return [0.1, 0.5, 0.9].every(x => [0.1, 0.5, 0.9].every(y =>
    document.elementFromPoint(r.left + r.width * x, r.top + r.height * y) === img));
}

// Sorts addresses into settled and wanted. Throws when ModStash does not answer.
async function askFor(urls) {
  urls = urls.filter(u => !settled.has(u) && !wanted.has(u));
  if (!urls.length) return;
  const r = await ask({ type: "missing", urls });
  if (!r?.missing) throw new Error(r?.error || "no answer");
  const need = new Set(r.missing);
  for (const u of urls) (need.has(u) ? wanted : settled).add(u);
}

// While you browse: takes what is on screen, as soon as the page rests for a moment.
async function passPictures() {
  if (passing || collecting || document.hidden || !chrome.runtime?.id) return;
  if (!allPictures().some(i => !settled.has(i.src) && onScreen(i))) return;
  const rest = Math.max(lastScroll + 120, lastPass + 550) - Date.now();
  if (rest > 0) return again(rest + 5);
  const error = await pass();
  if (!chrome.runtime?.id) return;
  if (error === COVERED) { again(coveredWait); coveredWait = Math.min(coveredWait * 2, 120000); }
  else { coveredWait = 5000; again(error ? 4000 : 550); } // stops by itself when nothing is left
}

// One round. Returns an error text, or "" when it worked.
async function pass() {
  passing = true;
  let error = "";
  try {
    await askFor(allPictures().filter(onScreen).map(i => i.src));
    const pics = allPictures().filter(i => wanted.has(i.src) && onScreen(i));
    if (pics.length) error = await shootPictures(pics);
  } catch (e) { error = e.message || String(e); }
  passing = false;
  lastPass = Date.now();
  document.documentElement.dataset.modstashPictures = error || "ok";
  return error;
}

async function shootPictures(pics) {
  // "Loaded" is not yet "painted": without this the screenshot can show an empty tile.
  await Promise.race([Promise.all(pics.map(i => i.decode().catch(() => { }))), sleep(3000)]);
  const started = Date.now();
  let cuts = [];
  try {
    // For a moment the pictures go on top, without hover zoom and without badges over them.
    pics.forEach(i => i.classList.add("modstash-shoot"));
    await frame(); await frame();
    cuts = pics.filter(i => onScreen(i) && uncovered(i)).map(img => {
      const r = img.getBoundingClientRect();
      return { img, url: img.src, x: r.left, y: r.top, w: r.width, h: r.height };
    });
    if (!cuts.length) return lastScroll >= started - 120 ? "" : COVERED;
    const r = await ask({ type: "shoot" });
    if (!r?.ok) return r?.error || "no answer";
    // Moved or changed while the screenshot was taken: leave it for the next one.
    cuts = lastScroll >= started ? [] : cuts.filter(c => {
      const n = c.img.getBoundingClientRect();
      return c.img.isConnected && c.img.src === c.url && n.left === c.x && n.top === c.y && n.width === c.w && n.height === c.h && uncovered(c.img);
    });
  } finally { pics.forEach(i => i.classList.remove("modstash-shoot")); }
  const r = await ask({ type: "save", width: innerWidth, cuts: cuts.map(({ url, x, y, w, h }) => ({ url, x, y, w, h })) });
  for (const url of r?.done || []) { settled.add(url); wanted.delete(url); }
  return r ? r.error || "" : "no answer";
}

// Popup button: scrolls through this page once and takes every picture on it.
async function collect(retake) {
  if (collecting) return { error: "already working" };
  collecting = true;
  const back = scrollY;
  try {
    while (passing) await sleep(50);
    const urls = allPictures().map(i => i.src);
    if (retake) urls.forEach(u => { settled.delete(u); wanted.add(u); });
    await askFor(urls);
    const todo = urls.filter(u => wanted.has(u)), tries = new Map();
    let problem = "";
    for (let url; url = todo.find(u => wanted.has(u) && (tries.get(u) || 0) < 4);) {
      if (document.hidden) { problem = "stopped, the tab was not in front"; break; }
      tries.set(url, (tries.get(url) || 0) + 1);
      ask({ type: "progress", done: todo.filter(u => !wanted.has(u)).length, total: todo.length }).catch(() => { });
      const img = allPictures().find(i => i.src === url);
      if (!img) continue;
      img.scrollIntoView({ block: "center", behavior: "instant" });
      for (let i = 0; i < 60 && !(img.complete && img.naturalWidth); i++) await sleep(100); // loads when it comes into view
      await sleep(150);
      problem = await pass();
      if (problem && problem !== COVERED && !(await ask({ type: "missing", urls: [url] }))?.missing) break; // ModStash is gone
    }
    const left = todo.filter(u => wanted.has(u)).length;
    return { total: urls.length, saved: todo.length - left, left, problem: left ? problem : "" };
  } catch (e) { return { error: e.message || String(e) }; }
  finally {
    collecting = false;
    scrollTo({ top: back, behavior: "instant" });
  }
}
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (msg.type === "alive") return reply(true);
  if (msg.type !== "collect") return;
  collect(!!msg.retake).then(reply);
  return true;
});

document.addEventListener("scroll", () => { lastScroll = Date.now(); again(130); }, { capture: true, passive: true });
addEventListener("resize", () => again(300));

// The site swaps pages without reloading, so watch for new content and loaded pictures.
function changed() { timer ??= setTimeout(() => { timer = null; mark(); }, 200); }
document.addEventListener("load", e => { if (e.target.tagName === "IMG") changed(); }, true);
new MutationObserver(changed).observe(document.documentElement, { childList: true, subtree: true });
document.addEventListener("visibilitychange", () => { if (!document.hidden) refresh(); });
refresh();
