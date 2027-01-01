// ModStash 3.8.11
using SptModManager.Core;
string samples = args[0], game = args[1];
int fails = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  OK   " : "  FAIL ") + what); if (!ok) fails++; }

// fake game folder like the user's
if (Directory.Exists(game)) Directory.Delete(game, true);
Directory.CreateDirectory(game);
File.WriteAllText(Path.Combine(game, "EscapeFromTarkov.exe"), "x");
Directory.CreateDirectory(Path.Combine(game, "BepInEx/plugins/spt"));
Directory.CreateDirectory(Path.Combine(game, "SPT_Runtime/user/mods"));
Directory.CreateDirectory(Path.Combine(game, "SPT_Runtime/SPT_Data/configs"));
File.WriteAllText(Path.Combine(game, "SPT_Runtime/SPT_Data/configs/core.json"), "{ \"sptVersion\": \"4.1.6\", \"projectName\":\"SPT\" }");
// a hand-installed client mod
Directory.CreateDirectory(Path.Combine(game, "BepInEx/plugins/Softwyx.CareerLog"));
File.Copy(args[2], Path.Combine(game, "BepInEx/plugins/Softwyx.CareerLog/Softwyx.CareerLog.dll"));
File.WriteAllText(Path.Combine(game, "BepInEx/plugins/Softwyx.CareerLog/data.json"), "{}");

Console.WriteLine("== detect");
var g = GameInfo.Detect(game);
Check(g.ServerRel == "SPT_Runtime", "server folder: " + g.ServerRel);
Check(g.SptVersion == "4.1.6", "SPT version: " + g.SptVersion + " (" + g.SptVersionSource + ")");

Console.WriteLine("== dll inspection");
var cl = DllInspector.Inspect(args[2]);
Check(cl.Kind == DllKind.ClientPlugin && cl.Plugins.Count > 0, $"CareerLog: {cl.Kind} {cl.Plugins.FirstOrDefault()?.Guid} {cl.Plugins.FirstOrDefault()?.Version}");

var api = new SpModApi();
var settings = new Settings();
var mgr = new Manager(g, api, settings) { Log = s => Console.WriteLine("    log: " + s) };

Console.WriteLine("== plans for real archives");
foreach (var f in Directory.GetFiles(samples).OrderBy(x => x))
{
    try
    {
        var dir = Installer.Extract(f, Path.Combine(game, "SPTModManager/temp"));
        var plan = Installer.Plan(dir, g, mgr.Store, Path.GetFileName(f).Split('_')[0], true);
        Console.WriteLine($"-- {Path.GetFileName(f)}: {plan.Files.Count} files, roots: {string.Join(" | ", plan.Roots.Take(6))}{(plan.Roots.Count > 6 ? " …" + plan.Roots.Count : "")}");
        Console.WriteLine($"   plugins: {string.Join(", ", plan.Plugins.Select(p => p.Guid + " " + p.Version))}  server: {string.Join(", ", plan.ServerMods.Select(p => p.Guid + " " + p.Version + " " + p.Name))}");
        foreach (var w in plan.Warnings) Console.WriteLine("   warn: " + w);
        if (plan.Skipped.Count > 0) Console.WriteLine("   skipped: " + string.Join(", ", plan.Skipped));
        Check(plan.Files.All(p => !p.Target.StartsWith("SPT/") && !p.Target.StartsWith("user/")), "nothing lands in a wrong server folder");
        mgr.Cleanup(plan);
    }
    catch (Exception e) { Console.WriteLine("   ERROR " + e.Message); fails++; }
}

