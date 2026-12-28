// ModStash 3.8.5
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
