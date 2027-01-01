// ModStash 3.8.12
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
using System;

namespace SptModManager.Core;

public static class Doctor
{
	private static readonly Regex NotLoadedRx = new Regex("(?:Could not load|Skipping) \\[(.+?)(?: [\\d\\.]+)?\\] (?:because )?(.*)$", RegexOptions.Compiled);

	private static readonly Regex ErrorRx = new Regex("^\\[(Error|Fatal)\\s*:\\s*(.+?)\\] (.*)$", RegexOptions.Compiled);

	private static readonly Regex BundleRx = new Regex("(Unable to open archive file|Failed to read data for the AssetBundle|another AssetBundle with the same files is already loaded|Failed to load AssetBundle|AssetBundle .* could not be loaded)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

	private static readonly Regex PluginFolderRx = new Regex("plugins(?:\\.disabled)?[\\\\/]+([^\\\\/]+)[\\\\/]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

	private static readonly Regex ServerModRx = new Regex("user[\\\\/]+mods(?:\\.disabled)?[\\\\/]+([^\\\\/]+)[\\\\/]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

	private static readonly Regex BundleNameRx = new Regex("AssetBundle '([^']+)'", RegexOptions.Compiled);

	private static readonly Regex ExceptionStart = new Regex("^([\\w\\.]*Exception)(?:: (.*))?$", RegexOptions.Compiled);

	private static readonly Regex MonoFrame = new Regex("^\\s*at (?:\\(wrapper [^)]*\\) )?([\\w\\.\\+`<>]+)\\.[\\w<>`]+\\s*[\\(\\[]", RegexOptions.Compiled);

	private static readonly Regex UnityFrame = new Regex("^([\\w\\.\\+`<>]+):[\\w<>`\\.]+\\s*\\(", RegexOptions.Compiled);

	private static readonly Regex PerfRx = new Regex("^\\s{2,}(.+?)\\s{2,}([\\d\\.]+)\\s+([\\d\\.]+) ms\\s+(\\d+)\\s+(\\d+)\\s*$", RegexOptions.Compiled);

	private static readonly Regex SlowLoadRx = new Regex("^\\s+([\\d\\.]+) s\\s{2}(.+)$", RegexOptions.Compiled);

	private static readonly Regex Digits = new Regex("\\d+", RegexOptions.Compiled);

	private static readonly string[] NotModNamespaces = new string[19]
	{
		"EFT", "UnityEngine", "Unity", "BepInEx", "HarmonyLib", "SPT", "Comfort", "Newtonsoft", "TMPro", "MonoMod",
		"Mono", "JetBrains", "Sirenix", "Diz", "Audio", "Bsg", "Systems", "Cysharp", "DG"
	};

	private static readonly ConcurrentDictionary<string, (DateTime, long, string)> BundleCache = new ConcurrentDictionary<string, (DateTime, long, string)>();

	public static string PlayerLogPath()
	{
		InlineArray6<string> buffer = default;
		buffer[0] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		buffer[1] = "AppData";
		buffer[2] = "LocalLow";
		buffer[3] = "Battlestate Games";
		buffer[4] = "EscapeFromTarkov";
		buffer[5] = "Player.log";
		return Path.Combine(buffer);
	}

	/// <summary>Mods the server or BepInEx will refuse because of the version they were made for.</summary>
	private static void CheckVersions(GameInfo g, List<InstalledEntry> entries)
	{
		bool il2cpp = File.Exists(Path.Combine(g.Root, "GameAssembly.dll"));
		Dictionary<string, string> have = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry e in entries.Where((InstalledEntry x) => x.Enabled))
		{
			foreach (KeyValuePair<string, string> v in e.GuidVersions)
			{
				have.TryAdd(v.Key, v.Value);
			}
		}
		foreach (InstalledEntry e in entries.Where((InstalledEntry x) => x.Enabled && !x.Core))
		{
			string range = string.IsNullOrEmpty(g.SptVersion) ? null : e.SptRanges.FirstOrDefault((string r) => !VersionUtil.Satisfies(r, g.SptVersion));
			if (range != null)
			{
				e.Problems.Add(new Problem
				{
					Severity = "error",
					Source = "Files",
					Title = "Stops ALL server mods: made for SPT " + range,
					Detail = $"The server part of {e.Name} only accepts SPT {range}, you have {g.SptVersion}. The SPT server then loads no server mods at all, not only this one.",
					Fix = "Update it, or disable it until there is a version for your SPT."
				});
			}
			if (il2cpp && e.OldBepInEx)
			{
				e.Problems.Add(new Problem
				{
					Severity = "error",
					Source = "Files",
					Title = "Will not load: this file is for SPT 4",
					Detail = $"The client part of {e.Name} is built for BepInEx 5 (SPT 4 and older). SPT 5 uses BepInEx 6 and skips it.",
					Fix = "Reinstall it. If the message stays, there is no file for SPT 5 yet."
				});
			}
			List<InstalledEntry> clash = entries.Where((InstalledEntry o) => o != e && o.Enabled && o.Guids.Any(e.IncompatibleWith.Contains)).ToList();
			if (clash.Count > 0)
			{
				string names = string.Join(" and ", clash.Select((InstalledEntry o) => o.Name));
				e.Problems.Add(new Problem
				{
					Severity = "error",
					Source = "Files",
					Title = "Will not load together with " + names,
					Detail = $"{e.Name} says that it does not work with {names}. BepInEx skips {e.Name} while that is enabled.",
					Fix = $"Disable {names}, or {e.Name}."
				});
			}
			foreach (DependencyInfo d in e.Dependencies.Where((DependencyInfo x) => x.Hard && !string.IsNullOrWhiteSpace(x.VersionRange)))
			{
				if (have.TryGetValue(d.Guid, out string version) && !string.IsNullOrEmpty(version) && !VersionUtil.Satisfies(d.VersionRange, version))
				{
					bool spt = d.Guid.StartsWith("com.sptushonka.", StringComparison.OrdinalIgnoreCase);
					e.Problems.Add(new Problem
					{
						Severity = "error",
						Source = "Files",
						Title = "Will not load: needs " + (spt ? "SPT" : d.Guid) + " " + d.VersionRange,
						Detail = $"{e.Name} only accepts {(spt ? "SPT" : d.Guid)} {d.VersionRange}, you have {version}. BepInEx skips it; other mods are not affected.",
						Fix = "Update it, or wait for a version that fits."
					});
				}
			}
		}
	}

	public static DoctorSummary Run(GameInfo g, List<InstalledEntry> entries)
	{
		DoctorSummary doctorSummary = new DoctorSummary();
		foreach (InstalledEntry entry in entries)
		{
			entry.Problems = new List<Problem>();
		}
		Dictionary<string, InstalledEntry> dictionary = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item in entries.OrderByDescending((InstalledEntry installedEntry9) => installedEntry9.Enabled))
		{
			foreach (string guid in item.Guids)
			{
				dictionary.TryAdd(guid, item);
			}
		}
		Dictionary<string, InstalledEntry> dictionary2 = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item2 in entries.OrderByDescending((InstalledEntry installedEntry9) => installedEntry9.Enabled))
		{
			foreach (string pluginName in item2.PluginNames)
			{
				dictionary2.TryAdd(pluginName, item2);
			}
			dictionary2.TryAdd(item2.Name ?? "", item2);
			foreach (string item3 in item2.Roots.Concat(item2.DisabledRoots))
			{
				dictionary2.TryAdd(Rel.RootName(item3), item2);
			}
		}
		Dictionary<string, InstalledEntry> dictionary3 = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item4 in entries.OrderByDescending((InstalledEntry installedEntry9) => installedEntry9.Enabled))
		{
			foreach (string item5 in item4.Roots.Concat(item4.DisabledRoots))
			{
				dictionary3.TryAdd(Path.GetFileName(item5), item4);
			}
		}
		List<(string, InstalledEntry)> list = new List<(string, InstalledEntry)>();
		foreach (InstalledEntry item6 in entries.Where((InstalledEntry installedEntry9) => !installedEntry9.Core))
		{
			foreach (string @namespace in item6.Namespaces)
			{
				if (!NotModNamespaces.Contains(@namespace.Split('.')[0]))
				{
					list.Add((@namespace, item6));
				}
			}
		}
		HashSet<string> shared = new HashSet<string>(list.GroupBy(((string ns, InstalledEntry e) x) => x.ns).Where((IGrouping<string, (string ns, InstalledEntry e)> gr) => gr.Select(((string ns, InstalledEntry e) x) => x.e).Distinct().Count() > 1).Select((IGrouping<string, (string ns, InstalledEntry e)> gr) => gr.Key));
		list = list.Where(((string ns, InstalledEntry e) x) => !shared.Contains(x.ns)).OrderByDescending(((string ns, InstalledEntry e) x) => x.ns.Length).ToList();
		HashSet<string> hashSet = new HashSet<string>(entries.Where((InstalledEntry installedEntry9) => installedEntry9.Enabled).SelectMany((InstalledEntry installedEntry9) => installedEntry9.Guids), StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item7 in entries.Where((InstalledEntry installedEntry9) => installedEntry9.Enabled && !installedEntry9.Core))
		{
			foreach (DependencyInfo item8 in item7.Dependencies.Where((DependencyInfo d) => d.Hard))
			{
				if (!hashSet.Contains(item8.Guid) && !item8.Guid.StartsWith("com.SPT.", StringComparison.OrdinalIgnoreCase) && !item8.Guid.StartsWith("com.spt-aki.", StringComparison.OrdinalIgnoreCase) && !item8.Guid.StartsWith("com.sptushonka.", StringComparison.OrdinalIgnoreCase))
				{
					if (dictionary.TryGetValue(item8.Guid, out var value))
					{
						Add(item7, new Problem
						{
							Severity = "error",
							Source = "Files",
							Title = "Needs " + value.Name + " – it is disabled",
							Detail = $"{item7.Name} requires {item8.Guid}{((item8.VersionRange != null) ? (" " + item8.VersionRange) : "")}. BepInEx will not load it while that mod is off.",
							Fix = "Enable it.",
							Action = "enable",
							ActionArg = value.Key,
							ActionLabel = "Enable " + value.Name
						});
					}
					else
					{
						Add(item7, new Problem
						{
							Severity = "error",
							Source = "Files",
							Title = "Needs " + item8.Guid + " – not installed",
							Detail = $"{item7.Name} requires the mod with the ID {item8.Guid}{((item8.VersionRange != null) ? (" (" + item8.VersionRange + ")") : "")}. BepInEx will skip {item7.Name} without it.",
							Fix = "Install it from sp-mod.com.",
							Action = "install-guid",
							ActionArg = item8.Guid,
							ActionLabel = "Find & install"
						});
					}
				}
			}
		}
		CheckVersions(g, entries);
		HashSet<string> hashSet2 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		try
		{
			string value2 = Path.Combine(g.ServerRoot, "user") + Path.DirectorySeparatorChar;
			foreach (string item9 in Directory.EnumerateFiles(g.ServerRoot, "*.dll", SearchOption.AllDirectories))
			{
				if (!item9.StartsWith(value2, StringComparison.OrdinalIgnoreCase))
				{
					hashSet2.Add(Path.GetFileNameWithoutExtension(item9));
				}
			}
		}
		catch
		{
		}
		foreach (InstalledEntry item10 in entries.Where((InstalledEntry installedEntry9) => installedEntry9.Enabled))
		{
			foreach (string assembly in item10.Assemblies)
			{
				hashSet2.Add(assembly);
			}
		}
		Dictionary<string, InstalledEntry> dictionary4 = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item11 in entries.Where((InstalledEntry installedEntry9) => !installedEntry9.Enabled))
		{
			foreach (string assembly2 in item11.Assemblies)
			{
				dictionary4.TryAdd(assembly2, item11);
			}
		}
		foreach (InstalledEntry item12 in entries.Where((InstalledEntry installedEntry9) => installedEntry9.Enabled && !installedEntry9.Core && installedEntry9.ServerRefs.Count > 0))
		{
			foreach (string serverRef in item12.ServerRefs)
			{
				if (!hashSet2.Contains(serverRef) && !IsFramework(serverRef))
				{
					if (dictionary4.TryGetValue(serverRef, out var value3))
					{
						Add(item12, new Problem
						{
							Severity = "error",
							Source = "Files",
							Title = "Needs " + value3.Name + " – it is disabled (server won't start)",
							Detail = $"Its server part uses {serverRef}.dll from {value3.Name}. Without it the SPT server stops at start with \"Could not load file or assembly '{serverRef}'\".",
							Fix = $"Enable {value3.Name}, or disable {item12.Name} too.",
							Action = "enable",
							ActionArg = value3.Key,
							ActionLabel = "Enable " + value3.Name
						});
					}
					else
					{
						Add(item12, new Problem
						{
							Severity = "warn",
							Source = "Files",
							Title = "Needs " + serverRef + ".dll – not found",
							Detail = $"Its server part uses {serverRef}.dll, which neither SPT nor an enabled mod seems to have. If the server stops with \"Could not load file or assembly '{serverRef}'\", this is why.",
							Fix = "Install the mod it needs (see its mod page), or disable this one."
						});
					}
				}
			}
		}
		foreach (InstalledEntry item13 in entries.Where((InstalledEntry installedEntry9) => !installedEntry9.Enabled && installedEntry9.Record != null))
		{
			foreach (string item14 in item13.Record.Roots.Where((string r) => (Rel.Under(r, g.ServerModsRel) || Rel.Under(r, "BepInEx/plugins")) && Directory.Exists(g.Abs(r))))
			{
				try
				{
					if (Directory.EnumerateFiles(g.Abs(item14), "*.dll", SearchOption.AllDirectories).Any())
					{
						continue;
					}
				}
				catch
				{
					continue;
				}
				int num;
				try
				{
					num = Directory.GetFiles(g.Abs(item14), "*", SearchOption.AllDirectories).Length;
				}
				catch
				{
					continue;
				}
				if (num != 0)
				{
					bool flag = Rel.Under(item14, g.ServerModsRel);
					Add(item13, new Problem
					{
						Severity = (flag ? "error" : "warn"),
						Source = "Files",
						Title = $"Disabled, but {num} file{((num == 1) ? "" : "s")} left in {Path.GetFileName(item14)}",
						Detail = item14.Replace('/', '\\') + " still has files (usually settings or caches the mod wrote while it ran)." + (flag ? " The SPT server sees the folder without a DLL and logs \"No Assemblies found\"." : ""),
						Fix = "Move them to the disabled copy – they come back when you enable the mod.",
						Action = "tidy",
						ActionArg = item13.Key,
						ActionLabel = "Move them"
					});
				}
			}
		}
		HashSet<string> hashSet3 = new HashSet<string>(entries.Where((InstalledEntry installedEntry9) => installedEntry9.Record != null && !installedEntry9.Enabled).SelectMany((InstalledEntry installedEntry9) => installedEntry9.Record.Roots), Rel.Cmp);
		try
		{
			string[] directories = Directory.GetDirectories(g.Abs(g.ServerModsRel));
			foreach (string text in directories)
			{
				string fileName = Path.GetFileName(text);
				string root = Rel.Combine(g.ServerModsRel, fileName);
				string twin = Rel.Combine(g.ServerModsRel + ".disabled", fileName);
				if (hashSet3.Contains(root) || !Directory.Exists(g.Abs(twin)))
				{
					continue;
				}
				string[] files;
				try
				{
					files = Directory.GetFiles(text, "*", SearchOption.AllDirectories);
				}
				catch
				{
					continue;
				}
				if (files.Length != 0 && !TopDlls(text))
				{
					InstalledEntry installedEntry = entries.FirstOrDefault((InstalledEntry installedEntry9) => !installedEntry9.Enabled && (installedEntry9.DisabledRoots.Contains(twin, Rel.Cmp) || (installedEntry9.Record?.Roots.Contains(root, Rel.Cmp) ?? false))) ?? entries.FirstOrDefault((InstalledEntry installedEntry9) => installedEntry9.Roots.Contains(root, Rel.Cmp));
					if (installedEntry == null)
					{
						doctorSummary.Unassigned.Add("Left-over folder: " + root);
						continue;
					}
					Add(installedEntry, new Problem
					{
						Severity = "error",
						Source = "Files",
						Title = $"{files.Length} file{((files.Length == 1) ? "" : "s")} left in user\\mods\\{fileName}",
						Detail = "The mod is in mods.disabled, but " + root.Replace('/', '\\') + " still has files (settings or data it wrote). The SPT server sees a folder without DLL and logs \"No Assemblies found\".",
						Fix = "Move them into the disabled copy – they come back when you enable the mod.",
						Action = "tidy-folder",
						ActionArg = root,
						ActionLabel = "Move them"
					});
				}
			}
		}
		catch
		{
		}
		try
		{
			string path = Path.Combine(g.ServerRoot, "user", "logs");
			FileInfo fileInfo = (Directory.Exists(path) ? (from f in new DirectoryInfo(path).GetFiles("*.log", SearchOption.AllDirectories)
				orderby f.LastWriteTimeUtc descending
				select f).FirstOrDefault() : null);
			if (fileInfo != null)
			{
				doctorSummary.ServerLogTime = fileInfo.LastWriteTime;
				Regex regex = new Regex("No Assemblies found in path: (.+?)\\s*$");
				foreach (string item15 in ReadLines(fileInfo.FullName))
				{
					Match match = regex.Match(item15);
					if (!match.Success)
					{
						continue;
					}
					string name = Path.GetFileName(match.Groups[1].Value.Trim().TrimEnd(new char[2] { '\\', '/' }));
					string root2 = Rel.Combine(g.ServerModsRel, name);
					string text2 = g.Abs(root2);
					if (!Directory.Exists(text2) || TopDlls(text2))
					{
						continue;
					}
					try
					{
						if (!Directory.EnumerateFiles(text2, "*", SearchOption.AllDirectories).Any())
						{
							continue;
						}
					}
					catch
					{
						continue;
					}
					if (!entries.Any((InstalledEntry installedEntry9) => installedEntry9.Problems.Any((Problem p) =>
					{
						if (!(p.ActionArg == root2))
						{
							string actionArg = p.ActionArg;
							if (actionArg == null || !actionArg.EndsWith("|" + root2))
							{
								return p.Title.Contains(name);
							}
						}
						return true;
					})))
					{
						string twin2 = Rel.Combine(g.ServerModsRel + ".disabled", name);
						InstalledEntry installedEntry2 = entries.FirstOrDefault((InstalledEntry installedEntry9) => installedEntry9.Roots.Contains(root2, Rel.Cmp) || installedEntry9.DisabledRoots.Contains(twin2, Rel.Cmp) || (installedEntry9.Record?.Roots.Contains(root2, Rel.Cmp) ?? false));
						if (installedEntry2 == null)
						{
							doctorSummary.Unassigned.Add("No Assemblies found: " + root2);
							continue;
						}
						bool flag2 = Directory.Exists(g.Abs(twin2));
						Add(installedEntry2, new Problem
						{
							Severity = "error",
							Source = "Log",
							Title = "Server: no DLL in user\\mods\\" + name,
							Detail = "The last server start logged \"No Assemblies found in path\" for this folder." + (flag2 ? " The mod itself is in mods.disabled – these are files left behind." : ""),
							Fix = (flag2 ? "Move them into the disabled copy." : "Remove the folder (into the backup), or reinstall the mod."),
							Action = (flag2 ? "tidy-folder" : "remove-folder"),
							ActionArg = (flag2 ? root2 : (installedEntry2.Key + "|" + root2)),
							ActionLabel = (flag2 ? "Move them" : "Remove folder")
						});
					}
				}
			}
		}
		catch
		{
		}
		foreach (InstalledEntry item16 in entries.Where((InstalledEntry installedEntry9) => !installedEntry9.Core))
		{
			string notes = item16.Notes;
			if (notes != null && notes.Contains("old format") && item16.Enabled)
			{
				Add(item16, new Problem
				{
					Severity = "error",
					Source = "Files",
					Title = "Old server mod format (SPT 3.x)",
					Detail = "This server mod uses the SPT 3 format (package.json, no DLL). The SPT 4 server logs \"No Assemblies found\" for it and does not load it.",
					Fix = ((item16.Update != null) ? "Update it." : "Look for a version for SPT 4 or remove it."),
					Action = ((item16.Update != null) ? "update" : "disable"),
					ActionArg = item16.Key,
					ActionLabel = ((item16.Update != null) ? "Update" : "Disable")
				});
			}
			if (item16.Enabled)
			{
				string notes2 = item16.Notes;
				if (notes2 == null || !notes2.Contains("old format"))
				{
					foreach (string root3 in item16.Roots.Where((string r) => Rel.Under(r, g.ServerModsRel) && Directory.Exists(g.Abs(r))))
					{
						string[] files2;
						try
						{
							files2 = Directory.GetFiles(g.Abs(root3), "*", SearchOption.AllDirectories);
						}
						catch
						{
							continue;
						}
						if (TopDlls(g.Abs(root3)) || Directory.Exists(g.Abs(Rel.Combine(g.ServerModsRel + ".disabled", Path.GetFileName(root3)))))
						{
							continue;
						}
						List<string> list2 = files2.Where((string f) => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList();
						if (list2.Count > 0)
						{
							Add(item16, new Problem
							{
								Severity = "error",
								Source = "Files",
								Title = "DLL one folder too deep: " + Path.GetFileName(root3),
								Detail = $"The SPT server only looks for DLLs directly in {root3.Replace('/', '\\')}, but they are in a subfolder ({Path.GetRelativePath(g.Abs(root3), list2[0]).Replace('/', '\\')}). It logs \"No Assemblies found\" and loads nothing.",
								Fix = "Reinstall the mod (the manager puts it in the right place), or move the contents of that subfolder up one level."
							});
							continue;
						}
						bool flag3 = files2.Any((string f) => Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase));
						List<string> list3 = files2.Select((string f) => Path.GetRelativePath(g.Abs(root3), f).Replace('/', '\\')).Take(6).ToList();
						Add(item16, new Problem
						{
							Severity = "error",
							Source = "Files",
							Title = (flag3 ? ("Old SPT 3 server part: " + Path.GetFileName(root3)) : ("Server folder without a DLL: " + Path.GetFileName(root3))),
							Detail = root3.Replace('/', '\\') + " has no .dll, so the SPT 4 server logs \"No Assemblies found\" for it and loads nothing from it. " + ((files2.Length == 0) ? "The folder is empty." : ("It only contains: " + string.Join(", ", list3) + ((files2.Length > list3.Count) ? $" … ({files2.Length} files)" : "") + ".")) + (flag3 ? " That is the SPT 3 format." : " Usually a leftover of an older version (settings only) or an incomplete install."),
							Fix = "Remove the folder (it goes into the backup and can be restored), or reinstall / update the mod.",
							Action = "remove-folder",
							ActionArg = item16.Key + "|" + root3,
							ActionLabel = "Remove folder"
						});
					}
				}
			}
			foreach (string duplicateRoot in item16.DuplicateRoots)
			{
				Add(item16, new Problem
				{
					Severity = (item16.Enabled ? "error" : "warn"),
					Source = "Files",
					Title = "Duplicate copy",
					Detail = "The same mod is also in " + duplicateRoot.Replace('/', '\\') + "." + (item16.Enabled ? " Both copies are loaded – that causes errors." : " Harmless while disabled, but enabling it would load both."),
					Fix = "Remove the extra copy (it goes into the backup).",
					Action = "remove-dup",
					ActionArg = item16.Key + "|" + duplicateRoot,
					ActionLabel = "Remove copy"
				});
			}
		}
		Dictionary<string, List<InstalledEntry>> dictionary5 = new Dictionary<string, List<InstalledEntry>>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item17 in entries.Where((InstalledEntry installedEntry9) => installedEntry9.Enabled && !installedEntry9.Core))
		{
			foreach (string item18 in item17.Roots.Where((string r) => Rel.Under(r, g.ServerModsRel)))
			{
				string path2 = g.Abs(item18);
				string text3 = Path.Combine(path2, "bundles.json");
				if (!File.Exists(text3))
				{
					continue;
				}
				List<string> list4;
				try
				{
					list4 = ReadBundleKeys(text3);
				}
				catch
				{
					continue;
				}
				int num3 = 0;
				int num4 = 0;
				List<string> list5 = new List<string>();
				foreach (string item19 in list4)
				{
					if (!dictionary5.TryGetValue(item19, out var value4))
					{
						List<InstalledEntry> list6 = (dictionary5[item19] = new List<InstalledEntry>());
						value4 = list6;
					}
					if (!value4.Contains(item17))
					{
						value4.Add(item17);
					}
					string text4 = CheckBundle(Path.Combine(path2, "bundles", item19.Replace('/', Path.DirectorySeparatorChar)));
					if (text4 == "missing")
					{
						num3++;
						if (list5.Count < 3)
						{
							list5.Add(item19);
						}
					}
					else if (text4 != null)
					{
						num4++;
						if (list5.Count < 3)
						{
							list5.Add(item19 + " (" + text4 + ")");
						}
					}
				}
				if (num3 > 0 || num4 > 0)
				{
					Add(item17, new Problem
					{
						Severity = "error",
						Source = "Files",
						Count = num3 + num4,
						Title = $"{((num4 > 0) ? (num4 + " damaged") : "")}{((num4 > 0 && num3 > 0) ? ", " : "")}{((num3 > 0) ? (num3 + " missing") : "")} asset bundle{((num3 + num4 == 1) ? "" : "s")}",
						Detail = "3D model files listed in bundles.json are missing or cut off: " + string.Join(", ", list5) + ". A classic cause of endless loading or invisible items.",
						Fix = "Reinstall or update the mod.",
						Action = ((item17.Update != null) ? "update" : null),
						ActionArg = item17.Key,
						ActionLabel = "Update"
					});
				}
			}
		}
		foreach (IGrouping<string, KeyValuePair<string, List<InstalledEntry>>> item20 in dictionary5.Where((KeyValuePair<string, List<InstalledEntry>> kv) =>
		{
			KeyValuePair<string, List<InstalledEntry>> keyValuePair = kv;
			return keyValuePair.Value.Count > 1;
		}).GroupBy((KeyValuePair<string, List<InstalledEntry>> kv) =>
		{
			KeyValuePair<string, List<InstalledEntry>> keyValuePair = kv;
			return string.Join("|", keyValuePair.Value.Select((InstalledEntry x) => x.Key));
		}))
		{
			List<InstalledEntry> value5 = item20.First().Value;
			List<string> list8 = item20.Select((KeyValuePair<string, List<InstalledEntry>> kv) => kv.Key).ToList();
			foreach (InstalledEntry e in value5)
			{
				string text5 = string.Join(", ", from o in value5
					where o != e
					select o.Name);
				Add(e, new Problem
				{
					Severity = "warn",
					Source = "Files",
					Count = list8.Count,
					Title = "Same 3D model file" + ((list8.Count == 1) ? "" : "s") + " as " + text5,
					Detail = $"{list8.Count} asset bundle{((list8.Count == 1) ? "" : "s")} exist in both mods, e.g. {Path.GetFileName(list8[0])}. Only one can be used; this can give errors or wrong models.",
					Fix = "Keep one of the two mods, or check the mod pages for a compatibility note."
				});
			}
		}
		string path3 = Path.Combine(g.Root, "BepInEx", "LogOutput.log");
		if (File.Exists(path3))
		{
			doctorSummary.LogTime = File.GetLastWriteTime(path3);
			foreach (string item21 in ReadLines(path3))
			{
				Match match2 = ErrorRx.Match(item21);
				if (!match2.Success)
				{
					continue;
				}
				string text6 = match2.Groups[2].Value.Trim();
				string value6 = match2.Groups[3].Value;
				if (text6 == "BepInEx")
				{
					Match match3 = NotLoadedRx.Match(value6);
					if (match3.Success)
					{
						InstalledEntry installedEntry3 = Find(dictionary2, match3.Groups[1].Value);
						if (installedEntry3 == null)
						{
							doctorSummary.Unassigned.Add("Not loaded: " + match3.Groups[1].Value);
						}
						else if (!Stale(installedEntry3, doctorSummary.LogTime))
						{
							Add(installedEntry3, new Problem
							{
								Severity = "error",
								Source = "Log",
								Title = "BepInEx did not load it",
								Detail = Trim(match3.Groups[2].Value, 220),
								Fix = "Install what it needs (see the message), or update / remove the mod."
							});
						}
					}
				}
				else
				{
					InstalledEntry installedEntry4 = Find(dictionary2, text6);
					if (installedEntry4 != null && !installedEntry4.Core && !Stale(installedEntry4, doctorSummary.LogTime))
					{
						bool flag4 = value6.Contains("Failed to patch") || value6.Contains("patch failed", StringComparison.OrdinalIgnoreCase);
						Add(installedEntry4, new Problem
						{
							Severity = (((match2.Groups[1].Value == "Fatal") | flag4) ? "error" : "warn"),
							Source = "Log",
							Title = (flag4 ? "A patch failed – part of the mod does nothing" : "Logged errors"),
							Detail = Trim((Digits.Replace(value6, "#").Length > 0) ? value6 : value6, 220),
							Fix = (flag4 ? "Usually made for another game / SPT version: update it." : "Many repeats usually mean a broken install, a clash or a config problem.")
						});
					}
				}
			}
		}
		string path4 = PlayerLogPath();
		if (File.Exists(path4))
		{
			doctorSummary.PlayerLogTime = File.GetLastWriteTime(path4);
			List<string> list9 = ReadLines(path4);
			for (int num5 = 0; num5 < list9.Count; num5++)
			{
				string text7 = list9[num5];
				if (text7.StartsWith("["))
				{
					continue;
				}
				if (BundleRx.IsMatch(text7))
				{
					Match match4 = PluginFolderRx.Match(text7);
					Match match5 = ServerModRx.Match(text7);
					InstalledEntry installedEntry5;
					if (match5.Success)
					{
						installedEntry5 = Find(dictionary3, match5.Groups[1].Value);
					}
					else
					{
						installedEntry5 = (match4.Success ? Find(dictionary3, match4.Groups[1].Value) : null);
					}
					if (installedEntry5 == null)
					{
						Match match6 = BundleNameRx.Match(text7);
						doctorSummary.Unassigned.Add("Bundle error: " + (match6.Success ? match6.Groups[1].Value : Trim(text7, 120)));
					}
					else if (!Stale(installedEntry5, doctorSummary.PlayerLogTime))
					{
						Add(installedEntry5, new Problem
						{
							Severity = "error",
							Source = "Log",
							Title = "Asset bundle failed to load",
							Detail = Trim(text7, 220),
							Fix = "A broken or clashing 3D model file – a classic cause of endless loading. Reinstall / update the mod or remove it."
						});
					}
					continue;
				}
				Match match7 = ExceptionStart.Match(text7);
				if (!match7.Success)
				{
					continue;
				}
				StringBuilder stringBuilder = new StringBuilder();
				int num6;
				for (num6 = num5 + 1; num6 < list9.Count && num6 < num5 + 60; num6++)
				{
					string text8 = list9[num6];
					if (text8.Length == 0 || text8.StartsWith("["))
					{
						break;
					}
					stringBuilder.AppendLine(text8);
				}
				num5 = num6;
				InstalledEntry installedEntry6 = Blame(stringBuilder.ToString(), list);
				if (installedEntry6 != null && !Stale(installedEntry6, doctorSummary.PlayerLogTime))
				{
					string text9 = stringBuilder.ToString();
					bool flag5 = text9.Contains(".Awake ()") || text9.Contains("Chainloader") || text9.Contains(".Awake()");
					Add(installedEntry6, new Problem
					{
						Severity = (flag5 ? "error" : "warn"),
						Source = "Log",
						Title = (flag5 ? "Crashed while starting" : ("Error while playing: " + match7.Groups[1].Value.Split('.').Last())),
						Detail = Trim(text7, 220),
						Fix = (flag5 ? "The mod did not start correctly (often made for another version or clashing with another mod). Update it or remove it." : "If it repeats or something breaks, update or remove the mod."),
						Action = ((installedEntry6.Update != null) ? "update" : null),
						ActionArg = installedEntry6.Key,
						ActionLabel = "Update"
					});
				}
			}
		}
		string path5 = Path.Combine(g.Root, "BepInEx", "ModDoctor-report.txt");
		if (File.Exists(path5))
		{
			doctorSummary.ReportTime = File.GetLastWriteTime(path5);
			string text10 = "";
			foreach (string item22 in ReadLines(path5))
			{
				if (item22.Contains("Slowest mods to load"))
				{
					text10 = "slow";
				}
				else if (item22.Contains("Performance run"))
				{
					text10 = "perf";
				}
				else if (item22.TrimStart().StartsWith("Hitches") || item22.StartsWith("Game methods") || item22.TrimStart().StartsWith("Waiting for"))
				{
					text10 = "";
				}
				else if (text10 == "slow")
				{
					Match match8 = SlowLoadRx.Match(item22);
					if (match8.Success)
					{
						double num7 = double.Parse(match8.Groups[1].Value, CultureInfo.InvariantCulture);
						InstalledEntry installedEntry7 = Find(dictionary2, match8.Groups[2].Value.Trim());
						if (installedEntry7 != null && !(num7 < 5.0))
						{
							Add(installedEntry7, new Problem
							{
								Severity = "info",
								Source = "ModDoctor",
								Title = $"Slow to load: {num7:0.0} s",
								Detail = $"Starting this mod took {num7:0.0} s of the game's loading time.",
								Fix = "Normal for big mods; if loading is too slow, this is one to look at."
							});
						}
					}
				}
				else
				{
					if (!(text10 == "perf"))
					{
						continue;
					}
					Match match9 = PerfRx.Match(item22);
					if (!match9.Success)
					{
						continue;
					}
					InstalledEntry installedEntry8 = Find(dictionary2, match9.Groups[1].Value.Trim());
					if (installedEntry8 != null && !installedEntry8.Core)
					{
						CultureInfo invariantCulture = CultureInfo.InvariantCulture;
						double num8 = double.Parse(match9.Groups[2].Value, invariantCulture);
						double num9 = double.Parse(match9.Groups[3].Value, invariantCulture);
						int num10 = int.Parse(match9.Groups[5].Value);
						if (num9 >= 100.0 || num10 > 0)
						{
							Add(installedEntry8, new Problem
							{
								Severity = "warn",
								Source = "ModDoctor",
								Title = $"Causes stutter (worst frame {num9:0} ms)",
								Detail = $"In the last measured raid: {num10} hitch{((num10 == 1) ? "" : "es")} over 100 ms, average {num8:0.00} ms per frame.",
								Fix = "Check its settings (update intervals, features), update it, or disable it to compare."
							});
						}
						else if (num8 >= 0.5)
						{
							Add(installedEntry8, new Problem
							{
								Severity = "info",
								Source = "ModDoctor",
								Title = $"Costs {num8:0.00} ms per frame",
								Detail = $"Average {num8:0.00} ms per frame in the last measured raid (worst {num9:0} ms).",
								Fix = "Fine on its own; adds up with many such mods."
							});
						}
					}
				}
			}
		}
		foreach (InstalledEntry entry2 in entries)
		{
			entry2.Problems = entry2.Problems.OrderBy((Problem p) =>
			{
				if (p.Severity == "error")
				{
					return 0;
				}
				return (p.Severity == "warn") ? 1 : 2;
			}).ToList();
		}
		doctorSummary.Errors = entries.Sum((InstalledEntry installedEntry9) => Enumerable.Count(installedEntry9.Problems, (Problem p) => p.Severity == "error"));
		doctorSummary.Warnings = entries.Sum((InstalledEntry installedEntry9) => Enumerable.Count(installedEntry9.Problems, (Problem p) => p.Severity == "warn"));
		doctorSummary.Infos = entries.Sum((InstalledEntry installedEntry9) => Enumerable.Count(installedEntry9.Problems, (Problem p) => p.Severity == "info"));
		doctorSummary.ModsWithProblems = Enumerable.Count(entries, (InstalledEntry installedEntry9) => installedEntry9.Problems.Any((Problem p) => p.Severity != "info"));
		doctorSummary.Unassigned = doctorSummary.Unassigned.Distinct().Take(20).ToList();
		return doctorSummary;
		static void Add(InstalledEntry installedEntry9, Problem p)
		{
			if (installedEntry9 != null)
			{
				Problem problem = installedEntry9.Problems.FirstOrDefault((Problem x) => x.Title == p.Title && x.Source == p.Source);
				if (problem != null)
				{
					problem.Count += p.Count;
				}
				else
				{
					installedEntry9.Problems.Add(p);
				}
			}
		}
	}

	private static bool TopDlls(string dir)
	{
		try
		{
			return Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly).Any();
		}
		catch
		{
			return true;
		}
	}

	private static bool IsFramework(string asm)
	{
		bool flag = asm.StartsWith("System", StringComparison.OrdinalIgnoreCase) || asm.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) || asm.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase);
		if (!flag)
		{
			bool flag2;
			switch (asm)
			{
			case "netstandard":
			case "mscorlib":
			case "0Harmony":
			case "WindowsBase":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = flag2;
		}
		if (!flag && !asm.StartsWith("Newtonsoft", StringComparison.OrdinalIgnoreCase))
		{
			return asm.StartsWith("Mono.", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private static bool Stale(InstalledEntry e, DateTime? logTime)
	{
		if (e.Enabled)
		{
			if (logTime.HasValue)
			{
				return e.InstalledAt > logTime;
			}
			return false;
		}
		return true;
	}

	private static InstalledEntry Find(Dictionary<string, InstalledEntry> map, string key)
	{
		if (key == null || !map.TryGetValue(key.Trim(), out var value))
		{
			return null;
		}
		return value;
	}

	private static InstalledEntry Blame(string stack, List<(string ns, InstalledEntry e)> byNs)
	{
		string[] array = stack.Split('\n');
		for (int i = 0; i < array.Length; i++)
		{
			string input = array[i].Trim();
			Match match = MonoFrame.Match(input);
			object obj;
			if (!match.Success)
			{
				Match match2 = UnityFrame.Match(input);
				obj = ((match2 != null && match2.Success) ? match2.Groups[1].Value : null);
			}
			else
			{
				obj = match.Groups[1].Value;
			}
			string text = (string)obj;
			if (text == null)
			{
				continue;
			}
			foreach (var (text2, result) in byNs)
			{
				if (text.StartsWith(text2 + ".", StringComparison.Ordinal) || text == text2)
				{
					return result;
				}
			}
		}
		return null;
	}

	private static List<string> ReadBundleKeys(string manifest)
	{
		List<string> list = new List<string>();
		using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(manifest), new JsonDocumentOptions
		{
			CommentHandling = JsonCommentHandling.Skip,
			AllowTrailingCommas = true
		});
		if (jsonDocument.RootElement.TryGetProperty("manifest", out var value) && value.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in value.EnumerateArray())
			{
				if (item.TryGetProperty("key", out var value2) && value2.ValueKind == JsonValueKind.String)
				{
					list.Add(value2.GetString().Replace('\\', '/'));
				}
			}
		}
		return list;
	}

	private static string CheckBundle(string file)
	{
		try
		{
			FileInfo fileInfo = new FileInfo(file);
			if (!fileInfo.Exists)
			{
				return "missing";
			}
			if (BundleCache.TryGetValue(file, out var value) && value.Item1 == fileInfo.LastWriteTimeUtc && value.Item2 == fileInfo.Length)
			{
				return value.Item3;
			}
			string text = null;
			using (FileStream fileStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
			{
				byte[] array = new byte[160];
				int num = fileStream.Read(array, 0, array.Length);
				string text2 = Encoding.ASCII.GetString(array, 0, Math.Min(num, 12));
				if (text2.StartsWith("UnityFS"))
				{
					int i = 12;
					for (int j = 0; j < 2; j++)
					{
						for (; i < num && array[i] != 0; i++)
						{
						}
						i++;
					}
					if (i + 8 <= num)
					{
						long num2 = 0L;
						for (int k = 0; k < 8; k++)
						{
							num2 = (num2 << 8) | array[i + k];
						}
						if (num2 > fileInfo.Length)
						{
							text = "cut off";
						}
					}
				}
				else if (!text2.StartsWith("UnityWeb") && !text2.StartsWith("UnityRaw") && !text2.StartsWith("UnityArchive"))
				{
					text = "not a bundle";
				}
			}
			BundleCache[file] = (fileInfo.LastWriteTimeUtc, fileInfo.Length, text);
			return text;
		}
		catch
		{
			return null;
		}
	}

	private static List<string> ReadLines(string path)
	{
		List<string> list = new List<string>();
		try
		{
			using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			using StreamReader streamReader = new StreamReader(stream);
			string item;
			while ((item = streamReader.ReadLine()) != null)
			{
				list.Add(item);
			}
		}
		catch
		{
		}
		return list;
	}

	private static string Trim(string s, int n)
	{
		if (!string.IsNullOrEmpty(s))
		{
			if (s.Length <= n)
			{
				return s;
			}
			return s.Substring(0, n) + "…";
		}
		return "";
	}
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

	public List<string> Unassigned { get; set; } = new List<string>();
}

public class Problem
{
	public string Severity { get; set; }

	public string Title { get; set; }

	public string Detail { get; set; }

	public string Fix { get; set; }

	public string Action { get; set; }

	public string ActionArg { get; set; }

	public string ActionLabel { get; set; }

	public string Source { get; set; }

	public int Count { get; set; } = 1;
}
