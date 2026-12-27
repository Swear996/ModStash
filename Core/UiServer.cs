using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace SptModManager.Core;

public class UiServer : IDisposable
{
	private class HttpError : Exception
	{
		public int Code;

		public HttpError(int code, string msg)
			: base(msg)
		{
			Code = code;
		}
	}

	public class GameBody
	{
		public string Path { get; set; }
	}

	public class KeysBody
	{
		public List<string> Keys { get; set; }
	}

	public class InstallBody
	{
		public int ModId { get; set; }

		public int VersionId { get; set; }

		public int AddonId { get; set; }

		public string Name { get; set; }
	}

	public class ConfigBody
	{
		public string Key { get; set; }

		public string Path { get; set; }

		public string Text { get; set; }
	}

	public class OpenBody
	{
		public string Url { get; set; }

		public string Folder { get; set; }

		public string Part { get; set; }

		public string File { get; set; }
	}

	public class ProfileBody
	{
		public string Name { get; set; }

		public string NewName { get; set; }
	}

	public class RunBody
	{
		public string Key { get; set; }

		public string Path { get; set; }
	}

	public class FixBody
	{
		public string Action { get; set; }

		public string Arg { get; set; }
	}

	public class CloudRunBody
	{
		public string Action { get; set; }

		public string Title { get; set; }

		public List<string> Args { get; set; }
	}

	public class CloudFolderBody
	{
		public string Path { get; set; }

		public bool Pick { get; set; }
	}

	public class CloudOpenBody
	{
		public string What { get; set; }
	}

	public class CloudConsoleBody
	{
		public string Source { get; set; }
	}

	public const string AppVersion = "3.8.1";

	private readonly HttpListener _http = new HttpListener();

	private readonly SpModApi _api;

	private readonly Settings _settings;

	private readonly IHostBridge _host;

