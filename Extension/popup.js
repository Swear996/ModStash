// ModStash 3.8.11
const $ = s => document.querySelector(s);
let data = null, filter = "all";

function el(tag, text, cls) {
  const e = document.createElement(tag);
  if (text) e.textContent = text;
  if (cls) e.className = cls;
  return e;
}

function render() {
  const mods = data ? data.mods : [];
  $("#spt").textContent = data?.sptVersion ? `SPT ${data.sptVersion}` : "";
  $("#nAll").textContent = mods.length;
  $("#nUpd").textContent = mods.filter(m => m.newVersion).length;
  const q = $("#q").value.trim().toLowerCase();
  const shown = mods
    .filter(m => (filter === "all" || m.newVersion) && m.name.toLowerCase().includes(q))
    .sort((a, b) => !!b.newVersion - !!a.newVersion || a.name.localeCompare(b.name));
  $("#list").replaceChildren(...shown.map(m => {
    const li = el("li", "", m.enabled ? "" : "off");
    let name = el("span", m.name, m.incompatible ? "bad" : "");
    if (/^https?:\/\//.test(m.page || "")) {
      const a = el("a", m.name, name.className);
      a.href = m.page; a.target = "_blank"; a.rel = "noreferrer";
      name = a;
    }
    if (!m.enabled) name.title = "Disabled";
    const v = el("span", m.version || "?", "v");
    if (m.newVersion) v.append(el("span", ` → ${m.newVersion}`, "new"));
    li.append(name, v);
    return li;
  }));
}

function note() {
  if (data.updateError) return `Update check problem: ${data.updateError}`;
  if (!data.checkedUpdates) return "Updates not checked yet. Press Check updates.";
  return `Updates checked ${new Date(data.lastCheck).toLocaleString()}`;
}

async function load(check) {
  $("#check").disabled = true;
  $("#status").textContent = check ? "Checking for updates…" : "Loading…";
  const fresh = await fetchMods(check);
  if (fresh) {
    data = fresh;
    $("#status").textContent = note();
  } else {
    const c = await chrome.storage.local.get(["data", "seen"]);
    data = c.data || null;
    $("#status").textContent = data
      ? `ModStash is not running. Showing the list from ${new Date(c.seen).toLocaleString()}.`
      : "ModStash is not running. Start it, then open this again.";
  }
  $("#check").disabled = !fresh;
  render();
}

$("#check").onclick = () => load(true);
$("#q").oninput = render;
document.querySelectorAll("nav button").forEach(b => b.onclick = () => {
  filter = b.dataset.f;
  document.querySelectorAll("nav button").forEach(x => x.classList.toggle("on", x === b));
  render();
});
load(false);

// Pictures: what happened last, and the buttons for the sp-mod.com page in front.
const showStatus = () => chrome.storage.local.get("pictures").then(({ pictures: p }) => {
  if (p) $("#pics").textContent = `Pictures (${new Date(p.at).toLocaleTimeString()}): ${p.status}`;
});
showStatus();
chrome.tabs.query({ active: true, currentWindow: true }).then(([tab]) => {
  if (!/^https:\/\/(www\.)?sp-mod\.com\//.test(tab?.url || "")) return;
  $("#shots").hidden = false;
  const run = async retake => {
    $("#collect").disabled = $("#retake").disabled = true;
    $("#pics").textContent = "Pictures: working…";
    const r = await chrome.tabs.sendMessage(tab.id, { type: "collect", retake }).catch(() => ({ error: "reload the sp-mod.com page (F5) and try again" }));
    $("#pics").textContent = "Pictures: " + (r?.error || (!r?.total ? "no mod pictures on this page"
      : r.left ? `${r.saved} saved, ${r.left} not possible (${r.problem || "did not load"})`
      : `all ${r.total} on this page are in ModStash (${r.saved} new)`));
    $("#collect").disabled = $("#retake").disabled = false;
  };
  $("#collect").onclick = () => run(false);
  $("#retake").onclick = () => run(true);
});
chrome.runtime.onMessage.addListener(m => { if (m.type === "progress") $("#pics").textContent = `Pictures: ${m.done} of ${m.total}…`; });