Console.WriteLine("== install / update / disable / enable / uninstall / undo (PBT archive)");
var pbt = Directory.GetFiles(samples, "3261_*").First();
var p1 = await mgr.Prepare(pbt, null, "PBT", null, null, default);
var rec = mgr.Apply(p1, null, null, "Datei");
Check(File.Exists(Path.Combine(game, "BepInEx/plugins/PBT/PBT.Client.dll")), "client dll installed");
Check(File.Exists(Path.Combine(game, "SPT_Runtime/user/mods/PBT/PBT.Server.dll")), "server dll in SPT_Runtime/user/mods");
Check(rec.Guid == "com.local.pbt.client" && rec.Version == "1.0.0", $"record: {rec.Guid} {rec.Version} {rec.Files.Count} files");
// user edits a config, then update with the same archive
var cfg = rec.Files.FirstOrDefault(Installer.IsConfig);
Console.WriteLine("   config file: " + cfg);
if (cfg != null) File.WriteAllText(g.Abs(cfg), "{\"mine\":true}");
File.WriteAllText(Path.Combine(game, "BepInEx/plugins/PBT/stale.dll"), "old");
var entries = mgr.Scanner.Scan();
var pe = entries.First(e => e.Key == rec.Key);
var p2 = await mgr.Prepare(pbt, null, "PBT", pe.Record, null, default);
mgr.Apply(p2, null, null, "Datei", pe);
Check(cfg == null || File.ReadAllText(g.Abs(cfg)).Contains("mine"), "config kept on update");
Check(!File.Exists(Path.Combine(game, "BepInEx/plugins/PBT/stale.dll")), "stale dll in the mod folder removed");

entries = mgr.Scanner.Scan();
pe = entries.First(e => e.Key == rec.Key);
mgr.Disable(pe);
Check(!File.Exists(Path.Combine(game, "BepInEx/plugins/PBT/PBT.Client.dll")) && !Directory.Exists(Path.Combine(game, "SPT_Runtime/user/mods/PBT")), "disabled: files moved out");
Check(File.Exists(Path.Combine(game, "BepInEx/plugins.disabled/PBT/PBT.Client.dll")) && File.Exists(Path.Combine(game, "SPT_Runtime/user/mods.disabled/PBT/PBT.Server.dll")), "disabled: in plugins.disabled + mods.disabled");
entries = mgr.Scanner.Scan();
pe = entries.First(e => e.Key == rec.Key);
Check(!pe.Enabled, "shows as switched off");
mgr.Enable(pe);
Check(File.Exists(Path.Combine(game, "SPT_Runtime/user/mods/PBT/PBT.Server.dll")), "enabled: back");

Console.WriteLine("== update a switched-off mod (managed)");
entries = mgr.Scanner.Scan(); pe = entries.First(e => e.Key == rec.Key); mgr.Disable(pe);
entries = mgr.Scanner.Scan(); pe = entries.First(e => e.Key == rec.Key);
var pu = await mgr.Prepare(pbt, null, "PBT", pe.Record, null, default);
mgr.Apply(pu, null, null, "Datei", pe);
entries = mgr.Scanner.Scan();
var after = entries.Where(e => e.Guids.Contains("com.local.pbt.client")).ToList();
Console.WriteLine("   after: " + string.Join(" | ", after.Select(e => $"{e.Key} en={e.Enabled} roots={string.Join(",", e.Roots)} off={string.Join(",", e.DisabledRoots)}")));
Check(after.Count == 1 && !after[0].Enabled && after[0].Version == "1.0.0", "updated switched-off managed mod stays off");
Check(File.Exists(Path.Combine(game, "BepInEx/plugins.disabled/PBT/PBT.Client.dll")) && !File.Exists(Path.Combine(game, "BepInEx/plugins/PBT/PBT.Client.dll")), "new version is in plugins.disabled");
mgr.Enable(after[0]);
Check(File.Exists(Path.Combine(game, "BepInEx/plugins/PBT/PBT.Client.dll")), "can be enabled after the update");

