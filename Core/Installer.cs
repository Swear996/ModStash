using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SptModManager.Core
{
    public class PlannedFile
    {
        public string Source;     // absolute, in the extracted temp folder
        public string Target;     // relative to the game folder
        public bool KeepExisting; // a config file the user already has: left as it is
        public bool Overwrites;   // a file that's already there (from another mod or an older version)
        public string OwnerOfExisting;
    }

    public class InstallPlan
    {
        public string ModName;
        public List<PlannedFile> Files = new List<PlannedFile>();
        public List<string> Skipped = new List<string>();     // readme / license at the archive root, junk
        public List<string> Warnings = new List<string>();
        public List<string> Unknown = new List<string>();     // folders / files with no known place: not installed automatically
        public string Archive;                                // the downloaded / given archive
        public List<string> Roots = new List<string>();       // the mod folders / single files this creates
        public List<PluginInfo> Plugins = new List<PluginInfo>();
        public List<PluginInfo> ServerMods = new List<PluginInfo>();
        public string TempDir;

        public bool HasClient => Roots.Any(r => Rel.Under(r, "BepInEx/plugins") || Rel.Under(r, "BepInEx/patchers"));
        public bool HasServer(GameInfo g) => Roots.Any(r => Rel.Under(r, g.ServerModsRel) || Rel.Under(r, g.ServerPatchersRel));
        public string MainGuid => Plugins.FirstOrDefault()?.Guid ?? ServerMods.FirstOrDefault()?.Guid;
        public string MainVersion => Plugins.FirstOrDefault()?.Version ?? ServerMods.FirstOrDefault()?.Version;
    }

    /// <summary>
    /// Works out where every file of a mod archive belongs, no matter how the author packed it:
    /// "BepInEx/…", "SPT/user/mods/…", "SPT_Runtime/…", old "user/mods/…", loose DLLs, a wrapper folder around all of it, …
    /// Loose DLLs and unknown folders are sorted by what is inside (client plugin, patcher or server mod).
    /// </summary>
    public static class Installer
    {
        // loose files that really belong next to EscapeFromTarkov.exe
        private static readonly HashSet<string> GameRootFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "doorstop_config.ini", ".doorstop_version", "winhttp.dll", "version.dll" };

        private static readonly HashSet<string> Junk = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "__MACOSX", ".DS_Store", "Thumbs.db", "desktop.ini", ".git", ".github", ".vs" };
        private static readonly HashSet<string> Markers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "BepInEx", "SPT", "SPT_Runtime", "user", "EscapeFromTarkov_Data", "plugins", "patchers", "config" };
        private static readonly string[] DocExt = { ".md", ".txt", ".pdf", ".url", ".html", ".htm", ".png", ".jpg", ".jpeg", ".gif", ".webp" };
        private static readonly string[] DocNames = { "readme", "license", "licence", "changelog", "credits", "install", "instructions", "notice", "copying" };

        // ---------- extraction ----------

        public static bool IsArchive(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".xz") return true;
            try
            {
                using var fs = File.OpenRead(path);
                var head = new byte[8];
                int n = fs.Read(head, 0, 8);
                if (n >= 4 && head[0] == 'P' && head[1] == 'K') return true;                                          // zip
                if (n >= 6 && head[0] == '7' && head[1] == 'z' && head[2] == 0xBC && head[3] == 0xAF) return true;      // 7z
                if (n >= 4 && head[0] == 'R' && head[1] == 'a' && head[2] == 'r' && head[3] == '!') return true;        // rar
                if (n >= 2 && head[0] == 0x1F && head[1] == 0x8B) return true;                                          // gzip
            }
            catch { }
            return false;
        }

        /// <summary>Unpacks an archive (zip, 7z, rar, tar.gz) – or copies a single DLL – into a fresh temp folder.</summary>
        public static string Extract(string file, string tempRoot)
        {
            string dir = Path.Combine(tempRoot, "x" + Guid.NewGuid().ToString("N").Substring(0, 10));
            Directory.CreateDirectory(dir);
            string full = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            if (!IsArchive(file))
            {
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
                return dir;
            }
            using var archive = ArchiveFactory.OpenArchive(file);
            string Target(string entryKey)
            {
                if (string.IsNullOrEmpty(entryKey)) return null;
                var t = Path.GetFullPath(Path.Combine(dir, Rel.Norm(entryKey).Replace('/', Path.DirectorySeparatorChar)));
                return t.StartsWith(full, StringComparison.OrdinalIgnoreCase) ? t : null; // no "../" tricks
            }
            if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
            {
                // read straight through (fast for solid 7z / rar, where single entries would be unpacked again and again)
                using var reader = archive.ExtractAllEntries();
                while (reader.MoveToNextEntry())
                {
                    if (reader.Entry.IsDirectory) continue;
                    var target = Target(reader.Entry.Key);
                    if (target == null) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using var outFile = File.Create(target);
                    reader.WriteEntryTo(outFile);
                }
            }
            else
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.IsDirectory) continue;
                    var target = Target(entry.Key);
                    if (target == null) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using var src = entry.OpenEntryStream();
                    using var outFile = File.Create(target);
                    src.CopyTo(outFile);
                }
            }
            // a .tar inside a .gz
            var inner = Directory.GetFiles(dir);
            if (inner.Length == 1 && inner[0].EndsWith(".tar", StringComparison.OrdinalIgnoreCase) && Directory.GetDirectories(dir).Length == 0)
            {
                var again = Extract(inner[0], tempRoot);
                Directory.Delete(dir, true);
                return again;
            }
            return dir;
        }

        // ---------- planning ----------

        public static InstallPlan Plan(string extracted, GameInfo g, Store store, string modName, bool keepConfigs, IEnumerable<string> ownFilesBefore = null)
        {
            var plan = new InstallPlan { ModName = modName, TempDir = extracted };
            var own = new HashSet<string>(ownFilesBefore ?? Enumerable.Empty<string>(), Rel.Cmp);

            var files = Directory.GetFiles(extracted, "*", SearchOption.AllDirectories)
                .Select(f => Rel.Norm(Path.GetRelativePath(extracted, f)))
                .Where(f => !f.Split('/').Any(Junk.Contains))
                .ToList();
            if (files.Count == 0) { plan.Warnings.Add("The archive is empty."); return plan; }

            // nested archives (a zip inside the zip, as some authors do): unpack them in place
            foreach (var f in files.ToList())
            {
                if (!IsArchive(Path.Combine(extracted, f)) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                if (files.Count > 3) continue; // only when the archive is basically just the inner archive
                var innerDir = Extract(Path.Combine(extracted, f), Path.GetDirectoryName(extracted));
                return Plan(innerDir, g, store, modName, keepConfigs, ownFilesBefore);
            }

            // strip wrapper folders: "MyMod-1.2/BepInEx/…" -> "BepInEx/…"
            string prefix = "";
            while (true)
            {
                var firsts = files.Select(f => Rel.First(Rel.Norm(f.Substring(prefix.Length)))).Distinct(Rel.Cmp).ToList();
                bool allInOneFolder = firsts.Count == 1 && files.All(f => f.Length > prefix.Length + firsts[0].Length);
                if (!allInOneFolder || Markers.Contains(firsts[0])) break;
                string next = prefix + firsts[0] + "/";
                // only strip if what's inside starts with a known folder, or the folder holds just one more folder
                var below = files.Select(f => Rel.First(f.Substring(next.Length))).Distinct(Rel.Cmp).ToList();
                bool belowHasMarker = below.Any(Markers.Contains);
                bool belowSingleDir = below.Count == 1 && files.All(f => f.Length > next.Length + below[0].Length);
                if (belowHasMarker || (belowSingleDir && !Markers.Contains(below[0]) && LooksLikeWrapper(firsts[0])))
                { prefix = next; continue; }
                break;
            }
            files = files.Select(f => f.Substring(prefix.Length)).ToList();
            string Src(string f) => Path.Combine(extracted, (prefix + f).Replace('/', Path.DirectorySeparatorChar));

            // map
            var targets = new List<(string src, string dst)>();
            var looseUnknown = new List<string>();   // loose files next to the game: fine next to a real mod (e.g. a tool .exe), not on their own
            var groups = files.GroupBy(f => Rel.First(f), Rel.Cmp);
            string safeName = SafeFolder(modName);
            foreach (var grp in groups)
            {
                string top = grp.Key;
                bool isFile = grp.Count() == 1 && grp.First().Equals(top, StringComparison.OrdinalIgnoreCase);
                string lower = top.ToLowerInvariant();

                if (lower == "bepinex") foreach (var f in grp) targets.Add((Src(f), "BepInEx/" + Rel.Rest(f)));
                else if (lower is "spt" or "spt_runtime" or "spt_server") foreach (var f in grp) targets.Add((Src(f), Rel.Combine(g.ServerRel, Rel.Rest(f))));
                else if (lower == "user") foreach (var f in grp) targets.Add((Src(f), Rel.Combine(g.ServerRel, f)));
                else if (lower == "escapefromtarkov_data") foreach (var f in grp) targets.Add((Src(f), f));
                else if (lower is "plugins" or "patchers" or "config") foreach (var f in grp) targets.Add((Src(f), "BepInEx/" + f));
                else if (isFile)
                {
                    var f = grp.First();
                    if (IsDoc(f)) { plan.Skipped.Add(f); continue; }
                    if (f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        var kind = DllInspector.Inspect(Src(f)).Kind;
                        if (kind == DllKind.ServerMod) targets.Add((Src(f), Rel.Combine(g.ServerModsRel, safeName, f)));
                        else if (kind == DllKind.Patcher) targets.Add((Src(f), Rel.Combine("BepInEx/patchers", f)));
                        else if (kind == DllKind.NotManaged) { targets.Add((Src(f), f)); plan.Warnings.Add($"{f}: not a .NET DLL, goes into the game folder."); }
                        else targets.Add((Src(f), Rel.Combine("BepInEx/plugins", f)));
                    }
                    else
                    {
                        targets.Add((Src(f), f));
                        plan.Warnings.Add($"{f} goes straight into the game folder (as the author intended).");
                        if (!GameRootFiles.Contains(f)) looseUnknown.Add(f);
                    }
                }
                else
                {
                    // an unknown folder: decide by its content
                    var dlls = grp.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(f => DllInspector.Inspect(Src(f)).Kind).ToList();
                    bool server = dlls.Contains(DllKind.ServerMod) || grp.Any(f => Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase));
                    bool client = dlls.Contains(DllKind.ClientPlugin);
                    bool patcher = dlls.Contains(DllKind.Patcher);
                    bool serverData = grp.Any(f => Rel.Rest(f).StartsWith("bundles/", StringComparison.OrdinalIgnoreCase) || Rel.Rest(f).StartsWith("db/", StringComparison.OrdinalIgnoreCase));
                    string dest;
                    if (server && !client) dest = g.ServerModsRel;
                    else if (client) dest = "BepInEx/plugins";
                    else if (patcher) dest = "BepInEx/patchers";
                    else if (serverData) dest = g.ServerModsRel;
                    else if (dlls.Count > 0) dest = "BepInEx/plugins";
                    else
                    {
                        dest = "";
                        plan.Unknown.Add(top + "/");
                        plan.Warnings.Add($"Folder \"{top}\" doesn't belong to any known area.");
                    }
                    if (server && client) plan.Warnings.Add($"Folder \"{top}\" contains client and server DLLs; it was sorted in as a client plugin.");
                    foreach (var f in grp) targets.Add((Src(f), Rel.Combine(dest, f)));
                }
            }
            if (looseUnknown.Count > 0 && looseUnknown.Count == targets.Count) plan.Unknown.AddRange(looseUnknown);

            // what it is, roots, warnings
            foreach (var (src, dst) in targets)
            {
                if (!dst.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                var info = DllInspector.Inspect(src);
                plan.Plugins.AddRange(info.Plugins.Where(p => !string.IsNullOrEmpty(p.Guid)));
                if (info.Kind == DllKind.ServerMod && info.Server != null) plan.ServerMods.Add(info.Server);
            }
            if (targets.Any(t => Rel.Under(t.dst, g.ServerModsRel) && Path.GetFileName(t.dst).Equals("package.json", StringComparison.OrdinalIgnoreCase)))
                plan.Warnings.Add("Contains a server mod in the old format (SPT 3.x, package.json). It does not run on SPT 4.");
            if (targets.Any(t => Rel.Under(t.dst, "EscapeFromTarkov_Data")))
                plan.Warnings.Add("Puts files into EscapeFromTarkov_Data (as the author intended).");

            foreach (var (src, dst) in targets)
            {
                var root = RootOf(dst, g);
                if (!plan.Roots.Contains(root, Rel.Cmp)) plan.Roots.Add(root);
            }

            foreach (var (src, dst) in targets)
            {
                var pf = new PlannedFile { Source = src, Target = Rel.Norm(dst) };
                var abs = g.Abs(pf.Target);
                if (File.Exists(abs))
                {
                    pf.Overwrites = true;
                    var owner = store.Owner(pf.Target);
                    if (owner != null && !own.Contains(pf.Target)) pf.OwnerOfExisting = owner.Name;
                    if (keepConfigs && IsConfig(pf.Target) && (own.Contains(pf.Target) || owner == null)) pf.KeepExisting = true;
                }
                plan.Files.Add(pf);
            }
            var others = plan.Files.Where(f => f.OwnerOfExisting != null).Select(f => f.OwnerOfExisting).Distinct().ToList();
            if (others.Count > 0) plan.Warnings.Add("Overwrites files of: " + string.Join(", ", others));
            return plan;
        }

        private static bool LooksLikeWrapper(string folder)
        {
            // "SAIN-4.5.1", "mod_v1.2", "release" … around a single folder like "SAIN": strip it
            return true;
        }

        /// <summary>The mod-level folder (or single file) a target belongs to, e.g. BepInEx/plugins/SAIN or SPT/user/mods/fika-server.</summary>
        public static string RootOf(string rel, GameInfo g)
        {
            rel = Rel.Norm(rel);
            foreach (var area in new[] { "BepInEx/plugins", "BepInEx/patchers", "BepInEx/config", g.ServerModsRel, g.ServerPatchersRel })
            {
                if (!Rel.Under(rel, area) || rel.Length <= area.Length) continue;
                var rest = rel.Substring(area.Length + 1);
                return Rel.Combine(area, Rel.First(rest));
            }
            return rel; // anything else: the file itself
        }

        public static bool IsConfig(string rel)
        {
            var name = Path.GetFileName(rel).ToLowerInvariant();
            var ext = Path.GetExtension(name);
            if (rel.Split('/').Any(s => s.Equals("config", StringComparison.OrdinalIgnoreCase) || s.Equals("configs", StringComparison.OrdinalIgnoreCase))
                && ext is ".json" or ".jsonc" or ".json5" or ".cfg" or ".ini" or ".toml" or ".yaml" or ".yml" or ".txt") return true;
            return (name.StartsWith("config") || name.EndsWith(".cfg")) && ext is ".json" or ".jsonc" or ".json5" or ".cfg" or ".ini" or ".toml" or ".yaml" or ".yml";
        }

        private static bool IsDoc(string file)
        {
            var name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (DocNames.Any(n => name.StartsWith(n))) return true;
            return DocExt.Contains(ext);
        }

        public static string SafeFolder(string name)
        {
            name = string.IsNullOrWhiteSpace(name) ? "Mod" : name.Trim();
            foreach (var c in Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':' })) name = name.Replace(c, '_');
            return name.Length > 60 ? name.Substring(0, 60) : name;
        }
    }
}
