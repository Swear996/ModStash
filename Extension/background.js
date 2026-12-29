// ModStash 3.8.7
importScripts("api.js");
const setup = () => { chrome.alarms.create("poll", { periodInMinutes: 30 }); current(); };

// Current mod list; runs the update check once if ModStash has not done one yet.
async function current() {
  let data = await fetchMods(false);
  if (data && !data.checkedUpdates) data = await fetchMods(true) || data;
  return data;
}

chrome.runtime.onInstalled.addListener(setup);
chrome.runtime.onStartup.addListener(setup);
chrome.alarms.onAlarm.addListener(current);
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (msg.type === "install") { callModStash(`install?id=${Number(msg.id)}`, "POST").then(reply); return true; }
  if (msg.type === "job") { callModStash(`job?id=${encodeURIComponent(msg.id)}`, "GET").then(reply); return true; }
  if (msg.type !== "mods") return;
  current().then(async d => reply(d || (await chrome.storage.local.get("data")).data || null));
  return true;
});
