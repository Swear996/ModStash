// ModStash 3.8.11
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace SptModManager.Core;

public class Manager
{
	public readonly GameInfo Game;

	public readonly Store Store;

	public readonly SpModApi Api;

	public readonly Scanner Scanner;

	public readonly Settings Settings;

	public Action<string> Log = (string _) =>
	{
	};

	public string TempDir => Path.Combine(Game.ManagerDir, "temp");

	public string DownloadDir => Path.Combine(Game.ManagerDir, "downloads");

	public string DisabledDir => "SPTModManager/disabled";

	public Manager(GameInfo game, SpModApi api, Settings settings)
	{
		Game = game;
		Api = api;
		Settings = settings;
		Store = new Store(game);
		Scanner = new Scanner(game, Store);
		Scanner.DisabledLocation = (ManagedMod rec, string f) => FindDisabledPublic(rec, f);
		Transaction.BackupsOn = () => Settings.MakeBackups;
		RepairAddons();
	}

	private void RepairAddons()
	{
		bool flag = false;
		List<ManagedMod> others = Store.Data.Mods.Where((ManagedMod m) =>
		{
			string source = m.Source;
			return source == null || !source.Contains("addon", StringComparison.OrdinalIgnoreCase);
		}).ToList();
		foreach (ManagedMod rec in Store.Data.Mods.Where((ManagedMod m) => m.Source?.Contains("addon", StringComparison.OrdinalIgnoreCase) ?? false))
		{
			flag |= rec.Files.RemoveAll((string f) => (Installer.IsConfig(f) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) && InParent(rec, f)) > 0;
		}
		foreach (ManagedMod item in Store.Data.Mods.Where((ManagedMod m) =>
		{
			string source = m.Source;
			return source != null && source.Contains("addon", StringComparison.OrdinalIgnoreCase) && m.Enabled;
		}))
		{
			foreach (string item2 in item.Roots.Where((string r) => !others.Any((ManagedMod o) => o.Roots.Any((string or) => Rel.Under(r, or) || Rel.Under(or, r)))))
			{
				try
				{
					foreach (string item3 in Scanner.FilesUnder(Game, new string[1] { item2 }))
					{
						if (Store.Owner(item3) == null && !item.Files.Contains(item3, Rel.Cmp))
						{
							item.Files.Add(item3);
							flag = true;
						}
					}
				}
				catch
				{
				}
			}
		}
		if (flag)
		{
			Store.Save();
		}
		bool InParent(ManagedMod addon, string f)
		{
			return others.Any((ManagedMod o) => o != addon && o.Roots.Any((string r) => Rel.Under(f, r)));
		}
	}

	public async Task<InstallPlan> Prepare(string fileOrNull, ApiVersion version, string modName, ManagedMod existing, IProgress<(long, long?)> progress, CancellationToken ct)
	{
		if (fileOrNull == null)
		{
			Log($"Downloading {modName} {version.Version} …");
			fileOrNull = await Api.Download(version.BuildFor(Game.SptVersion)?.Link ?? version.Link, Path.Combine(DownloadDir, Guid.NewGuid().ToString("N").Substring(0, 8)), progress, ct);
		}
		Log("Unpacking " + Path.GetFileName(fileOrNull) + " …");
		Directory.CreateDirectory(TempDir);
		string dir = await Task.Run(() => Installer.Extract(fileOrNull, TempDir), ct);
		IEnumerable<string> enumerable = ((existing != null) ? existing.Files : Enumerable.Empty<string>());
		IEnumerable<string> own = enumerable;
		InstallPlan installPlan = await Task.Run(() => Installer.Plan(dir, Game, Store, modName, Settings.KeepConfigs, own), ct);
		installPlan.Archive = fileOrNull;
		return installPlan;
	}

