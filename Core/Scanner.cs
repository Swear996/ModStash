// ModStash 3.8.11
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System;

namespace SptModManager.Core;

public class Scanner
{
	private readonly GameInfo _g;

	private readonly Store _store;

	private readonly Dictionary<string, (DateTime, DllInfo)> _cache = new Dictionary<string, (DateTime, DllInfo)>(StringComparer.OrdinalIgnoreCase);

	public Func<ManagedMod, string, string> DisabledLocation;

	private static readonly HashSet<string> CoreClient = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "spt", "sptushonka", "Fika.Core.dll" };

	public Scanner(GameInfo g, Store store)
	{
		_g = g;
		_store = store;
	}

	public List<InstalledEntry> Scan()
	{
		List<InstalledEntry> list = new List<InstalledEntry>();
		HashSet<string> hashSet = new HashSet<string>(Rel.Cmp);
		foreach (ManagedMod m in _store.Data.Mods)
		{
			InstalledEntry installedEntry = new InstalledEntry
			{
				Key = m.Key,
				Name = m.Name,
				Version = m.Version,
				ModId = m.ModId,
				Managed = true,
				Enabled = m.Enabled,
				Record = m,
				Roots = m.Roots.ToList(),
				InstalledAt = m.InstalledAt
			};
			if (!string.IsNullOrEmpty(m.Guid))
			{
				installedEntry.Guids.Add(m.Guid);
				installedEntry.GuidVersions[m.Guid] = m.Version;
			}
			bool flag = m.Roots.Any((string r) => Rel.Under(r, "BepInEx/plugins"));
			bool flag2 = m.Roots.Any((string r) => Rel.Under(r, _g.ServerModsRel));
			bool flag3 = m.Roots.Any((string r) => Rel.Under(r, "BepInEx/patchers"));
			installedEntry.Kind = ((flag & flag2) ? EntryKind.ClientAndServer : ((!flag) ? (flag2 ? EntryKind.Server : (flag3 ? EntryKind.Patcher : EntryKind.Other)) : EntryKind.Client));
			foreach (string root in m.Roots)
			{
				hashSet.Add(root);
			}
			foreach (string file in m.Files)
			{
				hashSet.Add(file);
			}
			AddGuidsFrom(installedEntry, m.Files.Where((string f) => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select((string f) =>
			{
				string text;
				if (!m.Enabled)
				{
					text = DisabledLocation?.Invoke(m, f);
					if (text == null)
					{
						return f;
					}
				}
				else
				{
					text = f;
				}
				return text;
			}));
			list.Add(installedEntry);
		}
		ScanFolder(list, hashSet, "BepInEx/plugins", EntryKind.Client);
		ScanFolder(list, hashSet, "BepInEx/patchers", EntryKind.Patcher);
		ScanFolder(list, hashSet, _g.ServerModsRel, EntryKind.Server);
		ScanFolder(list, hashSet, "BepInEx/plugins.disabled", EntryKind.Client, "BepInEx/plugins");
		ScanFolder(list, hashSet, "BepInEx/patchers.disabled", EntryKind.Patcher, "BepInEx/patchers");
		ScanFolder(list, hashSet, _g.ServerModsRel + ".disabled", EntryKind.Server, _g.ServerModsRel);
		MergeClientServer(list);
		return list.OrderBy((InstalledEntry e) => e.Core).ThenBy((InstalledEntry e) => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
	}

	private void ScanFolder(List<InstalledEntry> entries, HashSet<string> claimed, string relDir, EntryKind kind, string enabledDir = null)
	{
		string path = _g.Abs(relDir);
		if (!Directory.Exists(path))
		{
			return;
		}
		IEnumerable<string> fileSystemEntries;
		try
		{
			fileSystemEntries = Directory.GetFileSystemEntries(path);
		}
		catch
		{
			return;
		}
		foreach (string item in fileSystemEntries)
		{
			string fileName = Path.GetFileName(item);
			string text = Rel.Combine(relDir, fileName);
			string rel = ((enabledDir != null) ? Rel.Combine(enabledDir, fileName) : text);
			if (claimed.Contains(rel))
			{
				continue;
			}
			bool flag = Directory.Exists(item);
			if ((!flag && !fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) || (flag && claimed.Any((string c) => Rel.Under(c, rel))) || (enabledDir != null && entries.Any((InstalledEntry x) => x.Roots.Contains(rel, Rel.Cmp) && x.Enabled)))
			{
				continue;
			}
			InstalledEntry installedEntry = new InstalledEntry
			{
				Key = ((enabledDir != null) ? "off:" : "local:") + rel,
				Name = fileName,
				Roots = { rel },
				Kind = kind,
				Managed = false
			};
			if (enabledDir != null)
			{
				installedEntry.Enabled = false;
				installedEntry.DisabledRoots.Add(text);
			}
			try
			{
				installedEntry.InstalledAt = (flag ? Directory.GetCreationTime(item) : File.GetCreationTime(item));
			}
			catch
			{
			}
			if ((kind == EntryKind.Client && CoreClient.Contains(fileName)) || fileName.StartsWith("sptushonka", StringComparison.OrdinalIgnoreCase) || fileName.StartsWith("spt-prepatch", StringComparison.OrdinalIgnoreCase))
			{
				installedEntry.Core = true;
				installedEntry.Notes = "Part of SPT";
			}
			string[] array = (flag ? SafeFiles(item, "*.dll") : new string[1] { item });
			if (((kind == EntryKind.Server) & flag) && !array.Any())
			{
				string text2 = Path.Combine(item, "package.json");
				if (File.Exists(text2))
				{
					ReadPackageJson(installedEntry, text2);
				}
			}
			string[] array2 = array;
			foreach (string absDll in array2)
			{
				DllInfo dllInfo = Info(absDll);
				Collect(installedEntry, dllInfo);
				foreach (PluginInfo plugin in dllInfo.Plugins)
				{
					if (!string.IsNullOrEmpty(plugin.Guid))
					{
						if (!installedEntry.Guids.Contains(plugin.Guid, StringComparer.OrdinalIgnoreCase))
						{
							installedEntry.Guids.Add(plugin.Guid);
						}
						installedEntry.GuidVersions[plugin.Guid] = plugin.Version;
						if (installedEntry.Version == null)
						{
							installedEntry.Version = plugin.Version;
							installedEntry.Name = (string.IsNullOrWhiteSpace(plugin.Name) ? installedEntry.Name : plugin.Name);
						}
					}
				}
				if (dllInfo.Kind == DllKind.ServerMod && dllInfo.Server != null)
				{
					if (dllInfo.Server.Guid != null && !installedEntry.Guids.Contains(dllInfo.Server.Guid, StringComparer.OrdinalIgnoreCase))
					{
						installedEntry.Guids.Add(dllInfo.Server.Guid);
					}
					if (dllInfo.Server.Guid != null)
					{
						installedEntry.GuidVersions[dllInfo.Server.Guid] = dllInfo.Server.Version;
					}
					InstalledEntry installedEntry2 = installedEntry;
					if (installedEntry2.Version == null)
					{
						installedEntry2.Version = dllInfo.Server.Version;
					}
					if (!string.IsNullOrWhiteSpace(dllInfo.Server.Name) && installedEntry.Name == fileName)
					{
						installedEntry.Name = dllInfo.Server.Name;
					}
				}
				if (dllInfo.Kind == DllKind.Patcher && kind == EntryKind.Client)
				{
					installedEntry.Kind = EntryKind.Patcher;
				}
			}
			if (installedEntry.Guids.Any((string g) => g.StartsWith("com.SPT.", StringComparison.OrdinalIgnoreCase) || g.StartsWith("com.spt-aki", StringComparison.OrdinalIgnoreCase) || g.StartsWith("com.sptushonka.", StringComparison.OrdinalIgnoreCase)))
			{
				installedEntry.Core = true;
				installedEntry.Notes = "Part of SPT";
			}
			entries.Add(installedEntry);
		}
	}

	private void MergeClientServer(List<InstalledEntry> entries)
	{
		bool flag = true;
		while (flag)
		{
			flag = false;
			List<InstalledEntry> list = entries.Where(Free).ToList();
			for (int i = 0; i < list.Count; i++)
			{
				if (flag)
				{
					break;
				}
				for (int j = i + 1; j < list.Count; j++)
				{
					if (flag)
					{
						break;
					}
					InstalledEntry installedEntry = list[i];
					InstalledEntry installedEntry2 = list[j];
					if (installedEntry.Enabled != installedEntry2.Enabled)
					{
						continue;
					}
					bool flag2 = IsClient(installedEntry) != IsClient(installedEntry2) || IsServer(installedEntry) != IsServer(installedEntry2);
					if ((((IsPlugin(installedEntry) && IsPlugin(installedEntry2)) || (IsPatcher(installedEntry) && IsPatcher(installedEntry2)) || (IsServer(installedEntry) && IsServer(installedEntry2))) ? SameGuidSet(installedEntry, installedEntry2) : SameGuid(installedEntry, installedEntry2)) || (flag2 && (Halves(installedEntry, installedEntry2) || (Norm(Folder(installedEntry)) == Norm(Folder(installedEntry2)) && Norm(Folder(installedEntry)).Length > 2))) || PatcherOf(installedEntry, installedEntry2) || PatcherOf(installedEntry2, installedEntry))
					{
						InstalledEntry installedEntry3;
						if (IsPlugin(installedEntry) != IsPlugin(installedEntry2))
						{
							installedEntry3 = (IsPlugin(installedEntry) ? installedEntry : installedEntry2);
						}
						else
						{
							installedEntry3 = ((IsClient(installedEntry) || !IsClient(installedEntry2)) ? installedEntry : installedEntry2);
						}
						Absorb(installedEntry3, (installedEntry3 == installedEntry) ? installedEntry2 : installedEntry);
						flag = true;
					}
				}
			}
		}
		foreach (InstalledEntry lib in entries.Where((InstalledEntry e) => Free(e) && e.Guids.Count == 0 && e.Roots.Count == 1 && e.Roots[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList())
		{
			string n = Norm(Rel.RootName(lib.Roots[0]));
			InstalledEntry installedEntry4 = (from t in entries
				where Free(t) && t != lib && t.Enabled == lib.Enabled && t.Guids.Count > 0
				select (t: t, f: Norm(Folder(t))) into x
				where x.f.Length > 3 && n.StartsWith(x.f) && n != x.f
				orderby x.f.Length descending
				select x.t).FirstOrDefault();
			if (installedEntry4 != null)
			{
				Absorb(installedEntry4, lib);
			}
		}
		void Absorb(InstalledEntry into, InstalledEntry from)
		{
			if (SameGuidSet(into, from) && ((IsServer(into) && IsServer(from)) || (IsPlugin(into) && IsPlugin(from)) || (IsPatcher(into) && IsPatcher(from))))
			{
				string text = string.Join(", ", (from.DisabledRoots.Count > 0) ? from.DisabledRoots : from.Roots).Replace('/', '\\');
				into.Notes = ((into.Notes != null) ? (into.Notes + " · ") : "") + "Duplicate copy also in " + text;
				into.DuplicateRoots.AddRange(((from.DisabledRoots.Count > 0) ? from.DisabledRoots : from.Roots).Where((string r) => !into.DuplicateRoots.Contains(r, Rel.Cmp)));
			}
			into.Roots.AddRange(from.Roots.Where((string r) => !into.Roots.Contains(r, Rel.Cmp)));
			into.DisabledRoots.AddRange(from.DisabledRoots.Where((string r) => !into.DisabledRoots.Contains(r, Rel.Cmp)));
			if (from.InstalledAt > into.InstalledAt)
			{
				into.InstalledAt = from.InstalledAt;
			}
			foreach (string item in from.Guids.Where((string g) => !into.Guids.Contains(g, StringComparer.OrdinalIgnoreCase)))
			{
				into.Guids.Add(item);
			}
			foreach (KeyValuePair<string, string> guidVersion in from.GuidVersions)
			{
				into.GuidVersions.TryAdd(guidVersion.Key, guidVersion.Value);
			}
			InstalledEntry installedEntry5 = into;
			if (installedEntry5.Version == null)
			{
				installedEntry5.Version = from.Version;
			}
			foreach (string pluginName in from.PluginNames)
			{
				if (!into.PluginNames.Contains(pluginName))
				{
					into.PluginNames.Add(pluginName);
				}
			}
			foreach (DependencyInfo d in from.Dependencies)
			{
				if (!into.Dependencies.Any((DependencyInfo x) => x.Guid == d.Guid))
				{
					into.Dependencies.Add(d);
				}
			}
			foreach (string @namespace in from.Namespaces)
			{
				if (!into.Namespaces.Contains(@namespace))
				{
					into.Namespaces.Add(@namespace);
				}
			}
			foreach (string assembly in from.Assemblies)
			{
				if (!into.Assemblies.Contains(assembly, StringComparer.OrdinalIgnoreCase))
				{
					into.Assemblies.Add(assembly);
				}
			}
			into.OldBepInEx |= from.OldBepInEx;
			into.IncompatibleWith.UnionWith(from.IncompatibleWith);
			into.SptRanges.AddRange(from.SptRanges.Where((string r) => !into.SptRanges.Contains(r)));
			foreach (string serverRef in from.ServerRefs)
			{
				if (!into.ServerRefs.Contains(serverRef, StringComparer.OrdinalIgnoreCase))
				{
					into.ServerRefs.Add(serverRef);
				}
			}
			if (from.Notes != null)
			{
				string notes = into.Notes;
				if (notes == null || !notes.Contains(from.Notes))
				{
					into.Notes = ((into.Notes != null) ? (into.Notes + " · ") : "") + from.Notes;
				}
			}
			bool flag3 = IsClient(into);
			bool flag4 = IsServer(into);
			into.Kind = ((flag3 & flag4) ? EntryKind.ClientAndServer : (flag4 ? EntryKind.Server : into.Kind));
			into.Key = (into.Enabled ? "local:" : "off:") + string.Join("+", into.Roots);
			entries.Remove(from);
		}
		static string Core(string s)
		{
			string text = Norm(s);
			string[] array = new string[7] { "prepatcher", "prepatch", "preloader", "patcher", "patch", "plugin", "client" };
			foreach (string oldValue in array)
			{
				text = text.Replace(oldValue, "");
			}
			return text;
		}
		static string Folder(InstalledEntry e)
		{
			return Rel.RootName(e.Roots.FirstOrDefault() ?? "");
		}
		static bool Free(InstalledEntry e)
		{
			if (!e.Managed)
			{
				return !e.Core;
			}
			return false;
		}
		static bool Halves(InstalledEntry a, InstalledEntry b)
		{
			return a.Guids.Any((string x) => b.Guids.Any((string y) => x.StartsWith(y + ".", StringComparison.OrdinalIgnoreCase) || y.StartsWith(x + ".", StringComparison.OrdinalIgnoreCase)));
		}
		static bool IsClient(InstalledEntry e)
		{
			return e.Roots.Any((string r) => Rel.Under(r, "BepInEx/plugins") || Rel.Under(r, "BepInEx/patchers"));
		}
		static bool IsPatcher(InstalledEntry e)
		{
			return e.Roots.Any((string r) => Rel.Under(r, "BepInEx/patchers"));
		}
		static bool IsPlugin(InstalledEntry e)
		{
			return e.Roots.Any((string r) => Rel.Under(r, "BepInEx/plugins"));
		}
		bool IsServer(InstalledEntry e)
		{
			return e.Roots.Any((string r) => Rel.Under(r, _g.ServerModsRel));
		}
		static string Norm(string s)
		{
			return new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
		}
		static bool PatcherOf(InstalledEntry pat, InstalledEntry plug)
		{
			if (!IsPatcher(pat) || IsPlugin(pat) || !IsPlugin(plug))
			{
				return false;
			}
			if (pat.Guids.Any((string a) => plug.Guids.Any((string b) => Core(a) == Core(b) && Core(a).Length > 4)))
			{
				return true;
			}
			List<string> source = (from c in pat.PluginNames.Append(pat.Name).Append(Folder(pat)).Select(Core)
				where c.Length > 4
				select c).ToList();
			List<string> list2 = plug.PluginNames.Append(plug.Name).Concat(plug.Roots.Select((string r) => Rel.RootName(r))).Select(Core)
				.ToList();
			return source.Any(list2.Contains);
		}
		static bool SameGuid(InstalledEntry a, InstalledEntry b)
		{
			return a.Guids.Any((string x) => b.Guids.Contains(x, StringComparer.OrdinalIgnoreCase));
		}
		static bool SameGuidSet(InstalledEntry a, InstalledEntry b)
		{
			if (!Sub(a, b))
			{
				return Sub(b, a);
			}
			return true;
		}
		static bool Sub(InstalledEntry a, InstalledEntry b)
		{
			if (a.Guids.Count > 0)
			{
				return a.Guids.All((string x) => b.Guids.Contains(x, StringComparer.OrdinalIgnoreCase));
			}
			return false;
		}
	}

	private static void ReadPackageJson(InstalledEntry e, string pkg)
	{
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(pkg), new JsonDocumentOptions
			{
				CommentHandling = JsonCommentHandling.Skip,
				AllowTrailingCommas = true
			});
			JsonElement rootElement = jsonDocument.RootElement;
			if (rootElement.TryGetProperty("name", out var value) && value.ValueKind == JsonValueKind.String)
			{
				e.Name = value.GetString();
			}
			if (rootElement.TryGetProperty("version", out var value2) && value2.ValueKind == JsonValueKind.String)
			{
				e.Version = value2.GetString();
			}
			if (rootElement.TryGetProperty("author", out var value3) && value3.ValueKind == JsonValueKind.String)
			{
				e.Author = value3.GetString();
			}
			e.Notes = "Server mod in the old format (SPT 3.x) – does not run on SPT 4";
		}
		catch
		{
		}
	}

	private void AddGuidsFrom(InstalledEntry e, IEnumerable<string> relDlls)
	{
		foreach (string relDll in relDlls)
		{
			string text = _g.Abs(relDll);
			if (!File.Exists(text))
			{
				continue;
			}
			DllInfo dllInfo = Info(text);
			Collect(e, dllInfo);
			foreach (PluginInfo item in dllInfo.Plugins.Where((PluginInfo p) => !string.IsNullOrEmpty(p.Guid)))
			{
				if (!e.Guids.Contains(item.Guid, StringComparer.OrdinalIgnoreCase))
				{
					e.Guids.Add(item.Guid);
				}
				e.GuidVersions[item.Guid] = item.Version;
			}
			if (dllInfo.Server?.Guid != null)
			{
				if (!e.Guids.Contains(dllInfo.Server.Guid, StringComparer.OrdinalIgnoreCase))
				{
					e.Guids.Add(dllInfo.Server.Guid);
				}
				e.GuidVersions[dllInfo.Server.Guid] = dllInfo.Server.Version;
			}
		}
	}

	private static void Collect(InstalledEntry e, DllInfo info)
	{
		foreach (PluginInfo plugin in info.Plugins)
		{
			if (!string.IsNullOrWhiteSpace(plugin.Name) && !e.PluginNames.Contains(plugin.Name))
			{
				e.PluginNames.Add(plugin.Name);
			}
		}
		if (info.Server?.SptRange != null && !e.SptRanges.Contains(info.Server.SptRange))
		{
			e.SptRanges.Add(info.Server.SptRange);
		}
		e.IncompatibleWith.UnionWith(info.Incompatible);
		if (info.Plugins.Count > 0 && info.References.Any((string r) => r.Equals("BepInEx", StringComparison.OrdinalIgnoreCase)))
		{
			e.OldBepInEx = true;
		}
		if (info.Server?.Name != null && !e.PluginNames.Contains(info.Server.Name))
		{
			e.PluginNames.Add(info.Server.Name);
		}
		foreach (DependencyInfo d in info.Dependencies)
		{
			if (!e.Dependencies.Any((DependencyInfo x) => x.Guid == d.Guid))
			{
				e.Dependencies.Add(d);
			}
		}
		foreach (string @namespace in info.Namespaces)
		{
			if (!e.Namespaces.Contains(@namespace))
			{
				e.Namespaces.Add(@namespace);
			}
		}
		if (!string.IsNullOrEmpty(info.AssemblyName) && !e.Assemblies.Contains(info.AssemblyName, StringComparer.OrdinalIgnoreCase))
		{
			e.Assemblies.Add(info.AssemblyName);
		}
		if (!info.References.Any((string r) => r.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}
		foreach (string reference in info.References)
		{
			if (!e.ServerRefs.Contains(reference, StringComparer.OrdinalIgnoreCase))
			{
				e.ServerRefs.Add(reference);
			}
		}
	}

	public DllInfo Info(string absDll)
	{
		try
		{
			DateTime lastWriteTimeUtc = File.GetLastWriteTimeUtc(absDll);
			if (_cache.TryGetValue(absDll, out var value) && value.Item1 == lastWriteTimeUtc)
			{
				return value.Item2;
			}
			DllInfo dllInfo = DllInspector.Inspect(absDll);
			_cache[absDll] = (lastWriteTimeUtc, dllInfo);
			return dllInfo;
		}
		catch
		{
			return new DllInfo();
		}
	}

	private static string[] SafeFiles(string dir, string pattern)
	{
		try
		{
			return Directory.GetFiles(dir, pattern, SearchOption.AllDirectories);
		}
		catch
		{
			return Array.Empty<string>();
		}
	}

	public static List<string> FilesUnder(GameInfo g, IEnumerable<string> roots)
	{
		List<string> list = new List<string>();
		foreach (string root in roots)
		{
			string text = g.Abs(root);
			if (File.Exists(text))
			{
				list.Add(Rel.Norm(root));
			}
			else if (Directory.Exists(text))
			{
				string[] array = SafeFiles(text, "*");
				foreach (string path in array)
				{
					list.Add(Rel.Norm(Path.GetRelativePath(g.Root, path)));
				}
			}
		}
		return list;
	}
}

public enum EntryKind
{
	Client,
	Server,
	Patcher,
	ClientAndServer,
	Other
}

public class InstalledEntry
{
	public string Key;

	public string Name;

	public string Version;

	public string Author;

	public List<string> Guids = new List<string>();

	public Dictionary<string, string> GuidVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	public List<string> Roots = new List<string>();

	public List<string> DisabledRoots = new List<string>();

	public DateTime? InstalledAt;

	public List<string> PluginNames = new List<string>();

	public List<DependencyInfo> Dependencies = new List<DependencyInfo>();

	public List<string> Namespaces = new List<string>();

	public List<Problem> Problems = new List<Problem>();

	public List<string> DuplicateRoots = new List<string>();

	public List<string> Assemblies = new List<string>();

	public List<string> ServerRefs = new List<string>();

	/// <summary>SPT versions its server part accepts.</summary>
	public List<string> SptRanges = new List<string>();

	/// <summary>GUIDs of mods its client part refuses to run with.</summary>
	public HashSet<string> IncompatibleWith = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	/// <summary>Its client part is built for BepInEx 5 (SPT 4 and older).</summary>
	public bool OldBepInEx;

	public EntryKind Kind;

	public bool Managed;

	public bool Enabled = true;

	public bool Core;

	public int ModId;

	public string Notes;

	public ManagedMod Record;

	public ApiUpdate Update;

	public bool Incompatible;

	public string SpModName;

	public string KindText => Kind switch
	{
		EntryKind.Client => "Client", 
		EntryKind.Server => "Server", 
		EntryKind.Patcher => "Patcher", 
		EntryKind.ClientAndServer => "Client + Server", 
		_ => "Other", 
	};
}
