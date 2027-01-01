// ModStash 3.8.11
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System;

namespace SptModManager.Core;

public class GameInfo
{
	public string Root;

	public string ServerRel;

	public string SptVersion;

	public string SptVersionSource;

	private static readonly Regex VerRx = new Regex("(?<!\\d)([3-9]\\.\\d{1,2}\\.\\d{1,2})(?!\\d)", RegexOptions.Compiled);

	public string ServerRoot
	{
		get
		{
			if (!string.IsNullOrEmpty(ServerRel))
			{
				return Path.Combine(Root, ServerRel);
			}
			return Root;
		}
	}

	public string ServerModsRel => Rel.Combine(ServerRel, "user/mods");

	public string ServerPatchersRel => Rel.Combine(ServerRel, "user/patchers");

	public string ManagerDir => Path.Combine(Root, "SPTModManager");

	public string Abs(string rel)
	{
		return Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
	}

	public static bool LooksLikeGame(string dir)
	{
		if (!string.IsNullOrEmpty(dir))
		{
			return File.Exists(Path.Combine(dir, "EscapeFromTarkov.exe"));
		}
		return false;
	}

	public static GameInfo Detect(string root, string manualSptVersion = null)
	{
		GameInfo gameInfo = new GameInfo
		{
			Root = Path.GetFullPath(root)
		};
		gameInfo.ServerRel = FindServer(gameInfo.Root);
		if (!string.IsNullOrWhiteSpace(manualSptVersion))
		{
			gameInfo.SptVersion = manualSptVersion.Trim();
			gameInfo.SptVersionSource = "manual";
		}
		else
		{
			DetectVersion(gameInfo);
		}
		return gameInfo;
	}

	private static string FindServer(string root)
	{
		string[] array = new string[4] { "SPT", "SPT_Runtime", "SPT_Server", "Server" };
		foreach (string text in array)
		{
			string path = Path.Combine(root, text);
			if (Directory.Exists(Path.Combine(path, "user", "mods")) || File.Exists(Path.Combine(path, "SPT.Server.exe")) || Directory.Exists(Path.Combine(path, "SPT_Data")))
			{
				return text;
			}
		}
		foreach (string item in SafeDirs(root))
		{
			if (File.Exists(Path.Combine(item, "SPT.Server.exe")) || Directory.Exists(Path.Combine(item, "SPT_Data")))
			{
				return Path.GetFileName(item);
			}
		}
		if (Directory.Exists(Path.Combine(root, "user", "mods")) || File.Exists(Path.Combine(root, "SPT.Server.exe")))
		{
			return "";
		}
		return "SPT";
	}

	private static IEnumerable<string> SafeDirs(string d)
	{
		try
		{
			return Directory.GetDirectories(d);
		}
		catch
		{
			return Array.Empty<string>();
		}
	}