Console.WriteLine("== update a switched-off mod (by hand in *.disabled)");
var tmpRec = rec; 
entries = mgr.Scanner.Scan(); pe = entries.First(e => e.Key == rec.Key);
mgr.Store.Data.Mods.Remove(pe.Record); mgr.Store.Save();
Directory.Move(Path.Combine(game, "BepInEx/plugins/PBT"), Path.Combine(game, "BepInEx/plugins.disabled/PBT"));
Directory.Move(Path.Combine(game, "SPT_Runtime/user/mods/PBT"), Path.Combine(game, "SPT_Runtime/user/mods.disabled/PBT"));
entries = mgr.Scanner.Scan();
var hand = entries.Where(e => e.Guids.Contains("com.local.pbt.client")).ToList();
Console.WriteLine("   before: " + string.Join(" | ", hand.Select(e => $"{e.Key} en={e.Enabled} roots={string.Join(",", e.Roots)} off={string.Join(",", e.DisabledRoots)}")));
pu = await mgr.Prepare(pbt, null, "PBT", null, null, default);
rec = mgr.Apply(pu, null, null, "Datei", hand[0]);
entries = mgr.Scanner.Scan();
after = entries.Where(e => e.Guids.Contains("com.local.pbt.client")).ToList();
Console.WriteLine("   after: " + string.Join(" | ", after.Select(e => $"{e.Key} en={e.Enabled} roots={string.Join(",", e.Roots)} off={string.Join(",", e.DisabledRoots)}")));
Check(after.Count == 1 && !after[0].Enabled, "updated hand-disabled mod stays off");
Check(!Directory.Exists(Path.Combine(game, "BepInEx/plugins/PBT")) && File.Exists(Path.Combine(game, "BepInEx/plugins.disabled/PBT/PBT.Client.dll")) && File.Exists(Path.Combine(game, "SPT_Runtime/user/mods.disabled/PBT/PBT.Server.dll")), "only the new version, in *.disabled");
var undoUpd = Transaction.History(g).First();
Check(mgr.UndoUntil(undoUpd).Count == 0 && File.Exists(Path.Combine(game, "BepInEx/plugins.disabled/PBT/PBT.Client.dll")), "undo of that update works");
entries = mgr.Scanner.Scan(); hand = entries.Where(e => e.Guids.Contains("com.local.pbt.client")).ToList();
rec = mgr.Apply(await mgr.Prepare(pbt, null, "PBT", null, null, default), null, null, "Datei", hand[0]);
entries = mgr.Scanner.Scan(); mgr.Enable(entries.First(e => e.Key == rec.Key));