	public ManagedMod Apply(InstallPlan plan, ApiMod mod, ApiVersion version, string source, InstalledEntry replace = null, string key = null)
	{
		string text = ((replace != null) ? "Updated: " : "Installed: ") + (mod?.Name ?? plan.ModName) + ((version != null) ? (" " + version.Version) : "");
		using Transaction transaction = new Transaction(Game, Store, text);
		ManagedMod rec = replace?.Record ?? ((key != null) ? Store.Find(key) : null) ?? ((mod != null) ? Store.ByModId(mod.Id) : null) ?? ((plan.MainGuid != null) ? Store.ByGuid(plan.MainGuid) : null);
		bool flag = ((replace != null) ? (!replace.Enabled) : (rec != null && !rec.Enabled));
		if (rec != null && !rec.Enabled)
		{
			EnableInTx(transaction, rec);
		}
		HashSet<string> keepRel = new HashSet<string>(plan.Files.Select((PlannedFile plannedFile) => plannedFile.Target), Rel.Cmp);
		HashSet<string> hashSet = new HashSet<string>(rec?.Files ?? new List<string>(), Rel.Cmp);
		HashSet<string> hashSet2 = new HashSet<string>(Rel.Cmp);
		if (replace != null && !replace.Managed)
		{
			foreach (string item in Scanner.FilesUnder(Game, replace.Roots))
			{
				hashSet2.Add(item);
			}
		}
		bool flag2 = source?.Contains("addon", StringComparison.OrdinalIgnoreCase) ?? false;
		foreach (string root in plan.Roots.Where((string r) => Directory.Exists(Game.Abs(r)) && IsModFolder(r)))
		{
			if (flag2 || !plan.Files.Any((PlannedFile pf) => Rel.Under(pf.Target, root) && pf.Target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) || Store.Data.Mods.FirstOrDefault((ManagedMod m) => m != rec && m.Roots.Contains(root, Rel.Cmp)) != null)
			{
				continue;
			}
			foreach (string item2 in Scanner.FilesUnder(Game, new string[1] { root }))
			{
				if (!hashSet.Contains(item2))
				{
					hashSet2.Add(item2);
				}
			}
		}
		HashSet<string> hashSet3 = new HashSet<string>(Rel.Cmp);
		if (replace != null && replace.Record == null && replace.DisabledRoots.Count > 0)
		{
			foreach (string item3 in Scanner.FilesUnder(Game, replace.DisabledRoots))
			{
				if (hashSet3.Add(item3))
				{
					transaction.Delete(item3);
				}
			}
		}
		foreach (string item4 in plan.Roots.Concat(replace?.Roots ?? new List<string>()).Distinct(Rel.Cmp))
		{
			foreach (var (text2, text3) in Areas())
			{
				if (!Rel.Under(item4, text2) || item4.Length <= text2.Length)
				{
					continue;
				}
				string text4 = text3 + Rel.Norm(item4).Substring(text2.Length);
				if (!Directory.Exists(Game.Abs(text4)) && !File.Exists(Game.Abs(text4)))
				{
					continue;
				}
				foreach (string f in Scanner.FilesUnder(Game, new string[1] { text4 }))
				{
					ManagedMod managedMod = Store.Owner(f);
					if ((managedMod == null || (rec != null && !(managedMod.Key != rec.Key))) && !Store.Data.Mods.Any((ManagedMod m) => m != rec && !m.Enabled && m.Files.Any((string x) => Rel.Cmp.Equals(DisabledPath(m, x), f))) && hashSet3.Add(f))
					{
						transaction.Delete(f);
					}
				}
			}
		}
		HashSet<string> source2 = new HashSet<string>(hashSet.Concat(hashSet2), Rel.Cmp);
		foreach (string f2 in hashSet.Concat(hashSet2))
		{
			if (!keepRel.Contains(f2) && (!Settings.KeepConfigs || !Installer.IsConfig(f2) || !plan.Roots.Any((string r) => Rel.Under(f2, r))) && (hashSet.Contains(f2) || f2.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
			{
				ManagedMod managedMod2 = Store.Owner(f2);
				if (managedMod2 == null || (rec != null && !(managedMod2.Key != rec.Key)))
				{
					transaction.Delete(f2);
				}
			}
		}
		if (flag && rec != null && Settings.KeepConfigs)
		{
			foreach (PlannedFile file2 in plan.Files.Where((PlannedFile x) => !x.KeepExisting && hashSet.Contains(x.Target) && File.Exists(Game.Abs(x.Target))))
			{
				file2.KeepExisting = Installer.IsConfig(file2.Target) || (Installer.IsSettingsLike(file2.Target) && Installer.ChangedSinceInstall(rec, file2.Target, Game.Abs(file2.Target)));
			}
		}
		int num = 0;
		foreach (PlannedFile file in plan.Files)
		{
			if (file.KeepExisting && File.Exists(Game.Abs(file.Target)))
			{
				num++;
			}
			else
			{
				transaction.Write(file.Target, file.Source);
			}
		}
		if (rec == null)
		{
			rec = new ManagedMod();
			Store.Data.Mods.Add(rec);
		}
		foreach (ManagedMod item5 in Store.Data.Mods.Where((ManagedMod m) => m != rec))
		{
			item5.Files.RemoveAll((string item) => keepRel.Contains(item));
		}
		rec.ModId = mod?.Id ?? rec.ModId;
		rec.Key = key ?? ((rec.ModId > 0) ? ("spmod:" + rec.ModId) : (rec.Key ?? ("file:" + Guid.NewGuid().ToString("N").Substring(0, 8))));
		rec.Guid = mod?.Guid ?? plan.MainGuid ?? rec.Guid;
		rec.Name = mod?.Name ?? plan.Plugins.FirstOrDefault()?.Name ?? plan.ServerMods.FirstOrDefault()?.Name ?? plan.ModName;
		rec.Version = version?.Version ?? plan.MainVersion ?? rec.Version ?? "?";
		rec.Source = source;
		rec.Enabled = true;
		rec.InstalledAt = DateTime.Now;
		rec.Shipped = Installer.ShippedHashes(plan);
		HashSet<string> hashSet4 = new HashSet<string>(keepRel, Rel.Cmp);
		if (Settings.KeepConfigs)
		{
			foreach (string item6 in source2.Where((string text5) => Installer.IsConfig(text5) && plan.Roots.Any((string r) => Rel.Under(text5, r)) && File.Exists(Game.Abs(text5))))
			{
				hashSet4.Add(item6);
			}
		}
		rec.Files = hashSet4.OrderBy((string x) => x).ToList();
		rec.Roots = (from r in plan.Roots.Concat(replace?.Roots ?? new List<string>()).Distinct(Rel.Cmp)
			where File.Exists(Game.Abs(r)) || Directory.Exists(Game.Abs(r))
			select r).ToList();
		if (flag)
		{
			foreach (string item7 in rec.Files.ToList())
			{
				if (File.Exists(Game.Abs(item7)))
				{
					transaction.Move(item7, DisabledPath(rec, item7));
				}
			}
			rec.Enabled = false;
		}
		Store.Save();
		transaction.Commit();
		Log(text + ": " + transaction.Info.Summary + ((num > 0) ? $", kept {num} settings file(s)" : "") + ((plan.Skipped.Count > 0) ? (", not copied: " + string.Join(", ", plan.Skipped)) : ""));
		Cleanup(plan);
		Transaction.Prune(Game, Settings.KeepBackups);
		return rec;
	}

	private bool IsModFolder(string root)
	{
		string[] array = new string[4] { "BepInEx/plugins", "BepInEx/patchers", Game.ServerModsRel, Game.ServerPatchersRel };
		foreach (string text in array)
		{
			if (Rel.Under(root, text) && Rel.Norm(root).Length > text.Length)
			{
				return Directory.Exists(Game.Abs(root));
			}
		}
		return false;
	}

	public string KeepForManual(InstallPlan plan, string name)
	{
		if (plan == null || plan.Archive == null || !File.Exists(plan.Archive))
		{
			return null;
		}
		string text = Path.Combine(Game.ManagerDir, "manual");
		Directory.CreateDirectory(text);
		string extension = Path.GetExtension(plan.Archive);
		string text2 = Installer.SafeFolder(name ?? Path.GetFileNameWithoutExtension(plan.Archive));
		string text3 = Path.Combine(text, text2 + extension);
		int num = 2;
		while (File.Exists(text3))
		{
			text3 = Path.Combine(text, $"{text2} ({num}){extension}");
			num++;
		}
		File.Copy(plan.Archive, text3);
		return text3;
	}

	public void Cleanup(InstallPlan plan)
	{
		try
		{
			if (plan != null && plan.TempDir != null && Directory.Exists(plan.TempDir))
			{
				Directory.Delete(plan.TempDir, recursive: true);
			}
		}
		catch
		{
		}
		if (!Settings.KeepDownloads)
		{
			try
			{
				if (Directory.Exists(DownloadDir))
				{
					Directory.Delete(DownloadDir, recursive: true);
				}
			}
			catch
			{
			}
		}
		try
		{
			if (Directory.Exists(TempDir) && !Directory.EnumerateFileSystemEntries(TempDir).Any())
			{
				Directory.Delete(TempDir);
			}
		}
		catch
		{
		}
	}

	private List<string> FilesOf(InstalledEntry e)
	{
		if (!e.Managed)
		{
			return Scanner.FilesUnder(Game, e.Roots);
		}
		return e.Record.Files.ToList();
	}

	private ManagedMod Adopt(InstalledEntry e)
	{
		if (e.Managed)
		{
			return e.Record;
		}
		bool flag = e.DisabledRoots.Count > 0;
		ManagedMod managedMod = new ManagedMod
		{
			Key = "local:" + string.Join("+", e.Roots),
			Name = e.Name,
			Version = (e.Version ?? "?"),
			Guid = e.Guids.FirstOrDefault(),
			ModId = e.ModId,
			Source = "local",
			Roots = e.Roots.ToList(),
			Enabled = !flag,
			Files = (flag ? Scanner.FilesUnder(Game, e.DisabledRoots).Select(EnabledPath).ToList() : Scanner.FilesUnder(Game, e.Roots))
		};
		Store.Data.Mods.Add(managedMod);
		return managedMod;
	}

	private IEnumerable<(string on, string off)> Areas()
	{
		return new (string, string)[4]
		{
			("BepInEx/plugins", "BepInEx/plugins.disabled"),
			("BepInEx/patchers", "BepInEx/patchers.disabled"),
			(Game.ServerModsRel, Game.ServerModsRel + ".disabled"),
			(Game.ServerPatchersRel, Game.ServerPatchersRel + ".disabled")
		};
	}

	public string DisabledPath(ManagedMod rec, string rel)
	{
		rel = Rel.Norm(rel);
		foreach (var (text, text2) in Areas())
		{
			if (Rel.Under(rel, text) && rel.Length > text.Length)
			{
				return text2 + rel.Substring(text.Length);
			}
		}
		return Rel.Combine(DisabledDir, StoreKey(rec), rel);
	}

	public string EnabledPath(string disabledRel)
	{
		disabledRel = Rel.Norm(disabledRel);
		foreach (var (text, text2) in Areas())
		{
			if (Rel.Under(disabledRel, text2) && disabledRel.Length > text2.Length)
			{
				return text + disabledRel.Substring(text2.Length);
			}
		}
		return disabledRel;
	}

	public string FindDisabledPublic(ManagedMod rec, string rel)
	{
		return FindDisabled(rec, rel);
	}

	private string FindDisabled(ManagedMod rec, string rel)
	{
		string text = DisabledPath(rec, rel);
		if (File.Exists(Game.Abs(text)))
		{
			return text;
		}
		string text2 = Rel.Combine(DisabledDir, StoreKey(rec), rel);
		if (!File.Exists(Game.Abs(text2)))
		{
			return text;
		}
		return text2;
	}

	public void Uninstall(InstalledEntry e)
	{
		if (e.Core)
		{
			throw new InvalidOperationException("This is part of SPT and will not be removed.");
		}
		using Transaction transaction = new Transaction(Game, Store, "Removed: " + e.Name);
		ManagedMod rec = e.Record;
		if (rec != null && !rec.Enabled)
		{
			foreach (string file in rec.Files)
			{
				transaction.Delete(FindDisabled(rec, file));
			}
		}
		else if (rec == null && e.DisabledRoots.Count > 0)
		{
			foreach (string item in Scanner.FilesUnder(Game, e.DisabledRoots))
			{
				transaction.Delete(item);
			}
		}
		else
		{
			if (rec != null)
			{
				CollectOwnFiles(rec);
			}
			foreach (string item2 in FilesOf(e))
			{
				transaction.Delete(item2);
			}
		}
		if (rec != null && !rec.Enabled)
		{
			foreach (string item3 in rec.Roots.Where((string r) => Directory.Exists(Game.Abs(r)) && Areas().Any(((string on, string off) a) => Rel.Under(r, a.on) && Rel.Norm(r).Length > a.on.Length) && OwnsRoot(rec, r)))
			{
				foreach (string item4 in Scanner.FilesUnder(Game, new string[1] { item3 }))
				{
					if (Store.Owner(item4) == null || Store.Owner(item4) == rec)
					{
						transaction.Delete(item4);
					}
				}
			}
		}
		if (rec != null)
		{
			Store.Data.Mods.Remove(rec);
		}
		Store.Save();
		transaction.Commit();
		Log($"Removed: {e.Name} ({transaction.Info.Summary})");
		Transaction.Prune(Game, Settings.KeepBackups);
	}

	public void RemoveCopy(InstalledEntry e, string root)
	{
		if (e.Core)
		{
			throw new InvalidOperationException("This is part of SPT.");
		}
		if (!e.DuplicateRoots.Contains(root, Rel.Cmp))
		{
			throw new InvalidOperationException("That folder is not a known duplicate.");
		}
		if (e.Record != null && e.Record.Roots.Contains(root, Rel.Cmp))
		{
			throw new InvalidOperationException("That copy is the one the manager installed.");
		}
		using Transaction transaction = new Transaction(Game, Store, "Removed duplicate: " + e.Name);
		foreach (string item in Scanner.FilesUnder(Game, new List<string> { root }))
		{
			transaction.Delete(item);
		}
		transaction.Commit();
		Log("Removed duplicate copy of " + e.Name + ": " + root);
	}

	public void RemoveFolder(InstalledEntry e, string root)
	{
		if (e.Core)
		{
			throw new InvalidOperationException("This is part of SPT.");
		}
		if (!Rel.Under(root, Game.ServerModsRel) || !e.Roots.Contains(root, Rel.Cmp))
		{
			throw new InvalidOperationException("Not a server mod folder of this mod.");
		}
		List<string> list = Scanner.FilesUnder(Game, new List<string> { root });
		if (list.Any((string f) => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
		{
			throw new InvalidOperationException("That folder has a DLL – not removed.");
		}
		using Transaction transaction = new Transaction(Game, Store, "Removed folder: " + Path.GetFileName(root));
		foreach (string item in list)
		{
			transaction.Delete(item);
		}
		foreach (ManagedMod mod in Store.Data.Mods)
		{
			mod.Files.RemoveAll((string f) => Rel.Under(f, root));
			mod.Roots.RemoveAll((string r) => Rel.Cmp.Equals(r, root));
		}
		Store.Save();
		transaction.Commit();
		try
		{
			if (Directory.Exists(Game.Abs(root)) && !Directory.EnumerateFileSystemEntries(Game.Abs(root), "*", SearchOption.AllDirectories).Any((string p) => File.Exists(p)))
			{
				Directory.Delete(Game.Abs(root), recursive: true);
			}
		}
		catch
		{
		}
		Log("Removed folder without DLL: " + root);
	}

	public static string StoreKey(ManagedMod rec)
	{
		string text = rec.Key.Replace(':', '_').Replace('/', '_').Replace('+', '_');
		if (text.Length <= 80)
		{
			return text;
		}
		uint num = 2166136261u;
		string key = rec.Key;
		foreach (char c in key)
		{
			num ^= c;
			num *= 16777619;
		}
		return text.Substring(0, 60) + "_" + num.ToString("x8");
	}

	private bool OwnsRoot(ManagedMod rec, string root)
	{
		HashSet<string> hashSet = new HashSet<string>(rec.Files, Rel.Cmp);
		return (from f in Scanner.FilesUnder(Game, new string[1] { root })
			where f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
			select f).All(hashSet.Contains);
	}

	private void CollectOwnFiles(ManagedMod rec)
	{
		HashSet<string> hashSet = new HashSet<string>(rec.Files, Rel.Cmp);
		foreach (string root in rec.Roots)
		{
			if (!Areas().Any(((string on, string off) a) => Rel.Under(root, a.on) && Rel.Norm(root).Length > a.on.Length) || !Directory.Exists(Game.Abs(root)) || !OwnsRoot(rec, root))
			{
				continue;
			}
			foreach (string f in Scanner.FilesUnder(Game, new string[1] { root }))
			{
				if (!hashSet.Contains(f))
				{
					ManagedMod managedMod = Store.Owner(f);
					if ((managedMod == null || managedMod == rec) && !Store.Data.Mods.Any((ManagedMod m) => m != rec && m.Roots.Any((string r) => Rel.Under(f, r) && r.Length > root.Length)))
					{
						rec.Files.Add(f);
						hashSet.Add(f);
					}
				}
			}
		}
	}

	public void Tidy(InstalledEntry e)
	{
		ManagedMod rec = e.Record ?? throw new InvalidOperationException("Not a managed mod.");
		if (rec.Enabled)
		{
			return;
		}
		using Transaction transaction = new Transaction(Game, Store, "Tidied: " + e.Name);
		HashSet<string> hashSet = new HashSet<string>(rec.Files, Rel.Cmp);
		List<string> list = rec.Roots.Where((string r) => Directory.Exists(Game.Abs(r)) && OwnsRoot(rec, r)).SelectMany((string r) => Scanner.FilesUnder(Game, new string[1] { r })).ToList();
		foreach (string item in list)
		{
			string text = DisabledPath(rec, item);
			if (File.Exists(Game.Abs(text)))
			{
				transaction.Move(text, Rel.Combine(DisabledDir, StoreKey(rec), "older-copies", item));
			}
			transaction.Move(item, text);
			if (!hashSet.Contains(item))
			{
				rec.Files.Add(item);
			}
		}
		Store.Save();
		transaction.Commit();
		foreach (string root in rec.Roots)
		{
			RemoveEmptyDir(root);
		}
		Log($"Tidied {e.Name}: {list.Count} files");
	}

	public void TidyFolder(string root)
	{
		root = Rel.Norm(root);
		(string, string) tuple = Areas().FirstOrDefault(((string on, string off) a) => Rel.Under(root, a.on) && root.Length > a.on.Length);
		if (tuple.Item1 == null)
		{
			throw new InvalidOperationException("Not a mod folder.");
		}
		List<string> list = Scanner.FilesUnder(Game, new string[1] { root });
		if (Directory.EnumerateFiles(Game.Abs(root), "*.dll", SearchOption.TopDirectoryOnly).Any())
		{
			throw new InvalidOperationException("That folder has a DLL – not moved.");
		}
		using Transaction transaction = new Transaction(Game, Store, "Tidied: " + Path.GetFileName(root));
		ManagedMod managedMod = Store.Data.Mods.FirstOrDefault((ManagedMod m) => !m.Enabled && m.Roots.Contains(root, Rel.Cmp));
		foreach (string item in list)
		{
			string text = tuple.Item2 + item.Substring(tuple.Item1.Length);
			if (File.Exists(Game.Abs(text)))
			{
				transaction.Move(text, Rel.Combine(DisabledDir, "older-copies", text));
			}
			transaction.Move(item, text);
			if (managedMod != null && !managedMod.Files.Contains(item, Rel.Cmp))
			{
				managedMod.Files.Add(item);
			}
		}
		Store.Save();
		transaction.Commit();
		RemoveEmptyDir(root);
		Log($"Tidied {root}: {list.Count} files");
	}

	public int RemoveEmptyServerModFolders()
	{
		int num = 0;
		try
		{
			string[] directories = Directory.GetDirectories(Game.Abs(Game.ServerModsRel));
			foreach (string path in directories)
			{
				try
				{
					if (!Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any())
					{
						Directory.Delete(path, recursive: true);
						num++;
						Log("Removed empty mod folder: " + Path.GetFileName(path));
					}
				}
				catch
				{
				}
			}
		}
		catch
		{
		}
		return num;
	}

	private void RemoveEmptyDir(string rel)
	{
		try
		{
			string path = Game.Abs(rel);
			if (Directory.Exists(path) && !Areas().Any(((string on, string off) a) => Rel.Cmp.Equals(Rel.Norm(rel), a.on)) && !Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any())
			{
				Directory.Delete(path, recursive: true);
			}
		}
		catch
		{
		}
	}

	public void Disable(InstalledEntry e)
	{
		if (e.Core)
		{
			throw new InvalidOperationException("This is part of SPT and will not be disabled.");
		}
		using Transaction transaction = new Transaction(Game, Store, "Disabled: " + e.Name);
		ManagedMod managedMod = Adopt(e);
		if (!managedMod.Enabled)
		{
			return;
		}
		CollectOwnFiles(managedMod);
		foreach (string item in managedMod.Files.ToList())
		{
			transaction.Move(item, DisabledPath(managedMod, item));
		}
		managedMod.Enabled = false;
		Store.Save();
		transaction.Commit();
		Log("Disabled: " + e.Name);
	}

	public void Enable(InstalledEntry e)
	{
		if (e.Enabled || (e.Record != null && e.Record.Enabled))
		{
			return;
		}
		using Transaction transaction = new Transaction(Game, Store, "Enabled: " + e.Name);
		ManagedMod rec = e.Record ?? Adopt(e);
		EnableInTx(transaction, rec);
		Store.Save();
		transaction.Commit();
		Log("Enabled: " + e.Name);
	}

	public int SetEnabledMany(IEnumerable<(InstalledEntry e, bool on)> changes, string title)
	{
		List<(InstalledEntry, bool)> list = changes.Where(((InstalledEntry e, bool on) c) => !c.e.Core && c.e.Enabled != c.on).ToList();
		if (list.Count == 0)
		{
			return 0;
		}
		using Transaction transaction = new Transaction(Game, Store, title);
		foreach (var item in list)
		{
			var (installedEntry, _) = item;
			if (item.Item2)
			{
				ManagedMod managedMod = installedEntry.Record ?? Adopt(installedEntry);
				if (!managedMod.Enabled)
				{
					EnableInTx(transaction, managedMod);
				}
				continue;
			}
			ManagedMod managedMod2 = Adopt(installedEntry);
			if (!managedMod2.Enabled)
			{
				continue;
			}
			CollectOwnFiles(managedMod2);
			foreach (string item2 in managedMod2.Files.ToList())
			{
				transaction.Move(item2, DisabledPath(managedMod2, item2));
			}
			managedMod2.Enabled = false;
		}
		Store.Save();
		transaction.Commit();
		Log($"{title}: {Enumerable.Count(list, ((InstalledEntry e, bool on) c) => c.on)} on, {Enumerable.Count(list, ((InstalledEntry e, bool on) c) => !c.on)} off");
		return list.Count;
	}

	private void EnableInTx(Transaction tx, ManagedMod rec)
	{
		foreach (string file in rec.Files)
		{
			tx.Move(FindDisabled(rec, file), file);
		}
		rec.Enabled = true;
	}

	public List<string> UndoUntil(TxInfo target)
	{
		List<TxInfo> list = (from t in Transaction.History(Game)
			where t.Done && !t.Undone && t.Time >= target.Time && !t.Undoable
			select t).ToList();
		if (list.Count > 0)
		{
			throw new InvalidOperationException("\"" + list.Last().Title + "\" was made with backups switched off – it (and anything before it) can't be undone.");
		}
		List<string> list2 = new List<string>();
		foreach (TxInfo item in from t in Transaction.History(Game)
			where t.Done && !t.Undone && t.Time >= target.Time
			orderby t.Time descending
			select t)
		{
			Log("Undoing: " + item.Title);
			list2.AddRange(Transaction.Rollback(Game, Store, item));
			Transaction.MarkUndone(item);
		}
		Store.Load();
		return list2;
	}

	public async Task CheckUpdates(List<InstalledEntry> entries, CancellationToken ct)
	{
		Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item in entries.Where((InstalledEntry installedEntry6) => !installedEntry6.Core))
		{
			foreach (KeyValuePair<string, string> item2 in item.GuidVersions.Where((KeyValuePair<string, string> kv) => !string.IsNullOrWhiteSpace(kv.Value)))
			{
				string text = CleanVersion(item2.Value);
				string text2 = ((item.Key != null && item.Key.StartsWith("addon:")) ? null : CleanVersion(item.Version));
				if (!string.IsNullOrEmpty(text2) && text2 != "?" && char.IsDigit(text2[0]) && VersionUtil.Compare(text2, text) < 0)
				{
					text = text2;
				}
				if (!map.TryGetValue(item2.Key, out var value) || VersionUtil.Compare(text, value) < 0)
				{
					map[item2.Key] = text;
				}
			}
		}
		if (map.Count == 0 || string.IsNullOrEmpty(Game.SptVersion))
		{
			return;
		}
		var (list, list2, list3, list4) = await Api.Updates(map, Game.SptVersion, ct);
		Log($"Update check: {map.Count} mods asked, {list.Count} updates, {list4.Count} blocked (shown as updates), {list2.Count} up to date, {list3.Count} not for this SPT" + ((Api.FailedChecks.Count > 0) ? ($", {Api.FailedChecks.Count} batch(es) failed: " + string.Join(" | ", Api.FailedChecks)) : ""));
		Dictionary<string, List<InstalledEntry>> byGuid = new Dictionary<string, List<InstalledEntry>>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry entry in entries)
		{
			foreach (string guid in entry.Guids)
			{
				if (!byGuid.TryGetValue(guid, out var value2))
				{
					List<InstalledEntry> list5 = (byGuid[guid] = new List<InstalledEntry>());
					value2 = list5;
				}
				if (!value2.Contains(entry))
				{
					value2.Add(entry);
				}
			}
		}
		List<string> list7 = new List<string>();
		foreach (ApiUpdate item3 in list.Concat(list4))
		{
			if (item3.Guid == null || !byGuid.TryGetValue(item3.Guid, out var value3))
			{
				list7.Add($"{item3.Guid} {item3.CurrentVersion}->{item3.NewVersion} (no entry)");
				continue;
			}
			List<InstalledEntry> list8 = (value3.Any((InstalledEntry x) => x.Key == null || !x.Key.StartsWith("addon:")) ? value3.Where((InstalledEntry x) => x.Key == null || !x.Key.StartsWith("addon:")).ToList() : value3);
			bool flag = false;
			foreach (InstalledEntry item4 in list8)
			{
				if (item4.ModId == 0 && (item4.Key == null || !item4.Key.StartsWith("addon:")))
				{
					item4.ModId = item3.ModId;
				}
				InstalledEntry installedEntry = item4;
				if (installedEntry.SpModName == null)
				{
					installedEntry.SpModName = item3.Name;
				}
				string value4 = item4.Version;
				if ((item4.Key == null || !item4.Key.StartsWith("addon:") || (item4.GuidVersions.TryGetValue(item3.Guid, out value4) && !string.IsNullOrWhiteSpace(value4))) && (value4 == null || value4 == "?" || VersionUtil.Compare(item3.NewVersion, CleanVersion(value4)) > 0))
				{
					installedEntry = item4;
					if (installedEntry.Update == null || VersionUtil.Compare(item3.NewVersion, installedEntry.Update.NewVersion) > 0)
					{
						installedEntry.Update = item3;
					}
					flag = true;
				}
			}
			if (!flag)
			{
				list7.Add($"{item3.Guid} {item3.CurrentVersion}->{item3.NewVersion} (installed: {string.Join("/", list8.Select((InstalledEntry x) => x.Name + " " + x.Version))})");
			}
		}
		if (list7.Count > 0)
		{
			Log("Updates not shown: " + string.Join(" | ", list7));
		}
		foreach (ApiUpdate item5 in list2)
		{
			if (item5.Guid == null)
			{
				continue;
			}
			InstalledEntry installedEntry2 = Owner(item5.Guid);
			if (installedEntry2 != null)
			{
				if (installedEntry2.ModId == 0 && (installedEntry2.Key == null || !installedEntry2.Key.StartsWith("addon:")))
				{
					installedEntry2.ModId = item5.ModId;
				}
				InstalledEntry installedEntry3 = installedEntry2;
				if (installedEntry3.SpModName == null)
				{
					installedEntry3.SpModName = item5.Name;
				}
			}
		}
		foreach (ApiUpdate item6 in list3)
		{
			if (item6.Guid == null)
			{
				continue;
			}
			InstalledEntry installedEntry4 = Owner(item6.Guid);
			if (installedEntry4 != null)
			{
				installedEntry4.Incompatible = true;
				if (installedEntry4.ModId == 0 && (installedEntry4.Key == null || !installedEntry4.Key.StartsWith("addon:")))
				{
					installedEntry4.ModId = item6.ModId;
				}
				InstalledEntry installedEntry5 = installedEntry4;
				if (installedEntry5.SpModName == null)
				{
					installedEntry5.SpModName = item6.Name;
				}
			}
		}
		List<InstalledEntry> unknown = entries.Where((InstalledEntry installedEntry6) => installedEntry6.ModId == 0 && !installedEntry6.Core && installedEntry6.Guids.Count > 0 && (installedEntry6.Key == null || !installedEntry6.Key.StartsWith("addon:"))).ToList();
		if (unknown.Count <= 0)
		{
			return;
		}
		foreach (ApiMod m in await Api.ModsByGuid(unknown.SelectMany((InstalledEntry installedEntry6) => installedEntry6.Guids), ct))
		{
			InstalledEntry e = unknown.FirstOrDefault((InstalledEntry x) => x.Guids.Contains(m.Guid, StringComparer.OrdinalIgnoreCase));
			if (e != null)
			{
				e.ModId = m.Id;
				e.SpModName = m.Name;
				ApiVersion apiVersion = (await Api.Versions(m.Id, Game.SptVersion, ct)).FirstOrDefault();
				if (apiVersion != null && VersionUtil.Compare(apiVersion.Version, e.Version) > 0)
				{
					e.Update = new ApiUpdate
					{
						Guid = m.Guid,
						Name = m.Name,
						ModId = m.Id,
						CurrentVersion = e.Version,
						NewVersion = apiVersion.Version,
						Link = (apiVersion.BuildFor(Game.SptVersion)?.Link ?? apiVersion.Link),
						Size = (apiVersion.BuildFor(Game.SptVersion)?.ContentLength ?? apiVersion.ContentLength),
						Reason = "newer_version_available"
					};
				}
			}
		}
		InstalledEntry Owner(string guid)
		{
			if (!byGuid.TryGetValue(guid, out var value5))
			{
				return null;
			}
			return value5.OrderBy((InstalledEntry x) => (x.Key != null && x.Key.StartsWith("addon:")) ? 1 : 0).ThenBy((InstalledEntry x) => x.Version, Comparer<string>.Create(VersionUtil.Compare)).First();
		}
	}

	private static string CleanVersion(string v)
	{
		v = (v ?? "").Trim();
		string[] array = v.Split('.');
		if (array.Length == 4 && array[3] == "0")
		{
			v = string.Join(".", array.Take(3));
		}
		return v;
	}
}

public class Settings
{
	public string ActiveProfile { get; set; }

	public string GamePath { get; set; }

	public string SptVersionOverride { get; set; }

	public bool KeepConfigs { get; set; } = true;

	public bool InstallDependencies { get; set; } = true;

	public int KeepBackups { get; set; } = 30;

	public bool MakeBackups { get; set; } = true;

	public bool KeepDownloads { get; set; }

	public bool AutoConfirm { get; set; }

	public List<int> Favorites { get; set; } = new List<int>();

	public bool CheckAppUpdates { get; set; } = true;

	public string UpdateRepo { get; set; }

}

public static class VersionUtil
{
	private static readonly Regex MajMin = new Regex("(\\d+)\\.(\\d+)");

	public static bool Satisfies(string constraint, string version)
	{
		if (string.IsNullOrWhiteSpace(constraint) || string.IsNullOrWhiteSpace(version))
		{
			return false;
		}
		int[] array = P(version);
		string[] array2 = constraint.Split("||");
		foreach (string obj in array2)
		{
			bool flag = true;
			string[] array3 = obj.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			for (int j = 0; j < array3.Length; j++)
			{
				Match match = Regex.Match(array3[j], "^(~|\\^|>=|<=|>|<|=)?v?(\\d+|x|\\*)(?:\\.(\\d+|x|\\*))?(?:\\.(\\d+|x|\\*))?");
				if (match.Success)
				{
					string value = match.Groups[1].Value;
					bool flag2 = !match.Groups[3].Success;
					if (!flag2)
					{
						string value2 = match.Groups[3].Value;
						flag2 = ((value2 == "x" || value2 == "*") ? true : false);
					}
					bool flag3 = flag2;
					flag2 = !match.Groups[4].Success;
					if (!flag2)
					{
						string value3 = match.Groups[4].Value;
						flag2 = ((value3 == "x" || value3 == "*") ? true : false);
					}
					bool flag4 = flag2;
					int num = (int.TryParse(match.Groups[2].Value, out var result) ? result : 0);
					int num2 = ((!flag3) ? int.Parse(match.Groups[3].Value) : 0);
					int num3 = ((!flag4) ? int.Parse(match.Groups[4].Value) : 0);
					int[] array4 = new int[3] { num, num2, num3 };
					if (!(value switch
					{
						">=" => Cmp(array, array4) >= 0, 
						">" => Cmp(array, array4) > 0, 
						"<=" => Cmp(array, array4) <= 0, 
						"<" => Cmp(array, array4) < 0, 
						"~" => Cmp(array, array4) >= 0 && array[0] == num && (flag3 || array[1] == num2), 
						"^" => Cmp(array, array4) >= 0 && array[0] == num && (num != 0 || array[1] == num2), 
						_ => array[0] == num && (flag3 || array[1] == num2) && (flag4 || array[2] == num3), 
					}))
					{
						flag = false;
						break;
					}
				}
			}
			if (flag)
			{
				return true;
			}
		}
		return false;
		static int Cmp(int[] a, int[] array5)
		{
			for (int k = 0; k < 3; k++)
			{
				if (a[k] != array5[k])
				{
					return a[k].CompareTo(array5[k]);
				}
			}
			return 0;
		}
		static int[] P(string v)
		{
			string[] array5 = v.Trim().TrimStart(new char[2] { 'v', 'V' }).Split('.');
			int[] array6 = new int[3];
			for (int k = 0; k < 3; k++)
			{
				array6[k] = ((k < array5.Length && int.TryParse(new string(array5[k].TakeWhile(char.IsDigit).ToArray()), out var result2)) ? result2 : 0);
			}
			return array6;
		}
	}

	public static string MajorMinor(string v)
	{
		if (string.IsNullOrWhiteSpace(v))
		{
			return null;
		}
		Match match = MajMin.Match(v);
		if (!match.Success)
		{
			return null;
		}
		return match.Groups[1].Value + "." + match.Groups[2].Value;
	}

	public static bool SameMinor(string constraint, string sptVersion)
	{
		// "~4.1.6 || 5.0.0": one fitting part is enough
		string mine = MajorMinor(sptVersion);
		return mine != null && (constraint ?? "").Split("||").Any((string part) => MajorMinor(part) == mine && !part.Contains('<'));
	}

	public static int Compare(string a, string b)
	{
		if (a == b)
		{
			return 0;
		}
		if (string.IsNullOrEmpty(a))
		{
			return -1;
		}
		if (string.IsNullOrEmpty(b))
		{
			return 1;
		}
		string[] array = Split(a);
		string[] array2 = Split(b);
		for (int i = 0; i < Math.Max(array.Length, array2.Length); i++)
		{
			string text = ((i < array.Length) ? array[i] : null);
			string text2 = ((i < array2.Length) ? array2[i] : null);
			int result;
			if (text == null)
			{
				if (text2 == null || int.TryParse(text2, out result))
				{
					if (!(text2 == "0"))
					{
						return -1;
					}
					return 0;
				}
				return 1;
			}
			if (text2 == null)
			{
				if (text == null || int.TryParse(text, out result))
				{
					return (!(text == "0")) ? 1 : 0;
				}
				return -1;
			}
			bool flag = int.TryParse(text, out var result2);
			bool flag2 = int.TryParse(text2, out var result3);
			int num = ((flag & flag2) ? result2.CompareTo(result3) : string.Compare(text, text2, StringComparison.OrdinalIgnoreCase));
			if (num != 0)
			{
				return num;
			}
		}
		return 0;
		static string[] Split(string v)
		{
			return v.TrimStart(new char[2] { 'v', 'V' }).Split(new char[3] { '.', '-', '+' }, StringSplitOptions.RemoveEmptyEntries);
		}
	}
}
