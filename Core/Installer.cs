// ModStash 3.8.12
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System;

namespace SptModManager.Core;

public static class Installer
{
	private static readonly HashSet<string> GameRootFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "doorstop_config.ini", ".doorstop_version", "winhttp.dll", "version.dll" };

	private static readonly HashSet<string> Junk = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "__MACOSX", ".DS_Store", "Thumbs.db", "desktop.ini", ".git", ".github", ".vs" };

	private static readonly HashSet<string> Markers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BepInEx", "SPT", "SPT_Runtime", "user", "EscapeFromTarkov_Data", "plugins", "patchers", "config" };

	private static readonly string[] DocExt = new string[11]
	{
		".md", ".txt", ".pdf", ".url", ".html", ".htm", ".png", ".jpg", ".jpeg", ".gif",
		".webp"
	};

	private static readonly HashSet<string> SideExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		".ps1", ".bat", ".cmd", ".sh", ".py", ".sha256", ".sha1", ".md5", ".rtf", ".svg", ".docx", ".odt"
	};

	private static readonly HashSet<string> SideJson = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"files.json", "filelist.json", "file-list.json", "manifest.json", "checksums.json", "hashes.json", "sha256.json", "sha256sums.json", "version.json", "release.json", "build.json", "buildinfo.json", "build-info.json"
	};

	private static readonly HashSet<string> SettingsExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".json", ".jsonc", ".json5", ".toml", ".yaml", ".yml", ".ini", ".cfg" };

	private static readonly HashSet<string> DataFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "db", "database", "bundles", "locales", "locale", "lang", "languages", "wwwroot", "cache", "node_modules" };

	private const long MaxSettingsSize = 1048576;

	private static readonly string[] DocNames = new string[9] { "readme", "license", "licence", "changelog", "credits", "install", "instructions", "notice", "copying" };

	public static bool IsArchive(string path)
	{
		string text = Path.GetExtension(path).ToLowerInvariant();
		if (text == null)
		{
			goto IL_00d6;
		}
		int length = text.Length;
		if (length != 3)
		{
			if (length != 4)
			{
				goto IL_00d6;
			}
			char c = text[1];
			if (c != 'r')
			{
				if (c != 't')
				{
					if (c != 'z' || !(text == ".zip"))
					{
						goto IL_00d6;
					}
				}
				else if (!(text == ".tar") && !(text == ".tgz"))
				{
					goto IL_00d6;
				}
			}
			else if (!(text == ".rar"))
			{
				goto IL_00d6;
			}
		}
		else
		{
			char c2 = text[1];
			if (c2 != '7')
			{
				if (c2 != 'g')
				{
					if (c2 != 'x' || !(text == ".xz"))
					{
						goto IL_00d6;
					}
				}
				else if (!(text == ".gz"))
				{
					goto IL_00d6;
				}
			}
			else if (!(text == ".7z"))
			{
				goto IL_00d6;
			}
		}
		bool flag = true;
		goto IL_00d8;
		IL_00d8:
		if (flag)
		{
			return true;
		}
		try
		{
			using FileStream fileStream = File.OpenRead(path);
			byte[] array = new byte[8];
			int num = fileStream.Read(array, 0, 8);
			if (num >= 4 && array[0] == 80 && array[1] == 75)
			{
				flag = true;
				goto IL_01a0;
			}
			if (num >= 6 && array[0] == 55 && array[1] == 122 && array[2] == 188 && array[3] == 175)
			{
				flag = true;
				goto IL_01a0;
			}
			if (num >= 4 && array[0] == 82 && array[1] == 97 && array[2] == 114 && array[3] == 33)
			{
				flag = true;
				goto IL_01a0;
			}
			if (num >= 2 && array[0] == 31 && array[1] == 139)
			{
				flag = true;
				goto IL_01a0;
			}
		}
		catch
		{
		}
		return false;
		IL_01a0:
		return flag;
		IL_00d6:
		flag = false;
		goto IL_00d8;
	}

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
		using (IArchive archive = ArchiveFactory.OpenArchive(file))
		{
			if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
			{
				using IReader reader = archive.ExtractAllEntries();
				while (reader.MoveToNextEntry())
				{
					if (reader.Entry.IsDirectory)
					{
						continue;
					}
					string text = Target(reader.Entry.Key);
					if (text != null)
					{
						Directory.CreateDirectory(Path.GetDirectoryName(text));
						using FileStream writableStream = File.Create(text);
						reader.WriteEntryTo(writableStream);
					}
				}
			}
			else
			{
				foreach (IArchiveEntry entry in archive.Entries)
				{
					if (entry.IsDirectory)
					{
						continue;
					}
					string text2 = Target(entry.Key);
					if (text2 == null)
					{
						continue;
					}
					Directory.CreateDirectory(Path.GetDirectoryName(text2));
					using Stream stream = entry.OpenEntryStream();
					using FileStream destination = File.Create(text2);
					stream.CopyTo(destination);
				}
			}
			string[] files = Directory.GetFiles(dir);
			if (files.Length == 1 && files[0].EndsWith(".tar", StringComparison.OrdinalIgnoreCase) && Directory.GetDirectories(dir).Length == 0)
			{
				string result = Extract(files[0], tempRoot);
				Directory.Delete(dir, recursive: true);
				return result;
			}
			return dir;
		}
		string Target(string entryKey)
		{
			if (string.IsNullOrEmpty(entryKey))
			{
				return null;
			}
			string fullPath = Path.GetFullPath(Path.Combine(dir, Rel.Norm(entryKey).Replace('/', Path.DirectorySeparatorChar)));
			if (!fullPath.StartsWith(full, StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}
			return fullPath;
		}
	}

	public static InstallPlan Plan(string extracted, GameInfo g, Store store, string modName, bool keepConfigs, IEnumerable<string> ownFilesBefore = null)
	{
		InstallPlan installPlan = new InstallPlan
		{
			ModName = modName,
			TempDir = extracted
		};
		HashSet<string> hashSet = new HashSet<string>(ownFilesBefore ?? Enumerable.Empty<string>(), Rel.Cmp);
		List<string> list = (from f in Directory.GetFiles(extracted, "*", SearchOption.AllDirectories)
			select Rel.Norm(Path.GetRelativePath(extracted, f)) into f
			where !f.Split('/').Any(Junk.Contains)
			select f).ToList();
		if (list.Count == 0)
		{
			installPlan.Warnings.Add("The archive is empty.");
			return installPlan;
		}
		foreach (string item3 in list.ToList())
		{
			if (IsArchive(Path.Combine(extracted, item3)) && !item3.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && list.Count <= 3)
			{
				return Plan(Extract(Path.Combine(extracted, item3), Path.GetDirectoryName(extracted)), g, store, modName, keepConfigs, ownFilesBefore);
			}
		}
		string prefix = "";
		while (true)
		{
			List<string> firsts = list.Select((string f) => Rel.First(Rel.Norm(f.Substring(prefix.Length)))).Distinct(Rel.Cmp).ToList();
			if (firsts.Count != 1 || !list.All((string f) => f.Length > prefix.Length + firsts[0].Length) || Markers.Contains(firsts[0]))
			{
				break;
			}
			string next = prefix + firsts[0] + "/";
			List<string> below = list.Select((string f) => Rel.First(f.Substring(next.Length))).Distinct(Rel.Cmp).ToList();
			bool flag = below.Any(Markers.Contains);
			bool flag2 = below.Count == 1 && list.All((string f) => f.Length > next.Length + below[0].Length);
			if (!flag && (!flag2 || Markers.Contains(below[0]) || !LooksLikeWrapper(firsts[0])))
			{
				break;
			}
			prefix = next;
		}
		list = list.Select((string f) => f.Substring(prefix.Length)).ToList();
		List<(string, string)> list2 = new List<(string, string)>();
		List<string> list3 = new List<string>();
		List<(string Name, List<string> Files)> sideFolders = new List<(string, List<string>)>();
		IEnumerable<IGrouping<string, string>> enumerable = list.GroupBy((string f) => Rel.First(f), Rel.Cmp);
		string text = SafeFolder(modName);
		foreach (IGrouping<string, string> item4 in enumerable)
		{
			string key = item4.Key;
			bool flag3 = item4.Count() == 1 && item4.First().Equals(key, StringComparison.OrdinalIgnoreCase);
			string text2 = key.ToLowerInvariant();
			bool flag4;
			switch (text2)
			{
			case "bepinex":
				foreach (string item5 in item4)
				{
					list2.Add((Src(item5), "BepInEx/" + Rel.Rest(item5)));
				}
				continue;
			case "spt":
			case "spt_runtime":
			case "spt_server":
				flag4 = true;
				break;
			default:
				flag4 = false;
				break;
			}
			if (flag4)
			{
				foreach (string item6 in item4)
				{
					list2.Add((Src(item6), Rel.Combine(g.ServerRel, Rel.Rest(item6))));
				}
				continue;
			}
			switch (text2)
			{
			case "user":
				foreach (string item7 in item4)
				{
					list2.Add((Src(item7), Rel.Combine(g.ServerRel, item7)));
				}
				continue;
			case "escapefromtarkov_data":
				foreach (string item8 in item4)
				{
					list2.Add((Src(item8), item8));
				}
				continue;
			case "plugins":
			case "patchers":
			case "config":
				flag4 = true;
				break;
			default:
				flag4 = false;
				break;
			}
			if (flag4)
			{
				foreach (string item9 in item4)
				{
					list2.Add((Src(item9), "BepInEx/" + item9));
				}
				continue;
			}
			if (flag3)
			{
				string text3 = item4.First();
				if (IsDoc(text3))
				{
					installPlan.Skipped.Add(text3);
				}
				else if (text3.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				{
					switch (DllInspector.Inspect(Src(text3)).Kind)
					{
					case DllKind.ServerMod:
						list2.Add((Src(text3), Rel.Combine(g.ServerModsRel, text, text3)));
						break;
					case DllKind.Patcher:
						list2.Add((Src(text3), Rel.Combine("BepInEx/patchers", text3)));
						break;
					case DllKind.NotManaged:
						list2.Add((Src(text3), text3));
						installPlan.Warnings.Add(text3 + ": not a .NET DLL, goes into the game folder.");
						break;
					default:
						list2.Add((Src(text3), Rel.Combine("BepInEx/plugins", text3)));
						break;
					}
				}
				else
				{
					list2.Add((Src(text3), text3));
					installPlan.Warnings.Add(text3 + " goes straight into the game folder (as the author intended).");
					if (!GameRootFiles.Contains(text3))
					{
						list3.Add(text3);
					}
				}
				continue;
			}
			List<DllKind> list4 = (from f in item4
				where f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
				select DllInspector.Inspect(Src(f)).Kind).ToList();
			bool flag5 = list4.Contains(DllKind.ServerMod) || item4.Any((string f) => Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase));
			bool flag6 = list4.Contains(DllKind.ClientPlugin);
			bool flag7 = list4.Contains(DllKind.Patcher);
			bool flag8 = item4.Any((string f) => Rel.Rest(f).StartsWith("bundles/", StringComparison.OrdinalIgnoreCase) || Rel.Rest(f).StartsWith("db/", StringComparison.OrdinalIgnoreCase));
			if (list4.Count == 0 && !flag5 && !flag8 && item4.All(IsSideFile) && item4.Any((string f) => !SideJson.Contains(Path.GetFileName(f))))
			{
				sideFolders.Add((key, item4.ToList()));
				continue;
			}
			string text4;
			if (flag5 && !flag6)
			{
				text4 = g.ServerModsRel;
			}
			else if (flag6)
			{
				text4 = "BepInEx/plugins";
			}
			else if (flag7)
			{
				text4 = "BepInEx/patchers";
			}
			else if (flag8)
			{
				text4 = g.ServerModsRel;
			}
			else if (list4.Count > 0)
			{
				text4 = "BepInEx/plugins";
			}
			else
			{
				text4 = "";
				installPlan.Unknown.Add(key + "/");
				installPlan.Warnings.Add("Folder \"" + key + "\" doesn't belong to any known area.");
			}
			if (flag5 & flag6)
			{
				installPlan.Warnings.Add("Folder \"" + key + "\" contains client and server DLLs; it was sorted in as a client plugin.");
			}
			foreach (string item10 in item4)
			{
				list2.Add((Src(item10), Rel.Combine(text4, item10)));
			}
		}
		bool hasRealMod = installPlan.Unknown.Count == 0 && list2.Any(((string src, string dst) t) => InModFolder(t.dst, g));
		foreach (var side in sideFolders)
		{
			if (hasRealMod)
			{
				installPlan.Skipped.Add(side.Name + "/ (guides and tools of the author, the mod doesn't need them)");
				continue;
			}
			installPlan.Unknown.Add(side.Name + "/");
			installPlan.Warnings.Add("Folder \"" + side.Name + "\" doesn't belong to any known area.");
			foreach (string f in side.Files)
			{
				list2.Add((Src(f), f));
			}
		}
		if (list3.Count > 0 && list3.Count == list2.Count)
		{
			installPlan.Unknown.AddRange(list3);
		}
		foreach (var item11 in list2)
		{
			var (path, _) = item11;
			if (item11.Item2.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
			{
				DllInfo dllInfo = DllInspector.Inspect(path);
				installPlan.Plugins.AddRange(dllInfo.Plugins.Where((PluginInfo p) => !string.IsNullOrEmpty(p.Guid)));
				if (dllInfo.Kind == DllKind.ServerMod && dllInfo.Server != null)
				{
					installPlan.ServerMods.Add(dllInfo.Server);
				}
			}
		}
		if (list2.Any(((string src, string dst) t) => Rel.Under(t.dst, g.ServerModsRel) && Path.GetFileName(t.dst).Equals("package.json", StringComparison.OrdinalIgnoreCase)))
		{
			installPlan.Warnings.Add("Contains a server mod in the old format (SPT 3.x, package.json). It does not run on SPT 4.");
		}
		if (list2.Any(((string src, string dst) t) => Rel.Under(t.dst, "EscapeFromTarkov_Data")))
		{
			installPlan.Warnings.Add("Puts files into EscapeFromTarkov_Data (as the author intended).");
		}
		foreach (var item12 in list2)
		{
			string text5 = RootOf(item12.Item2, g);
			if (!installPlan.Roots.Contains(text5, Rel.Cmp))
			{
				installPlan.Roots.Add(text5);
			}
		}
		foreach (var item13 in list2)
		{
			string item = item13.Item1;
			string item2 = item13.Item2;
			PlannedFile plannedFile = new PlannedFile
			{
				Source = item,
				Target = Rel.Norm(item2)
			};
			if (File.Exists(g.Abs(plannedFile.Target)))
			{
				plannedFile.Overwrites = true;
				ManagedMod managedMod = store.Owner(plannedFile.Target);
				if (managedMod != null && !hashSet.Contains(plannedFile.Target))
				{
					plannedFile.OwnerOfExisting = managedMod.Name;
				}
				if (keepConfigs && IsConfig(plannedFile.Target) && (hashSet.Contains(plannedFile.Target) || managedMod == null))
				{
					plannedFile.KeepExisting = true;
				}
				else if (keepConfigs && managedMod != null && hashSet.Contains(plannedFile.Target) && IsSettingsLike(plannedFile.Target) && ChangedSinceInstall(managedMod, plannedFile.Target, g.Abs(plannedFile.Target)))
				{
					plannedFile.KeepExisting = true;
				}
			}
			installPlan.Files.Add(plannedFile);
		}
		installPlan.CanSkipUnknown = installPlan.Unknown.Count > 0 && installPlan.Unknown.All((string u) => u.EndsWith("/")) && installPlan.Files.Any((PlannedFile f) => !installPlan.IsUnknown(f.Target) && InModFolder(f.Target, g));
		List<string> list5 = (from f in installPlan.Files
			where f.OwnerOfExisting != null
			select f.OwnerOfExisting).Distinct().ToList();
		if (list5.Count > 0)
		{
			installPlan.Warnings.Add("Overwrites files of: " + string.Join(", ", list5));
		}
		return installPlan;
		string Src(string f)
		{
			return Path.Combine(extracted, (prefix + f).Replace('/', Path.DirectorySeparatorChar));
		}
	}

	private static bool LooksLikeWrapper(string folder)
	{
		return true;
	}

	public static string RootOf(string rel, GameInfo g)
	{
		rel = Rel.Norm(rel);
		string[] array = new string[5] { "BepInEx/plugins", "BepInEx/patchers", "BepInEx/config", g.ServerModsRel, g.ServerPatchersRel };
		foreach (string text in array)
		{
			if (Rel.Under(rel, text) && rel.Length > text.Length)
			{
				string p = rel.Substring(text.Length + 1);
				return Rel.Combine(text, Rel.First(p));
			}
		}
		return rel;
	}

	public static bool IsConfig(string rel)
	{
		string text = Path.GetFileName(rel).ToLowerInvariant();
		string extension = Path.GetExtension(text);
		bool flag = rel.Split('/').Any((string s) => s.Equals("config", StringComparison.OrdinalIgnoreCase) || s.Equals("configs", StringComparison.OrdinalIgnoreCase));
		if (flag)
		{
			bool flag2;
			switch (extension)
			{
			case ".json":
			case ".toml":
			case ".yaml":
			case ".json5":
			case ".jsonc":
			case ".txt":
			case ".yml":
			case ".cfg":
			case ".ini":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = flag2;
		}
		if (flag)
		{
			return true;
		}
		flag = text.StartsWith("config") || text.EndsWith(".cfg");
		if (flag)
		{
			bool flag3;
			switch (extension)
			{
			case ".json":
			case ".toml":
			case ".yaml":
			case ".json5":
			case ".jsonc":
			case ".cfg":
			case ".ini":
			case ".yml":
				flag3 = true;
				break;
			default:
				flag3 = false;
				break;
			}
			flag = flag3;
		}
		return flag;
	}

	/// <summary>Settings files with any name (e.g. Loader/loader.json), without the mod's own data folders.</summary>
	public static bool IsSettingsLike(string rel)
	{
		rel = Rel.Norm(rel);
		if (!SettingsExt.Contains(Path.GetExtension(rel)))
		{
			return false;
		}
		string name = Path.GetFileName(rel);
		if (name.Equals("package.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) || name.Equals("bundles.json", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		string[] parts = rel.Split('/');
		return !parts.Take(parts.Length - 1).Any(DataFolders.Contains);
	}

	/// <summary>Was this file changed after the mod manager put it there?</summary>
	public static bool ChangedSinceInstall(ManagedMod mod, string rel, string abs)
	{
		try
		{
			FileInfo fi = new FileInfo(abs);
			if (!fi.Exists || fi.Length > MaxSettingsSize)
			{
				return false;
			}
			string shipped = mod.Shipped?.FirstOrDefault((KeyValuePair<string, string> x) => Rel.Cmp.Equals(x.Key, rel)).Value;
			if (shipped != null)
			{
				return !shipped.Equals(HashOf(abs), StringComparison.OrdinalIgnoreCase);
			}
			return fi.LastWriteTime > mod.InstalledAt.AddSeconds(5.0);
		}
		catch
		{
			return false;
		}
	}

	public static string HashOf(string abs)
	{
		using FileStream s = File.OpenRead(abs);
		return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s));
	}

	public static Dictionary<string, string> ShippedHashes(InstallPlan plan)
	{
		Dictionary<string, string> d = new Dictionary<string, string>();
		foreach (PlannedFile f in plan.Files.Where((PlannedFile x) => IsSettingsLike(x.Target)))
		{
			try
			{
				if (new FileInfo(f.Source).Length <= MaxSettingsSize)
				{
					d[f.Target] = HashOf(f.Source);
				}
			}
			catch
			{
			}
		}
		return d;
	}

	private static bool InModFolder(string dst, GameInfo g)
	{
		return dst.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && (Rel.Under(dst, "BepInEx/plugins") || Rel.Under(dst, "BepInEx/patchers") || Rel.Under(dst, g.ServerModsRel) || Rel.Under(dst, g.ServerPatchersRel));
	}

	private static bool IsSideFile(string file)
	{
		return IsDoc(file) || SideExt.Contains(Path.GetExtension(file)) || SideJson.Contains(Path.GetFileName(file));
	}

	private static bool IsDoc(string file)
	{
		string name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
		string value = Path.GetExtension(file).ToLowerInvariant();
		if (DocNames.Any((string n) => name.StartsWith(n)))
		{
			return true;
		}
		return DocExt.Contains(value);
	}

	public static string SafeFolder(string name)
	{
		name = (string.IsNullOrWhiteSpace(name) ? "Mod" : name.Trim());
		foreach (char item in Path.GetInvalidFileNameChars().Concat(new char[3] { '/', '\\', ':' }))
		{
			name = name.Replace(item, '_');
		}
		if (name.Length <= 60)
		{
			return name;
		}
		return name.Substring(0, 60);
	}
}

public class InstallPlan
{
	public string ModName;

	public List<PlannedFile> Files = new List<PlannedFile>();

	public List<string> Skipped = new List<string>();

	public List<string> Warnings = new List<string>();

	public List<string> Unknown = new List<string>();

	/// <summary>The rest of the archive is a normal mod, so it can be installed without the unknown folders.</summary>
	public bool CanSkipUnknown;

	public bool IsUnknown(string target)
	{
		return Unknown.Any((string u) => Rel.Under(target, u.TrimEnd('/')));
	}

	public void DropUnknown()
	{
		if (!CanSkipUnknown)
		{
			return;
		}
		Files.RemoveAll((PlannedFile f) => IsUnknown(f.Target));
		Roots.RemoveAll((string r) => IsUnknown(r));
		Warnings.RemoveAll((string w) => Unknown.Any((string u) => w == "Folder \"" + u.TrimEnd('/') + "\" doesn't belong to any known area."));
		Skipped.AddRange(Unknown);
		Unknown.Clear();
		CanSkipUnknown = false;
	}

	public string Archive;

	public List<string> Roots = new List<string>();

	public List<PluginInfo> Plugins = new List<PluginInfo>();

	public List<PluginInfo> ServerMods = new List<PluginInfo>();

	public string TempDir;

	public bool HasClient => Roots.Any((string r) => Rel.Under(r, "BepInEx/plugins") || Rel.Under(r, "BepInEx/patchers"));

	public string MainGuid
	{
		get
		{
			string text = Plugins.FirstOrDefault()?.Guid;
			if (text == null)
			{
				PluginInfo pluginInfo = ServerMods.FirstOrDefault();
				if (pluginInfo == null)
				{
					return null;
				}
				text = pluginInfo.Guid;
			}
			return text;
		}
	}

	public string MainVersion
	{
		get
		{
			string text = Plugins.FirstOrDefault()?.Version;
			if (text == null)
			{
				PluginInfo pluginInfo = ServerMods.FirstOrDefault();
				if (pluginInfo == null)
				{
					return null;
				}
				text = pluginInfo.Version;
			}
			return text;
		}
	}

	public bool HasServer(GameInfo g)
	{
		return Roots.Any((string r) => Rel.Under(r, g.ServerModsRel) || Rel.Under(r, g.ServerPatchersRel));
	}
}

public class PlannedFile
{
	public string Source;

	public string Target;

	public bool KeepExisting;

	public bool Overwrites;

	public string OwnerOfExisting;
}
