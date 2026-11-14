using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SptModManager.Core
{
    public enum StepKind { Created, Replaced, Removed, Moved }

    public class Step
    {
        public StepKind Kind { get; set; }
        public string Path { get; set; }     // relative to the game folder
        public string Backup { get; set; }   // relative to the transaction folder (Replaced / Removed)
        public string From { get; set; }     // Moved: original place
    }

    public class TxInfo
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public DateTime Time { get; set; }
        public bool Done { get; set; }
        public bool Undone { get; set; }
        public List<Step> Steps { get; set; } = new List<Step>();
        public string StateBefore { get; set; }
        public long BackupBytes { get; set; }
        public bool NoBackup { get; set; }
        public bool Undoable => !NoBackup || !Steps.Any(s => s.Kind == StepKind.Removed || s.Kind == StepKind.Replaced);
        public string Folder;                // not saved
        public string Summary => $"{Steps.Count(s => s.Kind == StepKind.Created)} new, {Steps.Count(s => s.Kind == StepKind.Replaced)} replaced, {Steps.Count(s => s.Kind == StepKind.Removed)} removed, {Steps.Count(s => s.Kind == StepKind.Moved)} moved";
    }

    /// <summary>
    /// Every change to the game folder goes through a transaction: files that get replaced or deleted are MOVED into the
    /// transaction's backup folder (no copying, so it's fast even for big mods), created files are recorded. Undo puts
    /// everything back. If something fails halfway, the transaction rolls itself back.
    /// </summary>
    public class Transaction : IDisposable
    {
        private readonly GameInfo _game;
        private readonly Store _store;
        public readonly TxInfo Info;
        private readonly HashSet<string> _touched = new HashSet<string>(Rel.Cmp);
        private bool _committed;

        public static string BackupsDir(GameInfo g) => Path.Combine(g.ManagerDir, "backups");

        public Transaction(GameInfo game, Store store, string title)
        {
            _game = game; _store = store;
            var id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            Info = new TxInfo { Id = id, Title = title, Time = DateTime.Now, StateBefore = store.Snapshot() };
            Info.Folder = Path.Combine(BackupsDir(game), id);
            Directory.CreateDirectory(Path.Combine(Info.Folder, "files"));
            Save();
        }

        private string BackupPath(string rel) => Path.Combine(Info.Folder, "files", rel.Replace('/', Path.DirectorySeparatorChar));

        /// <summary>Put a file at rel (copy from source). An existing file is moved into the backup first.</summary>
        public void Write(string rel, string sourceFile)
        {
            rel = Rel.Norm(rel);
            string dst = _game.Abs(rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            if (File.Exists(dst))
            {
                if (_touched.Add(rel))
                {
                    MoveIntoBackup(rel, dst);
                    Info.Steps.Add(new Step { Kind = StepKind.Replaced, Path = rel, Backup = rel });
                }
                else File.Delete(dst); // written twice in this transaction: the first version is ours
            }
            else if (_touched.Add(rel)) Info.Steps.Add(new Step { Kind = StepKind.Created, Path = rel });
            File.Copy(sourceFile, dst, true);
            MaybeSave();
        }

        /// <summary>Remove a file (moved into the backup).</summary>
        public void Delete(string rel)
        {
            rel = Rel.Norm(rel);
            string p = _game.Abs(rel);
            if (!File.Exists(p)) return;
            if (_touched.Add(rel))
            {
                MoveIntoBackup(rel, p);
                Info.Steps.Add(new Step { Kind = StepKind.Removed, Path = rel, Backup = rel });
            }
            else File.Delete(p);
            CleanDirs(Path.GetDirectoryName(p));
            MaybeSave();
        }

        /// <summary>Move a file inside the game folder (used to switch mods off / on).</summary>
        public void Move(string fromRel, string toRel)
        {
            fromRel = Rel.Norm(fromRel); toRel = Rel.Norm(toRel);
            string a = _game.Abs(fromRel), b = _game.Abs(toRel);
            if (!File.Exists(a)) return;
            if (File.Exists(b)) Delete(toRel);
            Directory.CreateDirectory(Path.GetDirectoryName(b));
            File.Move(a, b);
            Info.Steps.Add(new Step { Kind = StepKind.Moved, From = fromRel, Path = toRel });
            CleanDirs(Path.GetDirectoryName(a));
            MaybeSave();
        }

        private void MoveIntoBackup(string rel, string abs)
        {
            var bp = BackupPath(rel);
            Directory.CreateDirectory(Path.GetDirectoryName(bp));
            if (File.Exists(bp)) File.Delete(bp);
            try { Info.BackupBytes += new FileInfo(abs).Length; } catch { }
            File.Move(abs, bp);
        }

        /// <summary>Delete empty folders upwards, but never the game's own top folders.</summary>
        public void CleanDirs(string dir)
        {
            var stop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                _game.Root, Path.Combine(_game.Root, "BepInEx"), Path.Combine(_game.Root, "BepInEx", "plugins"), Path.Combine(_game.Root, "BepInEx", "patchers"),
                Path.Combine(_game.Root, "BepInEx", "config"), _game.ServerRoot, Path.Combine(_game.ServerRoot, "user"), Path.Combine(_game.ServerRoot, "user", "mods"),
                Path.Combine(_game.ServerRoot, "user", "patchers"), _game.ManagerDir, Path.Combine(_game.ManagerDir, "disabled"),
                Path.Combine(_game.Root, "BepInEx", "plugins.disabled"), Path.Combine(_game.Root, "BepInEx", "patchers.disabled"),
                Path.Combine(_game.ServerRoot, "user", "mods.disabled"), Path.Combine(_game.ServerRoot, "user", "patchers.disabled")
            };
            try
            {
                while (!string.IsNullOrEmpty(dir) && dir.StartsWith(_game.Root, StringComparison.OrdinalIgnoreCase) && !stop.Contains(dir.TrimEnd(Path.DirectorySeparatorChar)))
                {
                    if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) break;
                    Directory.Delete(dir);
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { }
        }

        private int _sinceSave;
        private void MaybeSave() { if (++_sinceSave >= 200) { _sinceSave = 0; Save(); } }

        private void Save()
        {
            try { File.WriteAllText(Path.Combine(Info.Folder, "journal.json"), JsonSerializer.Serialize(Info, Store.Json)); } catch { }
        }

        /// <summary>Settings switch: keep copies of replaced / removed files (needed for Undo).</summary>
        public static Func<bool> BackupsOn = () => true;

        public void Commit()
        {
            Info.Done = true;
            _committed = true;
            // the copies were needed to put things back if something failed halfway – after success they can go
            if (!BackupsOn())
            {
                try { var files = Path.Combine(Info.Folder, "files"); if (Directory.Exists(files)) Directory.Delete(files, true); } catch { }
                Info.NoBackup = true; Info.BackupBytes = 0;
            }
            Save();
            if (!Info.Steps.Any() && Info.BackupBytes == 0) { /* keep: shows in history that nothing changed */ }
        }

        public void Dispose()
        {
            if (_committed) return;
            // failed halfway: put everything back
            try { Rollback(_game, _store, Info); } catch { }
            try { Directory.Delete(Info.Folder, true); } catch { }
        }

        /// <summary>Undo a transaction: newest step first.</summary>
        public static List<string> Rollback(GameInfo game, Store store, TxInfo tx)
        {
            var problems = new List<string>();
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = tx.Steps.Count - 1; i >= 0; i--)
            {
                var s = tx.Steps[i];
                string p = game.Abs(s.Path);
                try
                {
                    switch (s.Kind)
                    {
                        case StepKind.Created:
                            if (File.Exists(p)) File.Delete(p);
                            dirs.Add(Path.GetDirectoryName(p));
                            break;
                        case StepKind.Replaced:
                        case StepKind.Removed:
                            var bp = Path.Combine(tx.Folder, "files", s.Backup.Replace('/', Path.DirectorySeparatorChar));
                            if (!File.Exists(bp)) { problems.Add("Backup missing: " + s.Path); break; }
                            Directory.CreateDirectory(Path.GetDirectoryName(p));
                            if (File.Exists(p)) File.Delete(p);
                            File.Move(bp, p);
                            break;
                        case StepKind.Moved:
                            string from = game.Abs(s.From);
                            if (!File.Exists(p)) { problems.Add("Missing: " + s.Path); break; }
                            Directory.CreateDirectory(Path.GetDirectoryName(from));
                            if (File.Exists(from)) File.Delete(from);
                            File.Move(p, from);
                            dirs.Add(Path.GetDirectoryName(p));
                            break;
                    }
                }
                catch (Exception e) { problems.Add(s.Path + ": " + e.Message); }
            }
            if (tx.StateBefore != null) store.Restore(tx.StateBefore);
            var cleaner = new DirCleaner(game);
            foreach (var d in dirs.OrderByDescending(x => x.Length)) cleaner.Clean(d);
            return problems;
        }

        public static List<TxInfo> History(GameInfo game)
        {
            var list = new List<TxInfo>();
            var dir = BackupsDir(game);
            if (!Directory.Exists(dir)) return list;
            foreach (var d in Directory.GetDirectories(dir))
            {
                try
                {
                    var f = Path.Combine(d, "journal.json");
                    if (!File.Exists(f)) continue;
                    var tx = JsonSerializer.Deserialize<TxInfo>(File.ReadAllText(f), Store.Json);
                    tx.Folder = d;
                    list.Add(tx);
                }
                catch { }
            }
            return list.OrderByDescending(t => t.Time).ToList();
        }

        public static void MarkUndone(TxInfo tx)
        {
            tx.Undone = true;
            try { File.WriteAllText(Path.Combine(tx.Folder, "journal.json"), JsonSerializer.Serialize(tx, Store.Json)); } catch { }
        }

        public static (int count, long bytes) BackupSize(GameInfo game)
        {
            var dir = BackupsDir(game);
            if (!Directory.Exists(dir)) return (0, 0);
            long bytes = 0;
            try { bytes = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); } catch { }
            return (History(game).Count, bytes);
        }

        /// <summary>Delete every backup (and with it the history – nothing can be undone afterwards).</summary>
        public static int DeleteAll(GameInfo game)
        {
            int n = 0;
            foreach (var tx in History(game))
                try { Directory.Delete(tx.Folder, true); n++; } catch { }
            return n;
        }

        /// <summary>Keep the newest `keep` transactions, delete older backups.</summary>
        public static void Prune(GameInfo game, int keep)
        {
            foreach (var tx in History(game).Skip(Math.Max(1, keep)))
                try { Directory.Delete(tx.Folder, true); } catch { }
        }
    }

    internal class DirCleaner
    {
        private readonly GameInfo _g;
        public DirCleaner(GameInfo g) { _g = g; }
        public void Clean(string dir)
        {
            var stop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                _g.Root, Path.Combine(_g.Root, "BepInEx"), Path.Combine(_g.Root, "BepInEx", "plugins"), Path.Combine(_g.Root, "BepInEx", "patchers"),
                Path.Combine(_g.Root, "BepInEx", "config"), _g.ServerRoot, Path.Combine(_g.ServerRoot, "user"), Path.Combine(_g.ServerRoot, "user", "mods"),
                Path.Combine(_g.ServerRoot, "user", "patchers"), _g.ManagerDir, Path.Combine(_g.ManagerDir, "disabled"),
                Path.Combine(_g.Root, "BepInEx", "plugins.disabled"), Path.Combine(_g.Root, "BepInEx", "patchers.disabled"),
                Path.Combine(_g.ServerRoot, "user", "mods.disabled"), Path.Combine(_g.ServerRoot, "user", "patchers.disabled")
            };
            try
            {
                while (!string.IsNullOrEmpty(dir) && dir.StartsWith(_g.Root, StringComparison.OrdinalIgnoreCase) && !stop.Contains(dir.TrimEnd(Path.DirectorySeparatorChar)))
                {
                    if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) break;
                    Directory.Delete(dir);
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { }
        }
    }
}
