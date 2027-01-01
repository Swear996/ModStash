// ModStash 3.8.11
importScripts("api.js");
const setup = () => { chrome.alarms.create("poll", { periodInMinutes: 30 }); current(); };

// Current mod list; runs the update check once if ModStash has not done one yet.
async function current() {
  let data = await fetchMods(false);
  if (data && !data.checkedUpdates) data = await fetchMods(true) || data;
  return data;
}

chrome.runtime.onInstalled.addListener(setup);
// Open sp-mod.com tabs keep the old, dead script after the extension was updated or reloaded: give them the new one.
(async () => {
  for (const tab of await chrome.tabs.query({ url: ["https://sp-mod.com/*", "https://www.sp-mod.com/*"], status: "complete" })) {
    const target = { tabId: tab.id };
    try {
      if (await chrome.tabs.sendMessage(tab.id, { type: "alive" }).catch(() => false)) continue;
      await chrome.scripting.insertCSS({ target, files: ["content.css"] });
      await chrome.scripting.executeScript({ target, files: ["content.js"] });
    } catch { /* sleeping tab: it gets the script when it loads */ }
  }
})();
chrome.runtime.onStartup.addListener(setup);
chrome.alarms.onAlarm.addListener(current);
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (msg.type === "install") { callModStash(`install?id=${Number(msg.id)}`, "POST").then(reply); return true; }
  if (msg.type === "job") { callModStash(`job?id=${encodeURIComponent(msg.id)}`, "GET").then(reply); return true; }
  const pictures = { missing: () => missing(msg.urls), shoot: () => shoot(sender.tab), save: () => save(sender.tab, msg) }[msg.type];
  if (pictures) {
    if (!isSite(sender.tab?.url)) return;
    pictures().then(reply, e => note(`error: ${e.message}`).then(reply));
    return true;
  }
  if (msg.type !== "mods") return;
  current().then(async d => reply(d || (await chrome.storage.local.get("data")).data || null));
  return true;
});

// Mod pictures: cut out of a screenshot of the sp-mod.com tab. Nothing is downloaded from the site.
const isSite = url => /^https:\/\/(www\.)?sp-mod\.com\//.test(url || "");
const isPicture = url => /^https:\/\/files\.sp-mod\.com\/(mods|addons)\//.test(url);
const shots = new Map(); // tab id -> screenshot (data URL), only until it is cut up

// Remembers what happened for the popup; the answer means "not done, try again later".
async function note(status) {
  await chrome.storage.local.set({ pictures: { status, at: Date.now() } });
  return { error: status };
}

async function send(path, body) {
  const { port } = await chrome.storage.local.get("port");
  return fetch(`http://localhost:${port}/api/ext/${path}`, {
    method: "POST", headers: { "X-ModStash-Ext": "1" }, body, signal: AbortSignal.timeout(20000)
  });
}

// Which of these pictures does ModStash not have yet?
async function missing(urls) {
  const ask = () => send("pics", JSON.stringify(urls.filter(isPicture).slice(0, 300)));
  let res = await ask().catch(() => null); // the port from last time, usually right
  if (!res?.ok) {
    if (!await fetchMods(false)) return note("ModStash is not running");
    res = await ask();
  }
  if (!res.ok) return note(`ModStash answered ${res.status} (needs ModStash 3.8.0)`);
  return { missing: (await res.json()).missing };
}

// Chrome allows two screenshots a second, for all tabs together: one after the other, with a gap.
let turn = Promise.resolve(), lastShot = 0;
const pause = ms => new Promise(r => setTimeout(r, ms));
function shoot(tab) {
  const mine = turn.then(() => take(tab));
  turn = mine.catch(() => { });
  return mine;
}

// Takes the screenshot, but only while the sp-mod.com tab is the one in front.
async function take(tab) {
  const inFront = async () => { const t = await chrome.tabs.get(tab.id); return t.active && t.windowId === tab.windowId && isSite(t.url); };
  for (let tries = 0; ; tries++) {
    await pause(Math.max(0, lastShot + 520 - Date.now()));
    if (!await inFront()) return { error: "tab is not in front" };
    lastShot = Date.now();
    try {
      const shot = await chrome.tabs.captureVisibleTab(tab.windowId, { format: "png" });
      if (!await inFront()) return { error: "tab is not in front" }; // switched meanwhile: throw it away
      shots.set(tab.id, shot);
      return { ok: true };
    } catch (e) { if (tries >= 2) throw e; }
  }
}

// Cuts the pictures out of the last screenshot and hands them to ModStash.
async function save(tab, { cuts, width }) {
  const shot = shots.get(tab.id);
  shots.delete(tab.id);
  if (!shot || !cuts.length) return { done: [] };
  const image = await createImageBitmap(await (await fetch(shot)).blob());
  const scale = image.width / width; // page zoom and display scaling
  const done = [];
  try {
    for (const { url, x, y, w, h } of cuts.filter(c => isPicture(c.url))) {
      const left = Math.ceil(x * scale - 0.01), top = Math.ceil(y * scale - 0.01);
      const cw = Math.floor((x + w) * scale + 0.01) - left, ch = Math.floor((y + h) * scale + 0.01) - top;
      const canvas = new OffscreenCanvas(cw, ch);
      canvas.getContext("2d").drawImage(image, left, top, cw, ch, 0, 0, cw, ch);
      const res = await send(`pic?u=${encodeURIComponent(url)}`, await canvas.convertToBlob({ type: "image/webp", quality: 0.95 }));
      if (!res.ok) return { ...await note(`ModStash refused a picture (${res.status})`), done };
      done.push(url);
    }
  } finally { image.close(); }
  await note(`ok, ${done.length} new saved`);
  return { done };
}