Console.WriteLine("== files the mod wrote itself go along when it is disabled");
{
    entries = mgr.Scanner.Scan(); var pe2 = entries.First(e => e.Key == rec.Key);
    if (!pe2.Enabled) { mgr.Enable(pe2); entries = mgr.Scanner.Scan(); pe2 = entries.First(e => e.Key == rec.Key); }
    var cache = Path.Combine(game, "SPT_Runtime/user/mods/PBT/Data/cache.json");
    Directory.CreateDirectory(Path.GetDirectoryName(cache)); File.WriteAllText(cache, "{\"x\":1}");
    mgr.Disable(pe2);
    Check(!Directory.Exists(Path.Combine(game, "SPT_Runtime/user/mods/PBT")), "no PBT folder left in user/mods after disable");
    Check(File.Exists(Path.Combine(game, "SPT_Runtime/user/mods.disabled/PBT/Data/cache.json")), "self-written file moved to mods.disabled");
    entries = mgr.Scanner.Scan(); pe2 = entries.First(e => e.Key == rec.Key);
    mgr.Enable(pe2);
    Check(File.Exists(cache), "and comes back on enable");
    // a left-over from an older version of the manager: tidy
    entries = mgr.Scanner.Scan(); pe2 = entries.First(e => e.Key == rec.Key);
    mgr.Disable(pe2);
    File.WriteAllText(Path.Combine(game, "SPT_Runtime/user/mods/PBT.tmp"), "");  // unrelated file stays
    Directory.CreateDirectory(Path.Combine(game, "SPT_Runtime/user/mods/PBT")); File.WriteAllText(Path.Combine(game, "SPT_Runtime/user/mods/PBT/later.json"), "{}");
    entries = mgr.Scanner.Scan(); pe2 = entries.First(e => e.Key == rec.Key);
    Doctor.Run(g, entries);
    Check(pe2.Problems.Any(p => p.Action == "tidy"), "doctor sees the left-over files");
    mgr.Tidy(pe2);
    Check(!File.Exists(Path.Combine(game, "SPT_Runtime/user/mods/PBT/later.json")) && File.Exists(Path.Combine(game, "SPT_Runtime/user/mods.disabled/PBT/later.json")), "tidy moved them");
    File.Delete(Path.Combine(game, "SPT_Runtime/user/mods/PBT.tmp"));
    entries = mgr.Scanner.Scan(); pe2 = entries.First(e => e.Key == rec.Key); mgr.Enable(pe2);
    Check(File.Exists(Path.Combine(game, "SPT_Runtime/user/mods/PBT/later.json")), "tidied file comes back on enable");
}
Console.WriteLine("== update when only the client half is off");
entries = mgr.Scanner.Scan(); pe = entries.First(e => e.Key == rec.Key);
mgr.Store.Data.Mods.Remove(pe.Record); mgr.Store.Save();
Directory.Move(Path.Combine(game, "BepInEx/plugins/PBT"), Path.Combine(game, "BepInEx/plugins.disabled/PBT"));
entries = mgr.Scanner.Scan();
var halves = entries.Where(e => e.Guids.Any(x => x.StartsWith("com.local.pbt")) || e.Roots.Any(r => r.EndsWith("/PBT"))).ToList();
Console.WriteLine("   before: " + string.Join(" | ", halves.Select(e => $"{e.Key} en={e.Enabled}")));
var serverHalf = halves.First(e => e.Enabled);
pu = await mgr.Prepare(pbt, null, "PBT", null, null, default);
rec = mgr.Apply(pu, null, null, "Datei", serverHalf);
entries = mgr.Scanner.Scan();
after = entries.Where(e => e.Guids.Any(x => x.StartsWith("com.local.pbt")) || e.Roots.Any(r => r.EndsWith("/PBT"))).ToList();
Console.WriteLine("   after: " + string.Join(" | ", after.Select(e => $"{e.Key} en={e.Enabled}")));
Check(after.Count == 1 && after[0].Enabled && !Directory.Exists(Path.Combine(game, "BepInEx/plugins.disabled/PBT")), "half-off mod fully on after update");

// hand-installed mod: disable, then uninstall, then undo everything back to before the uninstall
entries = mgr.Scanner.Scan();
var cle = entries.First(e => e.Roots.Contains("BepInEx/plugins/Softwyx.CareerLog"));
Check(!cle.Managed && cle.Guids.Contains("com.softwyx.careerlog"), $"hand-installed CareerLog found: {cle.Name} {cle.Version}");
mgr.Disable(cle);
Check(!Directory.Exists(Path.Combine(game, "BepInEx/plugins/Softwyx.CareerLog")), "CareerLog switched off");
entries = mgr.Scanner.Scan();
cle = entries.First(e => e.Key == "local:BepInEx/plugins/Softwyx.CareerLog");
mgr.Uninstall(cle);
Check(!Directory.Exists(Path.Combine(game, "SPTModManager/disabled/local_BepInEx")), "uninstalled from the switched-off store");
var hist = Transaction.History(g);
Console.WriteLine("   history: " + string.Join(" | ", hist.Select(h => h.Title)));
var disableTx = hist.First(h => h.Title.StartsWith("Disabled: Career"));
var probs = mgr.UndoUntil(disableTx);
Check(probs.Count == 0, "undo without problems " + string.Join(";", probs));
Check(File.Exists(Path.Combine(game, "BepInEx/plugins/Softwyx.CareerLog/Softwyx.CareerLog.dll")) && File.Exists(Path.Combine(game, "BepInEx/plugins/Softwyx.CareerLog/data.json")), "CareerLog back where it was");
Check(mgr.Store.Data.Mods.All(m => m.Key != "local:BepInEx/plugins/Softwyx.CareerLog"), "state restored");