	private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);

	private readonly ConcurrentQueue<Job> _queue = new ConcurrentQueue<Job>();

	private readonly List<Job> _jobs = new List<Job>();

	private readonly SemaphoreSlim _queueSignal = new SemaphoreSlim(0);

	private readonly CancellationTokenSource _stop = new CancellationTokenSource();

	private readonly List<string> _log = new List<string>();

	private Manager _mgr;

	private ProfileStore _profiles;

	private List<InstalledEntry> _entries = new List<InstalledEntry>();

	private bool _updatesChecked;

	private DateTime _lastCheck;

	private readonly ConcurrentDictionary<int, ApiMod> _modCache = new ConcurrentDictionary<int, ApiMod>();

	private List<ApiCategory> _categories;

	private List<string> _sptVersions;

	public Func<string[], bool> AnyRunning = (string[] names) => names.Any((string n) =>
	{
		try
		{
			return Process.GetProcessesByName(n).Length != 0;
		}
		catch
		{
			return false;
		}
	});

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		PropertyNameCaseInsensitive = true
	};

	private static readonly string[] GameProcs = new string[2] { "EscapeFromTarkov", "EscapeFromTarkov_BE" };

	private static readonly string[] ServerProcs = new string[4] { "SPT.Server", "Aki.Server", "SPT.Server.Linux", "Fika.Headless" };

	private readonly ConcurrentDictionary<string, List<ApiDependency>> _directDeps = new ConcurrentDictionary<string, List<ApiDependency>>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, (DateTime at, List<ApiMod> list)> _resultCache = new Dictionary<string, (DateTime, List<ApiMod>)>();

	private readonly SemaphoreSlim _resultLock = new SemaphoreSlim(1, 1);

	private List<ApiAddon> _allAddons;

	private DateTime _addonsLoaded;

	private DoctorSummary _doctor;

	private string _updateError;

	private readonly ConcurrentDictionary<int, ApiAddon> _addonInfo = new ConcurrentDictionary<int, ApiAddon>();

	private SelfUpdate.Release _appRelease;

	private string _appState = "idle";

	private string _appError;

	private double _appProgress;

	private DateTime? _appChecked;

	private Dictionary<string, int> _cfgCount = new Dictionary<string, int>();

	private readonly Dictionary<string, List<ApiDependency>> _depCache = new Dictionary<string, List<ApiDependency>>();

	private static readonly string[] NotTools = new string[6] { "EscapeFromTarkov.exe", "SPT.Server.exe", "SPT.Server.Linux.exe", "SPT.Launcher.exe", "BsgLauncher.exe", "SPT-Mod-Manager.exe" };

	private static readonly HttpClient ImgHttp = new HttpClient
	{
		Timeout = TimeSpan.FromSeconds(20L)
	};

	private DateTime _cloudChangesAt;

	private object _cloudChanges;

	private readonly Dictionary<int, Job> _extJobs = new Dictionary<int, Job>();

	public string Url { get; }

	public string Token { get; } = Guid.NewGuid().ToString("N");

	public CloudService Cloud { get; }

	private Manager M => _mgr ?? throw new HttpError(400, "Choose your SPT folder first.");

	public UiServer(Settings settings, IHostBridge host, SpModApi api = null, int port = 0)
	{
		_settings = settings;
		_host = host;
		_api = api ?? new SpModApi("ModStash/" + UiServer.AppVersion);
		_api.Retrying = (string msg) =>
		{
			Log(msg);
			Job job;
			lock (_jobs)
			{
				job = _jobs.FirstOrDefault((Job j) => j.State == "downloading");
			}
			if (job != null)
			{
				job.Message = msg;
			}
		};
		Cloud = new CloudService(settings, Log, () =>
		{
			_host?.SaveSettings(_settings);
		});
		Cloud.Finished += (string action, int code) =>
		{
			if (code == 0)
			{
				bool flag;
				switch (action)
				{
				case "update":
				case "upload":
				case "tocloud":
				case "switchserver":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (flag)
				{
					_settings.CloudLastSync = DateTime.Now;
					_settings.CloudLastConfigSync = DateTime.Now;
					_settings.CloudServerConfigEdited = null;
				}
				else
				{
					if (!(action == "syncconfigs"))
					{
						return;
					}
					_settings.CloudLastConfigSync = DateTime.Now;
				}
				_host?.SaveSettings(_settings);
			}
		};
		if (port == 0)
		{
			port = FreePort();
		}
		Url = $"http://localhost:{port}/";
		_http.Prefixes.Add(Url);
	}

	private static int FreePort()
	{
		for (int i = 47815; i < 47820; i++)
		{
			try
			{
				TcpListener tcpListener = new TcpListener(IPAddress.Loopback, i);
				tcpListener.Start();
				tcpListener.Stop();
				using HttpListener httpListener = new HttpListener();
				httpListener.Prefixes.Add($"http://localhost:{i}/");
				httpListener.Start();
				httpListener.Stop();
				return i;
			}
			catch
			{
			}
		}
		TcpListener tcpListener2 = new TcpListener(IPAddress.Loopback, 0);
		tcpListener2.Start();
		int port = ((IPEndPoint)tcpListener2.LocalEndpoint).Port;
		tcpListener2.Stop();
		return port;
	}

	public void Start(string gamePath)
	{
		if (GameInfo.LooksLikeGame(gamePath))
		{
			OpenGame(gamePath);
		}
		Task.Run(() =>
		{
			try
			{
				Cloud.AutoDetect(_mgr?.Game.Root);
			}
			catch (Exception ex)
			{
				Log("Tarkov Cloud: " + ex.Message);
			}
		});
		_http.Start();
		SelfUpdate.CleanupOld();
		if (_settings.CheckAppUpdates)
		{
			Task.Run(async () =>
			{
				await Task.Delay(2500);
				await CheckApp(manual: false);
			});
		}
		Task.Run((Func<Task?>)Listen);
		Task.Run((Func<Task?>)Worker);
	}

	public void Dispose()
	{
		_stop.Cancel();
		try
		{
			Cloud.Dispose();
		}
		catch
		{
		}
		try
		{
			_http.Stop();
		}
		catch
		{
		}
	}

	public void Log(string line)
	{
		lock (_log)
		{
			_log.Add($"[{DateTime.Now:HH:mm:ss}] {line}");
			if (_log.Count > 400)
			{
				_log.RemoveRange(0, 100);
			}
		}
		try
		{
			string text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SPTModManager");
			Directory.CreateDirectory(text);
			File.AppendAllText(Path.Combine(text, "manager.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}{Environment.NewLine}");
		}
		catch
		{
		}
	}

	private void OpenGame(string path)
	{
		GameInfo gameInfo = GameInfo.Detect(path, _settings.SptVersionOverride);
		_settings.GamePath = gameInfo.Root;
		_host?.SaveSettings(_settings);
		_mgr = new Manager(gameInfo, _api, _settings)
		{
			Log = Log
		};
		_profiles = new ProfileStore(gameInfo);
		_entries = new List<InstalledEntry>();
		_updatesChecked = false;
		Log($"Game: {gameInfo.Root} | Server: {gameInfo.ServerRoot} | SPT {gameInfo.SptVersion ?? "?"} ({gameInfo.SptVersionSource ?? "not detected"})");
		Task.Run(async () =>
		{
			await Rescan(checkUpdates: true);
		});
	}

	private async Task Listen()
	{
		while (!_stop.IsCancellationRequested)
		{
			HttpListenerContext ctx;
			try
			{
				ctx = await _http.GetContextAsync();
			}
			catch
			{
				if (_stop.IsCancellationRequested)
				{
					break;
				}
				continue;
			}
			Task.Run(() => Handle(ctx));
		}
	}

	private async Task Handle(HttpListenerContext ctx)
	{
		if (SitePictures.TryHandle(ctx, Token) is Task pictures)
		{
			await pictures;
			return;
		}
		HttpListenerRequest request = ctx.Request;
		HttpListenerResponse res = ctx.Response;
		try
		{
			string absolutePath = request.Url.AbsolutePath;
			if (!absolutePath.StartsWith("/api/"))
			{
				await ServeStatic(absolutePath, res);
				return;
			}
			switch (absolutePath)
			{
			case "/api/ext/mods":
			{
				if (request.HttpMethod != "GET" || request.Headers["X-ModStash-Ext"] != "1")
				{
					throw new HttpError(403, "forbidden");
				}
				HttpListenerResponse res2 = res;
				Encoding uTF = Encoding.UTF8;
				await Write(res2, 200, uTF.GetBytes(JsonSerializer.Serialize(await ExtensionView(QB(request, "check")), Json)), "application/json; charset=utf-8");
				return;
			}
			case "/api/ext/install":
			case "/api/ext/job":
			{
				bool flag = absolutePath == "/api/ext/install";
				string text = request.Headers["Origin"] ?? "";
				if (request.Headers["X-ModStash-Ext"] != "1" || request.HttpMethod != (flag ? "POST" : "GET") || (flag && !text.StartsWith("chrome-extension://") && !text.StartsWith("moz-extension://")))
				{
					throw new HttpError(403, "forbidden");
				}
				Job job = ((!flag) ? FindJob(Q(request, "id")) : (await ExtensionInstall(QI(request, "id"))));
				Job job2 = job;
				await Write(res, 200, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
				{
					id = job2.Id,
					state = job2.State,
					message = job2.Message
				}, Json)), "application/json; charset=utf-8");
				return;
			}
			}
			if (request.Headers["X-Token"] != Token && request.QueryString["t"] != Token)
			{
				throw new HttpError(403, "forbidden");
			}
			object obj = await Route(request, absolutePath.Substring(5).TrimEnd('/'));
			if (obj is byte[] array)
			{
				string type;
				if (array.Length > 3 && array[0] == 137)
				{
					type = "image/png";
				}
				else if (array.Length <= 3 || array[0] != byte.MaxValue)
				{
					type = ((array.Length > 11 && array[8] == 87) ? "image/webp" : "application/octet-stream");
				}
				else
				{
					type = "image/jpeg";
				}
				await Write(res, 200, array, type);
				return;
			}
			await Write(res, 200, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(obj ?? new
			{
				ok = true
			}, Json)), "application/json; charset=utf-8");
		}
		catch (HttpError httpError)
		{
			await WriteError(res, httpError.Code, httpError.Message);
		}
		catch (NeedsBrowserException ex)
		{
			await WriteError(res, 409, ex.Message, ex.Url);
		}
		catch (Exception ex2)
		{
			Log("Error: " + ex2);
			await WriteError(res, 500, ex2.Message);
		}
	}

	private static async Task WriteError(HttpListenerResponse res, int code, string msg, string url = null)
	{
		try
		{
			await Write(res, code, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
			{
				error = msg,
				url = url
			}, Json)), "application/json; charset=utf-8");
		}
		catch
		{
		}
	}

	private static async Task Write(HttpListenerResponse res, int code, byte[] body, string type)
	{
		res.StatusCode = code;
		res.ContentType = type;
		res.Headers["Cache-Control"] = "no-store";
		res.ContentLength64 = body.Length;
		await res.OutputStream.WriteAsync(body, 0, body.Length);
		res.OutputStream.Close();
	}

	private async Task ServeStatic(string path, HttpListenerResponse res)
	{
		if (path == "/" || path == "")
		{
			path = "/index.html";
		}
		string name = "web" + path;
		using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
		if (s == null)
		{
			await Write(res, 404, Encoding.UTF8.GetBytes("not found"), "text/plain");
			return;
		}
		using MemoryStream ms = new MemoryStream();
		await s.CopyToAsync(ms);
		string type = Path.GetExtension(path) switch
		{
			".html" => "text/html; charset=utf-8", 
			".js" => "text/javascript; charset=utf-8", 
			".css" => "text/css; charset=utf-8", 
			".svg" => "image/svg+xml", 
			".png" => "image/png", 
			".ico" => "image/x-icon", 
			_ => "application/octet-stream", 
		};
		await Write(res, 200, ms.ToArray(), type);
	}

	private static T Body<T>(HttpListenerRequest req)
	{
		using StreamReader streamReader = new StreamReader(req.InputStream, Encoding.UTF8);
		string text = streamReader.ReadToEnd();
		return string.IsNullOrWhiteSpace(text) ? default(T) : JsonSerializer.Deserialize<T>(text, Json);
	}

	private static string Q(HttpListenerRequest r, string k)
	{
		return r.QueryString[k];
	}

	private static int QI(HttpListenerRequest r, string k, int def = 0)
	{
		if (!int.TryParse(r.QueryString[k], out var result))
		{
			return def;
		}
		return result;
	}

	private static bool QB(HttpListenerRequest r, string k)
	{
		if (!(r.QueryString[k] == "1"))
		{
			return r.QueryString[k] == "true";
		}
		return true;
	}

	private void EnsureClosed()
	{
		bool flag = AnyRunning(GameProcs);
		bool flag2 = AnyRunning(ServerProcs);
		if (flag | flag2)
		{
			string text;
			if (flag & flag2)
			{
				text = "The game and the SPT server are";
			}
			else
			{
				text = (flag ? "The game is" : "The SPT server is");
			}
			throw new HttpError(409, text + " still running. Please close them – mods are only loaded at startup, and files in use can't be replaced.");
		}
	}

	private List<string> ViewRoots(InstalledEntry e)
	{
		return ViewRootsOf(e);
	}

	private List<string> ViewRootsOf(InstalledEntry e)
	{
		if (!e.Enabled)
		{
			if (e.DisabledRoots.Count <= 0)
			{
				if (e.Record == null)
				{
					return e.Roots;
				}
				return e.Roots.Select((string r) => _mgr.DisabledPath(e.Record, r)).ToList();
			}
			return e.DisabledRoots;
		}
		return e.Roots;
	}

	private bool IsServerRoot(string r)
	{
		if (!r.Contains("/user/mods"))
		{
			return r.Contains("/user/patchers");
		}
		return true;
	}

	private string EntryFolder(string key, string part)
	{
		InstalledEntry installedEntry = _entries.FirstOrDefault((InstalledEntry x) => x.Key == key);
		if (installedEntry == null)
		{
			return null;
		}
		List<string> source = ViewRoots(installedEntry);
		string text;
		if (part == "server")
		{
			text = source.FirstOrDefault(IsServerRoot);
		}
		else
		{
			text = ((part == "client") ? source.FirstOrDefault((string r) => !IsServerRoot(r)) : null);
		}
		if (text == null)
		{
			text = source.FirstOrDefault();
		}
		if (text != null)
		{
			return M.Game.Abs(text);
		}
		return null;
	}

	private async Task<object> Route(HttpListenerRequest req, string route)
	{
		string[] parts = route.Split('/');
		string httpMethod = req.HttpMethod;
		switch (parts[0])
		{
		case "state":
			return State();
		case "log":
			lock (_log)
			{
				return _log.ToList();
			}
		case "game":
		{
			string text5 = ((!(httpMethod == "POST")) ? null : Body<GameBody>(req)?.Path);
			if (string.IsNullOrWhiteSpace(text5))
			{
				text5 = _host?.PickFolder("Choose the folder with EscapeFromTarkov.exe");
			}
			if (string.IsNullOrWhiteSpace(text5))
			{
				return State();
			}
			if (!GameInfo.LooksLikeGame(text5))
			{
				throw new HttpError(400, "There is no EscapeFromTarkov.exe in this folder.");
			}
			OpenGame(text5);
			return State();
		}
		case "settings":
		{
			Settings settings = Body<Settings>(req);
			if (settings != null)
			{
				bool flag2 = (settings.SptVersionOverride ?? "") != (_settings.SptVersionOverride ?? "");
				_settings.KeepConfigs = settings.KeepConfigs;
				_settings.InstallDependencies = settings.InstallDependencies;
				_settings.KeepBackups = Math.Clamp(settings.KeepBackups, 3, 500);
				_settings.KeepDownloads = settings.KeepDownloads;
				_settings.MakeBackups = settings.MakeBackups;
				_settings.SptVersionOverride = (string.IsNullOrWhiteSpace(settings.SptVersionOverride) ? null : settings.SptVersionOverride.Trim());
				_settings.AutoConfirm = settings.AutoConfirm;
				_settings.Favorites = settings.Favorites ?? _settings.Favorites;
				_settings.CheckAppUpdates = settings.CheckAppUpdates;
				_host?.SaveSettings(_settings);
				if (flag2 && _mgr != null)
				{
					OpenGame(_mgr.Game.Root);
				}
			}
			return State();
		}
		case "spt-versions":
			if (_sptVersions == null)
			{
				_sptVersions = await _api.SptVersions(_stop.Token);
			}
			return _sptVersions;
		case "categories":
			if (_categories == null)
			{
				_categories = (await _api.Categories(_stop.Token)).OrderBy((ApiCategory c) => c.Title).ToList();
			}
			return _categories;
		case "mods":
			return await Mods(req);
		case "mod":
			return await ModDetail(int.Parse(parts[1]));
		case "recommendations":
			return await Recommendations();
		case "addons":
			return await Addons(req);
		case "addon":
			return new
			{
				versions = await _api.AddonVersions(int.Parse(parts[1]), _stop.Token)
			};
		case "addondetail":
			return await AddonDetail(int.Parse(parts[1]));
		case "installed":
			if (parts.Length == 1)
			{
				if (QB(req, "check"))
				{
					await Rescan(checkUpdates: true);
				}
				else if (QB(req, "rescan") || _entries.Count == 0)
				{
					await Rescan(checkUpdates: false);
				}
				return InstalledView();
			}
			if (httpMethod != "POST")
			{
				throw new HttpError(405, "POST");
			}
			if (parts[1] == "deps")
			{
				return await MissingDeps(Body<KeysBody>(req)?.Keys ?? new List<string>());
			}
			return await InstalledAction(parts[1], Body<KeysBody>(req)?.Keys ?? new List<string>());
		case "profiles":
			if (_mgr == null)
			{
				throw new HttpError(400, "Set the SPT folder first.");
			}
			if (parts.Length == 1)
			{
				return ProfilesView();
			}
			if (httpMethod != "POST")
			{
				throw new HttpError(405, "POST");
			}
			return await ProfileAction(parts[1], Body<ProfileBody>(req) ?? new ProfileBody());
		case "run":
			if (httpMethod != "POST")
			{
				throw new HttpError(405, "POST");
			}
			return RunTool(Body<RunBody>(req));
		case "fix":
			if (httpMethod != "POST")
			{
				throw new HttpError(405, "POST");
			}
			return await Fix(Body<FixBody>(req));
		case "install":
		{
			EnsureClosed();
			InstallBody installBody = Body<InstallBody>(req);
			Job job2 = ((installBody.AddonId > 0) ? AddonJob(installBody.AddonId, installBody.VersionId, installBody.Name) : ModJob(installBody.ModId, installBody.VersionId, installBody.Name));
			Enqueue(job2);
			return job2;
		}
		case "update":
		{
			EnsureClosed();
			List<string> keys = Body<KeysBody>(req)?.Keys;
			List<InstalledEntry> list = _entries.Where((InstalledEntry e) => e.Update != null && (keys == null || keys.Count == 0 || keys.Contains(e.Key))).ToList();
			if (list.Count == 0)
			{
				throw new HttpError(400, "No updates selected.");
			}
			Job job = UpdateJob(list);
			Enqueue(job);
			return job;
		}
		case "upload":
		{
			EnsureClosed();
			string name = Path.GetFileName(Q(req, "name") ?? "mod.zip");
			string text4 = Path.Combine(M.DownloadDir, "up" + Guid.NewGuid().ToString("N").Substring(0, 8));
			Directory.CreateDirectory(text4);
			string file = Path.Combine(text4, name);
			using (FileStream fs = File.Create(file))
			{
				await req.InputStream.CopyToAsync(fs);
			}
			Job job3 = FileJob(file, name);
			Enqueue(job3);
			return job3;
		}
		case "jobs":
		{
			if (parts.Length == 1)
			{
				lock (_jobs)
				{
					return _jobs.OrderByDescending((Job j) => j.Created).Take(40).ToList();
				}
			}
			Job job4;
			lock (_jobs)
			{
				job4 = _jobs.FirstOrDefault((Job j) => j.Id == parts[1]);
			}
			if (job4 == null)
			{
				throw new HttpError(404, "Job not found.");
			}
			if (parts.Length > 2 && parts[2] == "confirm")
			{
				job4.Decision?.TrySetResult(result: true);
			}
			else if (parts.Length > 2 && parts[2] == "cancel")
			{
				job4.Decision?.TrySetResult(result: false);
				job4.Cts.Cancel();
			}
			else if (parts.Length > 2 && parts[2] == "dismiss")
			{
				lock (_jobs)
				{
					_jobs.Remove(job4);
				}
			}
			else
			{
				bool flag = parts.Length > 2 && parts[2] == "retry";
				if (flag)
				{
					string state = job4.State;
					flag = ((state == "failed" || state == "cancelled") ? true : false);
				}
				if (flag)
				{
					EnsureClosed();
					Job job5 = new Job
					{
						Title = job4.Title,
						Run = job4.Run,
						RetryOf = job4.Id
					};
					lock (_jobs)
					{
						_jobs.Remove(job4);
					}
					Enqueue(job5);
					return job5;
				}
			}
			return job4;
		}
		case "backups":
			if (_mgr == null)
			{
				throw new HttpError(400, "Set the SPT folder first.");
			}
			if (parts.Length > 1 && parts[1] == "delete" && httpMethod == "POST")
			{
				await _lock.WaitAsync();
				try
				{
					int value2 = Transaction.DeleteAll(M.Game);
					Log($"Deleted all backups ({value2})");
				}
				finally
				{
					_lock.Release();
				}
			}
			var (count, bytes) = Transaction.BackupSize(M.Game);
			return new { count, bytes };
		case "history":
		{
			if (parts.Length == 1)
			{
				return (from t in Transaction.History(M.Game)
					select new { t.Id, t.Title, t.Time, t.Done, t.Undone, t.Summary, t.BackupBytes, t.NoBackup, t.Undoable }).ToList();
			}
			EnsureClosed();
			TxInfo tx = Transaction.History(M.Game).FirstOrDefault((TxInfo t) => t.Id == parts[1]) ?? throw new HttpError(404, "Not found.");
			await _lock.WaitAsync();
			try
			{
				List<string> problems = await Task.Run(() => M.UndoUntil(tx));
				await Rescan(checkUpdates: false, locked: true);
				return new { problems };
			}
			finally
			{
				_lock.Release();
			}
		}
		case "open":
		{
			OpenBody openBody = Body<OpenBody>(req);
			if (openBody != null && openBody.Url != null && (openBody.Url.StartsWith("https://") || openBody.Url.StartsWith("http://")))
			{
				_host?.OpenExternal(openBody.Url);
			}
			else if (openBody != null && openBody.File != null)
			{
				string fullPath = Path.GetFullPath(openBody.File);
				string value = Path.GetFullPath(Path.Combine(M.Game.ManagerDir, "manual")) + Path.DirectorySeparatorChar;
				if (!fullPath.StartsWith(value, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
				{
					throw new HttpError(404, "File not found.");
				}
				_host?.OpenExternal(fullPath);
			}
			else if (openBody != null && openBody.Folder != null)
			{
				string text6 = openBody.Folder switch
				{
					"game" => M.Game.Root, 
					"plugins" => M.Game.Abs("BepInEx/plugins"), 
					"server" => M.Game.Abs(M.Game.ServerModsRel), 
					"backups" => Transaction.BackupsDir(M.Game), 
					"data" => M.Game.ManagerDir, 
					"config" => M.Game.Abs("BepInEx/config"), 
					_ => EntryFolder(openBody.Folder, openBody.Part), 
				};
				if (text6 != null)
				{
					if (!File.Exists(text6) && !Directory.Exists(text6))
					{
						if (openBody.Folder.Contains(':'))
						{
							throw new HttpError(404, "That folder does not exist (any more). Rescan.");
						}
						Directory.CreateDirectory(text6);
					}
					_host?.OpenExternal(text6);
				}
			}
			return new
			{
				ok = true
			};
		}
		case "launch":
			return Launch();
		case "cloud":
			return await CloudRoute(req, parts, httpMethod);
		case "appupdate":
			if (parts.Length > 1 && parts[1] == "install" && httpMethod == "POST")
			{
				StartAppUpdate();
				return AppUpdateView();
			}
			if (QB(req, "check"))
			{
				await CheckApp(manual: true);
			}
			return AppUpdateView();
		case "support":
		{
			if (httpMethod != "POST")
			{
				throw new HttpError(405, "POST");
			}
			List<string> log;
			lock (_log)
			{
				log = _log.ToList();
			}
			string text2 = ExportText();
			string text3 = await Task.Run(() => SupportPackage.Build(M.Game, _settings, _entries, log, text2));
			Log("Support package: " + text3);
			_host?.OpenExternal(text3);
			return new
			{
				file = text3
			};
		}
		case "configs":
		{
			InstalledEntry installedEntry2 = _entries.FirstOrDefault((InstalledEntry x) => x.Key == Q(req, "key")) ?? throw new HttpError(404, "Mod not found. Rescan.");
			List<string> source = ModConfigs.Find(M.Game, installedEntry2, ViewRoots(installedEntry2));
			return new
			{
				name = installedEntry2.Name,
				enabled = installedEntry2.Enabled,
				gameRunning = AnyRunning(GameProcs),
				serverRunning = AnyRunning(ServerProcs),
				files = source.Select((string f) => new
				{
					path = f,
					size = new FileInfo(M.Game.Abs(f)).Length,
					time = File.GetLastWriteTime(M.Game.Abs(f))
				})
			};
		}
		case "config":
		{
			string key = Q(req, "key");
			string text = Q(req, "path");
			ConfigBody configBody = null;
			if (httpMethod == "POST")
			{
				configBody = Body<ConfigBody>(req);
				key = configBody?.Key;
				text = configBody?.Path;
			}
			InstalledEntry installedEntry = _entries.FirstOrDefault((InstalledEntry x) => x.Key == key) ?? throw new HttpError(404, "Mod not found. Rescan.");
			if (!ModConfigs.Find(M.Game, installedEntry, ViewRoots(installedEntry)).Contains(Rel.Norm(text), Rel.Cmp))
			{
				throw new HttpError(403, "That file is not a settings file of this mod.");
			}
			string path = M.Game.Abs(Rel.Norm(text));
			if (httpMethod != "POST")
			{
				return new
				{
					path = text,
					text = File.ReadAllText(path)
				};
			}
			bool num = Rel.Norm(text).StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase) && !IsServerRoot(Rel.Norm(text));
			if (num && AnyRunning(GameProcs))
			{
				throw new HttpError(409, "The game is running – it writes this file itself when it closes, so your changes would be lost. Close the game first.");
			}
			if (!num && AnyRunning(ServerProcs))
			{
				throw new HttpError(409, "The SPT server is running – it only reads this file at start. Close the server first.");
			}
			ModConfigs.Save(M.Game, Rel.Norm(text), configBody.Text ?? "");
			if (!num && Cloud.Ready)
			{
				_settings.CloudServerConfigEdited = DateTime.Now;
				_host?.SaveSettings(_settings);
			}
			Log($"Saved settings: {text.Replace('/', '\\')} ({installedEntry.Name}) – old version in SPTModManager\\config-backups");
			return new
			{
				ok = true
			};
		}
		case "img":
			return await Image(Q(req, "u"));
		case "export":
			return Export(Q(req, "format"));
		default:
			throw new HttpError(404, "unknown: " + route);
		}
	}

	private object State()
	{
		GameInfo gameInfo = _mgr?.Game;
		return new
		{
			version = UiServer.AppVersion,
			gamePath = (gameInfo?.Root ?? _settings.GamePath),
			ready = (gameInfo != null),
			serverRel = gameInfo?.ServerRel,
			serverMods = gameInfo?.ServerModsRel,
			sptVersion = gameInfo?.SptVersion,
			sptSource = gameInfo?.SptVersionSource,
			running = new
			{
				game = AnyRunning(GameProcs),
				server = AnyRunning(ServerProcs)
			},
			settings = _settings,
			installedCount = Enumerable.Count(_entries, (InstalledEntry e) => !e.Core),
			updates = Enumerable.Count(_entries, (InstalledEntry e) => e.Update != null),
			checkedUpdates = _updatesChecked,
			problems = Enumerable.Count(_entries, (InstalledEntry e) => e.Problems.Any((Problem p) => p.Severity == "error")),
			busy = _jobs.Any((Job j) =>
			{
				switch (j.State)
				{
				case "queued":
				case "downloading":
				case "preparing":
				case "installing":
					return true;
				default:
					return false;
				}
			}),
			confirm = (from j in _jobs
				where j.State == "confirm"
				select j.Id).FirstOrDefault(),
			app = AppUpdateView()
		};
	}

	private async Task FillDeps(IEnumerable<(string guid, string version)> mods)
	{
		List<(string, string)> list = mods.Where(((string guid, string version) m) => !string.IsNullOrEmpty(m.guid) && !string.IsNullOrEmpty(m.version) && !_directDeps.ContainsKey(m.guid + ":" + m.version)).Distinct().ToList();
		if (list.Count == 0)
		{
			return;
		}
		try
		{
			using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
			cts.CancelAfter(TimeSpan.FromSeconds(8L));
			foreach (KeyValuePair<string, List<ApiDependency>> item in await _api.DependenciesMany(list, _mgr?.Game.SptVersion, cts.Token))
			{
				_directDeps[item.Key] = item.Value;
			}
		}
		catch (Exception ex)
		{
			Log("Dependency lookup failed: " + ex.Message);
		}
	}

	private List<object> DepView(IEnumerable<(string guid, string name)> deps)
	{
		List<object> list = new List<object>();
		foreach (var item in from g in deps.GroupBy(((string guid, string name) d) => d.guid, StringComparer.OrdinalIgnoreCase)
			select g.First())
		{
			var (guid, text) = item;
			if (!guid.StartsWith("com.SPT.", StringComparison.OrdinalIgnoreCase))
			{
				InstalledEntry installedEntry = (from x in _entries
					where x.Guids.Contains(guid, StringComparer.OrdinalIgnoreCase)
					orderby x.Enabled descending
					select x).FirstOrDefault();
				string guid2 = guid;
				string name = installedEntry?.Name ?? text ?? guid;
				string key = installedEntry?.Key;
				string state;
				if (installedEntry != null)
				{
					state = (installedEntry.Enabled ? "on" : "off");
				}
				else
				{
					state = "missing";
				}
				list.Add(new
				{
					guid = guid2,
					name = name,
					key = key,
					state = state
				});
			}
		}
		return list;
	}

	private IEnumerable<(string guid, string name)> NeedsOf(InstalledEntry e)
	{
		foreach (DependencyInfo item in e.Dependencies.Where((DependencyInfo d) => d.Hard))
		{
			yield return (guid: item.Guid, name: null);
		}
		if (e.Guids.Count <= 0 || string.IsNullOrEmpty(e.Version))
		{
			yield break;
		}
		foreach (string guid in e.Guids)
		{
			if (!_directDeps.TryGetValue(guid + ":" + e.Version, out var value))
			{
				continue;
			}
			foreach (ApiDependency item2 in value.Where((ApiDependency d) => !d.Conflict))
			{
				yield return (guid: item2.Guid, name: item2.Name);
			}
		}
	}

	private object ModCard(ApiMod m)
	{
		_ = _mgr?.Game.SptVersion;
		ApiVersion apiVersion = m.Versions?.OrderByDescending((ApiVersion v) => v.Version, Comparer<string>.Create(VersionUtil.Compare)).FirstOrDefault();
		InstalledEntry installedEntry = Find(m.Guid, m.Id);
		List<ApiDependency> value;
		return new
		{
			Id = m.Id,
			Guid = m.Guid,
			Name = m.Name,
			Teaser = m.Teaser,
			Thumbnail = m.Thumbnail,
			Downloads = m.Downloads,
			endorsements = m.Endorsements,
			author = m.Author,
			page = m.Page,
			category = m.Category?.Title,
			fika = (m.Fika == true),
			ads = m.ContainsAds,
			cheat = m.CheatNotice,
			featured = m.Featured,
			updated = m.UpdatedAt,
			latest = apiVersion?.Version,
			latestSpt = apiVersion?.SptConstraint,
			installed = ((installedEntry == null) ? null : new
			{
				Key = installedEntry.Key,
				Version = installedEntry.Version,
				Enabled = installedEntry.Enabled,
				update = installedEntry.Update?.NewVersion
			}),
			deps = ((m.Guid != null && apiVersion != null && _directDeps.TryGetValue(m.Guid + ":" + apiVersion.Version, out value)) ? DepView(from d in value
				where !d.Conflict
				select (Guid: d.Guid, Name: d.Name)) : null)
		};
	}

	private async Task<object> Mods(HttpListenerRequest req)
	{
		string spt = Q(req, "spt");
		if (spt == "installed")
		{
			spt = _mgr?.Game.SptVersion;
		}
		int perPage = Math.Clamp(QI(req, "perPage", 20), 5, 60);
		bool hideInstalled = QB(req, "hideInstalled");
		bool hideAds = QB(req, "hideAds");
		bool hideCheats = QB(req, "hideCheats");
		if (QB(req, "fresh"))
		{
			await _resultLock.WaitAsync();
			_resultCache.Clear();
			_resultLock.Release();
		}
		ApiPage<ApiMod> page;
		if (!string.IsNullOrEmpty(Q(req, "ids")))
		{
			List<int> ids = (from x in Q(req, "ids").Split(',')
				select int.TryParse(x, out var result) ? result : 0 into i
				where i > 0
				select i).ToList();
			List<ApiMod> list = await _api.ModsById(ids, _stop.Token);
			page = new ApiPage<ApiMod>
			{
				Items = list,
				Page = 1,
				LastPage = 1,
				Total = list.Count
			};
		}
		else
		{
			if (hideInstalled | hideAds | hideCheats)
			{
				List<ApiMod> kept = (await AllResults(Q(req, "q"), spt, Q(req, "sort") ?? "-downloads", QI(req, "category"), QB(req, "fika"))).Where((ApiMod m) => (!hideInstalled || Find(m.Guid, m.Id) == null) && (!hideAds || !m.ContainsAds) && (!hideCheats || !m.CheatNotice)).ToList();
				if (Q(req, "sort") == "-updated_at")
				{
					kept = ByNewestVersion(kept);
				}
				int last = Math.Max(1, (kept.Count + perPage - 1) / perPage);
				int pg = Math.Clamp(QI(req, "page", 1), 1, last);
				List<ApiMod> slice = kept.Skip((pg - 1) * perPage).Take(perPage).ToList();
				await FillDeps(slice.Select(LatestKey));
				return new
				{
					items = slice.Select(ModCard).ToList(),
					page = pg,
					lastPage = last,
					total = kept.Count
				};
			}
			page = Q(req, "sort") == "-updated_at"
				? await RecentlyUpdated(Q(req, "q"), spt, Math.Max(1, QI(req, "page", 1)), perPage, QI(req, "category"), QB(req, "fika"))
				: await _api.Search(Q(req, "q"), spt, Q(req, "sort") ?? "-downloads", Math.Max(1, QI(req, "page", 1)), perPage, _stop.Token, QI(req, "category"), QB(req, "fika"), withVersions: true);
		}
		foreach (ApiMod item in page.Items)
		{
			_modCache[item.Id] = item;
		}
		await FillDeps(page.Items.Select(LatestKey));
		return new
		{
			items = page.Items.Select(ModCard).ToList(),
			page = page.Page,
			lastPage = page.LastPage,
			total = page.Total
		};
	}

	/// <summary>When the mod's newest version was added. sp-mod.com sorts "Recently Updated" by this, not by edits of the mod page.</summary>
	private static DateTime NewestVersion(ApiMod m)
	{
		return m.Versions?.Max((ApiVersion v) => v.CreatedAt ?? v.PublishedAt) ?? DateTime.MinValue;
	}

	private static List<ApiMod> ByNewestVersion(IEnumerable<ApiMod> mods)
	{
		return mods.OrderByDescending(NewestVersion).ToList();
	}

	/// <summary>
	/// The API can only sort by the last change of any kind. A new version is such a change too, so once the list has been
	/// read back to some moment, every mod with a version newer than that moment has been seen: those are in their final order.
	/// </summary>
	private async Task<ApiPage<ApiMod>> RecentlyUpdated(string q, string spt, int page, int perPage, int category, bool fika)
	{
		int need = page * perPage;
		Dictionary<int, ApiMod> seen = new Dictionary<int, ApiMod>();
		List<ApiMod> sorted = null;
		int total = 0;
		for (int n = 1; n <= 8; n++)
		{
			ApiPage<ApiMod> part = await _api.Search(q, spt, "-updated_at", n, 50, _stop.Token, category, fika, withVersions: true);
			total = part.Total;
			foreach (ApiMod m in part.Items)
			{
				seen[m.Id] = m;
			}
			bool all = n >= part.LastPage || part.Items.Count == 0;
			DateTime readBackTo = part.Items.LastOrDefault()?.UpdatedAt ?? DateTime.MaxValue;
			if (all || seen.Values.Count((ApiMod m) => NewestVersion(m) >= readBackTo) >= need)
			{
				sorted = ByNewestVersion(seen.Values);
				break;
			}
		}
		if (sorted == null)
		{
			sorted = ByNewestVersion(await AllResults(q, spt, "-updated_at", category, fika));
			total = sorted.Count;
		}
		int last = Math.Max(1, (total + perPage - 1) / perPage);
		return new ApiPage<ApiMod>
		{
			Items = sorted.Skip((page - 1) * perPage).Take(perPage).ToList(),
			Page = page,
			LastPage = last,
			Total = total
		};
	}

	private static (string, string) LatestKey(ApiMod m)
	{
		return (m.Guid, m.Versions?.OrderByDescending((ApiVersion v) => v.Version, Comparer<string>.Create(VersionUtil.Compare)).FirstOrDefault()?.Version);
	}

	private async Task<List<ApiMod>> AllResults(string q, string spt, string sort, int category, bool fika)
	{
		string key = $"{q}|{spt}|{sort}|{category}|{fika}";
		await _resultLock.WaitAsync();
		try
		{
			if (_resultCache.TryGetValue(key, out (DateTime, List<ApiMod>) value) && DateTime.UtcNow - value.Item1 < TimeSpan.FromMinutes(5L))
			{
				return value.Item2;
			}
			ApiPage<ApiMod> apiPage = await _api.Search(q, spt, sort, 1, 50, _stop.Token, category, fika, withVersions: true);
			List<ApiMod>[] pages = new List<ApiMod>[Math.Min(apiPage.LastPage, 60) + 1];
			pages[1] = apiPage.Items;
			SemaphoreSlim gate = new SemaphoreSlim(4);
			try
			{
				await Task.WhenAll(Enumerable.Range(2, Math.Max(0, pages.Length - 2)).Select((Func<int, Task>)(async (int n) =>
				{
					await gate.WaitAsync();
					try
					{
						List<ApiMod>[] array = pages;
						List<ApiMod>[] array2 = array;
						array2[n] = (await _api.Search(q, spt, sort, n, 50, _stop.Token, category, fika, withVersions: true)).Items;
					}
					finally
					{
						gate.Release();
					}
				})));
				List<ApiMod> list = new List<ApiMod>();
				HashSet<int> hashSet = new HashSet<int>();
				foreach (List<ApiMod> item in pages.Skip(1))
				{
					foreach (ApiMod item2 in item ?? new List<ApiMod>())
					{
						if (hashSet.Add(item2.Id))
						{
							list.Add(item2);
							_modCache[item2.Id] = item2;
						}
					}
				}
				_resultCache[key] = (DateTime.UtcNow, list);
				if (_resultCache.Count > 20)
				{
					foreach (string item3 in _resultCache.OrderBy((KeyValuePair<string, (DateTime at, List<ApiMod> list)> x) => x.Value.at).Take(5).Select((KeyValuePair<string, (DateTime at, List<ApiMod> list)> x) =>
					{
						KeyValuePair<string, (DateTime, List<ApiMod>)> keyValuePair = x;
						return keyValuePair.Key;
					})
						.ToList())
					{
						_resultCache.Remove(item3);
					}
				}
				return list;
			}
			finally
			{
				if (gate != null)
				{
					((IDisposable)gate).Dispose();
				}
			}
		}
		finally
		{
			_resultLock.Release();
		}
	}

	private async Task<object> ModDetail(int id)
	{
		Task<ApiMod> mod = _api.Mod(id, _stop.Token);
		Task<List<ApiVersion>> all = _api.Versions(id, null, _stop.Token);
		Task<List<ApiVersion>> comp = (string.IsNullOrEmpty(_mgr?.Game.SptVersion) ? Task.FromResult(new List<ApiVersion>()) : _api.Versions(id, _mgr.Game.SptVersion, _stop.Token));
		InlineArray3<Task> buffer = default;
		buffer[0] = mod;
		buffer[1] = all;
		buffer[2] = comp;
		await Task.WhenAll(buffer);
		HashSet<int> ok = comp.Result.Select((ApiVersion v) => v.Id).ToHashSet();
		HashSet<int> near = (from v in all.Result
			where !ok.Contains(v.Id) && VersionUtil.SameMinor(v.SptConstraint, _mgr?.Game.SptVersion)
			select v.Id).ToHashSet();
		ApiMod result = mod.Result;
		_modCache[result.Id] = result;
		InstalledEntry installedEntry = Find(result.Guid, result.Id);
		return new
		{
			Id = result.Id,
			Guid = result.Guid,
			Name = result.Name,
			Teaser = result.Teaser,
			Description = result.Description,
			Thumbnail = result.Thumbnail,
			Downloads = result.Downloads,
			endorsements = result.Endorsements,
			author = result.Author,
			page = result.Page,
			category = result.Category?.Title,
			fika = (result.Fika == true),
			ads = result.ContainsAds,
			cheat = result.CheatNotice,
			installed = ((installedEntry == null) ? null : new
			{
				Key = installedEntry.Key,
				Version = installedEntry.Version,
				Enabled = installedEntry.Enabled,
				update = installedEntry.Update?.NewVersion
			}),
			versions = from v in all.Result.OrderByDescending((ApiVersion v) => ok.Contains(v.Id) || near.Contains(v.Id)).ThenByDescending((ApiVersion v) => v.Version, Comparer<string>.Create(VersionUtil.Compare))
				select new
				{
					Id = v.Id,
					Version = v.Version,
					SptConstraint = v.SptConstraint,
					Description = v.Description,
					ContentLength = v.ContentLength,
					PublishedAt = v.PublishedAt,
					Downloads = v.Downloads,
					fika = v.Fika,
					compatible = (ok.Contains(v.Id) || near.Contains(v.Id)),
					nearMatch = near.Contains(v.Id)
				}
		};
	}

	private async Task<object> Recommendations()
	{
		if (_mgr?.Game.SptVersion == null)
		{
			return new
			{
				items = new List<object>(),
				categories = new List<object>()
			};
		}
		List<ApiMod> source = (from e in _entries
			where e.ModId > 0
			select _modCache.TryGetValue(e.ModId, out var value) ? value : null into m
			where m?.CategoryId.HasValue ?? false
			select m).ToList();
		List<IGrouping<(int Value, string Title), ApiMod>> top = (from m in source
			group m by (Value: m.CategoryId.Value, Title: m.Category?.Title) into g
			orderby g.Count() descending
			select g).Take(3).ToList();
		List<(int, string)> list = ((top.Count > 0) ? top.Select((IGrouping<(int Value, string Title), ApiMod> g) => g.Key).ToList() : new List<(int, string)> { (0, null) });
		List<object> results = new List<object>();
		HashSet<int> seen = new HashSet<int>();
		foreach (var item in list)
		{
			var (categoryId, title) = item;
			foreach (ApiMod item2 in (await _api.Search(null, _mgr.Game.SptVersion, "-downloads", 1, 30, _stop.Token, categoryId, fikaOnly: false, withVersions: true)).Items)
			{
				_modCache[item2.Id] = item2;
				if (Find(item2.Guid, item2.Id) == null && seen.Add(item2.Id) && !item2.CheatNotice)
				{
					results.Add(new
					{
						card = ModCard(item2),
						reason = ((title != null) ? ("Popular in " + title) : "Popular for your SPT version"),
						cat = title
					});
					if (Enumerable.Count(results, (object r) => ((dynamic)r).cat == title) >= 6)
					{
						break;
					}
				}
			}
		}
		return new
		{
			items = results,
			categories = top.Select((IGrouping<(int Value, string Title), ApiMod> g) => new
			{
				title = g.Key.Title,
				count = g.Count()
			}),
			analyzed = Enumerable.Count(_entries, (InstalledEntry e) => !e.Core)
		};
	}

	private async Task<object> Addons(HttpListenerRequest req)
	{
		if (_allAddons == null || (DateTime.Now - _addonsLoaded).TotalMinutes > 10.0 || QB(req, "reload"))
		{
			List<ApiAddon> all = new List<ApiAddon>();
			for (int p = 1; p <= 30; p++)
			{
				ApiPage<ApiAddon> apiPage = await _api.Addons(null, null, p, 100, 0, _stop.Token);
				all.AddRange(apiPage.Items);
				if (apiPage.Page >= apiPage.LastPage)
				{
					break;
				}
			}
			List<int> list = (from id in (from a in all
					where a.ModId > 0
					select a.ModId.Value).Distinct()
				where !_modCache.ContainsKey(id)
				select id).ToList();
			if (list.Count > 0)
			{
				foreach (ApiMod item in await _api.ModsById(list, _stop.Token))
				{
					_modCache[item.Id] = item;
				}
			}
			_allAddons = all;
			_addonsLoaded = DateTime.Now;
		}
		string q = (Q(req, "q") ?? "").Trim();
		IEnumerable<ApiAddon> source = _allAddons.Where((ApiAddon a) => q.Length == 0 || (a.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) || (a.Teaser ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) || (a.Owner?.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) || ParentName(a).Contains(q, StringComparison.OrdinalIgnoreCase));
		string text = Q(req, "filter");
		if (!(text == "ready"))
		{
			if (text == "installed")
			{
				source = source.Where((ApiAddon a) => _entries.Any((InstalledEntry e) => e.Key == "addon:" + a.Id));
			}
		}
		else
		{
			source = source.Where(ParentReady);
		}
		List<ApiAddon> list2 = ((Q(req, "sort") ?? "-downloads") switch
		{
			"-updated_at" => (IEnumerable<ApiAddon>)source.OrderByDescending((ApiAddon a) => a.UpdatedAt), 
			"-created_at" => source.OrderByDescending((ApiAddon a) => a.PublishedAt ?? a.UpdatedAt), 
			"name" => source.OrderBy((ApiAddon a) => a.Name, StringComparer.OrdinalIgnoreCase), 
			_ => source.OrderByDescending((ApiAddon a) => a.Downloads), 
		}).ToList();
		int num = Math.Clamp(QI(req, "perPage", 24), 6, 60);
		int num2 = Math.Max(1, (list2.Count + num - 1) / num);
		int num3 = Math.Clamp(QI(req, "page", 1), 1, num2);
		ApiPage<ApiAddon> apiPage2 = new ApiPage<ApiAddon>
		{
			Items = list2.Skip((num3 - 1) * num).Take(num).ToList(),
			Page = num3,
			LastPage = num2,
			Total = list2.Count
		};
		return new
		{
			items = apiPage2.Items.Select((ApiAddon a) =>
			{
				ApiMod apiMod = ((a.ModId > 0 && _modCache.TryGetValue(a.ModId.Value, out var value)) ? value : null);
				InstalledEntry installedEntry = ((apiMod != null) ? Find(apiMod.Guid, apiMod.Id) : null);
				InstalledEntry installedEntry2 = _entries.FirstOrDefault((InstalledEntry e) => e.Key == "addon:" + a.Id);
				return new
				{
					Id = a.Id,
					Name = a.Name,
					Teaser = a.Teaser,
					Thumbnail = a.Thumbnail,
					Downloads = a.Downloads,
					author = a.Owner?.Name,
					page = a.DetailUrl,
					ads = a.ContainsAds,
					updated = a.UpdatedAt,
					parent = ((apiMod == null) ? null : new
					{
						Id = apiMod.Id,
						Name = apiMod.Name,
						ready = (installedEntry?.Enabled ?? false)
					}),
					installed = ((installedEntry2 == null) ? null : new { installedEntry2.Key, installedEntry2.Version })
				};
			}).ToList(),
			page = apiPage2.Page,
			lastPage = apiPage2.LastPage,
			total = apiPage2.Total
		};
		string ParentName(ApiAddon a)
		{
			if (!(a.ModId > 0) || !_modCache.TryGetValue(a.ModId.Value, out var value))
			{
				return "";
			}
			return value.Name;
		}
		bool ParentReady(ApiAddon a)
		{
			if (a.ModId > 0 && _modCache.TryGetValue(a.ModId.Value, out var value))
			{
				InstalledEntry installedEntry = Find(value.Guid, value.Id);
				if (installedEntry != null)
				{
					return installedEntry.Enabled;
				}
			}
			return false;
		}
	}

	private async Task<object> AddonDetail(int id)
	{
		Task<ApiAddon> info = _api.Addon(id, _stop.Token);
		Task<List<ApiAddonVersion>> vers = _api.AddonVersions(id, _stop.Token);
		InlineArray2<Task> buffer = default;
		buffer[0] = info;
		buffer[1] = vers;
		await Task.WhenAll(buffer);
		ApiAddon a = info.Result;
		_addonInfo[id] = a;
		ApiMod parent = null;
		if (a.ModId > 0 && !_modCache.TryGetValue(a.ModId.Value, out parent))
		{
			try
			{
				parent = (await _api.ModsById(new int[1] { a.ModId.Value }, _stop.Token)).FirstOrDefault();
				if (parent != null)
				{
					_modCache[parent.Id] = parent;
				}
			}
			catch
			{
			}
		}
		InstalledEntry installedEntry = ((parent != null) ? Find(parent.Guid, parent.Id) : null);
		InstalledEntry installedEntry2 = _entries.FirstOrDefault((InstalledEntry e) => e.Key == "addon:" + id);
		return new
		{
			Id = a.Id,
			name = a.Name?.Trim(),
			Teaser = a.Teaser,
			Description = a.Description,
			Thumbnail = a.Thumbnail,
			Downloads = a.Downloads,
			author = a.Owner?.Name,
			page = a.DetailUrl,
			ads = a.ContainsAds,
			updated = a.UpdatedAt,
			published = a.PublishedAt,
			parent = ((parent == null) ? null : new
			{
				Id = parent.Id,
				Name = parent.Name,
				ready = (installedEntry?.Enabled ?? false),
				installed = installedEntry?.Version
			}),
			installed = ((installedEntry2 == null) ? null : new { installedEntry2.Key, installedEntry2.Version, installedEntry2.Enabled }),
			versions = from v in vers.Result.OrderByDescending((ApiAddonVersion v) => v.Version, Comparer<string>.Create(VersionUtil.Compare))
				select new { v.Id, v.Version, v.ModConstraint, v.Description, v.ContentLength, v.PublishedAt }
		};
	}

	private InstalledEntry Find(string guid, int modId)
	{
		return _entries.FirstOrDefault((InstalledEntry e) => (modId > 0 && e.ModId == modId) || (guid != null && e.Guids.Contains(guid, StringComparer.OrdinalIgnoreCase)));
	}

	private async Task Rescan(bool checkUpdates, bool locked = false)
	{
		if (_mgr == null)
		{
			return;
		}
		if (!locked)
		{
			await _lock.WaitAsync();
		}
		try
		{
			List<InstalledEntry> list = await Task.Run(() =>
			{
				_mgr.RemoveEmptyServerModFolders();
				return _mgr.Scanner.Scan();
			});
			if (checkUpdates)
			{
				try
				{
					await _mgr.CheckUpdates(list, _stop.Token);
					_updatesChecked = true;
					_lastCheck = DateTime.Now;
					_updateError = ((_api.FailedChecks.Count > 0) ? $"{_api.FailedChecks.Count} part(s) of the update check failed – some updates may be missing. Details in Settings → Log." : null);
				}
				catch (Exception ex)
				{
					Log("Update check failed: " + ex.Message);
					_updateError = "Update check failed: " + ex.Message;
					checkUpdates = false;
				}
			}
			if (!checkUpdates)
			{
				foreach (InstalledEntry e in list)
				{
					InstalledEntry installedEntry = _entries.FirstOrDefault((InstalledEntry o) => o.Key == e.Key || o.Guids.Intersect(e.Guids, StringComparer.OrdinalIgnoreCase).Any());
					if (installedEntry != null)
					{
						if (e.ModId == 0)
						{
							e.ModId = installedEntry.ModId;
						}
						InstalledEntry installedEntry2 = e;
						if (installedEntry2.SpModName == null)
						{
							installedEntry2.SpModName = installedEntry.SpModName;
						}
						e.Incompatible = installedEntry.Incompatible;
						if (installedEntry.Update != null && VersionUtil.Compare(installedEntry.Update.NewVersion, e.Version) > 0)
						{
							e.Update = installedEntry.Update;
						}
					}
				}
			}
			List<int> list2 = (from installedEntry3 in list
				where installedEntry3.ModId > 0 && (checkUpdates || !_modCache.TryGetValue(installedEntry3.ModId, out var value2) || value2.Versions == null)
				select installedEntry3.ModId).Distinct().ToList();
			if (list2.Count > 0)
			{
				try
				{
					foreach (ApiMod item in await _api.ModsById(list2, _stop.Token))
					{
						_modCache[item.Id] = item;
					}
				}
				catch
				{
				}
			}
			if (checkUpdates && !string.IsNullOrEmpty(_mgr.Game.SptVersion))
			{
				string spt = _mgr.Game.SptVersion;
				int num = 0;
				foreach (InstalledEntry item2 in list.Where((InstalledEntry installedEntry3) => installedEntry3.Update == null && installedEntry3.ModId > 0 && !installedEntry3.Core && (installedEntry3.Key == null || !installedEntry3.Key.StartsWith("addon:")) && installedEntry3.Version != null && installedEntry3.Version != "?"))
				{
					if (_modCache.TryGetValue(item2.ModId, out var value) && value.Versions != null && (string.IsNullOrEmpty(value.Guid) || item2.Guids.Count <= 0 || item2.Guids.Contains(value.Guid, StringComparer.OrdinalIgnoreCase)))
					{
						ApiVersion apiVersion = value.Versions.Where((ApiVersion v) => VersionUtil.Satisfies(v.SptConstraint, spt)).OrderByDescending((ApiVersion v) => v.Version, Comparer<string>.Create(VersionUtil.Compare)).FirstOrDefault();
						if (apiVersion != null && VersionUtil.Compare(apiVersion.Version, item2.Version) > 0)
						{
							item2.Update = new ApiUpdate
							{
								Guid = item2.Guids.FirstOrDefault(),
								Name = value.Name,
								ModId = value.Id,
								CurrentVersion = item2.Version,
								NewVersion = apiVersion.Version,
								Link = apiVersion.Link,
								Size = apiVersion.ContentLength,
								Reason = "version_list"
							};
							num++;
						}
					}
				}
				if (num > 0)
				{
					Log($"{num} more update(s) found by comparing the version lists: " + string.Join(", ", from installedEntry3 in list
						where installedEntry3.Update?.Reason == "version_list"
						select $"{installedEntry3.Name} {installedEntry3.Version}->{installedEntry3.Update.NewVersion}"));
				}
			}
			foreach (int id in (from installedEntry3 in list
				select AddonIdOf(installedEntry3.Key) into num2
				where num2 > 0 && !_addonInfo.ContainsKey(num2)
				select num2).Distinct().ToList())
			{
				ApiAddon a = _allAddons?.FirstOrDefault((ApiAddon x) => x.Id == id);
				if (a == null)
				{
					try
					{
						a = await _api.Addon(id, _stop.Token);
					}
					catch
					{
					}
				}
				if (a != null)
				{
					_addonInfo[id] = a;
				}
			}
			await FillDeps(list.Where((InstalledEntry installedEntry3) => installedEntry3.ModId > 0 || installedEntry3.Update != null).SelectMany((InstalledEntry installedEntry3) => installedEntry3.Guids.Select((string g) => (g: g, Version: installedEntry3.Version))));
			try
			{
				_doctor = await Task.Run(() => Doctor.Run(_mgr.Game, list));
			}
			catch (Exception ex2)
			{
				Log("Problem check failed: " + ex2);
			}
			try
			{
				AddConflicts(list);
			}
			catch (Exception ex3)
			{
				Log("Conflict check failed: " + ex3.Message);
			}
			_cfgCount = await Task.Run(() => list.ToDictionary((InstalledEntry installedEntry3) => installedEntry3.Key, (InstalledEntry e2) =>
			{
				try
				{
					return ModConfigs.Find(_mgr.Game, e2, ViewRootsOf(e2)).Count;
				}
				catch
				{
					return 0;
				}
			}));
			_entries = list;
		}
		finally
		{
			if (!locked)
			{
				_lock.Release();
			}
		}
	}

	private static int AddonIdOf(string key)
	{
		if (key == null || !key.StartsWith("addon:") || !int.TryParse(key.Substring(6), out var result))
		{
			return 0;
		}
		return result;
	}

	private async Task CheckApp(bool manual)
	{
		string text = SelfUpdate.RepoOf(_settings);
		if (string.IsNullOrEmpty(text))
		{
			if (manual)
			{
				throw new HttpError(400, "The update source is not set up in this version yet.");
			}
			return;
		}
		try
		{
			using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
			cts.CancelAfter(TimeSpan.FromSeconds(15L));
			_appRelease = await SelfUpdate.Latest(text, cts.Token);
			_appChecked = DateTime.Now;
			if (SelfUpdate.IsNewer(_appRelease))
			{
				Log($"ModStash {_appRelease.Version} is available (you have {UiServer.AppVersion}).");
			}
		}
		catch (Exception ex)
		{
			Log("ModStash update check failed: " + ex.Message);
			if (manual)
			{
				throw new HttpError(502, "Could not check for updates: " + ex.Message);
			}
		}
	}

	private object AppUpdateView()
	{
		return new
		{
			current = UiServer.AppVersion,
			variant = SelfUpdate.Variant,
			github = (string.IsNullOrEmpty(SelfUpdate.RepoOf(_settings)) ? null : ("https://github.com/" + SelfUpdate.RepoOf(_settings))),
			forge = (string.IsNullOrEmpty("") ? null : ""),
			dotnet = Environment.Version.ToString(3),
			configured = !string.IsNullOrEmpty(SelfUpdate.RepoOf(_settings)),
			@checked = _appChecked,
			available = (SelfUpdate.IsNewer(_appRelease) ? new
			{
				Version = _appRelease.Version,
				Notes = _appRelease.Notes,
				Page = _appRelease.Page,
				Size = _appRelease.Size,
				Published = _appRelease.Published,
				canInstall = (_appRelease.AssetUrl != null)
			} : null),
			state = _appState,
			progress = _appProgress,
			error = _appError
		};
	}

	private void StartAppUpdate()
	{
		if (!SelfUpdate.IsNewer(_appRelease))
		{
			throw new HttpError(400, "No newer version found.");
		}
		string appState = _appState;
		if (appState == "downloading" || appState == "installing")
		{
			return;
		}
		lock (_jobs)
		{
			if (_jobs.Any((Job j) =>
			{
				switch (j.State)
				{
				case "downloading":
				case "preparing":
				case "installing":
					return true;
				default:
					return false;
				}
			}))
			{
				throw new HttpError(409, "Wait until the mod installs in the queue are finished.");
			}
		}
		_appState = "downloading";
		_appProgress = 0.0;
		_appError = null;
		Task.Run(async () =>
		{
			_ = 1;
			try
			{
				string exe = await SelfUpdate.Download(_appRelease, (double p) =>
				{
					_appProgress = p;
				}, _stop.Token);
				_appState = "installing";
				Log("Updating ModStash to " + _appRelease.Version + " – restarting …");
				await Task.Delay(800);
				SelfUpdate.Apply(exe);
			}
			catch (Exception ex)
			{
				_appState = "failed";
				_appError = ex.Message;
				Log("ModStash update failed: " + ex.Message);
			}
		});
	}

	private void AddConflicts(List<InstalledEntry> list)
	{
		List<InstalledEntry> source = list.Where((InstalledEntry installedEntry) => installedEntry.Enabled && !installedEntry.Core).ToList();
		Dictionary<string, List<InstalledEntry>> dictionary = new Dictionary<string, List<InstalledEntry>>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item in source.Where((InstalledEntry installedEntry) => installedEntry.Record != null))
		{
			foreach (string file in item.Record.Files)
			{
				if (!dictionary.TryGetValue(file, out var value))
				{
					List<InstalledEntry> list2 = (dictionary[file] = new List<InstalledEntry>());
					value = list2;
				}
				if (!value.Contains(item))
				{
					value.Add(item);
				}
			}
		}
		foreach (IGrouping<string, KeyValuePair<string, List<InstalledEntry>>> item2 in dictionary.Where((KeyValuePair<string, List<InstalledEntry>> kv) =>
		{
			KeyValuePair<string, List<InstalledEntry>> keyValuePair = kv;
			if (keyValuePair.Value.Count > 1)
			{
				keyValuePair = kv;
				return !IsHarmlessShared(keyValuePair.Key);
			}
			return false;
		}).GroupBy((KeyValuePair<string, List<InstalledEntry>> kv) =>
		{
			KeyValuePair<string, List<InstalledEntry>> keyValuePair = kv;
			return string.Join("|", from x in keyValuePair.Value
				select x.Key into x
				orderby x
				select x);
		}))
		{
			List<InstalledEntry> value2 = item2.First().Value;
			List<string> list4 = item2.Select((KeyValuePair<string, List<InstalledEntry>> kv) => kv.Key.Replace('/', '\\')).ToList();
			foreach (InstalledEntry e in value2)
			{
				e.Problems.Add(new Problem
				{
					Severity = "warn",
					Source = "Files",
					Title = $"Shares {list4.Count} file{((list4.Count > 1) ? "s" : "")} with {string.Join(", ", from x in value2
						where x != e
						select x.Name)}",
					Detail = "These files belong to more than one mod, so the one installed last replaced the others' version: " + string.Join(", ", list4.Take(5)) + ((list4.Count > 5) ? $" … (+{list4.Count - 5})" : "") + ".",
					Fix = "Usually fine for shared libraries. If one of the mods misbehaves, reinstall it last (or ask its author which version it needs)."
				});
			}
		}
	}

	private static bool IsHarmlessShared(string rel)
	{
		if (!rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
		{
			return rel.EndsWith("LICENSE", StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private async Task<Job> ExtensionInstall(int modId)
	{
		if (_mgr == null || modId <= 0)
		{
			throw new HttpError(400, "Set the SPT folder in ModStash first.");
		}
		EnsureClosed();
		if (_entries.Count == 0)
		{
			await Rescan(checkUpdates: false);
		}
		lock (_extJobs)
		{
			if (_extJobs.TryGetValue(modId, out var value) && value.State != "done" && value.State != "failed" && value.State != "cancelled" && value.State != "manual")
			{
				return value;
			}
			List<InstalledEntry> list = _entries.Where((InstalledEntry e) => e.ModId == modId && e.Update != null).ToList();
			if (list.Count == 0 && _entries.Any((InstalledEntry e) => e.ModId == modId))
			{
				throw new HttpError(400, "Already installed and up to date.");
			}
			Job job = ((list.Count > 0) ? UpdateJob(list) : ModJob(modId, 0));
			Enqueue(job);
			return _extJobs[modId] = job;
		}
	}

	private Job FindJob(string id)
	{
		lock (_jobs)
		{
			return _jobs.FirstOrDefault((Job j) => j.Id == id) ?? throw new HttpError(404, "Job not found.");
		}
	}

	private async Task<object> ExtensionView(bool check)
	{
		if (check)
		{
			await Rescan(checkUpdates: true);
		}
		else if (_entries.Count == 0)
		{
			await Rescan(checkUpdates: false);
		}
		return new
		{
			app = "ModStash",
			version = UiServer.AppVersion,
			sptVersion = _mgr?.Game.SptVersion,
			checkedUpdates = _updatesChecked,
			lastCheck = (_updatesChecked ? new DateTime?(_lastCheck) : ((DateTime?)null)),
			updateError = _updateError,
			mods = (from e in _entries.ToList()
				where !e.Core
				select e).Select((InstalledEntry e) =>
			{
				ApiMod apiMod = ((e.ModId > 0 && _modCache.TryGetValue(e.ModId, out var value)) ? value : null);
				return new
				{
					id = e.ModId,
					name = e.Name,
					siteName = (e.SpModName ?? apiMod?.Name),
					version = e.Version,
					enabled = e.Enabled,
					newVersion = e.Update?.NewVersion,
					incompatible = e.Incompatible,
					page = apiMod?.Page
				};
			}).ToList()
		};
	}

	private object InstalledView()
	{
		Dictionary<string, List<InstalledEntry>> requirers = new Dictionary<string, List<InstalledEntry>>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item in _entries.Where((InstalledEntry o) => !o.Core))
		{
			foreach (var item2 in NeedsOf(item))
			{
				if (item2.guid != null)
				{
					if (!requirers.TryGetValue(item2.guid, out var value))
					{
						List<InstalledEntry> list = (requirers[item2.guid] = new List<InstalledEntry>());
						value = list;
					}
					if (!value.Contains(item))
					{
						value.Add(item);
					}
				}
			}
		}
		return new
		{
			items = _entries.Select((InstalledEntry e) =>
			{
				ApiMod apiMod = ((e.ModId > 0 && _modCache.TryGetValue(e.ModId, out var value2)) ? value2 : null);
				int aid = AddonIdOf(e.Key);
				ApiAddon apiAddon = ((aid <= 0) ? null : (_addonInfo.TryGetValue(aid, out var value3) ? value3 : _allAddons?.FirstOrDefault((ApiAddon x) => x.Id == aid)));
				int value4;
				return new
				{
					Key = e.Key,
					Name = e.Name,
					Version = e.Version,
					kind = e.KindText,
					Enabled = e.Enabled,
					Managed = e.Managed,
					Core = e.Core,
					Notes = e.Notes,
					Guids = e.Guids,
					ModId = e.ModId,
					installedAt = e.InstalledAt,
					roots = from r in ViewRoots(e)
						select r.Replace('/', '\\'),
					hasClient = ViewRoots(e).Any((string r) => !IsServerRoot(r)),
					hasServer = ViewRoots(e).Any(IsServerRoot),
					source = (e.Core ? "SPT" : ((!e.Managed) ? "manual" : (e.Record?.Source ?? "Manager"))),
					update = ((e.Update == null) ? null : new
					{
						e.Update.NewVersion,
						e.Update.Size
					}),
					incompatible = e.Incompatible,
					thumbnail = (apiMod?.Thumbnail ?? apiAddon?.Thumbnail),
					category = apiMod?.Category?.Title,
					author = (apiMod?.Author ?? apiAddon?.Owner?.Name),
					page = (apiMod?.Page ?? apiAddon?.DetailUrl),
					siteName = (e.SpModName ?? apiMod?.Name),
					fika = (apiMod?.Fika.GetValueOrDefault() ?? false),
					needs = DepView(NeedsOf(e)),
					tools = (from t in ToolsOf(e)
						select new
						{
							name = Path.GetFileNameWithoutExtension(t),
							path = t
						}).ToList(),
					requiredBy = (from o in (from o in e.Guids.SelectMany((string g) => requirers.TryGetValue(g, out var value5) ? value5 : new List<InstalledEntry>())
							where o != e
							select o).Distinct()
						select new { o.Name, o.Key, o.Enabled }).ToList(),
					configs = (_cfgCount.TryGetValue(e.Key, out value4) ? value4 : 0),
					problems = e.Problems.Select((Problem p) => new { p.Severity, p.Title, p.Detail, p.Fix, p.Action, p.ActionArg, p.ActionLabel, p.Source, p.Count })
				};
			}).ToList(),
			checkedUpdates = _updatesChecked,
			lastCheck = (_updatesChecked ? new DateTime?(_lastCheck) : ((DateTime?)null)),
			doctor = _doctor,
			updateError = _updateError
		};
	}

	private async Task<object> InstalledAction(string action, List<string> keys)
	{
		EnsureClosed();
		await _lock.WaitAsync();
		try
		{
			string text = action;
			List<InstalledEntry> list = ((((text == "enable-all" || text == "disable-all") ? 1 : 0) != 0) ? _entries.Where((InstalledEntry installedEntry) => !installedEntry.Core).ToList() : _entries.Where((InstalledEntry installedEntry) => keys.Contains(installedEntry.Key)).ToList());
			List<string> done = new List<string>();
			List<string> failed = new List<string>();
			text = action;
			if (((text == "enable-all" || text == "disable-all") ? 1 : 0) != 0)
			{
				bool on = action == "enable-all";
				List<(InstalledEntry x, bool on)> ch = (from x in list
					where !x.Core && x.Enabled != @on
					select (x: x, @on: @on)).ToList();
				try
				{
					await Task.Run(() => M.SetEnabledMany(ch, on ? "Enabled all mods" : "Disabled all mods"));
					done.AddRange(ch.Select(((InstalledEntry x, bool on) c) => c.x.Name));
				}
				catch (Exception ex)
				{
					failed.Add(ex.Message);
					Log($"{action}: {ex}");
				}
				await Rescan(checkUpdates: false, locked: true);
				return new { done, failed };
			}
			text = action;
			if (((text == "enable" || text == "disable") ? 1 : 0) != 0 && list.Count > 1)
			{
				bool on2 = action == "enable";
				List<(InstalledEntry x, bool on)> ch2 = (from x in list
					where !x.Core && x.Enabled != on2
					select (x: x, @on: on2)).ToList();
				try
				{
					await Task.Run(() => M.SetEnabledMany(ch2, (on2 ? "Enabled " : "Disabled ") + ch2.Count + " mods"));
					done.AddRange(ch2.Select(((InstalledEntry x, bool on) c) => c.x.Name));
				}
				catch (Exception ex2)
				{
					failed.Add(ex2.Message);
					Log($"{action}: {ex2}");
				}
				await Rescan(checkUpdates: false, locked: true);
				return new { done, failed };
			}
			foreach (InstalledEntry e in list.Where((InstalledEntry x) => !x.Core))
			{
				try
				{
					switch (action)
					{
					case "enable":
					case "enable-all":
						if (!e.Enabled)
						{
							await Task.Run(() =>
							{
								M.Enable(e);
							});
							done.Add(e.Name);
						}
						break;
					case "disable":
					case "disable-all":
						if (e.Enabled)
						{
							await Task.Run(() =>
							{
								M.Disable(e);
							});
							done.Add(e.Name);
						}
						break;
					case "uninstall":
						await Task.Run(() =>
						{
							M.Uninstall(e);
						});
						done.Add(e.Name);
						break;
					default:
						throw new HttpError(404, "unknown action");
					}
				}
				catch (HttpError)
				{
					throw;
				}
				catch (Exception ex3)
				{
					failed.Add(e.Name + ": " + ex3.Message);
					Log($"{action} {e.Name}: {ex3}");
				}
			}
			await Rescan(checkUpdates: false, locked: true);
			return new { done, failed };
		}
		finally
		{
			_lock.Release();
		}
	}

	private object ProfilesView()
	{
		return new
		{
			profiles = _profiles.Items.OrderBy((Profile p) => p.Name, StringComparer.OrdinalIgnoreCase).Select((Profile p) =>
			{
				ProfilePreview profilePreview = _profiles.Preview(p, _entries);
				return new
				{
					Name = p.Name,
					Created = p.Created,
					Updated = p.Updated,
					on = Enumerable.Count(p.Mods, (ProfileMod m) => m.On),
					off = Enumerable.Count(p.Mods, (ProfileMod m) => !m.On),
					enable = (from c in profilePreview.Changes
						where c.@on
						select c.e.Name into x
						orderby x
						select x).ToList(),
					disable = (from c in profilePreview.Changes
						where !c.@on
						select c.e.Name into x
						orderby x
						select x).ToList(),
					missing = profilePreview.Missing,
					notInProfile = profilePreview.NotInProfile,
					active = (profilePreview.Changes.Count == 0 && profilePreview.Missing.Count == 0)
				};
			}).ToList(),
			current = _settings.ActiveProfile
		};
	}

	private async Task<object> ProfileAction(string action, ProfileBody b)
	{
		string name = (b.Name ?? "").Trim();
		if (name.Length == 0)
		{
			throw new HttpError(400, "Give the profile a name.");
		}
		if (name.Length > 60 || name.IndexOfAny(new char[2] { '\n', '\r' }) >= 0)
		{
			throw new HttpError(400, "That name is too long.");
		}
		switch (action)
		{
		case "save":
			await _lock.WaitAsync();
			try
			{
				_profiles.Snapshot(name, _entries);
				_settings.ActiveProfile = name;
				_host?.SaveSettings(_settings);
			}
			finally
			{
				_lock.Release();
			}
			return ProfilesView();
		case "delete":
			_profiles.Items.RemoveAll((Profile profile2) => string.Equals(profile2.Name, name, StringComparison.OrdinalIgnoreCase));
			_profiles.Save();
			if (string.Equals(_settings.ActiveProfile, name, StringComparison.OrdinalIgnoreCase))
			{
				_settings.ActiveProfile = null;
				_host?.SaveSettings(_settings);
			}
			return ProfilesView();
		case "rename":
		{
			Profile profile = _profiles.Get(name) ?? throw new HttpError(404, "Profile not found.");
			string text = (b.NewName ?? "").Trim();
			if (text.Length == 0 || text.Length > 60)
			{
				throw new HttpError(400, "Give the profile a name.");
			}
			if (_profiles.Get(text) != null && _profiles.Get(text) != profile)
			{
				throw new HttpError(409, "A profile with that name already exists.");
			}
			profile.Name = text;
			_profiles.Save();
			if (string.Equals(_settings.ActiveProfile, name, StringComparison.OrdinalIgnoreCase))
			{
				_settings.ActiveProfile = text;
				_host?.SaveSettings(_settings);
			}
			return ProfilesView();
		}
		case "apply":
		{
			EnsureClosed();
			Profile p = _profiles.Get(name) ?? throw new HttpError(404, "Profile not found.");
			await _lock.WaitAsync();
			try
			{
				ProfilePreview pv = _profiles.Preview(p, _entries);
				int n = await Task.Run(() => M.SetEnabledMany(pv.Changes, "Profile: " + p.Name));
				_settings.ActiveProfile = p.Name;
				_host?.SaveSettings(_settings);
				await Rescan(checkUpdates: false, locked: true);
				return new
				{
					changed = n,
					enabled = Enumerable.Count(pv.Changes, ((InstalledEntry e, bool on) c) => c.on),
					disabled = Enumerable.Count(pv.Changes, ((InstalledEntry e, bool on) c) => !c.on),
					missing = pv.Missing
				};
			}
			finally
			{
				_lock.Release();
			}
		}
		default:
			throw new HttpError(404, "Unknown profile action.");
		}
	}

	private async Task<object> MissingDeps(List<string> keys)
	{
		Dictionary<string, InstalledEntry> byGuid = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
		foreach (InstalledEntry item in _entries.OrderByDescending((InstalledEntry e) => e.Enabled))
		{
			foreach (string guid in item.Guids)
			{
				byGuid.TryAdd(guid, item);
			}
		}
		List<InstalledEntry> collection = _entries.Where((InstalledEntry e) => keys.Contains(e.Key)).ToList();
		HashSet<InstalledEntry> willBeOn = new HashSet<InstalledEntry>(collection);
		List<object> result = new List<object>();
		HashSet<string> seenMissing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		Queue<InstalledEntry> queue = new Queue<InstalledEntry>(collection);
		using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(6L));
		while (queue.Count > 0)
		{
			InstalledEntry t = queue.Dequeue();
			List<(string guid, string name, int modId)> deps = (from d in t.Dependencies
				where d.Hard
				select ((string guid, string name, int modId))(guid: d.Guid, name: null, modId: 0)).ToList();
			if (t.ModId > 0 && !string.IsNullOrEmpty(t.Version) && t.Guids.Count > 0)
			{
				string ck = t.Guids[0] + ":" + t.Version;
				if (!_depCache.TryGetValue(ck, out var value))
				{
					try
					{
						value = await _api.Dependencies(t.Guids[0], t.Version, M.Game.SptVersion, cts.Token);
						_depCache[ck] = value;
					}
					catch
					{
						value = new List<ApiDependency>();
					}
				}
				deps.AddRange(from a in value
					where !a.Conflict && a.Guid != null
					select (Guid: a.Guid, Name: a.Name, Id: a.Id));
			}
			foreach (string r in t.ServerRefs)
			{
				if (!_entries.Any((InstalledEntry x) => (x.Enabled || willBeOn.Contains(x)) && x.Assemblies.Contains(r, StringComparer.OrdinalIgnoreCase)))
				{
					InstalledEntry installedEntry = _entries.FirstOrDefault((InstalledEntry x) => !x.Enabled && x.Assemblies.Contains(r, StringComparer.OrdinalIgnoreCase));
					if (installedEntry != null && installedEntry != t)
					{
						willBeOn.Add(installedEntry);
						queue.Enqueue(installedEntry);
						result.Add(new
						{
							state = "disabled",
							key = installedEntry.Key,
							name = installedEntry.Name,
							guid = r,
							neededBy = t.Name
						});
					}
				}
			}
			foreach (var (text, text2, modId) in deps)
			{
				if (text.StartsWith("com.SPT.", StringComparison.OrdinalIgnoreCase) || text.StartsWith("com.spt-aki.", StringComparison.OrdinalIgnoreCase) || text.StartsWith("com.sptushonka.", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				if (byGuid.TryGetValue(text, out var value2))
				{
					if (!value2.Enabled && !willBeOn.Contains(value2))
					{
						willBeOn.Add(value2);
						queue.Enqueue(value2);
						result.Add(new
						{
							state = "disabled",
							key = value2.Key,
							name = value2.Name,
							guid = text,
							neededBy = t.Name
						});
					}
				}
				else if (seenMissing.Add(text))
				{
					result.Add(new
					{
						state = "missing",
						key = (string)null,
						name = (text2 ?? text),
						guid = text,
						modId = modId,
						neededBy = t.Name
					});
				}
			}
		}
		return new
		{
			items = result
		};
	}

	private List<string> ToolsOf(InstalledEntry e)
	{
		List<string> list = new List<string>();
		if (!e.Enabled || e.Core || _mgr == null)
		{
			return list;
		}
		IEnumerable<string> enumerable = ((e.Record != null) ? e.Record.Files : Enumerable.Empty<string>());
		IEnumerable<string> enumerable2 = enumerable;
		try
		{
			enumerable2 = enumerable2.Concat(Scanner.FilesUnder(M.Game, e.Roots.Where((string r) => Directory.Exists(M.Game.Abs(r))).ToList()));
		}
		catch
		{
		}
		if (e.Guids.Any((string gd) => gd.EndsWith(".svm", StringComparison.OrdinalIgnoreCase)) && File.Exists(M.Game.Abs("Greed.exe")))
		{
			enumerable2 = enumerable2.Append("Greed.exe");
		}
		foreach (string item in enumerable2.Distinct(Rel.Cmp))
		{
			if (item.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !NotTools.Contains(Path.GetFileName(item), StringComparer.OrdinalIgnoreCase) && !Path.GetFileName(item).StartsWith("unins", StringComparison.OrdinalIgnoreCase) && File.Exists(M.Game.Abs(item)))
			{
				list.Add(item);
			}
		}
		return list.Take(4).ToList();
	}

	private object RunTool(RunBody b)
	{
		InstalledEntry installedEntry = _entries.FirstOrDefault((InstalledEntry x) => x.Key == b?.Key) ?? throw new HttpError(404, "Mod not found – rescan.");
		string text = ToolsOf(installedEntry).FirstOrDefault((string t) => Rel.Cmp.Equals(t, b.Path)) ?? throw new HttpError(404, "That program does not belong to this mod.");
		string text2 = M.Game.Abs(text);
		Process.Start(new ProcessStartInfo(text2)
		{
			UseShellExecute = true,
			WorkingDirectory = Path.GetDirectoryName(text2)
		});
		Log($"Started {text} ({installedEntry.Name})");
		return new
		{
			ok = true
		};
	}

	private async Task<object> Fix(FixBody b)
	{
		if (b == null || string.IsNullOrEmpty(b.Action))
		{
			throw new HttpError(400, "No action.");
		}
		switch (b.Action)
		{
		case "enable":
			return await InstalledAction("enable", new List<string> { b.Arg });
		case "disable":
			return await InstalledAction("disable", new List<string> { b.Arg });
		case "update":
		{
			EnsureClosed();
			List<InstalledEntry> list = _entries.Where((InstalledEntry installedEntry) => installedEntry.Key == b.Arg && installedEntry.Update != null).ToList();
			if (list.Count == 0)
			{
				throw new HttpError(400, "No update known for this mod. Run Check for Updates first.");
			}
			Job job = UpdateJob(list);
			Enqueue(job);
			return job;
		}
		case "install-guid":
		{
			EnsureClosed();
			ApiMod apiMod = (await _api.ModsByGuid(new string[1] { b.Arg }, _stop.Token)).FirstOrDefault();
			if (apiMod == null)
			{
				throw new HttpError(404, "No mod with the ID " + b.Arg + " on sp-mod.com. It may come from somewhere else – look at the mod page of the mod that needs it.");
			}
			Job job2 = ModJob(apiMod.Id, 0, apiMod.Name);
			Enqueue(job2);
			return job2;
		}
		case "tidy-folder":
			EnsureClosed();
			await _lock.WaitAsync();
			try
			{
				await Task.Run(() =>
				{
					M.TidyFolder(b.Arg);
				});
				await Rescan(checkUpdates: false, locked: true);
				return new
				{
					done = new string[1] { Path.GetFileName(b.Arg ?? "") },
					failed = new string[0]
				};
			}
			finally
			{
				_lock.Release();
			}
		case "tidy":
			EnsureClosed();
			await _lock.WaitAsync();
			try
			{
				InstalledEntry e2 = _entries.FirstOrDefault((InstalledEntry x) => x.Key == b.Arg) ?? throw new HttpError(404, "Mod not found – rescan.");
				await Task.Run(() =>
				{
					M.Tidy(e2);
				});
				await Rescan(checkUpdates: false, locked: true);
				return new
				{
					done = new string[1] { e2.Name },
					failed = new string[0]
				};
			}
			finally
			{
				_lock.Release();
			}
		case "remove-folder":
		{
			EnsureClosed();
			string[] parts2 = (b.Arg ?? "").Split('|', 2);
			if (parts2.Length != 2)
			{
				throw new HttpError(400, "Bad argument.");
			}
			await _lock.WaitAsync();
			try
			{
				InstalledEntry e3 = _entries.FirstOrDefault((InstalledEntry x) => x.Key == parts2[0]) ?? throw new HttpError(404, "Mod not found – rescan.");
				await Task.Run(() =>
				{
					M.RemoveFolder(e3, parts2[1]);
				});
				await Rescan(checkUpdates: false, locked: true);
				return new
				{
					done = new string[1] { Path.GetFileName(parts2[1]) },
					failed = new string[0]
				};
			}
			finally
			{
				_lock.Release();
			}
		}
		case "remove-dup":
		{
			EnsureClosed();
			string[] parts = (b.Arg ?? "").Split('|', 2);
			if (parts.Length != 2)
			{
				throw new HttpError(400, "Bad argument.");
			}
			await _lock.WaitAsync();
			try
			{
				InstalledEntry e = _entries.FirstOrDefault((InstalledEntry x) => x.Key == parts[0]) ?? throw new HttpError(404, "Mod not found – rescan.");
				await Task.Run(() =>
				{
					M.RemoveCopy(e, parts[1]);
				});
				await Rescan(checkUpdates: false, locked: true);
				return new
				{
					done = new string[1] { e.Name },
					failed = new string[0]
				};
			}
			finally
			{
				_lock.Release();
			}
		}
		default:
			throw new HttpError(404, "Unknown fix.");
		}
	}

	private void Enqueue(Job job)
	{
		lock (_jobs)
		{
			_jobs.Add(job);
		}
		_queue.Enqueue(job);
		_queueSignal.Release();
	}

	private async Task Worker()
	{
		while (!_stop.IsCancellationRequested)
		{
			await _queueSignal.WaitAsync(_stop.Token);
			if (!_queue.TryDequeue(out var job))
			{
				continue;
			}
			if (job.Cts.IsCancellationRequested)
			{
				job.State = "cancelled";
				continue;
			}
			try
			{
				await job.Run(job);
			}
			catch (OperationCanceledException)
			{
				job.State = "cancelled";
				job.Message = "Cancelled.";
			}
			catch (NeedsBrowserException ex2)
			{
				job.State = "failed";
				job.Message = "Can only be downloaded in the browser: " + ex2.Url;
				job.Notes.Add("browser:" + ex2.Url);
			}
			catch (Exception ex3)
			{
				job.State = "failed";
				job.Message = ex3.Message;
				Log($"Job {job.Title} failed: {ex3}");
			}
			finally
			{
				foreach (JobItem item in job.Items)
				{
					if (item.Plan != null && job.State != "done")
					{
						_mgr?.Cleanup(item.Plan);
					}
				}
				job.Progress = ((job.State == "done") ? 1.0 : job.Progress);
			}
			job = null;
		}
	}

	private IProgress<(long, long?)> Progress(Job job, string what, int index, int count)
	{
		Queue<(DateTime t, long done)> samples = new Queue<(DateTime, long)>();
		return new Progress<(long, long?)>(((long done, long? total) p) =>
		{
			job.State = "downloading";
			long? item = p.total;
			double num;
			if (item.HasValue)
			{
				long valueOrDefault = item.GetValueOrDefault();
				if (valueOrDefault > 0)
				{
					num = (double)p.done / (double)valueOrDefault;
					goto IL_0126;
				}
			}
			num = 0.0;
			goto IL_0126;
			IL_004f:
			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler;
			string value;
			defaultInterpolatedStringHandler.AppendFormatted(value);
			Job job2;
			double num2;
			string text;
			job2.Message = defaultInterpolatedStringHandler.ToStringAndClear() + ((num2 > 0.0) ? (" · " + FormatSize((long)num2) + "/s" + text) : "");
			return;
			IL_0126:
			double num3 = num;
			job.Progress = ((double)index + num3) / (double)Math.Max(1, count) * 0.9;
			DateTime utcNow = DateTime.UtcNow;
			samples.Enqueue((utcNow, p.done));
			while (samples.Count > 2 && (utcNow - samples.Peek().t).TotalSeconds > 3.0)
			{
				samples.Dequeue();
			}
			(DateTime, long) tuple = samples.Peek();
			double totalSeconds = (utcNow - tuple.Item1).TotalSeconds;
			num2 = ((totalSeconds > 0.5) ? ((double)(p.done - tuple.Item2) / totalSeconds) : 0.0);
			string text2;
			if (num2 > 0.0)
			{
				item = p.total;
				if (item.HasValue)
				{
					long valueOrDefault2 = item.GetValueOrDefault();
					if (valueOrDefault2 > p.done)
					{
						text2 = " · " + FormatEta((double)(valueOrDefault2 - p.done) / num2) + " left";
						goto IL_0098;
					}
				}
			}
			text2 = "";
			goto IL_0098;
			IL_0098:
			text = text2;
			job2 = job;
			defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(14, 3);
			defaultInterpolatedStringHandler.AppendLiteral("Downloading ");
			defaultInterpolatedStringHandler.AppendFormatted(what);
			defaultInterpolatedStringHandler.AppendLiteral(": ");
			defaultInterpolatedStringHandler.AppendFormatted(FormatSize(p.done));
			item = p.total;
			if (item.HasValue)
			{
				long valueOrDefault3 = item.GetValueOrDefault();
				if (valueOrDefault3 > 0)
				{
					value = " / " + FormatSize(valueOrDefault3);
					goto IL_004f;
				}
			}
			value = "";
			goto IL_004f;
		});
	}

	private static string FormatEta(double s)
	{
		if (!(s >= 3600.0))
		{
			if (!(s >= 60.0))
			{
				return $"{(int)s} s";
			}
			return $"{(int)(s / 60.0)} min {(int)(s % 60.0)} s";
		}
		return $"{(int)(s / 3600.0)} h {(int)(s % 3600.0 / 60.0)} min";
	}

	private static string FormatSize(long b)
	{
		if (b < 1048576)
		{
			return $"{(double)b / 1024.0:0} KB";
		}
		return $"{(double)b / 1048576.0:0.0} MB";
	}

	private async Task PrepareConfirmApply(Job job)
	{
		for (int i = 0; i < job.Items.Count; i++)
		{
			JobItem it = job.Items[i];
			job.State = "downloading";
			job.Message = $"Downloading {it.Name} {it.Version} …";
			JobItem jobItem = it;
			InstallPlan installPlan = it.Plan;
			if (installPlan == null)
			{
				installPlan = await M.Prepare(null, it.Ver, it.Name, it.Replace?.Record, Progress(job, it.Name, i, job.Items.Count), job.Cts.Token);
			}
			jobItem.Plan = installPlan;
			Describe(it);
		}
		await ConfirmAndApply(job);
	}

	private void Describe(JobItem it)
	{
		InstallPlan plan = it.Plan;
		it.FileCount = plan.Files.Count;
		it.KeptConfigs = Enumerable.Count(plan.Files, (PlannedFile f) => f.KeepExisting);
		it.Targets = (from f in plan.Files
			group f by Installer.RootOf(f.Target, M.Game) into g
			select $"{g.Key.Replace('/', '\\')}  ({g.Count()} file{((g.Count() == 1) ? "" : "s")})").ToList();
		it.Warnings = plan.Warnings.ToList();
		it.Skipped = plan.Skipped.ToList();
		if (plan.Files.Count == 0)
		{
			it.Warnings.Add("No files found.");
		}
	}

	private async Task ConfirmAndApply(Job job)
	{
		List<JobItem> list = job.Items.Where((JobItem jobItem2) => jobItem2.Plan != null && jobItem2.Plan.Unknown.Count > 0).ToList();
		if (list.Count > 0)
		{
			foreach (JobItem item in list)
			{
				item.Unknown = item.Plan.Unknown.ToList();
				JobItem jobItem = item;
				if (jobItem.Page == null)
				{
					ApiMod mod = item.Mod;
					jobItem.Page = ((mod != null && mod.Id > 0) ? item.Mod.Page : null);
				}
				try
				{
					item.ManualFile = M.KeepForManual(item.Plan, item.Name + ((item.Version != null) ? (" " + item.Version) : ""));
				}
				catch (Exception ex)
				{
					Log("Keeping archive failed: " + ex.Message);
				}
			}
			job.State = "manual";
			job.Progress = 1.0;
			job.Message = "Needs a manual install – nothing was changed.";
			Log(job.Title + ": needs a manual install (" + string.Join(", ", list.SelectMany((JobItem m) => m.Unknown)) + ")");
			return;
		}
		if (!_settings.AutoConfirm)
		{
			job.State = "confirm";
			job.Progress = 0.9;
			job.Message = "Waiting for your confirmation";
			job.Decision = new TaskCompletionSource<bool>();
			using (job.Cts.Token.Register(() =>
			{
				job.Decision.TrySetResult(result: false);
			}))
			{
				if (!(await job.Decision.Task))
				{
					job.State = "cancelled";
					job.Message = "Cancelled.";
					return;
				}
			}
		}
		EnsureClosed();
		job.State = "installing";
		await _lock.WaitAsync();
		try
		{
			foreach (JobItem it in job.Items)
			{
				if (it.Plan.Files.Count == 0)
				{
					continue;
				}
				job.Message = "Installing " + it.Name + " …";
				ManagedMod managedMod = await Task.Run(() => M.Apply(it.Plan, it.Mod, it.Ver, it.Source, it.Replace, it.Key));
				if (!it.Dependency && job.Items.Count > 1)
				{
					managedMod.Dependencies = (from x in job.Items
						where x.Dependency
						select x.Mod?.Guid into g
						where g != null
						select g).ToList();
					M.Store.Save();
				}
			}
			bool flag;
			lock (_jobs)
			{
				flag = _jobs.Any((Job j) => j != job && j.Title != null && j.Title.StartsWith("Update") && j.State != "done" && j.State != "failed" && j.State != "cancelled" && j.State != "manual");
			}
			await Rescan(job.Title.StartsWith("Update") && !flag, locked: true);
		}
		finally
		{
			_lock.Release();
		}
		job.State = "done";
		job.Progress = 1.0;
		job.Message = "Done. Restart the server and the game to use it.";
	}

	private Job ModJob(int modId, int versionId, string name = null)
	{
		return new Job
		{
			Title = (string.IsNullOrWhiteSpace(name) ? $"Install mod #{modId}" : name),
			Run = async (Job j) =>
			{
				j.State = "preparing";
				j.Message = "Reading mod info …";
				ApiMod mod = await _api.Mod(modId, j.Cts.Token);
				j.Title = mod.Name;
				List<ApiVersion> versions = await _api.Versions(modId, null, j.Cts.Token);
				ApiVersion ver = ((versionId > 0) ? versions.FirstOrDefault((ApiVersion v) => v.Id == versionId) : null);
				if (ver == null)
				{
					List<ApiVersion> list = (string.IsNullOrEmpty(M.Game.SptVersion) ? versions : (await _api.Versions(modId, M.Game.SptVersion, j.Cts.Token)));
					List<ApiVersion> source = list;
					ver = source.FirstOrDefault();
					if (ver == null)
					{
						ver = versions.Where((ApiVersion v) => VersionUtil.SameMinor(v.SptConstraint, M.Game.SptVersion)).OrderByDescending((ApiVersion v) => v.Version, Comparer<string>.Create(VersionUtil.Compare)).FirstOrDefault() ?? throw new Exception($"No version of {mod.Name} for SPT {M.Game.SptVersion}.");
						j.Notes.Add($"{mod.Name} {ver.Version} is made for SPT {ver.SptConstraint}, not exactly {M.Game.SptVersion}. Same SPT {VersionUtil.MajorMinor(M.Game.SptVersion)}.x line, so it usually works.");
					}
				}
				j.Title = mod.Name + " " + ver.Version;
				if (_settings.InstallDependencies && !string.IsNullOrEmpty(mod.Guid) && !string.IsNullOrEmpty(M.Game.SptVersion))
				{
					j.Message = "Checking dependencies …";
					List<ApiDependency> list2;
					try
					{
						list2 = await _api.Dependencies(mod.Guid, ver.Version, M.Game.SptVersion, j.Cts.Token);
					}
					catch (Exception ex)
					{
						list2 = new List<ApiDependency>();
						j.Notes.Add("Could not check dependencies: " + ex.Message);
					}
					foreach (ApiDependency item in list2)
					{
						InstalledEntry installedEntry = Find(item.Guid, item.Id);
						if (installedEntry != null)
						{
							if (!installedEntry.Enabled)
							{
								j.Notes.Add(item.Name + " is installed but disabled – please enable it.");
							}
						}
						else
						{
							if (item.Conflict)
							{
								j.Notes.Add("⚠ Conflict according to sp-mod.com: " + item.Name);
							}
							if (item.LatestCompatible == null)
							{
								j.Notes.Add($"⚠ Needs {item.Name}, but there is no version of it for SPT {M.Game.SptVersion}.");
							}
							else
							{
								j.Items.Add(new JobItem
								{
									Name = item.Name,
									Version = item.LatestCompatible.Version,
									Dependency = true,
									Mod = new ApiMod
									{
										Id = item.Id,
										Guid = item.Guid,
										Name = item.Name,
										Slug = item.Slug
									},
									Ver = item.LatestCompatible
								});
							}
						}
					}
				}
				InstalledEntry installedEntry2 = Find(mod.Guid, mod.Id);
				j.Items.Add(new JobItem
				{
					Name = mod.Name,
					Version = ver.Version,
					Mod = mod,
					Ver = ver,
					Replace = installedEntry2,
					Replaces = installedEntry2?.Version,
					StaysDisabled = (installedEntry2 != null && !installedEntry2.Enabled)
				});
				await PrepareConfirmApply(j);
			}
		};
	}

	private Job AddonJob(int addonId, int versionId, string name)
	{
		return new Job
		{
			Title = (name ?? "Addon"),
			Run = async (Job j) =>
			{
				j.State = "preparing";
				j.Message = "Reading addon info …";
				List<ApiAddonVersion> versions = await _api.AddonVersions(addonId, j.Cts.Token);
				ApiAddon info = _allAddons?.FirstOrDefault((ApiAddon a) => a.Id == addonId);
				if (info == null || info.Description == null)
				{
					try
					{
						info = await _api.Addon(addonId, j.Cts.Token);
					}
					catch
					{
					}
				}
				ApiAddon apiAddon = info;
				if (apiAddon != null && apiAddon.ModId > 0 && !_modCache.ContainsKey(info.ModId.Value))
				{
					try
					{
						ConcurrentDictionary<int, ApiMod> modCache = _modCache;
						int value = info.ModId.Value;
						ConcurrentDictionary<int, ApiMod> concurrentDictionary = modCache;
						int key = value;
						concurrentDictionary[key] = await _api.Mod(info.ModId.Value, j.Cts.Token);
					}
					catch
					{
					}
				}
				ApiAddonVersion apiAddonVersion = ((versionId > 0) ? versions.FirstOrDefault((ApiAddonVersion v) => v.Id == versionId) : versions.FirstOrDefault()) ?? throw new Exception("This addon has no version.");
				string text = (string.IsNullOrWhiteSpace(name) ? (Q(apiAddonVersion.Link) ?? "Addon") : name);
				j.Title = text + " " + apiAddonVersion.Version;
				string key2 = "addon:" + addonId;
				InstalledEntry installedEntry = _entries.FirstOrDefault((InstalledEntry e) => e.Key == key2);
				List<JobItem> items = j.Items;
				JobItem jobItem = new JobItem
				{
					Name = text,
					Version = apiAddonVersion.Version,
					Key = key2,
					Source = "sp-mod.com (addon)",
					Replace = installedEntry,
					Replaces = installedEntry?.Version,
					StaysDisabled = (installedEntry != null && !installedEntry.Enabled),
					Mod = new ApiMod
					{
						Id = 0,
						Name = text
					},
					Ver = new ApiVersion
					{
						Version = apiAddonVersion.Version,
						Link = apiAddonVersion.Link,
						ContentLength = apiAddonVersion.ContentLength
					},
					Page = (info?.DetailUrl ?? $"{"https://sp-mod.com"}/addon/{addonId}"),
					Instructions = info?.Description
				};
				ApiAddon apiAddon2 = info;
				jobItem.Parent = ((apiAddon2 != null && apiAddon2.ModId > 0 && _modCache.TryGetValue(info.ModId.Value, out var value2)) ? value2.Name : null);
				items.Add(jobItem);
				await PrepareConfirmApply(j);
			}
		};
		static string Q(string link)
		{
			try
			{
				string[] segments = new Uri(link).Segments;
				return (segments.Length >= 5) ? Uri.UnescapeDataString(segments[4].Trim('/')).Replace('-', ' ') : null;
			}
			catch
			{
				return null;
			}
		}
	}

	private Job UpdateJob(List<InstalledEntry> list)
	{
		return new Job
		{
			Title = ((list.Count == 1) ? ("Update: " + list[0].Name) : $"Update: {list.Count} mods"),
			Run = async (Job j) =>
			{
				j.State = "preparing";
				foreach (InstalledEntry e in list)
				{
					ApiMod mod = null;
					if (e.ModId > 0)
					{
						try
						{
							mod = await _api.Mod(e.ModId, j.Cts.Token);
						}
						catch
						{
						}
					}
					ApiVersion ver = new ApiVersion
					{
						Version = e.Update.NewVersion,
						Link = e.Update.Link,
						ContentLength = e.Update.Size
					};
					if (string.IsNullOrEmpty(ver.Link) && e.ModId > 0)
					{
						ApiVersion apiVersion = (await _api.Versions(e.ModId, null, j.Cts.Token)).FirstOrDefault((ApiVersion x) => x.Version == ver.Version);
						if (apiVersion != null)
						{
							ver.Link = apiVersion.Link;
							ApiVersion apiVersion2 = ver;
							if (!apiVersion2.ContentLength.HasValue)
							{
								apiVersion2.ContentLength = apiVersion.ContentLength;
							}
						}
					}
					if (string.IsNullOrEmpty(ver.Link))
					{
						throw new Exception($"No download for {e.Name} {ver.Version} found.");
					}
					JobItem item = new JobItem
					{
						Name = e.Name,
						Version = ver.Version,
						Mod = mod,
						Ver = ver,
						Replace = e,
						Replaces = e.Version,
						Key = (e.Managed ? e.Key : null),
						StaysDisabled = !e.Enabled
					};
					if (e.ModId > 0)
					{
						try
						{
							JobItem jobItem = item;
							jobItem.Changelog = (from v in (await _api.Versions(e.ModId, null, j.Cts.Token)).Where((ApiVersion v) => VersionUtil.Compare(v.Version, e.Version) > 0 && VersionUtil.Compare(v.Version, ver.Version) <= 0).OrderByDescending((ApiVersion v) => v.Version, Comparer<string>.Create(VersionUtil.Compare)).Take(15)
								select new ChangelogEntry
								{
									Version = v.Version,
									Date = v.PublishedAt,
									Html = v.Description
								}).ToList();
						}
						catch (Exception ex)
						{
							Log("Changelog for " + e.Name + ": " + ex.Message);
						}
					}
					j.Items.Add(item);
				}
				await PrepareConfirmApply(j);
			}
		};
	}

	private Job FileJob(string file, string name)
	{
		return new Job
		{
			Title = "File: " + name,
			Run = async (Job j) =>
			{
				j.State = "preparing";
				j.Message = "Unpacking …";
				InstallPlan installPlan = await M.Prepare(file, null, Path.GetFileNameWithoutExtension(name), null, null, j.Cts.Token);
				InstalledEntry existing = ((installPlan.MainGuid != null) ? Find(installPlan.MainGuid, 0) : null);
				if (existing?.Record != null)
				{
					M.Cleanup(installPlan);
					installPlan = await M.Prepare(file, null, Path.GetFileNameWithoutExtension(name), existing.Record, null, j.Cts.Token);
				}
				string name2 = installPlan.Plugins.FirstOrDefault()?.Name ?? installPlan.ServerMods.FirstOrDefault()?.Name ?? installPlan.ModName;
				JobItem jobItem = new JobItem
				{
					Name = name2,
					Version = installPlan.MainVersion,
					Plan = installPlan,
					Replace = existing,
					Replaces = existing?.Version,
					Source = "File",
					StaysDisabled = (existing != null && !existing.Enabled)
				};
				j.Items.Add(jobItem);
				Describe(jobItem);
				await ConfirmAndApply(j);
			}
		};
	}

	private async Task<byte[]> Image(string url)
	{
		if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri result) || result.Scheme != "https" || (!result.Host.EndsWith("sp-mod.com") && !result.Host.EndsWith("githubusercontent.com") && !result.Host.EndsWith("imgur.com")))
		{
			throw new HttpError(400, "bad image");
		}
		string text = Path.Combine(_mgr?.Game.ManagerDir ?? Path.GetTempPath(), "cache", "img");
		Directory.CreateDirectory(text);
		string path = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url)));
		string file = Path.Combine(text, path);
		if (File.Exists(file))
		{
			return await File.ReadAllBytesAsync(file);
		}
		using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, result);
		req.Headers.UserAgent.ParseAdd("ModStash/" + UiServer.AppVersion);
		using HttpResponseMessage res = await ImgHttp.SendAsync(req, _stop.Token);
		if (!res.IsSuccessStatusCode)
		{
			throw new HttpError(404, "image " + (int)res.StatusCode);
		}
		byte[] bytes = await res.Content.ReadAsByteArrayAsync();
		try
		{
			await File.WriteAllBytesAsync(file, bytes);
		}
		catch
		{
		}
		return bytes;
	}

	private object CloudChanges()
	{
		if (_cloudChanges != null && DateTime.Now - _cloudChangesAt < TimeSpan.FromSeconds(15L))
		{
			return _cloudChanges;
		}
		DateTime? dateTime = null;
		DateTime? dateTime2 = null;
		DateTime? dateTime3;
		try
		{
			if (_mgr != null)
			{
				string filePath = _mgr.Store.FilePath;
				if (File.Exists(filePath))
				{
					dateTime = File.GetLastWriteTime(filePath);
				}
				TxInfo txInfo = Transaction.History(_mgr.Game).FirstOrDefault((TxInfo t) => !t.Undone);
				if (txInfo != null)
				{
					if (dateTime.HasValue)
					{
						DateTime time = txInfo.Time;
						dateTime3 = dateTime;
						if (!(time > dateTime3))
						{
							goto IL_00eb;
						}
					}
					dateTime = txInfo.Time;
				}
				goto IL_00eb;
			}
			goto end_IL_003e;
			IL_00eb:
			string path = _mgr.Game.Abs("BepInEx/config");
			if (Directory.Exists(path))
			{
				foreach (string item in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
				{
					DateTime lastWriteTime = File.GetLastWriteTime(item);
					if (dateTime2.HasValue)
					{
						dateTime3 = dateTime2;
						if (!(lastWriteTime > dateTime3))
						{
							continue;
						}
					}
					dateTime2 = lastWriteTime;
				}
			}
			end_IL_003e:;
		}
		catch
		{
		}
		dateTime3 = _settings.CloudServerConfigEdited;
		if (dateTime3.HasValue)
		{
			DateTime valueOrDefault = dateTime3.GetValueOrDefault();
			if (dateTime.HasValue)
			{
				dateTime3 = dateTime;
				if (!(valueOrDefault > dateTime3))
				{
					goto IL_01d6;
				}
			}
			dateTime = valueOrDefault;
		}
		goto IL_01d6;
		IL_01d6:
		DateTime? cloudLastSync = _settings.CloudLastSync;
		DateTime? lastConfigSync = _settings.CloudLastConfigSync ?? cloudLastSync;
		bool mods = cloudLastSync.HasValue && dateTime.HasValue && dateTime > cloudLastSync.Value.AddSeconds(5.0);
		bool configs = lastConfigSync.HasValue && dateTime2.HasValue && dateTime2 > lastConfigSync.Value.AddSeconds(5.0);
		_cloudChanges = new
		{
			mods = mods,
			configs = configs,
			modsAt = dateTime,
			configsAt = dateTime2,
			lastSync = cloudLastSync,
			lastConfigSync = lastConfigSync
		};
		_cloudChangesAt = DateTime.Now;
		return _cloudChanges;
	}

	private async Task<object> MapCheck()
	{
		List<string> lines = new List<string>();
		int port = 6969;
		try
		{
			if (int.TryParse((Cloud.Ready ? Cloud.ReadConfig() : null)?["SptPort"]?.ToString(), out var result))
			{
				port = result;
			}
		}
		catch
		{
		}
		string headless = null;
		try
		{
			headless = ((!Cloud.Ready) ? null : Cloud.ReadConfig()?["ProfileId"]?.ToString());
		}
		catch
		{
		}
		string profile = null;
		if (_mgr != null)
		{
			string text = Path.Combine(_mgr.Game.ServerRoot, "user");
			List<string> list = new List<string> { Path.Combine(text, "profiles") };
			try
			{
				list.AddRange(from d in Directory.GetDirectories(text, "profiles-*")
					orderby d descending
					select d);
			}
			catch
			{
			}
			foreach (string item2 in list.Where(Directory.Exists))
			{
				string text2 = (from x in Directory.GetFiles(item2, "*.json")
					where Path.GetFileNameWithoutExtension(x) != headless
					orderby new FileInfo(x).Length descending
					select x).FirstOrDefault();
				if (text2 != null)
				{
					profile = Path.GetFileNameWithoutExtension(text2);
					break;
				}
			}
		}
		if (profile == null)
		{
			throw new HttpError(400, "No SPT profile found in your game folder.");
		}
		HttpClientHandler handler = new HttpClientHandler
		{
			ServerCertificateCustomValidationCallback = (HttpRequestMessage m, X509Certificate2? c, X509Chain? ch, SslPolicyErrors e) => true,
			AutomaticDecompression = DecompressionMethods.None
		};
		using HttpClient http = new HttpClient(handler)
		{
			Timeout = TimeSpan.FromMinutes(10L)
		};
		byte[] raw = null;
		string used = null;
		Stopwatch sw = Stopwatch.StartNew();
		string[] array = new string[2] { "https", "http" };
		string[] array2 = array;
		foreach (string proto in array2)
		{
			try
			{
				HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Get, $"{proto}://127.0.0.1:{port}/client/locations");
				httpRequestMessage.Headers.Add("Cookie", "PHPSESSID=" + profile);
				HttpResponseMessage httpResponseMessage = await http.SendAsync(httpRequestMessage);
				if (!httpResponseMessage.IsSuccessStatusCode)
				{
					continue;
				}
				raw = await httpResponseMessage.Content.ReadAsByteArrayAsync();
				used = proto;
				break;
			}
			catch
			{
			}
		}
		if (raw == null)
		{
			throw new HttpError(409, $"The SPT server does not answer on port {port}. Start it first (PLAY SPT, or Cloud › Play when it runs in the cloud).");
		}
		double totalSeconds = sw.Elapsed.TotalSeconds;
		byte[] array3;
		try
		{
			using ZLibStream zLibStream = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress);
			using MemoryStream memoryStream = new MemoryStream();
			zLibStream.CopyTo(memoryStream);
			array3 = memoryStream.ToArray();
		}
		catch
		{
			array3 = raw;
		}
		lines.Add($"Map data: {(double)raw.Length / 1048576.0:F1} MB sent, {(double)array3.Length / 1048576.0:F1} MB unpacked ({totalSeconds:F1} s, {used}, profile {profile})");
		using JsonDocument jsonDocument = JsonDocument.Parse(array3, new JsonDocumentOptions
		{
			MaxDepth = 256
		});
		JsonElement rootElement = jsonDocument.RootElement;
		JsonElement jsonElement = (rootElement.TryGetProperty("data", out var value) ? value : rootElement);
		if (jsonElement.ValueKind == JsonValueKind.Object && jsonElement.TryGetProperty("locations", out var value2))
		{
			jsonElement = value2;
		}
		Dictionary<string, long> dictionary = new Dictionary<string, long>();
		List<(long, string, JsonElement)> list2 = new List<(long, string, JsonElement)>();
		foreach (JsonProperty item3 in jsonElement.EnumerateObject())
		{
			if (item3.Value.ValueKind != JsonValueKind.Object)
			{
				continue;
			}
			string item = ((item3.Value.TryGetProperty("Id", out var value3) && value3.ValueKind == JsonValueKind.String) ? value3.GetString() : item3.Name);
			foreach (JsonProperty item4 in item3.Value.EnumerateObject())
			{
				long num2 = item4.Value.GetRawText().Length;
				dictionary[item4.Name] = dictionary.GetValueOrDefault(item4.Name) + num2;
				if (item4.Name == "BossLocationSpawn" && item4.Value.ValueKind == JsonValueKind.Array)
				{
					list2.Add((num2, item, item4.Value));
				}
			}
		}
		lines.Add("Biggest parts (all maps):");
		foreach (KeyValuePair<string, long> item5 in dictionary.OrderByDescending((KeyValuePair<string, long> x) => x.Value).Take(6))
		{
			lines.Add($"  {(double)item5.Value / 1048576.0,8:F1} MB  {item5.Key}");
		}
		if (list2.Count > 0)
		{
			lines.Add("BossLocationSpawn per map:");
			foreach (var item6 in list2.OrderByDescending(((long size, string map, JsonElement list) x) => x.size).Take(12))
			{
				lines.Add($"  {(double)item6.Item1 / 1048576.0,8:F1} MB  {item6.Item2} ({item6.Item3.GetArrayLength()} entries)");
			}
			(long, string, JsonElement) tuple = list2.OrderByDescending(((long size, string map, JsonElement list) x) => x.size).First();
			Dictionary<string, (int, long)> dictionary2 = new Dictionary<string, (int, long)>();
			JsonElement jsonElement2 = default;
			long num3 = 0L;
			foreach (JsonElement item7 in tuple.Item3.EnumerateArray())
			{
				string key = ((item7.ValueKind == JsonValueKind.Object && item7.TryGetProperty("BossName", out var value4)) ? value4.ToString() : "?");
				long num4 = item7.GetRawText().Length;
				(int, long) valueOrDefault = dictionary2.GetValueOrDefault(key);
				dictionary2[key] = (valueOrDefault.Item1 + 1, valueOrDefault.Item2 + num4);
				if (num4 > num3)
				{
					num3 = num4;
					jsonElement2 = item7;
				}
			}
			lines.Add("Inside " + tuple.Item2 + ": which bot types fill it");
			foreach (KeyValuePair<string, (int, long)> item8 in dictionary2.OrderByDescending((KeyValuePair<string, (int count, long size)> x) => x.Value.size).Take(12))
			{
				lines.Add($"  {(double)item8.Value.Item2 / 1048576.0,8:F1} MB  {item8.Value.Item1,6} x {item8.Key}");
			}
			if (jsonElement2.ValueKind == JsonValueKind.Object)
			{
				IEnumerable<(string, long)> source = (from x in jsonElement2.EnumerateObject().Select((JsonProperty p) =>
					{
						JsonProperty jsonProperty2 = p;
						string name = jsonProperty2.Name;
						jsonProperty2 = p;
						return ((string Name, long n))(Name: name, n: jsonProperty2.Value.GetRawText().Length);
					})
					orderby x.n descending
					select x).Take(5);
				lines.Add($"Biggest single entry: {(double)num3 / 1024.0:F0} KB - " + string.Join(", ", source.Select(((string Name, long n) k) => $"{k.Name} {(double)k.n / 1024.0:F0} KB")));
				JsonProperty jsonProperty = jsonElement2.EnumerateObject().OrderByDescending((JsonProperty p) =>
				{
					JsonProperty jsonProperty2 = p;
					return jsonProperty2.Value.GetRawText().Length;
				}).First();
				string rawText = jsonProperty.Value.GetRawText();
				lines.Add("  " + jsonProperty.Name + " starts with: " + ((rawText.Length > 300) ? (rawText.Substring(0, 300) + " ...") : rawText));
			}
		}
		Log("Map data check: " + string.Join(" | ", lines.Take(3)));
		return new { lines };
	}

	private object CloudState(bool forceStatus = false)
	{
		return new
		{
			ready = Cloud.Ready,
			home = Cloud.Home,
			serverInCloud = Cloud.ServerInCloud,
			busy = Cloud.Busy,
			title = (Cloud.Busy ? Cloud.Title : null),
			action = (Cloud.Busy ? Cloud.Action : null),
			tunnel = Cloud.TunnelOpen,
			scripts = "1.1.16",
			status = (Cloud.Ready ? Cloud.Status(TimeSpan.FromSeconds(60L), forceStatus) : null),
			config = (Cloud.Ready ? Cloud.ReadConfig() : null),
			changes = (Cloud.Ready ? CloudChanges() : null)
		};
	}

	private async Task<object> CloudRoute(HttpListenerRequest req, string[] parts, string method)
	{
		string text = ((parts.Length > 1) ? parts[1] : "state");
		try
		{
			if (text != null)
			{
				switch (text.Length)
				{
				case 3:
					switch (text[0])
					{
					case 'o':
					{
						long result;
						if (text == "out")
						{
							return Cloud.Lines(long.TryParse(Q(req, "since"), out result) ? result : 0);
						}
						break;
					}
					case 'r':
						if (text == "run")
						{
							CloudRunBody cloudRunBody = Body<CloudRunBody>(req) ?? throw new HttpError(400, "action missing");
							if (cloudRunBody.Action == "tocloud" && AnyRunning(new string[2] { "SPT.Server", "Aki.Server" }))
							{
								throw new HttpError(409, "Close your SPT server first – it is copied to the cloud with your profiles.");
							}
							Cloud.Run(cloudRunBody.Action, cloudRunBody.Title, cloudRunBody.Args);
							return CloudState();
						}
						break;
					}
					break;
				case 6:
					switch (text[5])
					{
					case 'l':
						if (text == "cancel")
						{
							Cloud.Cancel();
							return CloudState();
						}
						break;
					case 's':
						if (text == "status")
						{
							return CloudState(forceStatus: true);
						}
						break;
					case 'g':
						if (text == "config")
						{
							if (method != "POST")
							{
								return Cloud.ReadConfig();
							}
							using StreamReader streamReader = new StreamReader(req.InputStream, Encoding.UTF8);
							JsonObject jsonObject = JsonNode.Parse(streamReader.ReadToEnd()) as JsonObject;
							Cloud.SaveConfig((jsonObject?["values"] as JsonObject) ?? jsonObject);
							return CloudState(forceStatus: true);
						}
						break;
					case 'r':
						if (text == "folder")
						{
							CloudFolderBody cloudFolderBody = Body<CloudFolderBody>(req);
							string text4 = cloudFolderBody?.Path;
							if (string.IsNullOrWhiteSpace(text4) || cloudFolderBody.Pick)
							{
								text4 = _host?.PickFolder("Choose your TarkovCloud folder (with tarkov-cloud.config.ps1) – or a new empty folder");
							}
							if (string.IsNullOrWhiteSpace(text4))
							{
								return CloudState();
							}
							Cloud.UseFolder(text4, _mgr?.Game.Root);
							if (!_settings.CloudLastSync.HasValue)
							{
								_settings.CloudLastSync = DateTime.Now;
								_host?.SaveSettings(_settings);
							}
							return CloudState(forceStatus: true);
						}
						break;
					case 'd':
						if (text == "synced")
						{
							_settings.CloudLastSync = DateTime.Now;
							_settings.CloudLastConfigSync = DateTime.Now;
							_settings.CloudServerConfigEdited = null;
							_host?.SaveSettings(_settings);
							_cloudChanges = null;
							return CloudState();
						}
						break;
					}
					break;
				case 5:
					if (text == "state")
					{
						return CloudState();
					}
					break;
				case 8:
					if (text == "mapcheck")
					{
						return await MapCheck();
					}
					break;
				case 4:
					if (text == "open")
					{
						string text2 = Body<CloudOpenBody>(req)?.What;
						if (!Cloud.Ready)
						{
							throw new HttpError(400, "Choose your TarkovCloud folder first.");
						}
						string text3 = text2 switch
						{
							"home" => Cloud.Home, 
							"backups" => Path.Combine(Cloud.Home, "profile-backups"), 
							"logs" => Path.Combine(Cloud.Home, "headless-logs"), 
							"headless" => Path.Combine(Cloud.Home, "HeadlessGame"), 
							"config" => Cloud.ConfigPath, 
							_ => null, 
						};
						if (text3 == null)
						{
							throw new HttpError(400, "unknown folder");
						}
						if (((text2 == "backups" || text2 == "logs") ? 1 : 0) != 0)
						{
							Directory.CreateDirectory(text3);
						}
						if (text2 == "config")
						{
							Process.Start(new ProcessStartInfo("notepad.exe", "\"" + text3 + "\"")
							{
								UseShellExecute = true
							});
						}
						else
						{
							_host?.OpenExternal(text3);
						}
						return new
						{
							ok = true
						};
					}
					break;
				case 7:
					if (text == "console")
					{
						if (method == "POST")
						{
							return Cloud.Console(Body<CloudConsoleBody>(req)?.Source);
						}
						return Cloud.ConsoleLines();
					}
					break;
				}
			}
		}
		catch (InvalidOperationException ex)
		{
			throw new HttpError(409, ex.Message);
		}
		throw new HttpError(404, "unknown: cloud/" + text);
	}

	private object Launch()
	{
		if (Cloud.Ready && Cloud.ServerInCloud)
		{
			if (AnyRunning(new string[2] { "SPT.Server", "Aki.Server" }))
			{
				throw new HttpError(409, "Your SPT server runs on this PC, but Tarkov Cloud has the server in the cloud. Close SPT.Server first.");
			}
			if (Cloud.Busy)
			{
				throw new HttpError(409, "Tarkov Cloud is busy: " + Cloud.Title + ". Wait until it has finished.");
			}
			Cloud.Run("play", "Play", null);
			return new
			{
				cloud = true,
				server = false,
				launcher = true
			};
		}
		GameInfo game = M.Game;
		string server = new string[2]
		{
			Path.Combine(game.ServerRoot, "SPT.Server.exe"),
			Path.Combine(game.Root, "SPT.Server.exe")
		}.FirstOrDefault(File.Exists);
		string launcher = new string[2]
		{
			Path.Combine(game.Root, "SPT.Launcher.exe"),
			Path.Combine(game.ServerRoot, "SPT.Launcher.exe")
		}.FirstOrDefault(File.Exists);
		if (server == null && launcher == null)
		{
			throw new HttpError(404, "SPT.Server.exe / SPT.Launcher.exe not found.");
		}
		if (server != null && !AnyRunning(ServerProcs))
		{
			Process.Start(new ProcessStartInfo(server)
			{
				WorkingDirectory = Path.GetDirectoryName(server),
				UseShellExecute = true
			});
		}
		if (launcher != null)
		{
			Task.Run(async () =>
			{
				await Task.Delay((server != null) ? 2500 : 0);
				try
				{
					Process.Start(new ProcessStartInfo(launcher)
					{
						WorkingDirectory = Path.GetDirectoryName(launcher),
						UseShellExecute = true
					});
				}
				catch (Exception ex)
				{
					Log("Launcher: " + ex.Message);
				}
			});
		}
		return new
		{
			server = (server != null),
			launcher = (launcher != null)
		};
	}

	private string ExportText()
	{
		StringBuilder stringBuilder = new StringBuilder();
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder3 = stringBuilder2;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(16, 2, stringBuilder2);
		handler.AppendLiteral("# Mods – SPT ");
		handler.AppendFormatted(_mgr?.Game.SptVersion);
		handler.AppendLiteral(" – ");
		handler.AppendFormatted(DateTime.Now, "yyyy-MM-dd HH:mm");
		stringBuilder3.AppendLine(ref handler);
		foreach (InstalledEntry item in from e in _entries
			where !e.Core
			orderby e.Name
			select e)
		{
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder4 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(5, 5, stringBuilder2);
			handler.AppendFormatted(item.Enabled ? "[x]" : "[ ]");
			handler.AppendLiteral(" ");
			handler.AppendFormatted(item.Name);
			handler.AppendLiteral(" ");
			handler.AppendFormatted(item.Version);
			handler.AppendLiteral(" (");
			handler.AppendFormatted(item.KindText);
			handler.AppendLiteral(")");
			handler.AppendFormatted((item.ModId > 0) ? $"  {"https://sp-mod.com"}/mod/{item.ModId}" : "");
			stringBuilder4.AppendLine(ref handler);
		}
		return stringBuilder.ToString();
	}

	private object Export(string format)
	{
		var mods = (from e in _entries
			where !e.Core
			orderby e.Name
			select new
			{
				Name = e.Name,
				Version = e.Version,
				kind = e.KindText,
				enabled = e.Enabled,
				guids = e.Guids,
				sptModId = e.ModId,
				url = ((e.ModId > 0) ? $"{"https://sp-mod.com"}/mod/{e.ModId}" : null),
				location = e.Roots
			}).ToList();
		if (format == "text")
		{
			return new
			{
				text = ExportText()
			};
		}
		return new
		{
			spt = _mgr?.Game.SptVersion,
			exported = DateTime.Now,
			mods = mods
		};
	}
}

public class ChangelogEntry
{
	public string Version { get; set; }

	public DateTime? Date { get; set; }

	public string Html { get; set; }
}

public interface IHostBridge
{
	string PickFolder(string title);

	void OpenExternal(string urlOrPath);

	void SaveSettings(Settings s);
}

public class Job
{
	[JsonIgnore]
	public TaskCompletionSource<bool> Decision;

	[JsonIgnore]
	public CancellationTokenSource Cts = new CancellationTokenSource();

	[JsonIgnore]
	public Func<Job, Task> Run;

	public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);

	public string Title { get; set; }

	public string State { get; set; } = "queued";

	public double Progress { get; set; } = -1.0;

	public string Message { get; set; }

	public DateTime Created { get; set; } = DateTime.Now;

	public List<JobItem> Items { get; set; } = new List<JobItem>();

	public List<string> Notes { get; set; } = new List<string>();

	public string RetryOf { get; set; }
}

public class JobItem
{
	[JsonIgnore]
	public InstallPlan Plan;

	[JsonIgnore]
	public ApiMod Mod;

	[JsonIgnore]
	public ApiVersion Ver;

	[JsonIgnore]
	public InstalledEntry Replace;

	[JsonIgnore]
	public string Key;

	[JsonIgnore]
	public string Source = "sp-mod.com";

	public string Name { get; set; }

	public string Version { get; set; }

	public string Replaces { get; set; }

	public bool Dependency { get; set; }

	public List<string> Targets { get; set; } = new List<string>();

	public List<string> Warnings { get; set; } = new List<string>();

	public List<string> Skipped { get; set; } = new List<string>();

	public int FileCount { get; set; }

	public int KeptConfigs { get; set; }

	public List<ChangelogEntry> Changelog { get; set; }

	public bool StaysDisabled { get; set; }

	public List<string> Unknown { get; set; }

	public string ManualFile { get; set; }

	public string Page { get; set; }

	public string Instructions { get; set; }

	public string Parent { get; set; }
}
