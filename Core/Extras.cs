// ModStash 3.8.11
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace SptModManager.Core;

public static class ModConfigs
{
	private static readonly string[] Exts = new string[8] { ".cfg", ".json", ".jsonc", ".json5", ".toml", ".yaml", ".yml", ".ini" };

	private static readonly string[] Skip = new string[4] { "package.json", "manifest.json", "deps.json", "runtimeconfig.json" };

	public const long MaxSize = 2097152L;

	public static List<string> Find(GameInfo g, InstalledEntry e, List<string> roots)
	{
		List<string> res = new List<string>();
		string path = g.Abs("BepInEx/config");
		if (Directory.Exists(path))
		{
			List<string> source = (from n in e.Guids.Concat(from r in roots
					where !r.Contains("/user/")
					select Rel.RootName(r))
				where !string.IsNullOrWhiteSpace(n) && n.Length > 2
				select n).ToList();
			foreach (string item in Directory.EnumerateFiles(path, "*.cfg"))
			{
				string b = Path.GetFileNameWithoutExtension(item);
				if (source.Any((string n) => b.Equals(n, StringComparison.OrdinalIgnoreCase)))
				{
					AddRel("BepInEx/config/" + Path.GetFileName(item));
				}
			}
		}
		foreach (string root in roots)
		{
			string text = g.Abs(root);
			if (!Directory.Exists(text))
			{
				continue;
			}
			IEnumerable<string> enumerable;
			try
			{
				enumerable = Directory.EnumerateFiles(text, "*", new EnumerationOptions
				{
					RecurseSubdirectories = true,
					MaxRecursionDepth = 4,
					IgnoreInaccessible = true
				}).ToList();
			}
			catch
			{
				continue;
			}
			foreach (string item2 in enumerable)
			{
				string name = Path.GetFileName(item2);
				if (!Exts.Contains(Path.GetExtension(item2), StringComparer.OrdinalIgnoreCase) || Skip.Any((string s) => name.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
				{
					continue;
				}
				string text2 = Path.GetRelativePath(text, item2).Replace('\\', '/');
				string text3 = text2.ToLowerInvariant();
				if (!text3.Contains("config") && !text3.Contains("setting") && !text3.Contains("option") && !Path.GetExtension(item2).Equals(".cfg", StringComparison.OrdinalIgnoreCase) && !Path.GetExtension(item2).Equals(".ini", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				try
				{
					if (new FileInfo(item2).Length > 2097152)
					{
						continue;
					}
				}
				catch
				{
					continue;
				}
				AddRel(Rel.Combine(root, text2));
				if (res.Count >= 40)
				{
					return res;
				}
			}
		}
		return res;
		void AddRel(string rel)
		{
			rel = Rel.Norm(rel);
			if (!res.Contains(rel, Rel.Cmp))
			{
				res.Add(rel);
			}
		}
	}

	public static void Save(GameInfo g, string rel, string text)
	{
		string text2 = g.Abs(rel);
		string text3 = Path.Combine(g.ManagerDir, "config-backups", DateTime.Now.ToString("yyyy-MM-dd_HHmmss"), rel.Replace('/', Path.DirectorySeparatorChar));
		Directory.CreateDirectory(Path.GetDirectoryName(text3));
		if (File.Exists(text2))
		{
			File.Copy(text2, text3, overwrite: true);
		}
		byte[] array = (File.Exists(text2) ? File.ReadAllBytes(text2) : Array.Empty<byte>());
		bool encoderShouldEmitUTF8Identifier = array.Length >= 3 && array[0] == 239 && array[1] == 187 && array[2] == 191;
		bool flag = Encoding.UTF8.GetString(array).Contains("\r\n");
		text = text.Replace("\r\n", "\n");
		if (flag)
		{
			text = text.Replace("\n", "\r\n");
		}
		string text4 = text2 + ".modstash.tmp";
		File.WriteAllText(text4, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier));
		File.Move(text4, text2, overwrite: true);
	}
}

public static class SelfUpdate
{
	public class Release
	{
		public string Version { get; set; }

		public string Notes { get; set; }

		public string Page { get; set; }

		public string Asset { get; set; }

		public string AssetUrl { get; set; }

		public long Size { get; set; }

		public DateTime? Published { get; set; }
	}

	public const string DefaultRepo = "Swear996/ModStash";

	public const string ForgePage = "";

	public static string Variant = "lite";

	public static Action<string> Restart;

	public static string ApiBase = "https://api.github.com";

	private static readonly HttpClient Http = CreateClient();

	private static HttpClient CreateClient()
	{
		HttpClient httpClient = new HttpClient();
		httpClient.Timeout = TimeSpan.FromMinutes(10L);
		httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("ModStash/" + UiServer.AppVersion);
		httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
		return httpClient;
	}

	public static string RepoOf(Settings s)
	{
		string text = (string.IsNullOrWhiteSpace(s?.UpdateRepo) ? "Swear996/ModStash" : s.UpdateRepo).Trim();
		if (text.StartsWith("http", StringComparison.OrdinalIgnoreCase))
		{
			string[] array = new Uri(text).AbsolutePath.Trim('/').Split('/');
			text = ((array.Length >= 2) ? (array[0] + "/" + array[1]) : "");
		}
		return text;
	}

	public static async Task<Release> Latest(string repo, CancellationToken ct)
	{
		if (string.IsNullOrWhiteSpace(repo))
		{
			return null;
		}
		using HttpResponseMessage res = await Http.GetAsync(ApiBase + "/repos/" + repo + "/releases/latest", ct);
		if (!res.IsSuccessStatusCode)
		{
			throw new Exception($"GitHub answered {(int)res.StatusCode}");
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
		JsonElement rootElement = jsonDocument.RootElement;
		Release release = new Release();
		release.Version = (rootElement.TryGetProperty("tag_name", out var value) ? value.GetString() : "").TrimStart(new char[2] { 'v', 'V' });
		release.Notes = (rootElement.TryGetProperty("body", out var value2) ? value2.GetString() : "");
		release.Page = (rootElement.TryGetProperty("html_url", out var value3) ? value3.GetString() : ("https://github.com/" + repo + "/releases"));
		release.Published = ((rootElement.TryGetProperty("published_at", out var value4) && value4.ValueKind == JsonValueKind.String) ? new DateTime?(value4.GetDateTime()) : ((DateTime?)null));
		Release release2 = release;
		List<(string name, string url, long size)> assets = (rootElement.TryGetProperty("assets", out var value5) ? value5.EnumerateArray().Select((JsonElement x) =>
		{
			JsonElement jsonElement = x;
			string? item = jsonElement.GetProperty("name").GetString();
			jsonElement = x;
			string? item2 = jsonElement.GetProperty("browser_download_url").GetString();
			jsonElement = x;
			return (name: item, url: item2, size: jsonElement.GetProperty("size").GetInt64());
		}).ToList() : new List<(string, string, long)>());
		bool lite = Variant == "lite";
		(string, string, long) tuple = (from x in assets
			where x.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || x.name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
			orderby (x.name.Contains("lite", StringComparison.OrdinalIgnoreCase) != lite && assets.Any(((string name, string url, long size) y) => y.name.Contains("lite", StringComparison.OrdinalIgnoreCase))) ? 1 : 0, (!x.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) ? 1 : 0
			select x).FirstOrDefault();
		if (tuple.Item1 != null)
		{
			(release2.Asset, release2.AssetUrl, release2.Size) = tuple;
		}
		return release2;
	}

	public static bool IsNewer(Release r)
	{
		if (r != null && !string.IsNullOrEmpty(r.Version))
		{
			return VersionUtil.Compare(r.Version, UiServer.AppVersion) > 0;
		}
		return false;
	}

	public static async Task<string> Download(Release r, Action<double> progress, CancellationToken ct)
	{
		if (r?.AssetUrl == null)
		{
			throw new Exception("This release has no download for your version of ModStash. Open the release page instead.");
		}
		string dir = Path.Combine(Path.GetTempPath(), "ModStash-update-" + r.Version);
		if (Directory.Exists(dir))
		{
			Directory.Delete(dir, recursive: true);
		}
		Directory.CreateDirectory(dir);
		string file = Path.Combine(dir, r.Asset);
		using (HttpResponseMessage res = await Http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
		{
			res.EnsureSuccessStatusCode();
			long total = res.Content.Headers.ContentLength ?? r.Size;
			long done = 0L;
			using Stream src = await res.Content.ReadAsStreamAsync(ct);
			using FileStream dst = File.Create(file);
			byte[] buf = new byte[65536];
			while (true)
			{
				int num;
				int n = (num = await src.ReadAsync(buf, ct));
				if (num <= 0)
				{
					break;
				}
				await dst.WriteAsync(buf.AsMemory(0, n), ct);
				done += n;
				if (total > 0)
				{
					progress?.Invoke((double)done / (double)total);
				}
			}
		}
		string text = file;
		if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
		{
			using ZipArchive zipArchive = ZipFile.OpenRead(file);
			ZipArchiveEntry zipArchiveEntry = (from e in zipArchive.Entries
				where e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
				orderby (!e.Name.StartsWith("ModStash", StringComparison.OrdinalIgnoreCase)) ? 1 : 0
				select e).FirstOrDefault() ?? throw new Exception("No .exe in the downloaded zip.");
			text = Path.Combine(dir, zipArchiveEntry.Name);
			zipArchiveEntry.ExtractToFile(text, overwrite: true);
		}
		if (new FileInfo(text).Length < 100000)
		{
			throw new Exception("The downloaded file is too small – download it by hand from the release page.");
		}
		return text;
	}

	public static void Apply(string newExe)
	{
		string text = Environment.ProcessPath ?? throw new Exception("Can't find my own exe.");
		string text2 = text + ".old";
		try
		{
			if (File.Exists(text2))
			{
				File.Delete(text2);
			}
		}
		catch
		{
		}
		File.Move(text, text2);
		try
		{
			File.Copy(newExe, text, overwrite: true);
		}
		catch
		{
			File.Move(text2, text);
			throw;
		}
		if (Restart != null)
		{
			Restart(text);
			return;
		}
		Process.Start(new ProcessStartInfo(text, $"--wait-pid {Environment.ProcessId}")
		{
			UseShellExecute = false
		});
		Environment.Exit(0);
	}

	public static void CleanupOld()
	{
		string processPath = Environment.ProcessPath;
		if (processPath == null)
		{
			return;
		}
		for (int i = 0; i < 10; i++)
		{
			try
			{
				if (File.Exists(processPath + ".old"))
				{
					File.Delete(processPath + ".old");
				}
				break;
			}
			catch
			{
				Thread.Sleep(300);
			}
		}
	}
}

public static class SupportPackage
{
	public static string AppLogFile;

	public static string Build(GameInfo g, Settings settings, IEnumerable<InstalledEntry> entries, IEnumerable<string> uiLog, string modList)
	{
		string text = Path.Combine(g.ManagerDir, "support");
		Directory.CreateDirectory(text);
		string text2 = Path.Combine(text, $"ModStash-support-{DateTime.Now:yyyy-MM-dd_HHmm}.zip");
		if (File.Exists(text2))
		{
			File.Delete(text2);
		}
		List<InstalledEntry> source = entries.ToList();
		ZipArchive zip = ZipFile.Open(text2, ZipArchiveMode.Create);
		try
		{
			StringBuilder stringBuilder = new StringBuilder();
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder3 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(12, 2, stringBuilder2);
			handler.AppendLiteral("ModStash ");
			handler.AppendFormatted(UiServer.AppVersion);
			handler.AppendLiteral(" (");
			handler.AppendFormatted(SelfUpdate.Variant);
			handler.AppendLiteral(")");
			stringBuilder3.AppendLine(ref handler);
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder4 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(9, 1, stringBuilder2);
			handler.AppendLiteral("Created: ");
			handler.AppendFormatted(DateTime.Now, "yyyy-MM-dd HH:mm");
			stringBuilder4.AppendLine(ref handler);
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder5 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(17, 2, stringBuilder2);
			handler.AppendLiteral("Windows: ");
			handler.AppendFormatted(Environment.OSVersion);
			handler.AppendLiteral(" · .NET ");
			handler.AppendFormatted(Environment.Version);
			stringBuilder5.AppendLine(ref handler);
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder6 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder2);
			handler.AppendLiteral("Game folder: ");
			handler.AppendFormatted(g.Root);
			stringBuilder6.AppendLine(ref handler);
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder7 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder2);
			handler.AppendLiteral("Server folder: ");
			handler.AppendFormatted(g.ServerRoot);
			stringBuilder7.AppendLine(ref handler);
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder8 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(8, 2, stringBuilder2);
			handler.AppendLiteral("SPT: ");
			handler.AppendFormatted(g.SptVersion);
			handler.AppendLiteral(" (");
			handler.AppendFormatted(g.SptVersionSource);
			handler.AppendLiteral(")");
			stringBuilder8.AppendLine(ref handler);
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder9 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(17, 2, stringBuilder2);
			handler.AppendLiteral("Mods: ");
			handler.AppendFormatted(Enumerable.Count(source, (InstalledEntry e) => !e.Core));
			handler.AppendLiteral(" (");
			handler.AppendFormatted(Enumerable.Count(source, (InstalledEntry e) => !e.Core && e.Enabled));
			handler.AppendLiteral(" enabled)");
			stringBuilder9.AppendLine(ref handler);
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder10 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(28, 2, stringBuilder2);
			handler.AppendLiteral("Problems: ");
			handler.AppendFormatted(source.Sum((InstalledEntry e) => Enumerable.Count(e.Problems, (Problem p) => p.Severity == "error")));
			handler.AppendLiteral(" errors, ");
			handler.AppendFormatted(source.Sum((InstalledEntry e) => Enumerable.Count(e.Problems, (Problem p) => p.Severity == "warn")));
			handler.AppendLiteral(" warnings");
			stringBuilder10.AppendLine(ref handler);
			Text("info.txt", stringBuilder.ToString());
			Text("mods.txt", modList);
			StringBuilder stringBuilder11 = new StringBuilder();
			foreach (InstalledEntry item in from e in source
				where e.Problems.Count > 0
				orderby e.Name
				select e)
			{
				stringBuilder2 = stringBuilder11;
				StringBuilder stringBuilder12 = stringBuilder2;
				handler = new StringBuilder.AppendInterpolatedStringHandler(10, 4, stringBuilder2);
				handler.AppendLiteral("## ");
				handler.AppendFormatted(item.Name);
				handler.AppendLiteral(" ");
				handler.AppendFormatted(item.Version);
				handler.AppendLiteral(" (");
				handler.AppendFormatted(item.Enabled ? "enabled" : "disabled");
				handler.AppendLiteral(") – ");
				handler.AppendFormatted(string.Join(", ", item.Roots));
				stringBuilder12.AppendLine(ref handler);
				foreach (Problem problem in item.Problems)
				{
					stringBuilder2 = stringBuilder11;
					StringBuilder stringBuilder13 = stringBuilder2;
					handler = new StringBuilder.AppendInterpolatedStringHandler(24, 5, stringBuilder2);
					handler.AppendLiteral("  [");
					handler.AppendFormatted(problem.Severity);
					handler.AppendLiteral("] ");
					handler.AppendFormatted(problem.Title);
					handler.AppendFormatted((problem.Count > 1) ? $" ({problem.Count}x)" : "");
					handler.AppendLiteral("\n      ");
					handler.AppendFormatted(problem.Detail);
					handler.AppendLiteral("\n      Fix: ");
					handler.AppendFormatted(problem.Fix);
					stringBuilder13.AppendLine(ref handler);
				}
				stringBuilder11.AppendLine();
			}
			Text("problems.txt", (stringBuilder11.Length == 0) ? "No problems found." : stringBuilder11.ToString());
			Text("settings.json", JsonSerializer.Serialize(settings, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			Text("modstash-session-log.txt", string.Join("\n", uiLog ?? Enumerable.Empty<string>()));
			Tail("modstash-log.txt", AppLogFile, 2097152);
			Tail("state.json", Path.Combine(g.ManagerDir, "state.json"));
			Tail("profiles.json", Path.Combine(g.ManagerDir, "profiles.json"));
			Tail("BepInEx-LogOutput.log", g.Abs("BepInEx/LogOutput.log"));
			Tail("ModDoctor-report.txt", g.Abs("BepInEx/ModDoctor-report.txt"));
			Tail("Player.log", Doctor.PlayerLogPath());
			Tail("Player-prev.log", Path.Combine(Path.GetDirectoryName(Doctor.PlayerLogPath()), "Player-prev.log"), 2097152);
			try
			{
				string path = Path.Combine(g.ServerRoot, "user", "logs");
				if (Directory.Exists(path))
				{
					foreach (FileInfo item2 in (from f in new DirectoryInfo(path).GetFiles("*.log", SearchOption.AllDirectories)
						orderby f.LastWriteTime descending
						select f).Take(2))
					{
						Tail("server-" + item2.Name, item2.FullName);
					}
				}
			}
			catch
			{
			}
			return text2;
		}
		finally
		{
			if (zip != null)
			{
				((IDisposable)zip).Dispose();
			}
		}
		void Tail(string name, string text3, int maxBytes = 4194304)
		{
			try
			{
				if (text3 == null || !File.Exists(text3))
				{
					return;
				}
				using FileStream fileStream = new FileStream(text3, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				if (fileStream.Length > maxBytes)
				{
					fileStream.Seek(-maxBytes, SeekOrigin.End);
				}
				using StreamReader streamReader = new StreamReader(fileStream);
				Text(name, ((fileStream.Position > 0) ? "[… only the last part of the file …]\n" : "") + streamReader.ReadToEnd());
			}
			catch
			{
			}
		}
		void Text(string name, string content)
		{
			if (content == null)
			{
				return;
			}
			using StreamWriter streamWriter = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			streamWriter.Write(Anon(content));
		}
	}

	private static string Anon(string s)
	{
		string userName = Environment.UserName;
		if (string.IsNullOrEmpty(userName) || userName.Length < 2)
		{
			return s;
		}
		return s.Replace("\\Users\\" + userName, "\\Users\\<user>", StringComparison.OrdinalIgnoreCase).Replace("/Users/" + userName, "/Users/<user>", StringComparison.OrdinalIgnoreCase);
	}
}