Console.WriteLine("== mods switched off by hand in *.disabled");
Directory.CreateDirectory(Path.Combine(game, "SPT_Runtime/user/mods.disabled/OldServerMod"));
File.Copy(Directory.GetFiles(samples, "3261_*").Length > 0 ? Path.Combine(game, "SPT_Runtime/user/mods/PBT/PBT.Server.dll") : "", Path.Combine(game, "SPT_Runtime/user/mods.disabled/OldServerMod/OldServerMod.dll"));
entries = mgr.Scanner.Scan();
var off = entries.FirstOrDefault(e => e.Key == "off:SPT_Runtime/user/mods/OldServerMod");
Check(off != null && !off.Enabled, "hand-disabled server mod listed as disabled");
mgr.Enable(off);
Check(File.Exists(Path.Combine(game, "SPT_Runtime/user/mods/OldServerMod/OldServerMod.dll")) && !Directory.Exists(Path.Combine(game, "SPT_Runtime/user/mods.disabled/OldServerMod")), "enabled: moved from mods.disabled to mods");
Check(Directory.Exists(Path.Combine(game, "SPT_Runtime/user/mods.disabled")), "the mods.disabled folder itself is kept");
entries = mgr.Scanner.Scan();
var onAgain = entries.First(e => e.Roots.Contains("SPT_Runtime/user/mods/OldServerMod"));
mgr.Uninstall(onAgain);
Check(!Directory.Exists(Path.Combine(game, "SPT_Runtime/user/mods/OldServerMod")), "removed again");
Check(mgr.Scanner.Scan().All(e => e.InstalledAt != null || e.Core), "every entry has an install time");

Console.WriteLine("== uninstall PBT + undo");
entries = mgr.Scanner.Scan();
pe = entries.First(e => e.Key == rec.Key);
mgr.Uninstall(pe);
Check(!Directory.Exists(Path.Combine(game, "BepInEx/plugins/PBT")) && !Directory.Exists(Path.Combine(game, "SPT_Runtime/user/mods/PBT")), "PBT removed, folders cleaned");
mgr.UndoUntil(Transaction.History(g).First(h => h.Title.StartsWith("Removed: PBT")));
Check(File.Exists(Path.Combine(game, "SPT_Runtime/user/mods/PBT/PBT.Server.dll")) && mgr.Store.Data.Mods.Any(m => m.Key == rec.Key), "PBT back after undo");

Console.WriteLine("== live: update check");
entries = mgr.Scanner.Scan();
await mgr.CheckUpdates(entries, default);
foreach (var e in entries) Console.WriteLine($"   {e.Name} [{e.KindText}] v{e.Version} guids={string.Join(",", e.Guids)} modId={e.ModId} update={e.Update?.NewVersion} incompatible={e.Incompatible} core={e.Core}");
var cl2 = entries.First(e => e.Guids.Contains("com.softwyx.careerlog"));
Check(cl2.ModId == 2713, "CareerLog matched to sp-mod.com");

Console.WriteLine("== live: search + dependencies");
var page = await api.Search("SAIN", g.SptVersion, "-downloads", 1, 5);
Console.WriteLine("   " + string.Join(" | ", page.Items.Select(m => m.Name)));
var sain = page.Items.First(m => m.Guid == "me.sol.sain");
var vs = await api.Versions(sain.Id, g.SptVersion);
Check(vs.Count > 0, "SAIN versions for 4.1.6: " + string.Join(",", vs.Select(v => v.Version)));
var deps = await api.Dependencies(sain.Guid, vs[0].Version, g.SptVersion);
Check(deps.Count > 0, "SAIN deps: " + string.Join(", ", deps.Select(d => d.Name + " " + d.LatestCompatible?.Version)));

Console.WriteLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