	private static void DetectVersion(GameInfo g)
	{
		string[] array = new string[4] { "SPTarkov.Server.Core.dll", "SPTarkov.Server.Core.Patched.dll", "SPT.Server.dll", "SPTarkov.Common.dll" };
		foreach (string path in array)
		{
			try
			{
				string path2 = Path.Combine(g.ServerRoot, path);
				if (File.Exists(path2))
				{
					string input = DllInspector.Inspect(path2).AssemblyVersion ?? "";
					Match match = VerRx.Match(input);
					if (match.Success)
					{
						g.SptVersion = match.Groups[1].Value;
						g.SptVersionSource = "server assembly";
						return;
					}
				}
			}
			catch
			{
			}
		}
		array = new string[5] { "SPT.Server.exe", "SPT.Server.dll", "SPTarkov.Server.Core.dll", "SPTarkov.Server.Core.Patched.dll", "SPTarkov.Common.dll" };
		foreach (string path3 in array)
		{
			try
			{
				string text = Path.Combine(g.ServerRoot, path3);
				if (File.Exists(text))
				{
					FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(text);
					Match match2 = VerRx.Match(versionInfo.FileVersion ?? "");
					if (!match2.Success)
					{
						match2 = VerRx.Match(versionInfo.ProductVersion ?? "");
					}
					if (match2.Success)
					{
						g.SptVersion = match2.Groups[1].Value;
						g.SptVersionSource = "server assembly";
						return;
					}
				}
			}
			catch
			{
			}
		}
		string[] array2 = new string[2]
		{
			Path.Combine(g.ServerRoot, "SPT_Data", "configs", "core.json"),
			null
		};
		InlineArray5<string> buffer = default;
		buffer[0] = g.ServerRoot;
		buffer[1] = "SPT_Data";
		buffer[2] = "Server";
		buffer[3] = "configs";
		buffer[4] = "core.json";
		array2[1] = Path.Combine(buffer);
		array = array2;
		foreach (string path4 in array)
		{
			try
			{
				if (!File.Exists(path4))
				{
					continue;
				}
				using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(path4), new JsonDocumentOptions
				{
					CommentHandling = JsonCommentHandling.Skip,
					AllowTrailingCommas = true
				});
				if (jsonDocument.RootElement.TryGetProperty("sptVersion", out var value))
				{
					Match match3 = VerRx.Match(value.GetString() ?? "");
					if (match3 != null && match3.Success)
					{
						g.SptVersion = match3.Groups[1].Value;
						g.SptVersionSource = "core.json";
						return;
					}
				}
			}
			catch
			{
			}
		}
		try
		{
			string path5 = Path.Combine(g.Root, "BepInEx", "LogOutput.log");
			if (File.Exists(path5))
			{
				using FileStream stream = new FileStream(path5, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				using StreamReader streamReader = new StreamReader(stream);
				for (int j = 0; j < 4000; j++)
				{
					string text2 = streamReader.ReadLine();
					if (text2 == null)
					{
						break;
					}
					if (text2.Contains("SPT", StringComparison.OrdinalIgnoreCase) && text2.IndexOf("Menu", StringComparison.OrdinalIgnoreCase) < 0)
					{
						Match match4 = Regex.Match(text2, "SPT[^\\d]{0,20}([3-9]\\.\\d{1,2}\\.\\d{1,2})");
						if (match4.Success)
						{
							g.SptVersion = match4.Groups[1].Value;
							g.SptVersionSource = "BepInEx log";
							return;
						}
					}
				}
			}
		}
		catch
		{
		}
		string[] array3 = new string[2];
		InlineArray5<string> buffer2 = default;
		buffer2[0] = g.Root;
		buffer2[1] = "BepInEx";
		buffer2[2] = "plugins";
		buffer2[3] = "spt";
		buffer2[4] = "spt-core.dll";
		array3[0] = Path.Combine(buffer2);
		InlineArray5<string> buffer3 = default;
		buffer3[0] = g.Root;
		buffer3[1] = "BepInEx";
		buffer3[2] = "plugins";
		buffer3[3] = "spt";
		buffer3[4] = "spt-common.dll";
		array3[1] = Path.Combine(buffer3);
		array = array3;
		foreach (string path6 in array)
		{
			try
			{
				if (!File.Exists(path6))
				{
					continue;
				}
				DllInfo dllInfo = DllInspector.Inspect(path6);
				string text3 = dllInfo.Plugins.FirstOrDefault()?.Version ?? dllInfo.AssemblyVersion;
				if (text3 != null)
				{
					Match match5 = VerRx.Match(text3);
					if (match5 != null && match5.Success)
					{
						g.SptVersion = match5.Groups[1].Value;
						g.SptVersionSource = "spt-core.dll";
						break;
					}
				}
			}
			catch
			{
			}
		}
	}
}

public static class Rel
{
	public static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

	public static string RootName(string root)
	{
		string fileName = Path.GetFileName((root ?? "").TrimEnd(new char[2] { '/', '\\' }));
		if (!fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
		{
			return fileName;
		}
		return fileName.Substring(0, fileName.Length - 4);
	}

	public static string Norm(string p)
	{
		return (p ?? "").Replace('\\', '/').Trim('/');
	}

	public static string Combine(params string[] parts)
	{
		return string.Join("/", from s in parts.Select(Norm)
			where s.Length > 0
			select s);
	}

	public static string First(string p)
	{
		p = Norm(p);
		int num = p.IndexOf('/');
		if (num >= 0)
		{
			return p.Substring(0, num);
		}
		return p;
	}

	public static string Rest(string p)
	{
		p = Norm(p);
		int num = p.IndexOf('/');
		if (num >= 0)
		{
			return p.Substring(num + 1);
		}
		return "";
	}

	public static bool Under(string p, string dir)
	{
		p = Norm(p);
		dir = Norm(dir);
		if (dir.Length != 0 && !p.Equals(dir, StringComparison.OrdinalIgnoreCase))
		{
			return p.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}
}
