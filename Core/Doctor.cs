using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SptModManager.Core
{
    public class Problem
    {
        public string Severity { get; set; }      // error, warn, info
        public string Title { get; set; }
        public string Detail { get; set; }
        public string Fix { get; set; }
        public string Action { get; set; }        // enable, install-guid, update, disable, remove-dup
        public string ActionArg { get; set; }
        public string ActionLabel { get; set; }
        public string Source { get; set; }        // Files, Log, ModDoctor
        public int Count { get; set; } = 1;
    }

    public class DoctorSummary
    {
        public DateTime? LogTime { get; set; }
        public DateTime? PlayerLogTime { get; set; }
        public DateTime? ReportTime { get; set; }
        public DateTime? ServerLogTime { get; set; }
        public int Errors { get; set; }
        public int Warnings { get; set; }
        public int Infos { get; set; }
        public int ModsWithProblems { get; set; }
        public List<string> Unassigned { get; set; } = new List<string>();   // problems no installed mod could be matched to
    }

    /// <summary>
    /// Finds problems per mod, without starting the game:
    ///  - files: missing / disabled dependencies ([BepInDependency]), two server mods shipping the same asset bundle,
    ///    missing or damaged bundles, old SPT 3 server mods, duplicate copies, versions not made for this SPT
    ///  - the last game start: BepInEx log (not loaded, errors per mod), Unity Player.log (crashes on start, bundle errors),
    ///  - ModDoctor's report: stutter and slow loading per mod.
    /// </summary>
    public static class Doctor
    {
        private static readonly Regex NotLoadedRx = new Regex(@"(?:Could not load|Skipping) \[(.+?)(?: [\d\.]+)?\] (?:because )?(.*)$", RegexOptions.Compiled);
        private static readonly Regex ErrorRx = new Regex(@"^\[(Error|Fatal)\s*:\s*(.+?)\] (.*)$", RegexOptions.Compiled);
        private static readonly Regex BundleRx = new Regex(@"(Unable to open archive file|Failed to read data for the AssetBundle|another AssetBundle with the same files is already loaded|Failed to load AssetBundle|AssetBundle .* could not be loaded)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex PluginFolderRx = new Regex(@"plugins(?:\.disabled)?[\\/]+([^\\/]+)[\\/]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ServerModRx = new Regex(@"user[\\/]+mods(?:\.disabled)?[\\/]+([^\\/]+)[\\/]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex BundleNameRx = new Regex(@"AssetBundle '([^']+)'", RegexOptions.Compiled);
        private static readonly Regex ExceptionStart = new Regex(@"^([\w\.]*Exception)(?:: (.*))?$", RegexOptions.Compiled);
        private static readonly Regex MonoFrame = new Regex(@"^\s*at (?:\(wrapper [^)]*\) )?([\w\.\+`<>]+)\.[\w<>`]+\s*[\(\[]", RegexOptions.Compiled);
        private static readonly Regex UnityFrame = new Regex(@"^([\w\.\+`<>]+):[\w<>`\.]+\s*\(", RegexOptions.Compiled);
        private static readonly Regex PerfRx = new Regex(@"^\s{2,}(.+?)\s{2,}([\d\.]+)\s+([\d\.]+) ms\s+(\d+)\s+(\d+)\s*$", RegexOptions.Compiled);
        private static readonly Regex SlowLoadRx = new Regex(@"^\s+([\d\.]+) s\s{2}(.+)$", RegexOptions.Compiled);
        private static readonly Regex Digits = new Regex(@"\d+", RegexOptions.Compiled);
        private static readonly string[] NotModNamespaces = { "EFT", "UnityEngine", "Unity", "BepInEx", "HarmonyLib", "SPT", "Comfort", "Newtonsoft", "TMPro", "MonoMod", "Mono", "JetBrains", "Sirenix", "Diz", "Audio", "Bsg", "Systems", "Cysharp", "DG" };

        private static readonly ConcurrentDictionary<string, (DateTime, long, string)> BundleCache = new ConcurrentDictionary<string, (DateTime, long, string)>();

        public static string PlayerLogPath() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Battlestate Games", "EscapeFromTarkov", "Player.log");

        public static DoctorSummary Run(GameInfo g, List<InstalledEntry> entries)
        {
            var sum = new DoctorSummary();
            foreach (var e in entries) e.Problems = new List<Problem>();

            void Add(InstalledEntry e, Problem p)
            {
                if (e == null) return;
                var same = e.Problems.FirstOrDefault(x => x.Title == p.Title && x.Source == p.Source);
                if (same != null) { same.Count += p.Count; return; }
                e.Problems.Add(p);
            }

            // ---------- lookups ----------
            var byGuid = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries.OrderByDescending(e => e.Enabled)) foreach (var gd in e.Guids) byGuid.TryAdd(gd, e);
            var byName = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries.OrderByDescending(e => e.Enabled))
            {
                foreach (var n in e.PluginNames) byName.TryAdd(n, e);
                byName.TryAdd(e.Name ?? "", e);
                foreach (var r in e.Roots.Concat(e.DisabledRoots)) byName.TryAdd(Path.GetFileNameWithoutExtension(r), e);
            }
            var byFolder = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries.OrderByDescending(e => e.Enabled))
                foreach (var r in e.Roots.Concat(e.DisabledRoots)) byFolder.TryAdd(Path.GetFileName(r), e);
            var byNs = new List<(string ns, InstalledEntry e)>();
            foreach (var e in entries.Where(e => !e.Core))
                foreach (var n in e.Namespaces)
                    if (!NotModNamespaces.Contains(n.Split('.')[0])) byNs.Add((n, e));
            // namespaces several mods ship (bundled helper libraries like DrakiaXYZ.VersionChecker) say nothing about the culprit
            var shared = new HashSet<string>(byNs.GroupBy(x => x.ns).Where(gr => gr.Select(x => x.e).Distinct().Count() > 1).Select(gr => gr.Key));
            byNs = byNs.Where(x => !shared.Contains(x.ns)).OrderByDescending(x => x.ns.Length).ToList();

            // ---------- 1) dependencies ----------
            var enabledGuids = new HashSet<string>(entries.Where(e => e.Enabled).SelectMany(e => e.Guids), StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries.Where(e => e.Enabled && !e.Core))
                foreach (var d in e.Dependencies.Where(d => d.Hard))
                {
                    if (enabledGuids.Contains(d.Guid)) continue;
                    if (d.Guid.StartsWith("com.SPT.", StringComparison.OrdinalIgnoreCase) || d.Guid.StartsWith("com.spt-aki.", StringComparison.OrdinalIgnoreCase)) continue; // SPT itself
                    if (byGuid.TryGetValue(d.Guid, out var off))
                        Add(e, new Problem { Severity = "error", Source = "Files", Title = $"Needs {off.Name} – it is disabled",
                            Detail = $"{e.Name} requires {d.Guid}{(d.VersionRange != null ? " " + d.VersionRange : "")}. BepInEx will not load it while that mod is off.",
                            Fix = "Enable it.", Action = "enable", ActionArg = off.Key, ActionLabel = "Enable " + off.Name });
                    else
                        Add(e, new Problem { Severity = "error", Source = "Files", Title = $"Needs {d.Guid} – not installed",
                            Detail = $"{e.Name} requires the mod with the ID {d.Guid}{(d.VersionRange != null ? " (" + d.VersionRange + ")" : "")}. BepInEx will skip {e.Name} without it.",
                            Fix = "Install it from sp-mod.com.", Action = "install-guid", ActionArg = d.Guid, ActionLabel = "Find & install" });
                }

            // ---------- 1b) server DLL needs an assembly no enabled mod has: the SPT server does not start at all ----------
            var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // everything the server itself ships (not the mods): SPT_Runtime and its subfolders except user/
            try
            {
                var userDir = Path.Combine(g.ServerRoot, "user") + Path.DirectorySeparatorChar;
                foreach (var f in Directory.EnumerateFiles(g.ServerRoot, "*.dll", SearchOption.AllDirectories))
                    if (!f.StartsWith(userDir, StringComparison.OrdinalIgnoreCase)) available.Add(Path.GetFileNameWithoutExtension(f));
            }
            catch { }
            foreach (var e in entries.Where(e => e.Enabled)) foreach (var a in e.Assemblies) available.Add(a);
            var ownerOf = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries.Where(e => !e.Enabled)) foreach (var a in e.Assemblies) ownerOf.TryAdd(a, e);
            foreach (var e in entries.Where(e => e.Enabled && !e.Core && e.ServerRefs.Count > 0))
                foreach (var r in e.ServerRefs)
                {
                    if (available.Contains(r) || IsFramework(r)) continue;
                    if (ownerOf.TryGetValue(r, out var off))
                        Add(e, new Problem { Severity = "error", Source = "Files", Title = $"Needs {off.Name} – it is disabled (server won't start)",
                            Detail = $"Its server part uses {r}.dll from {off.Name}. Without it the SPT server stops at start with \"Could not load file or assembly '{r}'\".",
                            Fix = $"Enable {off.Name}, or disable {e.Name} too.", Action = "enable", ActionArg = off.Key, ActionLabel = "Enable " + off.Name });
                    else
                        Add(e, new Problem { Severity = "warn", Source = "Files", Title = $"Needs {r}.dll – not found",
                            Detail = $"Its server part uses {r}.dll, which neither SPT nor an enabled mod seems to have. If the server stops with \"Could not load file or assembly '{r}'\", this is why.",
                            Fix = "Install the mod it needs (see its mod page), or disable this one." });
                }

            // ---------- 1c) files left in user/mods / plugins by a disabled mod (e.g. settings it wrote itself) ----------
            foreach (var e in entries.Where(e => !e.Enabled && e.Record != null))
                foreach (var root in e.Record.Roots.Where(r => (Rel.Under(r, g.ServerModsRel) || Rel.Under(r, "BepInEx/plugins")) && Directory.Exists(g.Abs(r))))
                {
                    // a folder with another mod's DLLs (an addon inside its parent mod) is not a left-over
                    try { if (Directory.EnumerateFiles(g.Abs(root), "*.dll", SearchOption.AllDirectories).Any()) continue; } catch { continue; }
                    int n; try { n = Directory.GetFiles(g.Abs(root), "*", SearchOption.AllDirectories).Length; } catch { continue; }
                    if (n == 0) continue;
                    bool server = Rel.Under(root, g.ServerModsRel);
                    Add(e, new Problem { Severity = server ? "error" : "warn", Source = "Files", Title = $"Disabled, but {n} file{(n == 1 ? "" : "s")} left in {Path.GetFileName(root)}",
                        Detail = $"{root.Replace('/', '\\')} still has files (usually settings or caches the mod wrote while it ran)." +
                                 (server ? " The SPT server sees the folder without a DLL and logs \"No Assemblies found\"." : ""),
                        Fix = "Move them to the disabled copy – they come back when you enable the mod.", Action = "tidy", ActionArg = e.Key, ActionLabel = "Move them" });
                }

            // ---------- 1d) any folder in user/mods without DLL whose twin is in mods.disabled: left behind when it was disabled ----------
            var reported = new HashSet<string>(entries.Where(e => e.Record != null && !e.Enabled).SelectMany(e => e.Record.Roots), Rel.Cmp);
            try
            {
                foreach (var dir in Directory.GetDirectories(g.Abs(g.ServerModsRel)))
                {
                    var name = Path.GetFileName(dir);
                    var root = Rel.Combine(g.ServerModsRel, name);
                    var twin = Rel.Combine(g.ServerModsRel + ".disabled", name);
                    if (reported.Contains(root) || !Directory.Exists(g.Abs(twin))) continue;
                    string[] files; try { files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories); } catch { continue; }
                    if (files.Length == 0 || TopDlls(dir)) continue;   // the server only looks for DLLs directly in the mod folder
                    var owner = entries.FirstOrDefault(e => !e.Enabled && (e.DisabledRoots.Contains(twin, Rel.Cmp) || e.Record?.Roots.Contains(root, Rel.Cmp) == true))
                             ?? entries.FirstOrDefault(e => e.Roots.Contains(root, Rel.Cmp));
                    if (owner == null) { sum.Unassigned.Add("Left-over folder: " + root); continue; }
                    Add(owner, new Problem { Severity = "error", Source = "Files", Title = $"{files.Length} file{(files.Length == 1 ? "" : "s")} left in user\\mods\\{name}",
                        Detail = $"The mod is in mods.disabled, but {root.Replace('/', '\\')} still has files (settings or data it wrote). The SPT server sees a folder without DLL and logs \"No Assemblies found\".",
                        Fix = "Move them into the disabled copy – they come back when you enable the mod.", Action = "tidy-folder", ActionArg = root, ActionLabel = "Move them" });
                }
            }
            catch { }

            // ---------- 1e) the server's own log: "No Assemblies found in path: …" ----------
            try
            {
                var logDir = Path.Combine(g.ServerRoot, "user", "logs");
                var newest = Directory.Exists(logDir) ? new DirectoryInfo(logDir).GetFiles("*.log", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault() : null;
                if (newest != null)
                {
                    sum.ServerLogTime = newest.LastWriteTime;
                    var noAsm = new Regex(@"No Assemblies found in path: (.+?)\s*$");
                    foreach (var line in ReadLines(newest.FullName))
                    {
                        var m = noAsm.Match(line);
                        if (!m.Success) continue;
                        var name = Path.GetFileName(m.Groups[1].Value.Trim().TrimEnd('\\', '/'));
                        var root = Rel.Combine(g.ServerModsRel, name);
                        var dir = g.Abs(root);
                        if (!Directory.Exists(dir) || TopDlls(dir)) continue;                     // fixed since
                        try { if (!Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any()) continue; } catch { continue; }   // only empty folders left
                        if (entries.Any(e => e.Problems.Any(p => p.ActionArg == root || p.ActionArg?.EndsWith("|" + root) == true || p.Title.Contains(name)))) continue;
                        var twin = Rel.Combine(g.ServerModsRel + ".disabled", name);
                        var owner = entries.FirstOrDefault(e => e.Roots.Contains(root, Rel.Cmp) || e.DisabledRoots.Contains(twin, Rel.Cmp) || e.Record?.Roots.Contains(root, Rel.Cmp) == true);
                        if (owner == null) { sum.Unassigned.Add("No Assemblies found: " + root); continue; }
                        bool hasTwin = Directory.Exists(g.Abs(twin));
                        Add(owner, new Problem { Severity = "error", Source = "Log", Title = $"Server: no DLL in user\\mods\\{name}",
                            Detail = $"The last server start logged \"No Assemblies found in path\" for this folder." + (hasTwin ? " The mod itself is in mods.disabled – these are files left behind." : ""),
                            Fix = hasTwin ? "Move them into the disabled copy." : "Remove the folder (into the backup), or reinstall the mod.",
                            Action = hasTwin ? "tidy-folder" : "remove-folder", ActionArg = hasTwin ? root : owner.Key + "|" + root, ActionLabel = hasTwin ? "Move them" : "Remove folder" });
                    }
                }
            }
            catch { }

            // ---------- 2) format, copies, SPT version ----------
            foreach (var e in entries.Where(e => !e.Core))
            {
                if (e.Notes?.Contains("old format") == true && e.Enabled)
                    Add(e, new Problem { Severity = "error", Source = "Files", Title = "Old server mod format (SPT 3.x)",
                        Detail = "This server mod uses the SPT 3 format (package.json, no DLL). The SPT 4 server logs \"No Assemblies found\" for it and does not load it.",
                        Fix = e.Update != null ? "Update it." : "Look for a version for SPT 4 or remove it.", Action = e.Update != null ? "update" : "disable", ActionArg = e.Key, ActionLabel = e.Update != null ? "Update" : "Disable" });
                // a server mod folder without any DLL: SPT 4 fails on it ("No Assemblies found in path")
                if (e.Enabled && e.Notes?.Contains("old format") != true)
                    foreach (var root in e.Roots.Where(r => Rel.Under(r, g.ServerModsRel) && Directory.Exists(g.Abs(r))))
                    {
                        string[] all;
                        try { all = Directory.GetFiles(g.Abs(root), "*", SearchOption.AllDirectories); } catch { continue; }
                        if (TopDlls(g.Abs(root))) continue;
                        if (Directory.Exists(g.Abs(Rel.Combine(g.ServerModsRel + ".disabled", Path.GetFileName(root))))) continue;   // reported as a left-over
                        var nested = all.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList();
                        if (nested.Count > 0)
                        {
                            Add(e, new Problem { Severity = "error", Source = "Files", Title = $"DLL one folder too deep: {Path.GetFileName(root)}",
                                Detail = $"The SPT server only looks for DLLs directly in {root.Replace('/', '\\')}, but they are in a subfolder ({Path.GetRelativePath(g.Abs(root), nested[0]).Replace('/', '\\')}). It logs \"No Assemblies found\" and loads nothing.",
                                Fix = "Reinstall the mod (the manager puts it in the right place), or move the contents of that subfolder up one level." });
                            continue;
                        }
                        bool pkg = all.Any(f => Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase));
                        var names = all.Select(f => Path.GetRelativePath(g.Abs(root), f).Replace('/', '\\')).Take(6).ToList();
                        Add(e, new Problem
                        {
                            Severity = "error", Source = "Files",
                            Title = pkg ? $"Old SPT 3 server part: {Path.GetFileName(root)}" : $"Server folder without a DLL: {Path.GetFileName(root)}",
                            Detail = $"{root.Replace('/', '\\')} has no .dll, so the SPT 4 server logs \"No Assemblies found\" for it and loads nothing from it. " +
                                     (all.Length == 0 ? "The folder is empty." : $"It only contains: {string.Join(", ", names)}{(all.Length > names.Count ? $" … ({all.Length} files)" : "")}.") +
                                     (pkg ? " That is the SPT 3 format." : " Usually a leftover of an older version (settings only) or an incomplete install."),
                            Fix = "Remove the folder (it goes into the backup and can be restored), or reinstall / update the mod.",
                            Action = "remove-folder", ActionArg = e.Key + "|" + root, ActionLabel = "Remove folder"
                        });
                    }
                foreach (var dup in e.DuplicateRoots)
                    Add(e, new Problem { Severity = e.Enabled ? "error" : "warn", Source = "Files", Title = "Duplicate copy",
                        Detail = $"The same mod is also in {dup.Replace('/', '\\')}." + (e.Enabled ? " Both copies are loaded – that causes errors." : " Harmless while disabled, but enabling it would load both."),
                        Fix = "Remove the extra copy (it goes into the backup).", Action = "remove-dup", ActionArg = e.Key + "|" + dup, ActionLabel = "Remove copy" });
                // "not for your SPT version" is shown as a tag on the card only, not as a problem

            }

            // ---------- 3) asset bundles of server mods ----------
            var bundleOwners = new Dictionary<string, List<InstalledEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries.Where(e => e.Enabled && !e.Core))
                foreach (var root in e.Roots.Where(r => Rel.Under(r, g.ServerModsRel)))
                {
                    var dir = g.Abs(root);
                    var manifest = Path.Combine(dir, "bundles.json");
                    if (!File.Exists(manifest)) continue;
                    List<string> keys;
                    try { keys = ReadBundleKeys(manifest); } catch { continue; }
                    int missing = 0, broken = 0; var examples = new List<string>();
                    foreach (var key in keys)
                    {
                        if (!bundleOwners.TryGetValue(key, out var owners)) bundleOwners[key] = owners = new List<InstalledEntry>();
                        if (!owners.Contains(e)) owners.Add(e);
                        var file = Path.Combine(dir, "bundles", key.Replace('/', Path.DirectorySeparatorChar));
                        var state = CheckBundle(file);
                        if (state == "missing") { missing++; if (examples.Count < 3) examples.Add(key); }
                        else if (state != null) { broken++; if (examples.Count < 3) examples.Add(key + " (" + state + ")"); }
                    }
                    if (missing > 0 || broken > 0)
                        Add(e, new Problem { Severity = "error", Source = "Files", Count = missing + broken,
                            Title = $"{(broken > 0 ? broken + " damaged" : "")}{(broken > 0 && missing > 0 ? ", " : "")}{(missing > 0 ? missing + " missing" : "")} asset bundle{(missing + broken == 1 ? "" : "s")}",
                            Detail = "3D model files listed in bundles.json are missing or cut off: " + string.Join(", ", examples) + ". A classic cause of endless loading or invisible items.",
                            Fix = "Reinstall or update the mod.", Action = e.Update != null ? "update" : null, ActionArg = e.Key, ActionLabel = "Update" });
                }
            foreach (var grp in bundleOwners.Where(kv => kv.Value.Count > 1).GroupBy(kv => string.Join("|", kv.Value.Select(x => x.Key))))
            {
                var owners = grp.First().Value;
                var keys = grp.Select(kv => kv.Key).ToList();
                foreach (var e in owners)
                {
                    var others = string.Join(", ", owners.Where(o => o != e).Select(o => o.Name));
                    Add(e, new Problem { Severity = "warn", Source = "Files", Count = keys.Count,
                        Title = $"Same 3D model file{(keys.Count == 1 ? "" : "s")} as {others}",
                        Detail = $"{keys.Count} asset bundle{(keys.Count == 1 ? "" : "s")} exist in both mods, e.g. {Path.GetFileName(keys[0])}. Only one can be used; this can give errors or wrong models.",
                        Fix = "Keep one of the two mods, or check the mod pages for a compatibility note." });
                }
            }

            // ---------- 4) BepInEx log of the last start ----------
            var logPath = Path.Combine(g.Root, "BepInEx", "LogOutput.log");
            if (File.Exists(logPath))
            {
                sum.LogTime = File.GetLastWriteTime(logPath);
                foreach (var line in ReadLines(logPath))
                {
                    var em = ErrorRx.Match(line);
                    if (!em.Success) continue;
                    string src = em.Groups[2].Value.Trim(), msg = em.Groups[3].Value;
                    if (src == "BepInEx")
                    {
                        var nl = NotLoadedRx.Match(msg);
                        if (!nl.Success) continue;
                        var e = Find(byName, nl.Groups[1].Value);
                        if (e == null) { sum.Unassigned.Add("Not loaded: " + nl.Groups[1].Value); continue; }
                        if (Stale(e, sum.LogTime)) continue;
                        Add(e, new Problem { Severity = "error", Source = "Log", Title = "BepInEx did not load it",
                            Detail = Trim(nl.Groups[2].Value, 220), Fix = "Install what it needs (see the message), or update / remove the mod." });
                        continue;
                    }
                    var owner = Find(byName, src);
                    if (owner == null || owner.Core || Stale(owner, sum.LogTime)) continue;
                    bool patch = msg.Contains("Failed to patch") || msg.Contains("patch failed", StringComparison.OrdinalIgnoreCase);
                    Add(owner, new Problem
                    {
                        Severity = em.Groups[1].Value == "Fatal" || patch ? "error" : "warn", Source = "Log",
                        Title = patch ? "A patch failed – part of the mod does nothing" : "Logged errors",
                        Detail = Trim(Digits.Replace(msg, "#").Length > 0 ? msg : msg, 220),
                        Fix = patch ? "Usually made for another game / SPT version: update it." : "Many repeats usually mean a broken install, a clash or a config problem."
                    });
                }
            }

            // ---------- 5) Unity Player.log: crashes on start, bundle errors ----------
            var player = PlayerLogPath();
            if (File.Exists(player))
            {
                sum.PlayerLogTime = File.GetLastWriteTime(player);
                var lines = ReadLines(player);
                for (int i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    if (line.StartsWith("[")) continue;
                    if (BundleRx.IsMatch(line))
                    {
                        var fm = PluginFolderRx.Match(line); var sm = ServerModRx.Match(line);
                        InstalledEntry e = sm.Success ? Find(byFolder, sm.Groups[1].Value) : fm.Success ? Find(byFolder, fm.Groups[1].Value) : null;
                        if (e == null) { var bn = BundleNameRx.Match(line); sum.Unassigned.Add("Bundle error: " + (bn.Success ? bn.Groups[1].Value : Trim(line, 120))); continue; }
                        if (Stale(e, sum.PlayerLogTime)) continue;
                        Add(e, new Problem { Severity = "error", Source = "Log", Title = "Asset bundle failed to load",
                            Detail = Trim(line, 220), Fix = "A broken or clashing 3D model file – a classic cause of endless loading. Reinstall / update the mod or remove it." });
                        continue;
                    }
                    var xm = ExceptionStart.Match(line);
                    if (!xm.Success) continue;
                    var stack = new StringBuilder();
                    int j = i + 1;
                    for (; j < lines.Count && j < i + 60; j++)
                    {
                        var s = lines[j];
                        if (s.Length == 0 || s.StartsWith("[")) break;
                        stack.AppendLine(s);
                    }
                    i = j;
                    var blamed = Blame(stack.ToString(), byNs);
                    if (blamed == null || Stale(blamed, sum.PlayerLogTime)) continue;
                    var st = stack.ToString();
                    bool startup = st.Contains(".Awake ()") || st.Contains("Chainloader") || st.Contains(".Awake()");
                    Add(blamed, new Problem
                    {
                        Severity = startup ? "error" : "warn", Source = "Log",
                        Title = startup ? "Crashed while starting" : "Error while playing: " + xm.Groups[1].Value.Split('.').Last(),
                        Detail = Trim(line, 220),
                        Fix = startup ? "The mod did not start correctly (often made for another version or clashing with another mod). Update it or remove it."
                                      : "If it repeats or something breaks, update or remove the mod.",
                        Action = blamed.Update != null ? "update" : null, ActionArg = blamed.Key, ActionLabel = "Update"
                    });
                }
            }

            // ---------- 6) ModDoctor report: stutter, slow loading ----------
            var report = Path.Combine(g.Root, "BepInEx", "ModDoctor-report.txt");
            if (File.Exists(report))
            {
                sum.ReportTime = File.GetLastWriteTime(report);
                string section = "";
                foreach (var line in ReadLines(report))
                {
                    if (line.Contains("Slowest mods to load")) { section = "slow"; continue; }
                    if (line.Contains("Performance run")) { section = "perf"; continue; }
                    if (line.TrimStart().StartsWith("Hitches") || line.StartsWith("Game methods") || line.TrimStart().StartsWith("Waiting for")) { section = ""; continue; }
                    if (section == "slow")
                    {
                        var m = SlowLoadRx.Match(line);
                        if (!m.Success) continue;
                        double secs = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                        var e = Find(byName, m.Groups[2].Value.Trim());
                        if (e == null || secs < 5) continue;
                        Add(e, new Problem { Severity = "info", Source = "ModDoctor", Title = $"Slow to load: {secs:0.0} s",
                            Detail = $"Starting this mod took {secs:0.0} s of the game's loading time.", Fix = "Normal for big mods; if loading is too slow, this is one to look at." });
                    }
                    else if (section == "perf")
                    {
                        var m = PerfRx.Match(line);
                        if (!m.Success) continue;
                        var e = Find(byName, m.Groups[1].Value.Trim());
                        if (e == null || e.Core) continue;
                        var ci = System.Globalization.CultureInfo.InvariantCulture;
                        double avg = double.Parse(m.Groups[2].Value, ci), worst = double.Parse(m.Groups[3].Value, ci);
                        int hitches = int.Parse(m.Groups[5].Value);
                        if (worst >= 100 || hitches > 0)
                            Add(e, new Problem { Severity = "warn", Source = "ModDoctor", Title = $"Causes stutter (worst frame {worst:0} ms)",
                                Detail = $"In the last measured raid: {hitches} hitch{(hitches == 1 ? "" : "es")} over 100 ms, average {avg:0.00} ms per frame.",
                                Fix = "Check its settings (update intervals, features), update it, or disable it to compare." });
                        else if (avg >= 0.5)
                            Add(e, new Problem { Severity = "info", Source = "ModDoctor", Title = $"Costs {avg:0.00} ms per frame",
                                Detail = $"Average {avg:0.00} ms per frame in the last measured raid (worst {worst:0} ms).", Fix = "Fine on its own; adds up with many such mods." });
                    }
                }
            }

            foreach (var e in entries)
                e.Problems = e.Problems.OrderBy(p => p.Severity == "error" ? 0 : p.Severity == "warn" ? 1 : 2).ToList();
            sum.Errors = entries.Sum(e => e.Problems.Count(p => p.Severity == "error"));
            sum.Warnings = entries.Sum(e => e.Problems.Count(p => p.Severity == "warn"));
            sum.Infos = entries.Sum(e => e.Problems.Count(p => p.Severity == "info"));
            sum.ModsWithProblems = entries.Count(e => e.Problems.Any(p => p.Severity != "info"));
            sum.Unassigned = sum.Unassigned.Distinct().Take(20).ToList();
            return sum;
        }

        private static bool TopDlls(string dir)
        {
            try { return Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly).Any(); } catch { return true; }
        }

        private static bool IsFramework(string asm)
            => asm.StartsWith("System", StringComparison.OrdinalIgnoreCase) || asm.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
               || asm.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase) || asm is "netstandard" or "mscorlib" or "0Harmony" or "WindowsBase"
               || asm.StartsWith("Newtonsoft", StringComparison.OrdinalIgnoreCase) || asm.StartsWith("Mono.", StringComparison.OrdinalIgnoreCase);

        /// <summary>A log problem is out of date when the mod was installed / updated / disabled after that start.</summary>
        private static bool Stale(InstalledEntry e, DateTime? logTime) => !e.Enabled || (logTime != null && e.InstalledAt > logTime);

        private static InstalledEntry Find(Dictionary<string, InstalledEntry> map, string key)
            => key != null && map.TryGetValue(key.Trim(), out var e) ? e : null;

        private static InstalledEntry Blame(string stack, List<(string ns, InstalledEntry e)> byNs)
        {
            foreach (var raw in stack.Split('\n'))
            {
                var line = raw.Trim();
                var m = MonoFrame.Match(line);
                string type = m.Success ? m.Groups[1].Value : UnityFrame.Match(line) is { Success: true } u ? u.Groups[1].Value : null;
                if (type == null) continue;
                foreach (var (ns, e) in byNs)
                    if (type.StartsWith(ns + ".", StringComparison.Ordinal) || type == ns) return e;
            }
            return null;
        }

        private static List<string> ReadBundleKeys(string manifest)
        {
            var keys = new List<string>();
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.TryGetProperty("manifest", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var x in arr.EnumerateArray())
                    if (x.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String) keys.Add(k.GetString().Replace('\\', '/'));
            return keys;
        }

        /// <summary>null = fine, "missing", "not a bundle", "cut off".</summary>
        private static string CheckBundle(string file)
        {
            try
            {
                var fi = new FileInfo(file);
                if (!fi.Exists) return "missing";
                if (BundleCache.TryGetValue(file, out var c) && c.Item1 == fi.LastWriteTimeUtc && c.Item2 == fi.Length) return c.Item3;
                string res = null;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var head = new byte[160];
                    int n = fs.Read(head, 0, head.Length);
                    string sig = Encoding.ASCII.GetString(head, 0, Math.Min(n, 12));
                    if (sig.StartsWith("UnityFS"))
                    {
                        // "UnityFS\0" int32 version, "x.x.x\0", "revision\0", int64 total size (big endian)
                        int p = 8 + 4;
                        for (int s = 0; s < 2; s++) { while (p < n && head[p] != 0) p++; p++; }
                        if (p + 8 <= n)
                        {
                            long size = 0;
                            for (int b = 0; b < 8; b++) size = (size << 8) | head[p + b];
                            if (size > fi.Length) res = "cut off";
                        }
                    }
                    else if (!(sig.StartsWith("UnityWeb") || sig.StartsWith("UnityRaw") || sig.StartsWith("UnityArchive"))) res = "not a bundle";
                }
                BundleCache[file] = (fi.LastWriteTimeUtc, fi.Length, res);
                return res;
            }
            catch { return null; }
        }

        private static List<string> ReadLines(string path)
        {
            var result = new List<string>();
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                string l;
                while ((l = sr.ReadLine()) != null) result.Add(l);
            }
            catch { }
            return result;
        }

        private static string Trim(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length > n ? s.Substring(0, n) + "…" : s);
    }
}
