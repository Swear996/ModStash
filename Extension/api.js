// ModStash 3.8.12
// ModStash listens on the first free port in 47815-47819.
const PORTS = [47815, 47816, 47817, 47818, 47819];

async function fetchMods(check) {
  const { port } = await chrome.storage.local.get("port");
  const order = port ? [port, ...PORTS.filter(p => p !== port)] : PORTS;
  for (const p of order) {
    try {
      const res = await fetch(`http://localhost:${p}/api/ext/mods${check ? "?check=1" : ""}`, {
        headers: { "X-ModStash-Ext": "1" },
        signal: AbortSignal.timeout(check ? 90000 : 20000)
      });
      if (!res.ok) continue;
      const data = await res.json();
      if (data.app !== "ModStash") continue;
      await chrome.storage.local.set({ port: p, data, seen: Date.now() });
      await setBadge(data);
      return data;
    } catch { /* nothing on this port */ }
  }
  return null;
}

// Calls an action on ModStash; returns its JSON or { error }.
async function callModStash(path, method) {
  if (!await fetchMods(false)) return { error: "ModStash is not running" };
  const { port } = await chrome.storage.local.get("port");
  try {
    const res = await fetch(`http://localhost:${port}/api/ext/${path}`, { method, headers: { "X-ModStash-Ext": "1" } });
    const body = await res.json();
    return res.ok ? body : { error: body.error || `Error ${res.status}` };
  } catch {
    return { error: "No answer from ModStash" };
  }
}

async function setBadge(data) {
  const n = data.mods.filter(m => m.newVersion).length;
  await chrome.action.setBadgeBackgroundColor({ color: "#d97706" });
  await chrome.action.setBadgeText({ text: n ? String(n) : "" });
}
