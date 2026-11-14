using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SptModManager.Core
{
    public class Settings
    {
        public string ActiveProfile { get; set; }
        public string GamePath { get; set; }
        public string SptVersionOverride { get; set; }
        public bool KeepConfigs { get; set; } = true;
        public bool InstallDependencies { get; set; } = true;
        public int KeepBackups { get; set; } = 30;
        public bool MakeBackups { get; set; } = true;   // off: replaced / removed files are not kept, no undo for those
        public bool KeepDownloads { get; set; } = false;
        public bool AutoConfirm { get; set; } = false;
        public List<int> Favorites { get; set; } = new List<int>();
        public bool CheckAppUpdates { get; set; } = true;   // look for new ModStash versions on GitHub at start
        public string UpdateRepo { get; set; }              // "owner/repo" – overrides the built-in one
    }

    /// <summary>What the UI calls: install / update / uninstall / switch off / switch on / undo. Every change runs in a
    /// transaction (backup + undo) and is recorded in state.json.</summary>
    public class Manager
    {
        public readonly GameInfo Game;
        public readonly Store Store;
        public readonly SpModApi Api;
        public readonly Scanner Scanner;
        public readonly Settings Settings;
        public Action<string> Log = _ => { };

        public Manager(GameInfo game, SpModApi api, Settings settings)
        {
            Game = game; Api = api; Settings = settings;
            Store = new Store(game);
            Scanner = new Scanner(game, Store);
            Scanner.DisabledLocation = (rec, f) => FindDisabledPublic(rec, f);
            Transaction.BackupsOn = () => Settings.MakeBackups;
            RepairAddons();
        }

        /// <summary>Before 2.7.5 an addon installed into its parent mod's folder could take over the parent's settings
        /// files (and the parent's DLL was removed as "old code"). Give those files back: an addon owns only what it brought.</summary>
        private void RepairAddons()
        {
            bool changed = false;
            // only files inside ANOTHER mod's folder: an addon with its own folders (own DLLs, own settings) keeps them
            var others = Store.Data.Mods.Where(m => m.Source?.Contains("addon", StringComparison.OrdinalIgnoreCase) != true).ToList();
            bool InParent(ManagedMod addon, string f) => others.Any(o => o != addon && o.Roots.Any(r => Rel.Under(f, r)));
            foreach (var rec in Store.Data.Mods.Where(m => m.Source?.Contains("addon", StringComparison.OrdinalIgnoreCase) == true))
                changed |= rec.Files.RemoveAll(f => (Installer.IsConfig(f) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) && InParent(rec, f)) > 0;
            // 3.1.6 and older took the DLLs away from every addon, also from addons with their own folder
            // (e.g. Brainiac Weekend Collections): disabling then left the DLL active. Give them back.
            foreach (var rec in Store.Data.Mods.Where(m => m.Source?.Contains("addon", StringComparison.OrdinalIgnoreCase) == true && m.Enabled))
                foreach (var root in rec.Roots.Where(r => !others.Any(o => o.Roots.Any(or => Rel.Under(r, or) || Rel.Under(or, r)))))
                {
                    try
                    {
                        foreach (var f in Scanner.FilesUnder(Game, new[] { root }))
                            if (Store.Owner(f) == null && !rec.Files.Contains(f, Rel.Cmp)) { rec.Files.Add(f); changed = true; }
                    }
                    catch { }
                }
            if (changed) Store.Save();
        }

        public string TempDir => Path.Combine(Game.ManagerDir, "temp");
        public string DownloadDir => Path.Combine(Game.ManagerDir, "downloads");
        public string DisabledDir => "SPTModManager/disabled";

        // ---------- preparing ----------

        /// <summary>Downloads (if needed) and unpacks, then works out where everything goes.</summary>
        public async Task<InstallPlan> Prepare(string fileOrNull, ApiVersion version, string modName, ManagedMod existing,
            IProgress<(long, long?)> progress, CancellationToken ct)
        {
            string file = fileOrNull;
            if (file == null)
            {
                Log($"Downloading {modName} {version.Version} …");
                file = await Api.Download(version.Link, Path.Combine(DownloadDir, Guid.NewGuid().ToString("N").Substring(0, 8)), progress, ct);
            }
            Log("Unpacking " + Path.GetFileName(file) + " …");
            Directory.CreateDirectory(TempDir);
            string dir = await Task.Run(() => Installer.Extract(file, TempDir), ct);
            var own = existing != null ? existing.Files : Enumerable.Empty<string>();
            var plan = await Task.Run(() => Installer.Plan(dir, Game, Store, modName, Settings.KeepConfigs, own), ct);
            plan.Archive = file;
            return plan;
        }

        // ---------- install / update ----------

        /// <summary>
        /// Puts a planned mod into the game folder. With `replace`, the old files of that mod (and of unmanaged folders the new
        /// version also uses) are removed first, so leftovers of the old version don't stay behind.
        /// </summary>
        public ManagedMod Apply(InstallPlan plan, ApiMod mod, ApiVersion version, string source, InstalledEntry replace = null, string key = null)
        {
            string title = (replace != null ? "Updated: " : "Installed: ") + (mod?.Name ?? plan.ModName) + (version != null ? " " + version.Version : "");
            using var tx = new Transaction(Game, Store, title);

            ManagedMod rec = replace?.Record
                             ?? (key != null ? Store.Find(key) : null)
                             ?? (mod != null ? Store.ByModId(mod.Id) : null)
                             ?? (plan.MainGuid != null ? Store.ByGuid(plan.MainGuid) : null);
            // a mod that is switched off stays off after the update (the new version goes to plugins.disabled / mods.disabled)
            bool keepOff = replace != null ? !replace.Enabled : (rec != null && !rec.Enabled);
            if (rec != null && !rec.Enabled) EnableInTx(tx, rec);

            // Old files that go away:
            //  - files the manager installed for this mod before: all that the new version doesn't have (except settings)
            //  - folders installed by hand that the new version writes to: only stale DLLs (old code next to new code breaks
            //    mods); presets, data and settings the user may have there stay
            var keepRel = new HashSet<string>(plan.Files.Select(f => f.Target), Rel.Cmp);
            var oldOwn = new HashSet<string>(rec?.Files ?? new List<string>(), Rel.Cmp);
            var oldForeign = new HashSet<string>(Rel.Cmp);
            if (replace != null && !replace.Managed) foreach (var f in Scanner.FilesUnder(Game, replace.Roots)) oldForeign.Add(f);
            // only when the new files bring their own DLLs into that folder (a new version of the code). An addon or preset
            // that goes into its parent mod's folder must never touch the parent's files.
            bool isAddon = source?.Contains("addon", StringComparison.OrdinalIgnoreCase) == true;
            foreach (var root in plan.Roots.Where(r => Directory.Exists(Game.Abs(r)) && IsModFolder(r)))
            {
                if (isAddon || !plan.Files.Any(pf => Rel.Under(pf.Target, root) && pf.Target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) continue;
                var otherOwner = Store.Data.Mods.FirstOrDefault(m => m != rec && m.Roots.Contains(root, Rel.Cmp));
                if (otherOwner != null) continue;
                foreach (var f in Scanner.FilesUnder(Game, new[] { root })) if (!oldOwn.Contains(f)) oldForeign.Add(f);
            }

            // a switched-off copy that gets updated: the old files in plugins.disabled / mods.disabled go (into the backup)
            var gone = new HashSet<string>(Rel.Cmp);
            if (replace != null && replace.Record == null && replace.DisabledRoots.Count > 0)
                foreach (var f in Scanner.FilesUnder(Game, replace.DisabledRoots)) if (gone.Add(f)) tx.Delete(f);
            // also switched-off copies of the folders the new version uses (e.g. only the client half was off, or the
            // disabled copy was listed as its own entry): otherwise the update lands but the mod still looks / is half off
            foreach (var root in plan.Roots.Concat(replace?.Roots ?? new List<string>()).Distinct(Rel.Cmp))
                foreach (var (on, off) in Areas())
                {
                    if (!Rel.Under(root, on) || root.Length <= on.Length) continue;
                    var offRoot = off + Rel.Norm(root).Substring(on.Length);
                    if (!Directory.Exists(Game.Abs(offRoot)) && !File.Exists(Game.Abs(offRoot))) continue;
                    foreach (var f in Scanner.FilesUnder(Game, new[] { offRoot }))
                    {
                        var owner = Store.Owner(f);
                        if (owner != null && (rec == null || owner.Key != rec.Key)) continue;
                        if (Store.Data.Mods.Any(m => m != rec && !m.Enabled && m.Files.Any(x => Rel.Cmp.Equals(DisabledPath(m, x), f)))) continue;
                        if (gone.Add(f)) tx.Delete(f);
                    }
                }
            var old = new HashSet<string>(oldOwn.Concat(oldForeign), Rel.Cmp);
            foreach (var f in oldOwn.Concat(oldForeign))
            {
                if (keepRel.Contains(f)) continue;
                // the user's settings stay – but only in folders the new version still uses; a settings file left alone in a
                // folder the new version dropped would leave a server folder without DLL behind ("No Assemblies found")
                if (Settings.KeepConfigs && Installer.IsConfig(f) && plan.Roots.Any(r => Rel.Under(f, r))) continue;
                bool own = oldOwn.Contains(f);
                if (!own && !f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                var owner = Store.Owner(f);
                if (owner != null && (rec == null || owner.Key != rec.Key)) continue; // belongs to another managed mod
                tx.Delete(f);
            }

            int kept = 0;
            foreach (var pf in plan.Files)
            {
                if (pf.KeepExisting && File.Exists(Game.Abs(pf.Target))) { kept++; continue; }
                tx.Write(pf.Target, pf.Source);
            }

            // record
            if (rec == null)
            {
                rec = new ManagedMod();
                Store.Data.Mods.Add(rec);
            }
            // a mod with other managed mods' files now in it: those mods lose these files
            foreach (var other in Store.Data.Mods.Where(m => m != rec))
                other.Files.RemoveAll(f => keepRel.Contains(f));

            rec.ModId = mod?.Id ?? rec.ModId;
            rec.Key = key ?? (rec.ModId > 0 ? "spmod:" + rec.ModId : (rec.Key ?? "file:" + Guid.NewGuid().ToString("N").Substring(0, 8)));
            rec.Guid = mod?.Guid ?? plan.MainGuid ?? rec.Guid;
            rec.Name = mod?.Name ?? (plan.Plugins.FirstOrDefault()?.Name ?? plan.ServerMods.FirstOrDefault()?.Name ?? plan.ModName);
            rec.Version = version?.Version ?? plan.MainVersion ?? rec.Version ?? "?";
            rec.Source = source;
            rec.Enabled = true;
            rec.InstalledAt = DateTime.Now;
            var files = new HashSet<string>(keepRel, Rel.Cmp);
            if (Settings.KeepConfigs) foreach (var f in old.Where(f => Installer.IsConfig(f) && plan.Roots.Any(r => Rel.Under(f, r)) && File.Exists(Game.Abs(f)))) files.Add(f);
            rec.Files = files.OrderBy(x => x).ToList();
            rec.Roots = plan.Roots.Concat(replace?.Roots ?? new List<string>()).Distinct(Rel.Cmp).Where(r => File.Exists(Game.Abs(r)) || Directory.Exists(Game.Abs(r))).ToList();
            if (keepOff)
            {
                foreach (var f in rec.Files.ToList()) if (File.Exists(Game.Abs(f))) tx.Move(f, DisabledPath(rec, f));
                rec.Enabled = false;
            }
            Store.Save();
            tx.Commit();
            Log($"{title}: {tx.Info.Summary}" + (kept > 0 ? $", kept {kept} settings file(s)" : ""));
            Cleanup(plan);
            Transaction.Prune(Game, Settings.KeepBackups);
            return rec;
        }

        /// <summary>Only folders below plugins / patchers / user/mods count as "this mod's folder" (never the areas themselves).</summary>
        private bool IsModFolder(string root)
        {
            foreach (var area in new[] { "BepInEx/plugins", "BepInEx/patchers", Game.ServerModsRel, Game.ServerPatchersRel })
                if (Rel.Under(root, area) && Rel.Norm(root).Length > area.Length) return Directory.Exists(Game.Abs(root));
            return false;
        }

        /// <summary>Keeps an archive the manager could not place, so it can be installed by hand. Returns where it is now.</summary>
        public string KeepForManual(InstallPlan plan, string name)
        {
            if (plan?.Archive == null || !File.Exists(plan.Archive)) return null;
            var dir = Path.Combine(Game.ManagerDir, "manual");
            Directory.CreateDirectory(dir);
            var ext = Path.GetExtension(plan.Archive);
            var baseName = Installer.SafeFolder(name ?? Path.GetFileNameWithoutExtension(plan.Archive));
            var dest = Path.Combine(dir, baseName + ext);
            for (int n = 2; File.Exists(dest); n++) dest = Path.Combine(dir, $"{baseName} ({n}){ext}");
            File.Copy(plan.Archive, dest);
            return dest;
        }

        public void Cleanup(InstallPlan plan)
        {
            try { if (plan?.TempDir != null && Directory.Exists(plan.TempDir)) Directory.Delete(plan.TempDir, true); } catch { }
            if (!Settings.KeepDownloads) try { if (Directory.Exists(DownloadDir)) Directory.Delete(DownloadDir, true); } catch { }
            try { if (Directory.Exists(TempDir) && !Directory.EnumerateFileSystemEntries(TempDir).Any()) Directory.Delete(TempDir); } catch { }
        }

        // ---------- uninstall / switch off / on ----------

        /// <summary>The files an entry consists of (managed: its list; otherwise everything under its folders).</summary>
        private List<string> FilesOf(InstalledEntry e)
            => e.Managed ? e.Record.Files.ToList() : Scanner.FilesUnder(Game, e.Roots);

        private ManagedMod Adopt(InstalledEntry e)
        {
            if (e.Managed) return e.Record;
            bool off = e.DisabledRoots.Count > 0;
            var rec = new ManagedMod
            {
                Key = "local:" + string.Join("+", e.Roots), Name = e.Name, Version = e.Version ?? "?", Guid = e.Guids.FirstOrDefault(),
                ModId = e.ModId, Source = "local", Roots = e.Roots.ToList(), Enabled = !off,
                // files are always recorded at their "enabled" place
                Files = off ? Scanner.FilesUnder(Game, e.DisabledRoots).Select(EnabledPath).ToList() : Scanner.FilesUnder(Game, e.Roots)
            };
            Store.Data.Mods.Add(rec);
            return rec;
        }

        // ---------- where switched-off files live ----------
        // BepInEx/plugins/X        <-> BepInEx/plugins.disabled/X
        // BepInEx/patchers/X       <-> BepInEx/patchers.disabled/X
        // <server>/user/mods/X     <-> <server>/user/mods.disabled/X
        // <server>/user/patchers/X <-> <server>/user/patchers.disabled/X
        // anything else (e.g. files in EscapeFromTarkov_Data) -> SPTModManager/disabled/<mod>/...

        private IEnumerable<(string on, string off)> Areas() => new[]
        {
            ("BepInEx/plugins", "BepInEx/plugins.disabled"), ("BepInEx/patchers", "BepInEx/patchers.disabled"),
            (Game.ServerModsRel, Game.ServerModsRel + ".disabled"), (Game.ServerPatchersRel, Game.ServerPatchersRel + ".disabled")
        };

        public string DisabledPath(ManagedMod rec, string rel)
        {
            rel = Rel.Norm(rel);
            foreach (var (on, off) in Areas())
                if (Rel.Under(rel, on) && rel.Length > on.Length) return off + rel.Substring(on.Length);
            return Rel.Combine(DisabledDir, StoreKey(rec), rel);
        }

        public string EnabledPath(string disabledRel)
        {
            disabledRel = Rel.Norm(disabledRel);
            foreach (var (on, off) in Areas())
                if (Rel.Under(disabledRel, off) && disabledRel.Length > off.Length) return on + disabledRel.Substring(off.Length);
            return disabledRel;
        }

        public string FindDisabledPublic(ManagedMod rec, string rel) => FindDisabled(rec, rel);

        /// <summary>Where a switched-off file is now (new place, or the old SPTModManager/disabled store of version 2.0.0).</summary>
        private string FindDisabled(ManagedMod rec, string rel)
        {
            var p = DisabledPath(rec, rel);
            if (File.Exists(Game.Abs(p))) return p;
            var legacy = Rel.Combine(DisabledDir, StoreKey(rec), rel);
            return File.Exists(Game.Abs(legacy)) ? legacy : p;
        }

        public void Uninstall(InstalledEntry e)
        {
            if (e.Core) throw new InvalidOperationException("This is part of SPT and will not be removed.");
            using var tx = new Transaction(Game, Store, "Removed: " + e.Name);
            var rec = e.Record;
            if (rec != null && !rec.Enabled)
            {
                foreach (var f in rec.Files) tx.Delete(FindDisabled(rec, f));
            }
            else if (rec == null && e.DisabledRoots.Count > 0)
            {
                foreach (var f in Scanner.FilesUnder(Game, e.DisabledRoots)) tx.Delete(f);
            }
            else
            {
                if (rec != null) CollectOwnFiles(rec);   // also what it wrote itself, or the folder stays without DLL
                foreach (var f in FilesOf(e)) tx.Delete(f);
            }
            if (rec != null && !rec.Enabled)          // left-overs in the enabled folders of a disabled mod
                foreach (var root in rec.Roots.Where(r => Directory.Exists(Game.Abs(r)) && Areas().Any(a => Rel.Under(r, a.on) && Rel.Norm(r).Length > a.on.Length) && OwnsRoot(rec, r)))
                    foreach (var f in Scanner.FilesUnder(Game, new[] { root })) if (Store.Owner(f) == null || Store.Owner(f) == rec) tx.Delete(f);
            if (rec != null) Store.Data.Mods.Remove(rec);
            Store.Save();
            tx.Commit();
            Log($"Removed: {e.Name} ({tx.Info.Summary})");
            Transaction.Prune(Game, Settings.KeepBackups);
        }

        /// <summary>Removes one extra copy of a mod (a duplicate folder), into the backup so it can be undone.</summary>
        public void RemoveCopy(InstalledEntry e, string root)
        {
            if (e.Core) throw new InvalidOperationException("This is part of SPT.");
            if (!e.DuplicateRoots.Contains(root, Rel.Cmp)) throw new InvalidOperationException("That folder is not a known duplicate.");
            if (e.Record != null && e.Record.Roots.Contains(root, Rel.Cmp)) throw new InvalidOperationException("That copy is the one the manager installed.");
            using var tx = new Transaction(Game, Store, "Removed duplicate: " + e.Name);
            foreach (var f in Scanner.FilesUnder(Game, new List<string> { root })) tx.Delete(f);
            tx.Commit();
            Log($"Removed duplicate copy of {e.Name}: {root}");
        }

        /// <summary>Removes a server mod folder that has no DLL (SPT 4 can't load it), into the backup.</summary>
        public void RemoveFolder(InstalledEntry e, string root)
        {
            if (e.Core) throw new InvalidOperationException("This is part of SPT.");
            if (!Rel.Under(root, Game.ServerModsRel) || !e.Roots.Contains(root, Rel.Cmp)) throw new InvalidOperationException("Not a server mod folder of this mod.");
            var files = Scanner.FilesUnder(Game, new List<string> { root });
            if (files.Any(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("That folder has a DLL – not removed.");
            using var tx = new Transaction(Game, Store, $"Removed folder: {Path.GetFileName(root)}");
            foreach (var f in files) tx.Delete(f);
            foreach (var m in Store.Data.Mods) { m.Files.RemoveAll(f => Rel.Under(f, root)); m.Roots.RemoveAll(r => Rel.Cmp.Equals(r, root)); }
            Store.Save();
            tx.Commit();
            try { if (Directory.Exists(Game.Abs(root)) && !Directory.EnumerateFileSystemEntries(Game.Abs(root), "*", SearchOption.AllDirectories).Any(p => File.Exists(p))) Directory.Delete(Game.Abs(root), true); } catch { }
            Log($"Removed folder without DLL: {root}");
        }

        /// <summary>Folder-safe key for the switched-off store.</summary>
        public static string StoreKey(ManagedMod rec)
        {
            var k = rec.Key.Replace(':', '_').Replace('/', '_').Replace('+', '_');
            if (k.Length <= 80) return k;
            uint h = 2166136261;                       // FNV-1a: the same every run (string.GetHashCode is not)
            foreach (char c in rec.Key) { h ^= c; h *= 16777619; }
            return k.Substring(0, 60) + "_" + h.ToString("x8");
        }

        /// <summary>Everything in the mod's own folders belongs to it – also files it wrote itself after it was installed
        /// (settings, caches, presets). Without this they stay behind when it is disabled, and the SPT server finds a mod
        /// folder without DLL ("No Assemblies found").</summary>
        /// <summary>Is this folder the mod's own? Not when it holds DLLs that are not the mod's – e.g. an addon (preset)
        /// installed into its parent mod's folder: then the folder belongs to the parent and must not be touched.</summary>
        private bool OwnsRoot(ManagedMod rec, string root)
        {
            var mine = new HashSet<string>(rec.Files, Rel.Cmp);
            return Scanner.FilesUnder(Game, new[] { root }).Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).All(mine.Contains);
        }

        private void CollectOwnFiles(ManagedMod rec)
        {
            var known = new HashSet<string>(rec.Files, Rel.Cmp);
            foreach (var root in rec.Roots)
            {
                bool inArea = Areas().Any(a => Rel.Under(root, a.on) && Rel.Norm(root).Length > a.on.Length);
                if (!inArea || !Directory.Exists(Game.Abs(root)) || !OwnsRoot(rec, root)) continue;
                foreach (var f in Scanner.FilesUnder(Game, new[] { root }))
                {
                    if (known.Contains(f)) continue;
                    var owner = Store.Owner(f);
                    if (owner != null && owner != rec) continue;
                    if (Store.Data.Mods.Any(m => m != rec && m.Roots.Any(r => Rel.Under(f, r) && r.Length > root.Length))) continue;
                    rec.Files.Add(f); known.Add(f);
                }
            }
        }

        /// <summary>A disabled mod still has files in its enabled folder: move them over to the disabled copy.</summary>
        public void Tidy(InstalledEntry e)
        {
            var rec = e.Record ?? throw new InvalidOperationException("Not a managed mod.");
            if (rec.Enabled) return;
            using var tx = new Transaction(Game, Store, "Tidied: " + e.Name);
            var before = new HashSet<string>(rec.Files, Rel.Cmp);
            var left = rec.Roots.Where(r => Directory.Exists(Game.Abs(r)) && OwnsRoot(rec, r)).SelectMany(r => Scanner.FilesUnder(Game, new[] { r })).ToList();
            foreach (var f in left)
            {
                var dst = DisabledPath(rec, f);
                // the file left behind is the newest one (the mod wrote it while it ran): it wins, the older copy goes aside
                if (File.Exists(Game.Abs(dst))) tx.Move(dst, Rel.Combine(DisabledDir, StoreKey(rec), "older-copies", f));
                tx.Move(f, dst);
                if (!before.Contains(f)) rec.Files.Add(f);
            }
            Store.Save();
            tx.Commit();
            foreach (var r in rec.Roots) RemoveEmptyDir(r);
            Log($"Tidied {e.Name}: {left.Count} files");
        }

        /// <summary>Files left in user/mods/X (no DLL) while the mod is in mods.disabled/X: move them over.</summary>
        public void TidyFolder(string root)
        {
            root = Rel.Norm(root);
            var area = Areas().FirstOrDefault(a => Rel.Under(root, a.on) && root.Length > a.on.Length);
            if (area.on == null) throw new InvalidOperationException("Not a mod folder.");
            var files = Scanner.FilesUnder(Game, new[] { root });
            if (Directory.EnumerateFiles(Game.Abs(root), "*.dll", SearchOption.TopDirectoryOnly).Any()) throw new InvalidOperationException("That folder has a DLL – not moved.");
            using var tx = new Transaction(Game, Store, "Tidied: " + Path.GetFileName(root));
            var rec = Store.Data.Mods.FirstOrDefault(m => !m.Enabled && m.Roots.Contains(root, Rel.Cmp));
            foreach (var f in files)
            {
                var dst = area.off + f.Substring(area.on.Length);
                if (File.Exists(Game.Abs(dst))) tx.Move(dst, Rel.Combine(DisabledDir, "older-copies", dst));   // the left-over is the newest
                tx.Move(f, dst);
                if (rec != null && !rec.Files.Contains(f, Rel.Cmp)) rec.Files.Add(f);
            }
            Store.Save();
            tx.Commit();
            RemoveEmptyDir(root);
            Log($"Tidied {root}: {files.Count} files");
        }

        /// <summary>Empty folders in user/mods (no file anywhere inside) make the SPT server log "No Assemblies found":
        /// remove them. Only completely empty ones – nothing is lost.</summary>
        public int RemoveEmptyServerModFolders()
        {
            int n = 0;
            try
            {
                foreach (var dir in Directory.GetDirectories(Game.Abs(Game.ServerModsRel)))
                {
                    try
                    {
                        if (Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any()) continue;
                        Directory.Delete(dir, true); n++;
                        Log("Removed empty mod folder: " + Path.GetFileName(dir));
                    }
                    catch { }
                }
            }
            catch { }
            return n;
        }

        /// <summary>An emptied mod folder goes too – SPT would still see it as a mod without DLL.</summary>
        private void RemoveEmptyDir(string rel)
        {
            try
            {
                var abs = Game.Abs(rel);
                if (!Directory.Exists(abs) || Areas().Any(a => Rel.Cmp.Equals(Rel.Norm(rel), a.on))) return;
                if (Directory.EnumerateFiles(abs, "*", SearchOption.AllDirectories).Any()) return;
                Directory.Delete(abs, true);
            }
            catch { }
        }

        public void Disable(InstalledEntry e)
        {
            if (e.Core) throw new InvalidOperationException("This is part of SPT and will not be disabled.");
            using var tx = new Transaction(Game, Store, "Disabled: " + e.Name);
            var rec = Adopt(e);
            if (!rec.Enabled) return;
            CollectOwnFiles(rec);
            foreach (var f in rec.Files.ToList())
                tx.Move(f, DisabledPath(rec, f));
            rec.Enabled = false;
            Store.Save();
            tx.Commit();
            Log($"Disabled: {e.Name}");
        }

        public void Enable(InstalledEntry e)
        {
            if (e.Enabled || (e.Record != null && e.Record.Enabled)) return;
            using var tx = new Transaction(Game, Store, "Enabled: " + e.Name);
            var rec = e.Record ?? Adopt(e);   // also mods that were put into plugins.disabled / mods.disabled by hand
            EnableInTx(tx, rec);
            Store.Save();
            tx.Commit();
            Log($"Enabled: {e.Name}");
        }

        /// <summary>Switches many mods on / off as ONE change (one entry in History, all or nothing).</summary>
        public int SetEnabledMany(IEnumerable<(InstalledEntry e, bool on)> changes, string title)
        {
            var list = changes.Where(c => !c.e.Core && c.e.Enabled != c.on).ToList();
            if (list.Count == 0) return 0;
            using var tx = new Transaction(Game, Store, title);
            foreach (var (e, on) in list)
            {
                if (on)
                {
                    var rec = e.Record ?? Adopt(e);
                    if (!rec.Enabled) EnableInTx(tx, rec);
                }
                else
                {
                    var rec = Adopt(e);
                    if (!rec.Enabled) continue;
                    CollectOwnFiles(rec);
                    foreach (var f in rec.Files.ToList()) tx.Move(f, DisabledPath(rec, f));
                    rec.Enabled = false;
                }
            }
            Store.Save();
            tx.Commit();
            Log($"{title}: {list.Count(c => c.on)} on, {list.Count(c => !c.on)} off");
            return list.Count;
        }

        private void EnableInTx(Transaction tx, ManagedMod rec)
        {
            foreach (var f in rec.Files)
                tx.Move(FindDisabled(rec, f), f);
            rec.Enabled = true;
        }

        // ---------- undo ----------

        /// <summary>Undo this change and every newer one (newest first), so nothing gets mixed up.</summary>
        public List<string> UndoUntil(TxInfo target)
        {
            var blocked = Transaction.History(Game).Where(t => t.Done && !t.Undone && t.Time >= target.Time && !t.Undoable).ToList();
            if (blocked.Count > 0)
                throw new InvalidOperationException($"\"{blocked.Last().Title}\" was made with backups switched off – it (and anything before it) can't be undone.");
            var problems = new List<string>();
            foreach (var tx in Transaction.History(Game).Where(t => t.Done && !t.Undone && t.Time >= target.Time).OrderByDescending(t => t.Time))
            {
                Log("Undoing: " + tx.Title);
                problems.AddRange(Transaction.Rollback(Game, Store, tx));
                Transaction.MarkUndone(tx);
            }
            Store.Load();
            return problems;
        }

        // ---------- update check ----------

        /// <summary>Asks sp-mod.com about every GUID found; fills Update / Incompatible / ModId on the entries.</summary>
        public async Task CheckUpdates(List<InstalledEntry> entries, CancellationToken ct)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries.Where(e => !e.Core))
                foreach (var kv in e.GuidVersions.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)))
                    map[kv.Key] = CleanVersion(kv.Value);
            if (map.Count == 0 || string.IsNullOrEmpty(Game.SptVersion)) return;

            var (updates, ok, bad, blocked) = await Api.Updates(map, Game.SptVersion, ct);
            var byGuid = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries) foreach (var g in e.Guids) byGuid.TryAdd(g, e);

            foreach (var u in updates.Concat(blocked))
                if (u.Guid != null && byGuid.TryGetValue(u.Guid, out var e)) {
                    // the DLL can say an older version than the release (author didn't bump it): the version installed
                    // from sp-mod.com counts, otherwise an update stays listed after updating
                    if (!(VersionUtil.Compare(u.NewVersion, e.Version) <= 0 && e.Version != null && e.Version != "?")) e.Update ??= u; if (e.ModId == 0) e.ModId = u.ModId; e.SpModName ??= u.Name; }
            foreach (var u in ok)
                if (u.Guid != null && byGuid.TryGetValue(u.Guid, out var e)) { if (e.ModId == 0) e.ModId = u.ModId; e.SpModName ??= u.Name; }
            foreach (var u in bad)
                if (u.Guid != null && byGuid.TryGetValue(u.Guid, out var e)) { e.Incompatible = true; if (e.ModId == 0) e.ModId = u.ModId; e.SpModName ??= u.Name; }

            // GUIDs sp-mod.com didn't match by version (e.g. "1.2.0.0"): look the mods up and compare locally
            var unknown = entries.Where(e => e.ModId == 0 && !e.Core && e.Guids.Count > 0).ToList();
            if (unknown.Count > 0)
            {
                var found = await Api.ModsByGuid(unknown.SelectMany(e => e.Guids), ct);
                foreach (var m in found)
                {
                    var e = unknown.FirstOrDefault(x => x.Guids.Contains(m.Guid, StringComparer.OrdinalIgnoreCase));
                    if (e == null) continue;
                    e.ModId = m.Id; e.SpModName = m.Name;
                    var vs = await Api.Versions(m.Id, Game.SptVersion, ct);
                    var best = vs.FirstOrDefault();
                    if (best != null && VersionUtil.Compare(best.Version, e.Version) > 0)
                        e.Update = new ApiUpdate { Guid = m.Guid, Name = m.Name, ModId = m.Id, CurrentVersion = e.Version, NewVersion = best.Version, Link = best.Link, Size = best.ContentLength, Reason = "newer_version_available" };
                }
            }
        }

        private static string CleanVersion(string v)
        {
            v = (v ?? "").Trim();
            var parts = v.Split('.');
            if (parts.Length == 4 && parts[3] == "0") v = string.Join(".", parts.Take(3)); // 1.2.3.0 -> 1.2.3
            return v;
        }
    }

    public static class VersionUtil
    {
        /// <summary>Loose comparison ("1.10.0" > "1.9.2", "2.0.0-beta" &lt; "2.0.0").</summary>
        public static int Compare(string a, string b)
        {
            if (a == b) return 0;
            if (string.IsNullOrEmpty(a)) return -1;
            if (string.IsNullOrEmpty(b)) return 1;
            string[] Split(string v) => v.TrimStart('v', 'V').Split(new[] { '.', '-', '+' }, StringSplitOptions.RemoveEmptyEntries);
            var x = Split(a); var y = Split(b);
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                string p = i < x.Length ? x[i] : null, q = i < y.Length ? y[i] : null;
                if (p == null) return q != null && !int.TryParse(q, out _) ? 1 : (q == "0" ? 0 : -1);   // 2.0.0 > 2.0.0-beta
                if (q == null) return p != null && !int.TryParse(p, out _) ? -1 : (p == "0" ? 0 : 1);
                bool pn = int.TryParse(p, out int pi), qn = int.TryParse(q, out int qi);
                int c = pn && qn ? pi.CompareTo(qi) : string.Compare(p, q, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
            }
            return 0;
        }
    }
}
