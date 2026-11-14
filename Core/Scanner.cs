using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SptModManager.Core
{
    public enum EntryKind { Client, Server, Patcher, ClientAndServer, Other }

    /// <summary>One line in "Installiert": a managed mod, or a mod folder / DLL found in the game folder.</summary>
    public class InstalledEntry
    {
        public string Key;                 // ManagedMod.Key, or "local:<root>"
        public string Name, Version, Author;
        public List<string> Guids = new List<string>();
        public Dictionary<string, string> GuidVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> Roots = new List<string>();   // mod folders / single files (relative), where they are when enabled
        public List<string> DisabledRoots = new List<string>(); // found switched off in plugins.disabled / mods.disabled (not managed)
        public DateTime? InstalledAt;
        public List<string> PluginNames = new List<string>();
        public List<DependencyInfo> Dependencies = new List<DependencyInfo>();
        public List<string> Namespaces = new List<string>();
        public List<Problem> Problems = new List<Problem>();
        public List<string> DuplicateRoots = new List<string>();
        public List<string> Assemblies = new List<string>();   // assembly names of its DLLs
        public List<string> ServerRefs = new List<string>();   // what its server DLLs reference   // second copy of the same part
        public EntryKind Kind;
        public bool Managed, Enabled = true, Core;        // Core = part of SPT itself, not touchable
        public int ModId;
        public string Notes;
        public ManagedMod Record;

        // filled by the update check
        public ApiUpdate Update;
        public bool Incompatible;
        public string SpModName;

        public string KindText => Kind switch
        {
            EntryKind.Client => "Client",
            EntryKind.Server => "Server",
            EntryKind.Patcher => "Patcher",
            EntryKind.ClientAndServer => "Client + Server",
            _ => "Other"
        };
    }

    /// <summary>Finds what is installed: BepInEx plugins and patchers, SPT server mods, plus everything the manager manages
    /// (including switched-off mods).</summary>
    public class Scanner
    {
        private readonly GameInfo _g;
        private readonly Store _store;
        private readonly Dictionary<string, (DateTime, DllInfo)> _cache = new Dictionary<string, (DateTime, DllInfo)>(StringComparer.OrdinalIgnoreCase);

        public Scanner(GameInfo g, Store store) { _g = g; _store = store; }

        /// <summary>Where a switched-off managed file is (set by the Manager).</summary>
        public Func<ManagedMod, string, string> DisabledLocation;

        private static readonly HashSet<string> CoreClient = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "spt", "Fika.Core.dll" };

        public List<InstalledEntry> Scan()
        {
            var entries = new List<InstalledEntry>();
            var claimed = new HashSet<string>(Rel.Cmp); // roots already covered by a managed mod

            // 1) managed mods (enabled or not)
            foreach (var m in _store.Data.Mods)
            {
                var e = new InstalledEntry
                {
                    Key = m.Key, Name = m.Name, Version = m.Version, ModId = m.ModId, Managed = true, Enabled = m.Enabled, Record = m,
                    Roots = m.Roots.ToList(), InstalledAt = m.InstalledAt
                };
                if (!string.IsNullOrEmpty(m.Guid)) { e.Guids.Add(m.Guid); e.GuidVersions[m.Guid] = m.Version; }
                bool client = m.Roots.Any(r => Rel.Under(r, "BepInEx/plugins")), server = m.Roots.Any(r => Rel.Under(r, _g.ServerModsRel)), patcher = m.Roots.Any(r => Rel.Under(r, "BepInEx/patchers"));
                e.Kind = client && server ? EntryKind.ClientAndServer : client ? EntryKind.Client : server ? EntryKind.Server : patcher ? EntryKind.Patcher : EntryKind.Other;
                foreach (var r in m.Roots) claimed.Add(r);
                foreach (var f in m.Files) claimed.Add(f);
                AddGuidsFrom(e, m.Files.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(f => m.Enabled ? f : DisabledLocation?.Invoke(m, f) ?? f));
                entries.Add(e);
            }

            // 2) everything else in BepInEx/plugins, BepInEx/patchers and user/mods
            ScanFolder(entries, claimed, "BepInEx/plugins", EntryKind.Client);
            ScanFolder(entries, claimed, "BepInEx/patchers", EntryKind.Patcher);
            ScanFolder(entries, claimed, _g.ServerModsRel, EntryKind.Server);
            // switched off by hand or by another tool
            ScanFolder(entries, claimed, "BepInEx/plugins.disabled", EntryKind.Client, "BepInEx/plugins");
            ScanFolder(entries, claimed, "BepInEx/patchers.disabled", EntryKind.Patcher, "BepInEx/patchers");
            ScanFolder(entries, claimed, _g.ServerModsRel + ".disabled", EntryKind.Server, _g.ServerModsRel);
            MergeClientServer(entries);

            return entries.OrderBy(e => e.Core).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private void ScanFolder(List<InstalledEntry> entries, HashSet<string> claimed, string relDir, EntryKind kind, string enabledDir = null)
        {
            var abs = _g.Abs(relDir);
            if (!Directory.Exists(abs)) return;
            IEnumerable<string> items;
            try { items = Directory.GetFileSystemEntries(abs); } catch { return; }
            foreach (var item in items)
            {
                string name = Path.GetFileName(item);
                string actual = Rel.Combine(relDir, name);
                string rel = enabledDir != null ? Rel.Combine(enabledDir, name) : actual;   // where it belongs when enabled
                if (claimed.Contains(rel)) continue;
                bool isDir = Directory.Exists(item);
                if (!isDir && !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                // a folder partly owned by a managed mod (e.g. its files were added into an existing folder): skip
                if (isDir && claimed.Any(c => Rel.Under(c, rel))) continue;
                if (enabledDir != null && entries.Any(x => x.Roots.Contains(rel, Rel.Cmp) && x.Enabled)) continue; // an enabled copy exists

                var e = new InstalledEntry { Key = (enabledDir != null ? "off:" : "local:") + rel, Name = name, Roots = { rel }, Kind = kind, Managed = false };
                if (enabledDir != null) { e.Enabled = false; e.DisabledRoots.Add(actual); }
                try { e.InstalledAt = isDir ? Directory.GetCreationTime(item) : File.GetCreationTime(item); } catch { }
                if (kind == EntryKind.Client && CoreClient.Contains(name)) { e.Core = true; e.Notes = "Part of SPT"; }

                var dlls = isDir ? SafeFiles(item, "*.dll") : new[] { item };
                // package.json only means "SPT 3" when there is no DLL – several SPT 4 mods still ship one
                if (kind == EntryKind.Server && isDir && !dlls.Any())
                {
                    var pkg = Path.Combine(item, "package.json");
                    if (File.Exists(pkg)) ReadPackageJson(e, pkg);
                }
                foreach (var dll in dlls)
                {
                    var info = Info(dll);
                    Collect(e, info);
                    foreach (var p in info.Plugins)
                    {
                        if (string.IsNullOrEmpty(p.Guid)) continue;
                        if (!e.Guids.Contains(p.Guid, StringComparer.OrdinalIgnoreCase)) e.Guids.Add(p.Guid);
                        e.GuidVersions[p.Guid] = p.Version;
                        if (e.Version == null) { e.Version = p.Version; e.Name = string.IsNullOrWhiteSpace(p.Name) ? e.Name : p.Name; }
                    }
                    if (info.Kind == DllKind.ServerMod && info.Server != null)
                    {
                        if (info.Server.Guid != null && !e.Guids.Contains(info.Server.Guid, StringComparer.OrdinalIgnoreCase)) e.Guids.Add(info.Server.Guid);
                        if (info.Server.Guid != null) e.GuidVersions[info.Server.Guid] = info.Server.Version;
                        e.Version ??= info.Server.Version;
                        if (!string.IsNullOrWhiteSpace(info.Server.Name) && e.Name == name) e.Name = info.Server.Name;
                    }
                    if (info.Kind == DllKind.Patcher && kind == EntryKind.Client) e.Kind = EntryKind.Patcher;
                }
                if (e.Guids.Any(g => g.StartsWith("com.SPT.", StringComparison.OrdinalIgnoreCase) || g.StartsWith("com.spt-aki", StringComparison.OrdinalIgnoreCase))) { e.Core = true; e.Notes = "Part of SPT"; }
                entries.Add(e);
            }
        }

        /// <summary>
        /// One mod often lives in several places: client part in BepInEx/plugins, server part in user/mods, helper DLLs
        /// next to it, sometimes two copies. Everything that belongs together (same enabled state) becomes ONE entry:
        ///  1. same GUID (any parts), or client + server halves (GUIDs like com.x.pbt.client + com.x.pbt, or same folder name)
        ///  2. helper DLLs without a GUID whose name starts with a mod's name ("maschine-Redeploy.Core.dll" -> maschine-Redeploy)
        /// Real duplicates (two folders with the same GUID in the same area) get a note.
        /// </summary>
        private void MergeClientServer(List<InstalledEntry> entries)
        {
            static string Folder(InstalledEntry e) => Path.GetFileNameWithoutExtension(e.Roots.FirstOrDefault() ?? "");
            static string Norm(string s) => new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            // "MoreBotsPrepatch" / "MoreBotsPlugin", "com.morebotsapiprepatch.x" / "com.morebotsapi.x" -> the same core
            static string Core(string s)
            {
                var n = Norm(s);
                foreach (var w in new[] { "prepatcher", "prepatch", "preloader", "patcher", "patch", "plugin", "client" })
                    n = n.Replace(w, "");
                return n;
            }
            bool PatcherOf(InstalledEntry pat, InstalledEntry plug)
            {
                if (!(IsPatcher(pat) && !IsPlugin(pat) && IsPlugin(plug))) return false;
                if (pat.Guids.Any(a => plug.Guids.Any(b => Core(a) == Core(b) && Core(a).Length > 4))) return true;
                var names = pat.PluginNames.Append(pat.Name).Append(Folder(pat)).Select(Core).Where(c => c.Length > 4).ToList();
                var other = plug.PluginNames.Append(plug.Name).Concat(plug.Roots.Select(r => Path.GetFileNameWithoutExtension(r))).Select(Core).ToList();
                return names.Any(other.Contains);
            }
            static bool Free(InstalledEntry e) => !e.Managed && !e.Core;
            static bool SameGuid(InstalledEntry a, InstalledEntry b) => a.Guids.Any(x => b.Guids.Contains(x, StringComparer.OrdinalIgnoreCase));
            // one entry's GUIDs all appear in the other (a copy of the same mod, or of one half of it);
            // two mods that only share a helper library each have a GUID of their own and don't match
            static bool Sub(InstalledEntry a, InstalledEntry b) => a.Guids.Count > 0 && a.Guids.All(x => b.Guids.Contains(x, StringComparer.OrdinalIgnoreCase));
            static bool SameGuidSet(InstalledEntry a, InstalledEntry b) => Sub(a, b) || Sub(b, a);
            static bool Halves(InstalledEntry a, InstalledEntry b) => a.Guids.Any(x => b.Guids.Any(y =>
                x.StartsWith(y + ".", StringComparison.OrdinalIgnoreCase) || y.StartsWith(x + ".", StringComparison.OrdinalIgnoreCase)));
            bool IsServer(InstalledEntry e) => e.Roots.Any(r => Rel.Under(r, _g.ServerModsRel));
            bool IsClient(InstalledEntry e) => e.Roots.Any(r => Rel.Under(r, "BepInEx/plugins") || Rel.Under(r, "BepInEx/patchers"));
            bool IsPlugin(InstalledEntry e) => e.Roots.Any(r => Rel.Under(r, "BepInEx/plugins"));
            bool IsPatcher(InstalledEntry e) => e.Roots.Any(r => Rel.Under(r, "BepInEx/patchers"));

            void Absorb(InstalledEntry into, InstalledEntry from)
            {
                // the same part twice (two server folders, two client folders with one GUID): a real duplicate
                // (a plugin in plugins + its preloader patcher in patchers is one mod, not a copy)
                if (SameGuidSet(into, from) && (IsServer(into) && IsServer(from) || IsPlugin(into) && IsPlugin(from) || IsPatcher(into) && IsPatcher(from)))
                {
                    var where = string.Join(", ", from.DisabledRoots.Count > 0 ? from.DisabledRoots : from.Roots).Replace('/', '\\');
                    into.Notes = (into.Notes != null ? into.Notes + " · " : "") + "Duplicate copy also in " + where;
                    into.DuplicateRoots.AddRange((from.DisabledRoots.Count > 0 ? from.DisabledRoots : from.Roots).Where(r => !into.DuplicateRoots.Contains(r, Rel.Cmp)));
                }
                into.Roots.AddRange(from.Roots.Where(r => !into.Roots.Contains(r, Rel.Cmp)));
                into.DisabledRoots.AddRange(from.DisabledRoots.Where(r => !into.DisabledRoots.Contains(r, Rel.Cmp)));
                if (from.InstalledAt > into.InstalledAt) into.InstalledAt = from.InstalledAt;
                foreach (var g in from.Guids.Where(g => !into.Guids.Contains(g, StringComparer.OrdinalIgnoreCase))) into.Guids.Add(g);
                foreach (var kv in from.GuidVersions) into.GuidVersions.TryAdd(kv.Key, kv.Value);
                into.Version ??= from.Version;
                foreach (var n in from.PluginNames) if (!into.PluginNames.Contains(n)) into.PluginNames.Add(n);
                foreach (var d in from.Dependencies) if (!into.Dependencies.Any(x => x.Guid == d.Guid)) into.Dependencies.Add(d);
                foreach (var n in from.Namespaces) if (!into.Namespaces.Contains(n)) into.Namespaces.Add(n);
                foreach (var n in from.Assemblies) if (!into.Assemblies.Contains(n, StringComparer.OrdinalIgnoreCase)) into.Assemblies.Add(n);
                foreach (var n in from.ServerRefs) if (!into.ServerRefs.Contains(n, StringComparer.OrdinalIgnoreCase)) into.ServerRefs.Add(n);
                if (from.Notes != null && into.Notes?.Contains(from.Notes) != true) into.Notes = (into.Notes != null ? into.Notes + " · " : "") + from.Notes;
                bool c = IsClient(into), sv = IsServer(into);
                into.Kind = c && sv ? EntryKind.ClientAndServer : sv ? EntryKind.Server : into.Kind;
                into.Key = (into.Enabled ? "local:" : "off:") + string.Join("+", into.Roots);
                entries.Remove(from);
            }

            // 1) same GUID / client + server halves
            bool changed = true;
            while (changed)
            {
                changed = false;
                var free = entries.Where(Free).ToList();
                for (int a = 0; a < free.Count && !changed; a++)
                    for (int b = a + 1; b < free.Count && !changed; b++)
                    {
                        var x = free[a]; var y = free[b];
                        if (x.Enabled != y.Enabled) continue;
                        bool clientServer = IsClient(x) != IsClient(y) || IsServer(x) != IsServer(y);
                        // two folders in the same place (two plugin folders, two server mods) are one mod only when they have exactly
                        // the same GUIDs – mods of one author often ship the same helper library (with its own GUID) in each folder
                        bool sameArea = IsPlugin(x) && IsPlugin(y) || IsPatcher(x) && IsPatcher(y) || IsServer(x) && IsServer(y);
                        bool match = (sameArea ? SameGuidSet(x, y) : SameGuid(x, y)) ||
                                     clientServer && (Halves(x, y) || Norm(Folder(x)) == Norm(Folder(y)) && Norm(Folder(x)).Length > 2);
                        match = match || PatcherOf(x, y) || PatcherOf(y, x);   // a preloader patcher belongs to its plugin
                        if (!match) continue;
                        // keep the one with the client part (its name is the mod's name in game)
                        var into = IsPlugin(x) != IsPlugin(y) ? (IsPlugin(x) ? x : y) : (IsClient(x) || !IsClient(y) ? x : y);
                        Absorb(into, into == x ? y : x);
                        changed = true;
                    }
            }

            // 2) helper DLLs without a GUID
            foreach (var lib in entries.Where(e => Free(e) && e.Guids.Count == 0 && e.Roots.Count == 1 && e.Roots[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var n = Norm(Path.GetFileNameWithoutExtension(lib.Roots[0]));
                var target = entries.Where(t => Free(t) && t != lib && t.Enabled == lib.Enabled && t.Guids.Count > 0)
                    .Select(t => (t, f: Norm(Folder(t))))
                    .Where(x => x.f.Length > 3 && n.StartsWith(x.f) && n != x.f)
                    .OrderByDescending(x => x.f.Length).Select(x => x.t).FirstOrDefault();
                if (target != null) Absorb(target, lib);
            }
        }

        private static void ReadPackageJson(InstalledEntry e, string pkg)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(pkg), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var r = doc.RootElement;
                if (r.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) e.Name = n.GetString();
                if (r.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String) e.Version = v.GetString();
                if (r.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.String) e.Author = a.GetString();
                e.Notes = "Server mod in the old format (SPT 3.x) – does not run on SPT 4";
            }
            catch { }
        }

        private void AddGuidsFrom(InstalledEntry e, IEnumerable<string> relDlls)
        {
            foreach (var rel in relDlls)
            {
                var abs = _g.Abs(rel);
                if (!File.Exists(abs)) continue;
                var info = Info(abs);
                Collect(e, info);
                foreach (var p in info.Plugins.Where(p => !string.IsNullOrEmpty(p.Guid)))
                {
                    if (!e.Guids.Contains(p.Guid, StringComparer.OrdinalIgnoreCase)) e.Guids.Add(p.Guid);
                    e.GuidVersions[p.Guid] = p.Version;
                }
                if (info.Server?.Guid != null)
                {
                    if (!e.Guids.Contains(info.Server.Guid, StringComparer.OrdinalIgnoreCase)) e.Guids.Add(info.Server.Guid);
                    e.GuidVersions[info.Server.Guid] = info.Server.Version;
                }
            }
        }

        private static void Collect(InstalledEntry e, DllInfo info)
        {
            foreach (var p in info.Plugins) if (!string.IsNullOrWhiteSpace(p.Name) && !e.PluginNames.Contains(p.Name)) e.PluginNames.Add(p.Name);
            if (info.Server?.Name != null && !e.PluginNames.Contains(info.Server.Name)) e.PluginNames.Add(info.Server.Name);
            foreach (var d in info.Dependencies) if (!e.Dependencies.Any(x => x.Guid == d.Guid)) e.Dependencies.Add(d);
            foreach (var n in info.Namespaces) if (!e.Namespaces.Contains(n)) e.Namespaces.Add(n);
            if (!string.IsNullOrEmpty(info.AssemblyName) && !e.Assemblies.Contains(info.AssemblyName, StringComparer.OrdinalIgnoreCase)) e.Assemblies.Add(info.AssemblyName);
            if (info.References.Any(r => r.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase)))
                foreach (var r in info.References) if (!e.ServerRefs.Contains(r, StringComparer.OrdinalIgnoreCase)) e.ServerRefs.Add(r);
        }

        public DllInfo Info(string absDll)
        {
            try
            {
                var t = File.GetLastWriteTimeUtc(absDll);
                if (_cache.TryGetValue(absDll, out var c) && c.Item1 == t) return c.Item2;
                var info = DllInspector.Inspect(absDll);
                _cache[absDll] = (t, info);
                return info;
            }
            catch { return new DllInfo(); }
        }

        private static string[] SafeFiles(string dir, string pattern)
        {
            try { return Directory.GetFiles(dir, pattern, SearchOption.AllDirectories); } catch { return Array.Empty<string>(); }
        }

        /// <summary>All files under the given roots (folders or single files), relative.</summary>
        public static List<string> FilesUnder(GameInfo g, IEnumerable<string> roots)
        {
            var res = new List<string>();
            foreach (var r in roots)
            {
                var abs = g.Abs(r);
                if (File.Exists(abs)) res.Add(Rel.Norm(r));
                else if (Directory.Exists(abs))
                    foreach (var f in SafeFiles(abs, "*"))
                        res.Add(Rel.Norm(Path.GetRelativePath(g.Root, f)));
            }
            return res;
        }
    }
}
