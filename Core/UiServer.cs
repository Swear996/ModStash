using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SptModManager.Core
{
    /// <summary>What only the window around the UI can do (native dialogs, opening the browser).</summary>
    public interface IHostBridge
    {
        string PickFolder(string title);
        void OpenExternal(string urlOrPath);
        void SaveSettings(Settings s);
    }

    public class Job
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Title { get; set; }
        public string State { get; set; } = "queued";   // queued, downloading, preparing, confirm, installing, done, failed, cancelled
        public double Progress { get; set; } = -1;
        public string Message { get; set; }
        public DateTime Created { get; set; } = DateTime.Now;
        public List<JobItem> Items { get; set; } = new List<JobItem>();
        public List<string> Notes { get; set; } = new List<string>();
        [JsonIgnore] public TaskCompletionSource<bool> Decision;
        [JsonIgnore] public CancellationTokenSource Cts = new CancellationTokenSource();
        [JsonIgnore] public Func<Job, Task> Run;
        public string RetryOf { get; set; }
    }

    public class ChangelogEntry { public string Version { get; set; } public DateTime? Date { get; set; } public string Html { get; set; } }

    public class JobItem
    {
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
        // could not be placed automatically: install by hand
        public List<string> Unknown { get; set; }
        public string ManualFile { get; set; }
        public string Page { get; set; }
        public string Instructions { get; set; }   // the author's description (HTML), usually with install steps
        public string Parent { get; set; }
        [JsonIgnore] public InstallPlan Plan;
        [JsonIgnore] public ApiMod Mod;
        [JsonIgnore] public ApiVersion Ver;
        [JsonIgnore] public InstalledEntry Replace;
        [JsonIgnore] public string Key;
        [JsonIgnore] public string Source = "sp-mod.com";
    }

    /// <summary>
    /// Local web service behind the UI (only on localhost, every call needs the session token).
    /// Installs run one after another in a queue; each one waits for the user's OK before anything is changed.
    /// </summary>
    public class UiServer : IDisposable
    {
        public const string AppVersion = "3.2.0";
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

        public string Url { get; }
        public string Token { get; } = Guid.NewGuid().ToString("N");
        public Func<string[], bool> AnyRunning = names => names.Any(n => { try { return Process.GetProcessesByName(n).Length > 0; } catch { return false; } });

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNameCaseInsensitive = true
        };

        private static readonly string[] GameProcs = { "EscapeFromTarkov", "EscapeFromTarkov_BE" };
        private static readonly string[] ServerProcs = { "SPT.Server", "Aki.Server", "SPT.Server.Linux", "Fika.Headless" };

        public UiServer(Settings settings, IHostBridge host, SpModApi api = null, int port = 0)
        {
            _settings = settings; _host = host; _api = api ?? new SpModApi("ModStash/" + AppVersion);
            _api.Retrying = msg =>
            {
                Log(msg);
                Job cur; lock (_jobs) cur = _jobs.FirstOrDefault(j => j.State == "downloading");
                if (cur != null) cur.Message = msg;
            };
            if (port == 0) port = FreePort();
            Url = $"http://localhost:{port}/";
            _http.Prefixes.Add(Url);
        }

        // a fixed port when possible: the page's origin stays the same between starts, so
        // per-viewer UI settings (theme, scale, view) kept in browser storage survive a restart
        private static int FreePort()
        {
            for (int fp = 47815; fp < 47820; fp++)
            {
                try
                {
                    var t = new TcpListener(IPAddress.Loopback, fp); t.Start(); t.Stop();
                    using var probe = new HttpListener(); probe.Prefixes.Add($"http://localhost:{fp}/"); probe.Start(); probe.Stop();
                    return fp;
                }
                catch { }
            }
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        public void Start(string gamePath)
        {
            if (GameInfo.LooksLikeGame(gamePath)) OpenGame(gamePath);
            _http.Start();
            SelfUpdate.CleanupOld();
            if (_settings.CheckAppUpdates) Task.Run(async () => { await Task.Delay(2500); await CheckApp(false); });
            Task.Run(Listen);
            Task.Run(Worker);
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _http.Stop(); } catch { }
        }

        public void Log(string line)
        {
            lock (_log)
            {
                _log.Add($"[{DateTime.Now:HH:mm:ss}] {line}");
                if (_log.Count > 400) _log.RemoveRange(0, 100);
            }
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SPTModManager");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "manager.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}{Environment.NewLine}");
            }
            catch { }
        }

        private void OpenGame(string path)
        {
            var game = GameInfo.Detect(path, _settings.SptVersionOverride);
            _settings.GamePath = game.Root;
            _host?.SaveSettings(_settings);
            _mgr = new Manager(game, _api, _settings) { Log = Log };
            _profiles = new ProfileStore(game);
            _entries = new List<InstalledEntry>();
            _updatesChecked = false;
            Log($"Game: {game.Root} | Server: {game.ServerRoot} | SPT {game.SptVersion ?? "?"} ({game.SptVersionSource ?? "not detected"})");
            Task.Run(async () => { await Rescan(true); });
        }

        // ================= HTTP plumbing =================

        private async Task Listen()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _http.GetContextAsync(); }
                catch { if (_stop.IsCancellationRequested) return; continue; }
                _ = Task.Run(() => Handle(ctx));
            }
        }

        private class HttpError : Exception { public int Code; public HttpError(int code, string msg) : base(msg) { Code = code; } }

        private async Task Handle(HttpListenerContext ctx)
        {
            var req = ctx.Request; var res = ctx.Response;
            try
            {
                string path = req.Url.AbsolutePath;
                if (!path.StartsWith("/api/"))
                {
                    await ServeStatic(path, res);
                    return;
                }
                if (req.Headers["X-Token"] != Token && req.QueryString["t"] != Token) throw new HttpError(403, "forbidden");
                object result = await Route(req, path.Substring(5).TrimEnd('/'));
                if (result is byte[] raw) { await Write(res, 200, raw, raw.Length > 3 && raw[0] == 0x89 ? "image/png" : raw.Length > 3 && raw[0] == 0xFF ? "image/jpeg" : raw.Length > 11 && raw[8] == (byte)'W' ? "image/webp" : "application/octet-stream"); return; }
                await Write(res, 200, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(result ?? new { ok = true }, Json)), "application/json; charset=utf-8");
            }
            catch (HttpError e) { await WriteError(res, e.Code, e.Message); }
            catch (NeedsBrowserException nb) { await WriteError(res, 409, nb.Message, nb.Url); }
            catch (Exception e) { Log("Error: " + e); await WriteError(res, 500, e.Message); }
        }

        private static async Task WriteError(HttpListenerResponse res, int code, string msg, string url = null)
        {
            try { await Write(res, code, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { error = msg, url }, Json)), "application/json; charset=utf-8"); } catch { }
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
            if (path == "/" || path == "") path = "/index.html";
            var name = "web" + path;
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (s == null) { await Write(res, 404, Encoding.UTF8.GetBytes("not found"), "text/plain"); return; }
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            string type = Path.GetExtension(path) switch
            {
                ".html" => "text/html; charset=utf-8", ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8",
                ".svg" => "image/svg+xml", ".png" => "image/png", ".ico" => "image/x-icon", _ => "application/octet-stream"
            };
            await Write(res, 200, ms.ToArray(), type);
        }

        private static T Body<T>(HttpListenerRequest req)
        {
            using var sr = new StreamReader(req.InputStream, Encoding.UTF8);
            var txt = sr.ReadToEnd();
            return string.IsNullOrWhiteSpace(txt) ? default : JsonSerializer.Deserialize<T>(txt, Json);
        }

        private static string Q(HttpListenerRequest r, string k) => r.QueryString[k];
        private static int QI(HttpListenerRequest r, string k, int def = 0) => int.TryParse(r.QueryString[k], out var v) ? v : def;
        private static bool QB(HttpListenerRequest r, string k) => r.QueryString[k] == "1" || r.QueryString[k] == "true";

        private Manager M => _mgr ?? throw new HttpError(400, "Choose your SPT folder first.");

        private void EnsureClosed()
        {
            bool game = AnyRunning(GameProcs), server = AnyRunning(ServerProcs);
            if (game || server)
                throw new HttpError(409, (game && server ? "The game and the SPT server are" : game ? "The game is" : "The SPT server is") +
                                         " still running. Please close them – mods are only loaded at startup, and files in use can't be replaced.");
        }

        // ================= routes =================

        public class GameBody { public string Path { get; set; } }
        public class KeysBody { public List<string> Keys { get; set; } }
        public class InstallBody { public int ModId { get; set; } public int VersionId { get; set; } public int AddonId { get; set; } public string Name { get; set; } }
        public class ConfigBody { public string Key { get; set; } public string Path { get; set; } public string Text { get; set; } }
        public class OpenBody { public string Url { get; set; } public string Folder { get; set; } public string Part { get; set; } public string File { get; set; } }

        /// <summary>Where a mod's files are now (the *.disabled locations when it is off).</summary>
        private List<string> ViewRoots(InstalledEntry e) => ViewRootsOf(e);
        private List<string> ViewRootsOf(InstalledEntry e)
            => e.Enabled ? e.Roots : (e.DisabledRoots.Count > 0 ? e.DisabledRoots : e.Record != null ? e.Roots.Select(r => _mgr.DisabledPath(e.Record, r)).ToList() : e.Roots);

        private bool IsServerRoot(string r) => r.Contains("/user/mods") || r.Contains("/user/patchers");

        private string EntryFolder(string key, string part)
        {
            var e = _entries.FirstOrDefault(x => x.Key == key);
            if (e == null) return null;
            var roots = ViewRoots(e);
            var pick = part == "server" ? roots.FirstOrDefault(IsServerRoot) : part == "client" ? roots.FirstOrDefault(r => !IsServerRoot(r)) : null;
            pick ??= roots.FirstOrDefault();
            return pick == null ? null : M.Game.Abs(pick);
        }

        private async Task<object> Route(HttpListenerRequest req, string route)
        {
            var parts = route.Split('/');
            string method = req.HttpMethod;
            switch (parts[0])
            {
                case "state": return State();
                case "log": lock (_log) return _log.ToList();
                case "game":
                    {
                        string p = method == "POST" ? Body<GameBody>(req)?.Path : null;
                        if (string.IsNullOrWhiteSpace(p)) p = _host?.PickFolder("Choose the folder with EscapeFromTarkov.exe");
                        if (string.IsNullOrWhiteSpace(p)) return State();
                        if (!GameInfo.LooksLikeGame(p)) throw new HttpError(400, "There is no EscapeFromTarkov.exe in this folder.");
                        OpenGame(p);
                        return State();
                    }
                case "settings":
                    {
                        var s = Body<Settings>(req);
                        if (s != null)
                        {
                            bool sptChanged = (s.SptVersionOverride ?? "") != (_settings.SptVersionOverride ?? "");
                            _settings.KeepConfigs = s.KeepConfigs; _settings.InstallDependencies = s.InstallDependencies;
                            _settings.KeepBackups = Math.Clamp(s.KeepBackups, 3, 500); _settings.KeepDownloads = s.KeepDownloads; _settings.MakeBackups = s.MakeBackups;
                            _settings.SptVersionOverride = string.IsNullOrWhiteSpace(s.SptVersionOverride) ? null : s.SptVersionOverride.Trim();
                            _settings.AutoConfirm = s.AutoConfirm; _settings.Favorites = s.Favorites ?? _settings.Favorites; _settings.CheckAppUpdates = s.CheckAppUpdates;
                            _host?.SaveSettings(_settings);
                            if (sptChanged && _mgr != null) OpenGame(_mgr.Game.Root);
                        }
                        return State();
                    }
                case "spt-versions":
                    _sptVersions ??= await _api.SptVersions(_stop.Token);
                    return _sptVersions;
                case "categories":
                    _categories ??= (await _api.Categories(_stop.Token)).OrderBy(c => c.Title).ToList();
                    return _categories;
                case "mods": return await Mods(req);
                case "mod": return await ModDetail(int.Parse(parts[1]));
                case "recommendations": return await Recommendations();
                case "addons": return await Addons(req);
                case "addon": return new { versions = await _api.AddonVersions(int.Parse(parts[1]), _stop.Token) };
                case "installed":
                    {
                        if (parts.Length == 1)
                        {
                            if (QB(req, "check")) await Rescan(true);
                            else if (QB(req, "rescan") || _entries.Count == 0) await Rescan(false);
                            return InstalledView();
                        }
                        if (method != "POST") throw new HttpError(405, "POST");
                        if (parts[1] == "deps") return await MissingDeps(Body<KeysBody>(req)?.Keys ?? new List<string>());
                        return await InstalledAction(parts[1], Body<KeysBody>(req)?.Keys ?? new List<string>());
                    }
                case "profiles":
                    {
                        if (_mgr == null) throw new HttpError(400, "Set the SPT folder first.");
                        if (parts.Length == 1) return ProfilesView();
                        if (method != "POST") throw new HttpError(405, "POST");
                        return await ProfileAction(parts[1], Body<ProfileBody>(req) ?? new ProfileBody());
                    }
                case "run":
                    {
                        if (method != "POST") throw new HttpError(405, "POST");
                        return RunTool(Body<RunBody>(req));
                    }
                case "fix":
                    {
                        if (method != "POST") throw new HttpError(405, "POST");
                        return await Fix(Body<FixBody>(req));
                    }
                case "install":
                    {
                        EnsureClosed();
                        var b = Body<InstallBody>(req);
                        var job = b.AddonId > 0 ? AddonJob(b.AddonId, b.VersionId, b.Name) : ModJob(b.ModId, b.VersionId, b.Name);
                        Enqueue(job);
                        return job;
                    }
                case "update":
                    {
                        EnsureClosed();
                        var keys = Body<KeysBody>(req)?.Keys;
                        var list = _entries.Where(e => e.Update != null && (keys == null || keys.Count == 0 || keys.Contains(e.Key))).ToList();
                        if (list.Count == 0) throw new HttpError(400, "No updates selected.");
                        var job = UpdateJob(list);
                        Enqueue(job);
                        return job;
                    }
                case "upload":
                    {
                        EnsureClosed();
                        var name = Path.GetFileName(Q(req, "name") ?? "mod.zip");
                        var dir = Path.Combine(M.DownloadDir, "up" + Guid.NewGuid().ToString("N").Substring(0, 8));
                        Directory.CreateDirectory(dir);
                        var file = Path.Combine(dir, name);
                        using (var fs = File.Create(file)) await req.InputStream.CopyToAsync(fs);
                        var job = FileJob(file, name);
                        Enqueue(job);
                        return job;
                    }
                case "jobs":
                    {
                        if (parts.Length == 1) lock (_jobs) return _jobs.OrderByDescending(j => j.Created).Take(40).ToList();
                        Job job; lock (_jobs) job = _jobs.FirstOrDefault(j => j.Id == parts[1]);
                        if (job == null) throw new HttpError(404, "Job not found.");
                        if (parts.Length > 2 && parts[2] == "confirm") job.Decision?.TrySetResult(true);
                        else if (parts.Length > 2 && parts[2] == "cancel") { job.Decision?.TrySetResult(false); job.Cts.Cancel(); }
                        else if (parts.Length > 2 && parts[2] == "dismiss") lock (_jobs) _jobs.Remove(job);
                        else if (parts.Length > 2 && parts[2] == "retry" && job.State is "failed" or "cancelled")
                        {
                            EnsureClosed();
                            var again = new Job { Title = job.Title, Run = job.Run, RetryOf = job.Id };
                            lock (_jobs) _jobs.Remove(job);
                            Enqueue(again);
                            return again;
                        }
                        return job;
                    }
                case "backups":
                    {
                        if (_mgr == null) throw new HttpError(400, "Set the SPT folder first.");
                        if (parts.Length > 1 && parts[1] == "delete" && method == "POST")
                        {
                            await _lock.WaitAsync();
                            try { int n = Transaction.DeleteAll(M.Game); Log($"Deleted all backups ({n})"); }
                            finally { _lock.Release(); }
                        }
                        var (count, bytes) = Transaction.BackupSize(M.Game);
                        return new { count, bytes };
                    }
                case "history":
                    {
                        if (parts.Length == 1) return Transaction.History(M.Game).Select(t => new { t.Id, t.Title, t.Time, t.Done, t.Undone, t.Summary, t.BackupBytes, t.NoBackup, t.Undoable }).ToList();
                        EnsureClosed();
                        var tx = Transaction.History(M.Game).FirstOrDefault(t => t.Id == parts[1]) ?? throw new HttpError(404, "Not found.");
                        await _lock.WaitAsync();
                        try { var problems = await Task.Run(() => M.UndoUntil(tx)); await Rescan(false, locked: true); return new { problems }; }
                        finally { _lock.Release(); }
                    }
                case "open":
                    {
                        var b = Body<OpenBody>(req);
                        if (b?.Url != null && (b.Url.StartsWith("https://") || b.Url.StartsWith("http://"))) _host?.OpenExternal(b.Url);
                        else if (b?.File != null)
                        {
                            // only files the manager kept for a manual install
                            var full = Path.GetFullPath(b.File);
                            var dir = Path.GetFullPath(Path.Combine(M.Game.ManagerDir, "manual")) + Path.DirectorySeparatorChar;
                            if (!full.StartsWith(dir, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) throw new HttpError(404, "File not found.");
                            _host?.OpenExternal(full);
                        }
                        else if (b?.Folder != null)
                        {
                            string f = b.Folder switch
                            {
                                "game" => M.Game.Root, "plugins" => M.Game.Abs("BepInEx/plugins"), "server" => M.Game.Abs(M.Game.ServerModsRel),
                                "backups" => Transaction.BackupsDir(M.Game), "data" => M.Game.ManagerDir, "config" => M.Game.Abs("BepInEx/config"),
                                _ => EntryFolder(b.Folder, b.Part)
                            };
                            if (f != null)
                            {
                                if (File.Exists(f)) { }                                     // a single DLL: Explorer opens its folder with the DLL selected
                                else if (!Directory.Exists(f)) { if (b.Folder.Contains(':')) throw new HttpError(404, "That folder does not exist (any more). Rescan."); Directory.CreateDirectory(f); }
                                _host?.OpenExternal(f);
                            }
                        }
                        return new { ok = true };
                    }
                case "launch": return Launch();
                case "appupdate":
                    {
                        if (parts.Length > 1 && parts[1] == "install" && method == "POST") { StartAppUpdate(); return AppUpdateView(); }
                        if (QB(req, "check")) await CheckApp(true);
                        return AppUpdateView();
                    }
                case "support":
                    {
                        if (method != "POST") throw new HttpError(405, "POST");
                        List<string> log; lock (_log) log = _log.ToList();
                        var text = ExportText();
                        var file = await Task.Run(() => SupportPackage.Build(M.Game, _settings, _entries, log, text));
                        Log("Support package: " + file);
                        _host?.OpenExternal(file);
                        return new { file };
                    }
                case "configs":
                    {
                        var e = _entries.FirstOrDefault(x => x.Key == Q(req, "key")) ?? throw new HttpError(404, "Mod not found. Rescan.");
                        var files = ModConfigs.Find(M.Game, e, ViewRoots(e));
                        return new { name = e.Name, enabled = e.Enabled, gameRunning = AnyRunning(GameProcs), serverRunning = AnyRunning(ServerProcs),
                                     files = files.Select(f => new { path = f, size = new FileInfo(M.Game.Abs(f)).Length, time = File.GetLastWriteTime(M.Game.Abs(f)) }) };
                    }
                case "config":
                    {
                        string key = Q(req, "key"), rel = Q(req, "path");
                        ConfigBody b = null;
                        if (method == "POST") { b = Body<ConfigBody>(req); key = b?.Key; rel = b?.Path; }
                        var e = _entries.FirstOrDefault(x => x.Key == key) ?? throw new HttpError(404, "Mod not found. Rescan.");
                        if (!ModConfigs.Find(M.Game, e, ViewRoots(e)).Contains(Rel.Norm(rel), Rel.Cmp)) throw new HttpError(403, "That file is not a settings file of this mod.");
                        var abs = M.Game.Abs(Rel.Norm(rel));
                        if (method != "POST") return new { path = rel, text = File.ReadAllText(abs) };
                        bool client = Rel.Norm(rel).StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase) && !IsServerRoot(Rel.Norm(rel));
                        if (client && AnyRunning(GameProcs)) throw new HttpError(409, "The game is running – it writes this file itself when it closes, so your changes would be lost. Close the game first.");
                        if (!client && AnyRunning(ServerProcs)) throw new HttpError(409, "The SPT server is running – it only reads this file at start. Close the server first.");
                        ModConfigs.Save(M.Game, Rel.Norm(rel), b.Text ?? "");
                        Log($"Saved settings: {rel.Replace('/', '\\')} ({e.Name}) – old version in SPTModManager\\config-backups");
                        return new { ok = true };
                    }
                case "img": return await Image(Q(req, "u"));
                case "export": return Export(Q(req, "format"));
            }
            throw new HttpError(404, "unknown: " + route);
        }

        private object State()
        {
            var g = _mgr?.Game;
            return new
            {
                version = AppVersion,
                gamePath = g?.Root ?? _settings.GamePath,
                ready = g != null,
                serverRel = g?.ServerRel,
                serverMods = g?.ServerModsRel,
                sptVersion = g?.SptVersion,
                sptSource = g?.SptVersionSource,
                running = new { game = AnyRunning(GameProcs), server = AnyRunning(ServerProcs) },
                settings = _settings,
                installedCount = _entries.Count(e => !e.Core),
                updates = _entries.Count(e => e.Update != null),
                checkedUpdates = _updatesChecked,
                problems = _entries.Count(e => e.Problems.Any(p => p.Severity == "error")),
                busy = _jobs.Any(j => j.State is "queued" or "downloading" or "preparing" or "installing"),
                confirm = _jobs.Where(j => j.State == "confirm").Select(j => j.Id).FirstOrDefault(),
                app = AppUpdateView()
            };
        }

        // ================= browse =================

        // direct dependencies from sp-mod.com, "guid:version" -> list (names + guids)
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<ApiDependency>> _directDeps = new System.Collections.Concurrent.ConcurrentDictionary<string, List<ApiDependency>>(StringComparer.OrdinalIgnoreCase);

        private async Task FillDeps(IEnumerable<(string guid, string version)> mods)
        {
            var todo = mods.Where(m => !string.IsNullOrEmpty(m.guid) && !string.IsNullOrEmpty(m.version) && !_directDeps.ContainsKey(m.guid + ":" + m.version)).Distinct().ToList();
            if (todo.Count == 0) return;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                foreach (var kv in await _api.DependenciesMany(todo, _mgr?.Game.SptVersion, cts.Token)) _directDeps[kv.Key] = kv.Value;
            }
            catch (Exception e) { Log("Dependency lookup failed: " + e.Message); }
        }

        /// <summary>What a mod needs, each with its state here: on / off / missing.</summary>
        private List<object> DepView(IEnumerable<(string guid, string name)> deps)
        {
            var res = new List<object>();
            foreach (var (guid, name) in deps.GroupBy(d => d.guid, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
            {
                if (guid.StartsWith("com.SPT.", StringComparison.OrdinalIgnoreCase)) continue;
                var e = _entries.Where(x => x.Guids.Contains(guid, StringComparer.OrdinalIgnoreCase)).OrderByDescending(x => x.Enabled).FirstOrDefault();
                res.Add(new { guid, name = e?.Name ?? name ?? guid, key = e?.Key, state = e == null ? "missing" : e.Enabled ? "on" : "off" });
            }
            return res;
        }

        private IEnumerable<(string guid, string name)> NeedsOf(InstalledEntry e)
        {
            foreach (var d in e.Dependencies.Where(d => d.Hard)) yield return (d.Guid, null);
            if (e.Guids.Count > 0 && !string.IsNullOrEmpty(e.Version))
                foreach (var g in e.Guids)
                    if (_directDeps.TryGetValue(g + ":" + e.Version, out var list))
                        foreach (var d in list.Where(d => !d.Conflict)) yield return (d.Guid, d.Name);
        }

        private object ModCard(ApiMod m)
        {
            string spt = _mgr?.Game.SptVersion;
            var latest = m.Versions?.OrderByDescending(v => v.Version, Comparer<string>.Create(VersionUtil.Compare)).FirstOrDefault();
            var inst = Find(m.Guid, m.Id);
            return new
            {
                m.Id, m.Guid, m.Name, m.Teaser, m.Thumbnail, m.Downloads, endorsements = m.Endorsements, author = m.Author, page = m.Page, category = m.Category?.Title,
                fika = m.Fika == true, ads = m.ContainsAds, cheat = m.CheatNotice, featured = m.Featured, updated = m.UpdatedAt,
                latest = latest?.Version, latestSpt = latest?.SptConstraint,
                installed = inst == null ? null : new { inst.Key, inst.Version, inst.Enabled, update = inst.Update?.NewVersion },
                deps = m.Guid != null && latest != null && _directDeps.TryGetValue(m.Guid + ":" + latest.Version, out var dl)
                    ? DepView(dl.Where(d => !d.Conflict).Select(d => (d.Guid, d.Name))) : null
            };
        }

        private async Task<object> Mods(HttpListenerRequest req)
        {
            string spt = Q(req, "spt");
            if (spt == "installed") spt = _mgr?.Game.SptVersion;
            int perPage = Math.Clamp(QI(req, "perPage", 20), 5, 60);
            bool hideInstalled = QB(req, "hideInstalled"), hideAds = QB(req, "hideAds"), hideCheats = QB(req, "hideCheats");
            if (QB(req, "fresh")) { await _resultLock.WaitAsync(); _resultCache.Clear(); _resultLock.Release(); }
            ApiPage<ApiMod> page;
            if (!string.IsNullOrEmpty(Q(req, "ids")))
            {
                var ids = Q(req, "ids").Split(',').Select(x => int.TryParse(x, out var i) ? i : 0).Where(i => i > 0).ToList();
                var list = await _api.ModsById(ids, _stop.Token);
                page = new ApiPage<ApiMod> { Items = list, Page = 1, LastPage = 1, Total = list.Count };
            }
            else if (hideInstalled || hideAds || hideCheats)
            {
                // filters sp-mod.com can't do: get the whole result list (cached a few minutes), filter it, then page it here –
                // otherwise a page of 20 shows only the 3 mods that are not installed
                var all = await AllResults(Q(req, "q"), spt, Q(req, "sort") ?? "-downloads", QI(req, "category"), QB(req, "fika"));
                var kept = all.Where(m => !(hideInstalled && Find(m.Guid, m.Id) != null) && !(hideAds && m.ContainsAds) && !(hideCheats && m.CheatNotice)).ToList();
                int last = Math.Max(1, (kept.Count + perPage - 1) / perPage);
                int pg = Math.Clamp(QI(req, "page", 1), 1, last);
                var slice = kept.Skip((pg - 1) * perPage).Take(perPage).ToList();
                await FillDeps(slice.Select(LatestKey));
                return new { items = slice.Select(ModCard).ToList(), page = pg, lastPage = last, total = kept.Count };
            }
            else page = await _api.Search(Q(req, "q"), spt, Q(req, "sort") ?? "-downloads", Math.Max(1, QI(req, "page", 1)), perPage, _stop.Token,
                QI(req, "category"), QB(req, "fika"), withVersions: true);
            foreach (var m in page.Items) _modCache[m.Id] = m;
            await FillDeps(page.Items.Select(LatestKey));
            var items = page.Items.Select(ModCard).ToList();
            return new { items, page = page.Page, lastPage = page.LastPage, total = page.Total };
        }

        private static (string, string) LatestKey(ApiMod m)
            => (m.Guid, m.Versions?.OrderByDescending(v => v.Version, Comparer<string>.Create(VersionUtil.Compare)).FirstOrDefault()?.Version);

        private readonly Dictionary<string, (DateTime at, List<ApiMod> list)> _resultCache = new Dictionary<string, (DateTime, List<ApiMod>)>();
        private readonly SemaphoreSlim _resultLock = new SemaphoreSlim(1, 1);

        private async Task<List<ApiMod>> AllResults(string q, string spt, string sort, int category, bool fika)
        {
            string key = $"{q}|{spt}|{sort}|{category}|{fika}";
            await _resultLock.WaitAsync();
            try
            {
                if (_resultCache.TryGetValue(key, out var c) && DateTime.UtcNow - c.at < TimeSpan.FromMinutes(5)) return c.list;
                const int per = 50;
                var first = await _api.Search(q, spt, sort, 1, per, _stop.Token, category, fika, withVersions: true);
                var pages = new List<ApiMod>[Math.Min(first.LastPage, 60) + 1];
                pages[1] = first.Items;
                using var gate = new SemaphoreSlim(4);
                await Task.WhenAll(Enumerable.Range(2, Math.Max(0, pages.Length - 2)).Select(async n =>
                {
                    await gate.WaitAsync();
                    try { pages[n] = (await _api.Search(q, spt, sort, n, per, _stop.Token, category, fika, withVersions: true)).Items; }
                    finally { gate.Release(); }
                }));
                var list = new List<ApiMod>(); var seen = new HashSet<int>();
                foreach (var p in pages.Skip(1)) foreach (var m in p ?? new List<ApiMod>()) if (seen.Add(m.Id)) { list.Add(m); _modCache[m.Id] = m; }
                _resultCache[key] = (DateTime.UtcNow, list);
                if (_resultCache.Count > 20) foreach (var old in _resultCache.OrderBy(x => x.Value.at).Take(5).Select(x => x.Key).ToList()) _resultCache.Remove(old);
                return list;
            }
            finally { _resultLock.Release(); }
        }

        private async Task<object> ModDetail(int id)
        {
            var mod = _api.Mod(id, _stop.Token);
            var all = _api.Versions(id, null, _stop.Token);
            var comp = string.IsNullOrEmpty(_mgr?.Game.SptVersion) ? Task.FromResult(new List<ApiVersion>()) : _api.Versions(id, _mgr.Game.SptVersion, _stop.Token);
            await Task.WhenAll(mod, all, comp);
            var ok = comp.Result.Select(v => v.Id).ToHashSet();
            var m = mod.Result;
            _modCache[m.Id] = m;
            var inst = Find(m.Guid, m.Id);
            return new
            {
                m.Id, m.Guid, m.Name, m.Teaser, m.Description, m.Thumbnail, m.Downloads, endorsements = m.Endorsements, author = m.Author, page = m.Page, category = m.Category?.Title,
                fika = m.Fika == true, ads = m.ContainsAds, cheat = m.CheatNotice,
                installed = inst == null ? null : new { inst.Key, inst.Version, inst.Enabled, update = inst.Update?.NewVersion },
                versions = all.Result.OrderByDescending(v => ok.Contains(v.Id)).ThenByDescending(v => v.Version, Comparer<string>.Create(VersionUtil.Compare))
                    .Select(v => new { v.Id, v.Version, v.SptConstraint, v.Description, v.ContentLength, v.PublishedAt, v.Downloads, fika = v.Fika, compatible = ok.Contains(v.Id) })
            };
        }

        /// <summary>Popular mods for your SPT version in the categories you use most, that you don't have yet.</summary>
        private async Task<object> Recommendations()
        {
            if (_mgr?.Game.SptVersion == null) return new { items = new List<object>(), categories = new List<object>() };
            var mine = _entries.Where(e => e.ModId > 0).Select(e => _modCache.TryGetValue(e.ModId, out var m) ? m : null).Where(m => m?.CategoryId != null).ToList();
            var top = mine.GroupBy(m => (m.CategoryId.Value, m.Category?.Title)).OrderByDescending(g => g.Count()).Take(3).ToList();
            var cats = top.Count > 0 ? top.Select(g => g.Key).ToList() : new List<(int, string)> { (0, null) };
            var results = new List<object>();
            var seen = new HashSet<int>();
            foreach (var (catId, title) in cats)
            {
                var page = await _api.Search(null, _mgr.Game.SptVersion, "-downloads", 1, 30, _stop.Token, catId, false, withVersions: true);
                foreach (var m in page.Items)
                {
                    _modCache[m.Id] = m;
                    if (Find(m.Guid, m.Id) != null || !seen.Add(m.Id) || m.CheatNotice) continue;
                    results.Add(new { card = ModCard(m), reason = title != null ? $"Popular in {title}" : "Popular for your SPT version", cat = title });
                    if (results.Count(r => ((dynamic)r).cat == title) >= 6) break;
                }
            }
            return new
            {
                items = results,
                categories = top.Select(g => new { title = g.Key.Title, count = g.Count() }),
                analyzed = _entries.Count(e => !e.Core)
            };
        }

        private List<ApiAddon> _allAddons;
        private DateTime _addonsLoaded;

        /// <summary>The API ignores sorting for addons, and there are only a few hundred: load them all (cached 10 min),
        /// then search / sort / filter / page here.</summary>
        private async Task<object> Addons(HttpListenerRequest req)
        {
            if (_allAddons == null || (DateTime.Now - _addonsLoaded).TotalMinutes > 10 || QB(req, "reload"))
            {
                var all = new List<ApiAddon>();
                for (int p = 1; p <= 30; p++)
                {
                    var pg = await _api.Addons(null, null, p, 100, 0, _stop.Token);
                    all.AddRange(pg.Items);
                    if (pg.Page >= pg.LastPage) break;
                }
                var parentIds = all.Where(a => a.ModId > 0).Select(a => a.ModId.Value).Distinct().Where(id => !_modCache.ContainsKey(id)).ToList();
                if (parentIds.Count > 0) foreach (var m in await _api.ModsById(parentIds, _stop.Token)) _modCache[m.Id] = m;
                _allAddons = all; _addonsLoaded = DateTime.Now;
            }
            string q = (Q(req, "q") ?? "").Trim();
            string ParentName(ApiAddon a) => a.ModId > 0 && _modCache.TryGetValue(a.ModId.Value, out var pm) ? pm.Name : "";
            bool ParentReady(ApiAddon a) => a.ModId > 0 && _modCache.TryGetValue(a.ModId.Value, out var pm) && Find(pm.Guid, pm.Id) is InstalledEntry ie && ie.Enabled;
            IEnumerable<ApiAddon> list = _allAddons.Where(a => q.Length == 0 ||
                (a.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) || (a.Teaser ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (a.Owner?.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) || ParentName(a).Contains(q, StringComparison.OrdinalIgnoreCase));
            switch (Q(req, "filter"))
            {
                case "ready": list = list.Where(ParentReady); break;
                case "installed": list = list.Where(a => _entries.Any(e => e.Key == "addon:" + a.Id)); break;
            }
            list = (Q(req, "sort") ?? "-downloads") switch
            {
                "-updated_at" => list.OrderByDescending(a => a.UpdatedAt),
                "-created_at" => list.OrderByDescending(a => a.PublishedAt ?? a.UpdatedAt),
                "name" => list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase),
                _ => list.OrderByDescending(a => a.Downloads)
            };
            var filtered = list.ToList();
            int per = Math.Clamp(QI(req, "perPage", 24), 6, 60);
            int last = Math.Max(1, (filtered.Count + per - 1) / per);
            int pageNo = Math.Clamp(QI(req, "page", 1), 1, last);
            var page = new ApiPage<ApiAddon> { Items = filtered.Skip((pageNo - 1) * per).Take(per).ToList(), Page = pageNo, LastPage = last, Total = filtered.Count };
            var items = page.Items.Select(a =>
            {
                ApiMod parent = a.ModId > 0 && _modCache.TryGetValue(a.ModId.Value, out var pm) ? pm : null;
                var parentInst = parent != null ? Find(parent.Guid, parent.Id) : null;
                var mine = _entries.FirstOrDefault(e => e.Key == "addon:" + a.Id);
                return new
                {
                    a.Id, a.Name, a.Teaser, a.Thumbnail, a.Downloads, author = a.Owner?.Name, page = a.DetailUrl, ads = a.ContainsAds, updated = a.UpdatedAt,
                    parent = parent == null ? null : new { parent.Id, parent.Name, ready = parentInst != null && parentInst.Enabled },
                    installed = mine == null ? null : new { mine.Key, mine.Version }
                };
            }).ToList();
            return new { items, page = page.Page, lastPage = page.LastPage, total = page.Total };
        }

        // ================= installed =================

        private InstalledEntry Find(string guid, int modId)
            => _entries.FirstOrDefault(e => (modId > 0 && e.ModId == modId) || (guid != null && e.Guids.Contains(guid, StringComparer.OrdinalIgnoreCase)));

        private async Task Rescan(bool checkUpdates, bool locked = false)
        {
            if (_mgr == null) return;
            if (!locked) await _lock.WaitAsync();
            try
            {
                var list = await Task.Run(() => { _mgr.RemoveEmptyServerModFolders(); return _mgr.Scanner.Scan(); });
                if (checkUpdates)
                {
                    try { await _mgr.CheckUpdates(list, _stop.Token); _updatesChecked = true; _lastCheck = DateTime.Now; }
                    catch (Exception e) { Log("Update check failed: " + e.Message); checkUpdates = false; }
                }
                if (!checkUpdates)
                    foreach (var e in list)
                    {
                        var old = _entries.FirstOrDefault(o => o.Key == e.Key || o.Guids.Intersect(e.Guids, StringComparer.OrdinalIgnoreCase).Any());
                        if (old == null) continue;
                        if (e.ModId == 0) e.ModId = old.ModId;
                        e.SpModName ??= old.SpModName; e.Incompatible = old.Incompatible;
                        if (old.Update != null && VersionUtil.Compare(old.Update.NewVersion, e.Version) > 0) e.Update = old.Update;
                    }
                // pictures and categories for the cards
                var missing = list.Where(e => e.ModId > 0 && !_modCache.ContainsKey(e.ModId)).Select(e => e.ModId).Distinct().ToList();
                if (missing.Count > 0)
                    try { foreach (var m in await _api.ModsById(missing, _stop.Token)) _modCache[m.Id] = m; } catch { }
                await FillDeps(list.Where(e => e.ModId > 0 || e.Update != null).SelectMany(e => e.Guids.Select(g => (g, e.Version))));
                try { _doctor = await Task.Run(() => Doctor.Run(_mgr.Game, list)); }
                catch (Exception e) { Log("Problem check failed: " + e); }
                try { AddConflicts(list); } catch (Exception e) { Log("Conflict check failed: " + e.Message); }
                _cfgCount = await Task.Run(() => list.ToDictionary(e => e.Key, e => { try { return ModConfigs.Find(_mgr.Game, e, ViewRootsOf(e)).Count; } catch { return 0; } }));
                _entries = list;
            }
            finally { if (!locked) _lock.Release(); }
        }

        private DoctorSummary _doctor;

        // ---------- ModStash's own updates ----------
        private SelfUpdate.Release _appRelease;
        private string _appState = "idle", _appError;   // idle, downloading, installing, failed
        private double _appProgress;
        private DateTime? _appChecked;

        private async Task CheckApp(bool manual)
        {
            var repo = SelfUpdate.RepoOf(_settings);
            if (string.IsNullOrEmpty(repo)) { if (manual) throw new HttpError(400, "The update source is not set up in this version yet."); return; }
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(15));
                _appRelease = await SelfUpdate.Latest(repo, cts.Token);
                _appChecked = DateTime.Now;
                if (SelfUpdate.IsNewer(_appRelease)) Log($"ModStash {_appRelease.Version} is available (you have {AppVersion}).");
            }
            catch (Exception e) { Log("ModStash update check failed: " + e.Message); if (manual) throw new HttpError(502, "Could not check for updates: " + e.Message); }
        }

        private object AppUpdateView() => new
        {
            current = AppVersion, variant = SelfUpdate.Variant, github = string.IsNullOrEmpty(SelfUpdate.RepoOf(_settings)) ? null : "https://github.com/" + SelfUpdate.RepoOf(_settings), forge = string.IsNullOrEmpty(SelfUpdate.ForgePage) ? null : SelfUpdate.ForgePage, dotnet = Environment.Version.ToString(3), configured = !string.IsNullOrEmpty(SelfUpdate.RepoOf(_settings)), @checked = _appChecked,
            available = SelfUpdate.IsNewer(_appRelease) ? new { _appRelease.Version, _appRelease.Notes, _appRelease.Page, _appRelease.Size, _appRelease.Published, canInstall = _appRelease.AssetUrl != null } : null,
            state = _appState, progress = _appProgress, error = _appError
        };

        private void StartAppUpdate()
        {
            if (!SelfUpdate.IsNewer(_appRelease)) throw new HttpError(400, "No newer version found.");
            if (_appState is "downloading" or "installing") return;
            lock (_jobs) if (_jobs.Any(j => j.State is "downloading" or "preparing" or "installing")) throw new HttpError(409, "Wait until the mod installs in the queue are finished.");
            _appState = "downloading"; _appProgress = 0; _appError = null;
            Task.Run(async () =>
            {
                try
                {
                    var exe = await SelfUpdate.Download(_appRelease, p => _appProgress = p, _stop.Token);
                    _appState = "installing";
                    Log($"Updating ModStash to {_appRelease.Version} – restarting …");
                    await Task.Delay(800);   // let the page show "restarting"
                    SelfUpdate.Apply(exe);
                }
                catch (Exception e) { _appState = "failed"; _appError = e.Message; Log("ModStash update failed: " + e.Message); }
            });
        }

        private Dictionary<string, int> _cfgCount = new Dictionary<string, int>();

        /// <summary>Mods that don't work together: what sp-mod.com lists as a conflict, and files two mods both claim.</summary>
        private void AddConflicts(List<InstalledEntry> list)
        {
            var on = list.Where(e => e.Enabled && !e.Core).ToList();
            // note: sp-mod.com's "conflict" flag on dependencies means the requested versions clash inside one lookup,
            // not that two mods are incompatible – it is not used here
            // the same file in the records of two enabled mods: the one installed later replaced the other's file
            var owners = new Dictionary<string, List<InstalledEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in on.Where(e => e.Record != null))
                foreach (var f in e.Record.Files)
                {
                    if (!owners.TryGetValue(f, out var l)) owners[f] = l = new List<InstalledEntry>();
                    if (!l.Contains(e)) l.Add(e);
                }
            foreach (var grp in owners.Where(kv => kv.Value.Count > 1 && !IsHarmlessShared(kv.Key)).GroupBy(kv => string.Join("|", kv.Value.Select(x => x.Key).OrderBy(x => x))))
            {
                var mods = grp.First().Value;
                var files = grp.Select(kv => kv.Key.Replace('/', '\\')).ToList();
                foreach (var e in mods)
                    e.Problems.Add(new Problem { Severity = "warn", Source = "Files",
                        Title = $"Shares {files.Count} file{(files.Count > 1 ? "s" : "")} with {string.Join(", ", mods.Where(x => x != e).Select(x => x.Name))}",
                        Detail = $"These files belong to more than one mod, so the one installed last replaced the others' version: {string.Join(", ", files.Take(5))}{(files.Count > 5 ? $" … (+{files.Count - 5})" : "")}.",
                        Fix = "Usually fine for shared libraries. If one of the mods misbehaves, reinstall it last (or ask its author which version it needs)." });
            }
        }

        private static bool IsHarmlessShared(string rel) => rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || rel.EndsWith("LICENSE", StringComparison.OrdinalIgnoreCase);

        private object InstalledView()
        {
            // who needs whom – built once instead of per card
            var requirers = new Dictionary<string, List<InstalledEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in _entries.Where(o => !o.Core))
                foreach (var n in NeedsOf(o))
                    if (n.guid != null) { if (!requirers.TryGetValue(n.guid, out var l)) requirers[n.guid] = l = new List<InstalledEntry>(); if (!l.Contains(o)) l.Add(o); }
            var items = _entries.Select(e =>
            {
                ApiMod m = e.ModId > 0 && _modCache.TryGetValue(e.ModId, out var mm) ? mm : null;
                return new
                {
                    e.Key, e.Name, e.Version, kind = e.KindText, e.Enabled, e.Managed, e.Core, e.Notes, e.Guids, e.ModId,
                    installedAt = e.InstalledAt,
                    roots = ViewRoots(e).Select(r => r.Replace('/', '\\')),
                    hasClient = ViewRoots(e).Any(r => !IsServerRoot(r)), hasServer = ViewRoots(e).Any(IsServerRoot),
                    source = e.Core ? "SPT" : e.Managed ? (e.Record?.Source ?? "Manager") : "manual",
                    update = e.Update == null ? null : new { e.Update.NewVersion, e.Update.Size },
                    incompatible = e.Incompatible,
                    thumbnail = m?.Thumbnail, category = m?.Category?.Title, author = m?.Author, page = m?.Page, siteName = e.SpModName ?? m?.Name,
                    fika = m?.Fika == true,
                    needs = DepView(NeedsOf(e)),
                    tools = ToolsOf(e).Select(t => new { name = Path.GetFileNameWithoutExtension(t), path = t }).ToList(),
                    requiredBy = e.Guids.SelectMany(g => requirers.TryGetValue(g, out var l) ? l : new List<InstalledEntry>()).Where(o => o != e).Distinct().Select(o => new { o.Name, o.Key, o.Enabled }).ToList(),
                    configs = _cfgCount.TryGetValue(e.Key, out var cc) ? cc : 0,
                    problems = e.Problems.Select(p => new { p.Severity, p.Title, p.Detail, p.Fix, p.Action, p.ActionArg, p.ActionLabel, p.Source, p.Count })
                };
            }).ToList();
            return new { items, checkedUpdates = _updatesChecked, lastCheck = _updatesChecked ? _lastCheck : (DateTime?)null, doctor = _doctor };
        }

        private async Task<object> InstalledAction(string action, List<string> keys)
        {
            EnsureClosed();
            await _lock.WaitAsync();
            try
            {
                var sel = action is "enable-all" or "disable-all"
                    ? _entries.Where(e => !e.Core).ToList()
                    : _entries.Where(e => keys.Contains(e.Key)).ToList();
                var done = new List<string>(); var failed = new List<string>();
                if (action is "enable-all" or "disable-all")
                {
                    bool on = action == "enable-all";
                    var ch = sel.Where(x => !x.Core && x.Enabled != on).Select(x => (x, on)).ToList();
                    try { await Task.Run(() => M.SetEnabledMany(ch, on ? "Enabled all mods" : "Disabled all mods")); done.AddRange(ch.Select(c => c.x.Name)); }
                    catch (Exception ex) { failed.Add(ex.Message); Log($"{action}: {ex}"); }
                    await Rescan(false, locked: true);
                    return new { done, failed };
                }
                if ((action is "enable" or "disable") && sel.Count > 1)
                {
                    bool on = action == "enable";
                    var ch = sel.Where(x => !x.Core && x.Enabled != on).Select(x => (x, on)).ToList();
                    try { await Task.Run(() => M.SetEnabledMany(ch, (on ? "Enabled " : "Disabled ") + ch.Count + " mods")); done.AddRange(ch.Select(c => c.x.Name)); }
                    catch (Exception ex) { failed.Add(ex.Message); Log($"{action}: {ex}"); }
                    await Rescan(false, locked: true);
                    return new { done, failed };
                }
                foreach (var e in sel.Where(x => !x.Core))
                {
                    try
                    {
                        switch (action)
                        {
                            case "enable": case "enable-all": if (!e.Enabled) { await Task.Run(() => M.Enable(e)); done.Add(e.Name); } break;
                            case "disable": case "disable-all": if (e.Enabled) { await Task.Run(() => M.Disable(e)); done.Add(e.Name); } break;
                            case "uninstall": await Task.Run(() => M.Uninstall(e)); done.Add(e.Name); break;
                            default: throw new HttpError(404, "unknown action");
                        }
                    }
                    catch (HttpError) { throw; }
                    catch (Exception ex) { failed.Add($"{e.Name}: {ex.Message}"); Log($"{action} {e.Name}: {ex}"); }
                }
                await Rescan(false, locked: true);
                return new { done, failed };
            }
            finally { _lock.Release(); }
        }

        public class ProfileBody { public string Name { get; set; } public string NewName { get; set; } }

        private object ProfilesView()
        {
            var list = _profiles.Items.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p =>
            {
                var pv = _profiles.Preview(p, _entries);
                return new
                {
                    p.Name, p.Created, p.Updated, on = p.Mods.Count(m => m.On), off = p.Mods.Count(m => !m.On),
                    enable = pv.Changes.Where(c => c.on).Select(c => c.e.Name).OrderBy(x => x).ToList(),
                    disable = pv.Changes.Where(c => !c.on).Select(c => c.e.Name).OrderBy(x => x).ToList(),
                    missing = pv.Missing, notInProfile = pv.NotInProfile,
                    active = pv.Changes.Count == 0 && pv.Missing.Count == 0
                };
            }).ToList();
            return new { profiles = list, current = _settings.ActiveProfile };
        }

        private async Task<object> ProfileAction(string action, ProfileBody b)
        {
            string name = (b.Name ?? "").Trim();
            if (name.Length == 0) throw new HttpError(400, "Give the profile a name.");
            if (name.Length > 60 || name.IndexOfAny(new[] { '\n', '\r' }) >= 0) throw new HttpError(400, "That name is too long.");
            switch (action)
            {
                case "save":
                    await _lock.WaitAsync();
                    try { _profiles.Snapshot(name, _entries); _settings.ActiveProfile = name; _host?.SaveSettings(_settings); }
                    finally { _lock.Release(); }
                    return ProfilesView();
                case "delete":
                    _profiles.Items.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)); _profiles.Save();
                    if (string.Equals(_settings.ActiveProfile, name, StringComparison.OrdinalIgnoreCase)) { _settings.ActiveProfile = null; _host?.SaveSettings(_settings); }
                    return ProfilesView();
                case "rename":
                    {
                        var p = _profiles.Get(name) ?? throw new HttpError(404, "Profile not found.");
                        var nn = (b.NewName ?? "").Trim();
                        if (nn.Length == 0 || nn.Length > 60) throw new HttpError(400, "Give the profile a name.");
                        if (_profiles.Get(nn) != null && _profiles.Get(nn) != p) throw new HttpError(409, "A profile with that name already exists.");
                        p.Name = nn; _profiles.Save();
                        if (string.Equals(_settings.ActiveProfile, name, StringComparison.OrdinalIgnoreCase)) { _settings.ActiveProfile = nn; _host?.SaveSettings(_settings); }
                        return ProfilesView();
                    }
                case "apply":
                    {
                        EnsureClosed();
                        var p = _profiles.Get(name) ?? throw new HttpError(404, "Profile not found.");
                        await _lock.WaitAsync();
                        try
                        {
                            var pv = _profiles.Preview(p, _entries);
                            int n = await Task.Run(() => M.SetEnabledMany(pv.Changes, "Profile: " + p.Name));
                            _settings.ActiveProfile = p.Name; _host?.SaveSettings(_settings);
                            await Rescan(false, locked: true);
                            return new { changed = n, enabled = pv.Changes.Count(c => c.on), disabled = pv.Changes.Count(c => !c.on), missing = pv.Missing };
                        }
                        finally { _lock.Release(); }
                    }
                default: throw new HttpError(404, "Unknown profile action.");
            }
        }

        private readonly Dictionary<string, List<ApiDependency>> _depCache = new Dictionary<string, List<ApiDependency>>();

        /// <summary>What the mods about to be enabled need that is switched off or not installed (also what those need).
        /// Sources: [BepInDependency] in the DLLs and the dependency list on sp-mod.com.</summary>
        private async Task<object> MissingDeps(List<string> keys)
        {
            var byGuid = new Dictionary<string, InstalledEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in _entries.OrderByDescending(e => e.Enabled)) foreach (var g in e.Guids) byGuid.TryAdd(g, e);
            var targets = _entries.Where(e => keys.Contains(e.Key)).ToList();
            var willBeOn = new HashSet<InstalledEntry>(targets);
            var result = new List<object>();
            var seenMissing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<InstalledEntry>(targets);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            while (queue.Count > 0)
            {
                var t = queue.Dequeue();
                var deps = t.Dependencies.Where(d => d.Hard).Select(d => (guid: d.Guid, name: (string)null, modId: 0)).ToList();
                if (t.ModId > 0 && !string.IsNullOrEmpty(t.Version) && t.Guids.Count > 0)
                {
                    string ck = t.Guids[0] + ":" + t.Version;
                    if (!_depCache.TryGetValue(ck, out var api))
                    {
                        try { api = await _api.Dependencies(t.Guids[0], t.Version, M.Game.SptVersion, cts.Token); _depCache[ck] = api; }
                        catch { api = new List<ApiDependency>(); }
                    }
                    deps.AddRange(api.Where(a => !a.Conflict && a.Guid != null).Select(a => (a.Guid, a.Name, a.Id)));
                }
                // server DLLs that use another mod's assembly (e.g. SAINServerMod): without it the server does not start
                foreach (var r in t.ServerRefs)
                {
                    if (_entries.Any(x => (x.Enabled || willBeOn.Contains(x)) && x.Assemblies.Contains(r, StringComparer.OrdinalIgnoreCase))) continue;
                    var owner = _entries.FirstOrDefault(x => !x.Enabled && x.Assemblies.Contains(r, StringComparer.OrdinalIgnoreCase));
                    if (owner == null || owner == t) continue;
                    willBeOn.Add(owner); queue.Enqueue(owner);
                    result.Add(new { state = "disabled", key = owner.Key, name = owner.Name, guid = r, neededBy = t.Name });
                }
                foreach (var (guid, name, modId) in deps)
                {
                    if (guid.StartsWith("com.SPT.", StringComparison.OrdinalIgnoreCase) || guid.StartsWith("com.spt-aki.", StringComparison.OrdinalIgnoreCase)) continue;
                    if (byGuid.TryGetValue(guid, out var e))
                    {
                        if (e.Enabled || willBeOn.Contains(e)) continue;
                        willBeOn.Add(e);
                        queue.Enqueue(e);
                        result.Add(new { state = "disabled", key = e.Key, name = e.Name, guid, neededBy = t.Name });
                    }
                    else if (seenMissing.Add(guid))
                        result.Add(new { state = "missing", key = (string)null, name = name ?? guid, guid, modId, neededBy = t.Name });
                }
            }
            return new { items = result };
        }

        private static readonly string[] NotTools = { "EscapeFromTarkov.exe", "SPT.Server.exe", "SPT.Server.Linux.exe", "SPT.Launcher.exe", "BsgLauncher.exe", "SPT-Mod-Manager.exe" };

        /// <summary>Programs that come with a mod (e.g. Greed.exe of SVM) – only while the mod is on.</summary>
        private List<string> ToolsOf(InstalledEntry e)
        {
            var res = new List<string>();
            if (!e.Enabled || e.Core || _mgr == null) return res;
            IEnumerable<string> files = e.Record != null ? e.Record.Files : Enumerable.Empty<string>();
            try { files = files.Concat(Scanner.FilesUnder(M.Game, e.Roots.Where(r => Directory.Exists(M.Game.Abs(r))).ToList())); } catch { }
            // SVM puts its settings program next to EscapeFromTarkov.exe
            if (e.Guids.Any(gd => gd.EndsWith(".svm", StringComparison.OrdinalIgnoreCase)) && File.Exists(M.Game.Abs("Greed.exe"))) files = files.Append("Greed.exe");
            foreach (var f in files.Distinct(Rel.Cmp))
                if (f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !NotTools.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                    && !Path.GetFileName(f).StartsWith("unins", StringComparison.OrdinalIgnoreCase) && File.Exists(M.Game.Abs(f)))
                    res.Add(f);
            return res.Take(4).ToList();
        }

        public class RunBody { public string Key { get; set; } public string Path { get; set; } }

        private object RunTool(RunBody b)
        {
            var e = _entries.FirstOrDefault(x => x.Key == b?.Key) ?? throw new HttpError(404, "Mod not found – rescan.");
            var tool = ToolsOf(e).FirstOrDefault(t => Rel.Cmp.Equals(t, b.Path)) ?? throw new HttpError(404, "That program does not belong to this mod.");
            var abs = M.Game.Abs(tool);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(abs) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(abs) });
            Log($"Started {tool} ({e.Name})");
            return new { ok = true };
        }

        public class FixBody { public string Action { get; set; } public string Arg { get; set; } }

        private async Task<object> Fix(FixBody b)
        {
            if (b == null || string.IsNullOrEmpty(b.Action)) throw new HttpError(400, "No action.");
            switch (b.Action)
            {
                case "enable": return await InstalledAction("enable", new List<string> { b.Arg });
                case "disable": return await InstalledAction("disable", new List<string> { b.Arg });
                case "update":
                    {
                        EnsureClosed();
                        var list = _entries.Where(e => e.Key == b.Arg && e.Update != null).ToList();
                        if (list.Count == 0) throw new HttpError(400, "No update known for this mod. Run Check for Updates first.");
                        var job = UpdateJob(list); Enqueue(job); return job;
                    }
                case "install-guid":
                    {
                        EnsureClosed();
                        var mods = await _api.ModsByGuid(new[] { b.Arg }, _stop.Token);
                        var m = mods.FirstOrDefault();
                        if (m == null) throw new HttpError(404, $"No mod with the ID {b.Arg} on sp-mod.com. It may come from somewhere else – look at the mod page of the mod that needs it.");
                        var job = ModJob(m.Id, 0, m.Name); Enqueue(job); return job;
                    }
                case "tidy-folder":
                    {
                        EnsureClosed();
                        await _lock.WaitAsync();
                        try
                        {
                            await Task.Run(() => M.TidyFolder(b.Arg));
                            await Rescan(false, locked: true);
                            return new { done = new[] { Path.GetFileName(b.Arg ?? "") }, failed = new string[0] };
                        }
                        finally { _lock.Release(); }
                    }
                case "tidy":
                    {
                        EnsureClosed();
                        await _lock.WaitAsync();
                        try
                        {
                            var e = _entries.FirstOrDefault(x => x.Key == b.Arg) ?? throw new HttpError(404, "Mod not found – rescan.");
                            await Task.Run(() => M.Tidy(e));
                            await Rescan(false, locked: true);
                            return new { done = new[] { e.Name }, failed = new string[0] };
                        }
                        finally { _lock.Release(); }
                    }
                case "remove-folder":
                    {
                        EnsureClosed();
                        var parts = (b.Arg ?? "").Split('|', 2);
                        if (parts.Length != 2) throw new HttpError(400, "Bad argument.");
                        await _lock.WaitAsync();
                        try
                        {
                            var e = _entries.FirstOrDefault(x => x.Key == parts[0]) ?? throw new HttpError(404, "Mod not found – rescan.");
                            await Task.Run(() => M.RemoveFolder(e, parts[1]));
                            await Rescan(false, locked: true);
                            return new { done = new[] { Path.GetFileName(parts[1]) }, failed = new string[0] };
                        }
                        finally { _lock.Release(); }
                    }
                case "remove-dup":
                    {
                        EnsureClosed();
                        var parts = (b.Arg ?? "").Split('|', 2);
                        if (parts.Length != 2) throw new HttpError(400, "Bad argument.");
                        await _lock.WaitAsync();
                        try
                        {
                            var e = _entries.FirstOrDefault(x => x.Key == parts[0]) ?? throw new HttpError(404, "Mod not found – rescan.");
                            await Task.Run(() => M.RemoveCopy(e, parts[1]));
                            await Rescan(false, locked: true);
                            return new { done = new[] { e.Name }, failed = new string[0] };
                        }
                        finally { _lock.Release(); }
                    }
                default: throw new HttpError(404, "Unknown fix.");
            }
        }

        // ================= jobs =================

        private void Enqueue(Job job)
        {
            lock (_jobs) _jobs.Add(job);
            _queue.Enqueue(job);
            _queueSignal.Release();
        }

        private async Task Worker()
        {
            while (!_stop.IsCancellationRequested)
            {
                await _queueSignal.WaitAsync(_stop.Token);
                if (!_queue.TryDequeue(out var job)) continue;
                if (job.Cts.IsCancellationRequested) { job.State = "cancelled"; continue; }
                try
                {
                    await job.Run(job);
                }
                catch (OperationCanceledException) { job.State = "cancelled"; job.Message = "Cancelled."; }
                catch (NeedsBrowserException nb) { job.State = "failed"; job.Message = "Can only be downloaded in the browser: " + nb.Url; job.Notes.Add("browser:" + nb.Url); }
                catch (Exception e) { job.State = "failed"; job.Message = e.Message; Log($"Job {job.Title} failed: {e}"); }
                finally
                {
                    foreach (var it in job.Items) if (it.Plan != null && job.State != "done") _mgr?.Cleanup(it.Plan);
                    job.Progress = job.State == "done" ? 1 : job.Progress;
                }
            }
        }

        private IProgress<(long, long?)> Progress(Job job, string what, int index, int count)
        {
            var samples = new Queue<(DateTime t, long done)>();
            return new Progress<(long done, long? total)>(p =>
            {
                job.State = "downloading";
                double part = p.total is long t && t > 0 ? (double)p.done / t : 0;
                job.Progress = (index + part) / Math.Max(1, count) * 0.9;
                // speed over the last ~3 seconds
                var now = DateTime.UtcNow;
                samples.Enqueue((now, p.done));
                while (samples.Count > 2 && (now - samples.Peek().t).TotalSeconds > 3) samples.Dequeue();
                var first = samples.Peek();
                double secs = (now - first.t).TotalSeconds, speed = secs > 0.5 ? (p.done - first.done) / secs : 0;
                string eta = speed > 0 && p.total is long tt2 && tt2 > p.done ? " · " + FormatEta((tt2 - p.done) / speed) + " left" : "";
                job.Message = $"Downloading {what}: {FormatSize(p.done)}{(p.total is long tt && tt > 0 ? " / " + FormatSize(tt) : "")}"
                              + (speed > 0 ? $" · {FormatSize((long)speed)}/s{eta}" : "");
            });
        }

        private static string FormatEta(double s) => s >= 3600 ? $"{(int)(s / 3600)} h {(int)(s % 3600 / 60)} min" : s >= 60 ? $"{(int)(s / 60)} min {(int)(s % 60)} s" : $"{(int)s} s";

        private static string FormatSize(long b) => b >= 1 << 20 ? $"{b / 1048576.0:0.0} MB" : $"{b / 1024.0:0} KB";

        /// <summary>Download + plan everything, wait for OK, then install one after another (each with its own backup).</summary>
        private async Task PrepareConfirmApply(Job job)
        {
            for (int i = 0; i < job.Items.Count; i++)
            {
                var it = job.Items[i];
                job.State = "downloading";
                job.Message = $"Downloading {it.Name} {it.Version} …";
                it.Plan = it.Plan ?? await M.Prepare(null, it.Ver, it.Name, it.Replace?.Record, Progress(job, it.Name, i, job.Items.Count), job.Cts.Token);
                Describe(it);
            }
            await ConfirmAndApply(job);
        }

        private void Describe(JobItem it)
        {
            var p = it.Plan;
            it.FileCount = p.Files.Count;
            it.KeptConfigs = p.Files.Count(f => f.KeepExisting);
            it.Targets = p.Files.GroupBy(f => Installer.RootOf(f.Target, M.Game)).Select(g => $"{g.Key.Replace('/', '\\')}  ({g.Count()} file{(g.Count() == 1 ? "" : "s")})").ToList();
            it.Warnings = p.Warnings.ToList();
            it.Skipped = p.Skipped.ToList();
            if (p.Files.Count == 0) it.Warnings.Add("No files found.");
        }

        private async Task ConfirmAndApply(Job job)
        {
            // something without a known place (a preset folder, loose files …): don't guess – nothing is installed,
            // the archive is kept and the user is told to install it by hand
            var manual = job.Items.Where(it => it.Plan != null && it.Plan.Unknown.Count > 0).ToList();
            if (manual.Count > 0)
            {
                foreach (var it in manual)
                {
                    it.Unknown = it.Plan.Unknown.ToList();
                    it.Page ??= it.Mod?.Id > 0 ? it.Mod.Page : null;
                    try { it.ManualFile = M.KeepForManual(it.Plan, it.Name + (it.Version != null ? " " + it.Version : "")); } catch (Exception e) { Log("Keeping archive failed: " + e.Message); }
                }
                job.State = "manual";
                job.Progress = 1;
                job.Message = "Needs a manual install – nothing was changed.";
                Log($"{job.Title}: needs a manual install ({string.Join(", ", manual.SelectMany(m => m.Unknown))})");
                return;
            }
            if (!_settings.AutoConfirm)
            {
                job.State = "confirm";
                job.Progress = 0.9;
                job.Message = "Waiting for your confirmation";
                job.Decision = new TaskCompletionSource<bool>();
                using (job.Cts.Token.Register(() => job.Decision.TrySetResult(false)))
                    if (!await job.Decision.Task) { job.State = "cancelled"; job.Message = "Cancelled."; return; }
            }
            EnsureClosed();
            job.State = "installing";
            await _lock.WaitAsync();
            try
            {
                foreach (var it in job.Items)
                {
                    if (it.Plan.Files.Count == 0) continue;
                    job.Message = $"Installing {it.Name} …";
                    var rec = await Task.Run(() => M.Apply(it.Plan, it.Mod, it.Ver, it.Source, it.Replace, it.Key));
                    if (!it.Dependency && job.Items.Count > 1)
                    {
                        rec.Dependencies = job.Items.Where(x => x.Dependency).Select(x => x.Mod?.Guid).Where(g => g != null).ToList();
                        M.Store.Save();
                    }
                }
                await Rescan(job.Title.StartsWith("Update"), locked: true);
            }
            finally { _lock.Release(); }
            job.State = "done";
            job.Progress = 1;
            job.Message = "Done. Restart the server and the game to use it.";
        }

        private Job ModJob(int modId, int versionId, string name = null)
        {
            var job = new Job { Title = string.IsNullOrWhiteSpace(name) ? $"Install mod #{modId}" : name };
            job.Run = async j =>
            {
                j.State = "preparing"; j.Message = "Reading mod info …";
                var mod = await _api.Mod(modId, j.Cts.Token);
                j.Title = mod.Name;
                var versions = await _api.Versions(modId, null, j.Cts.Token);
                var ver = versionId > 0 ? versions.FirstOrDefault(v => v.Id == versionId) : null;
                if (ver == null)
                {
                    var comp = string.IsNullOrEmpty(M.Game.SptVersion) ? versions : await _api.Versions(modId, M.Game.SptVersion, j.Cts.Token);
                    ver = comp.FirstOrDefault() ?? throw new Exception($"No version of {mod.Name} for SPT {M.Game.SptVersion}.");
                }
                j.Title = $"{mod.Name} {ver.Version}";
                if (_settings.InstallDependencies && !string.IsNullOrEmpty(mod.Guid) && !string.IsNullOrEmpty(M.Game.SptVersion))
                {
                    j.Message = "Checking dependencies …";
                    List<ApiDependency> deps;
                    try { deps = await _api.Dependencies(mod.Guid, ver.Version, M.Game.SptVersion, j.Cts.Token); }
                    catch (Exception e) { deps = new List<ApiDependency>(); j.Notes.Add("Could not check dependencies: " + e.Message); }
                    foreach (var d in deps)
                    {
                        var have = Find(d.Guid, d.Id);
                        if (have != null) { if (!have.Enabled) j.Notes.Add($"{d.Name} is installed but disabled – please enable it."); continue; }
                        if (d.Conflict) j.Notes.Add($"⚠ Conflict according to sp-mod.com: {d.Name}");
                        if (d.LatestCompatible == null) { j.Notes.Add($"⚠ Needs {d.Name}, but there is no version of it for SPT {M.Game.SptVersion}."); continue; }
                        j.Items.Add(new JobItem { Name = d.Name, Version = d.LatestCompatible.Version, Dependency = true, Mod = new ApiMod { Id = d.Id, Guid = d.Guid, Name = d.Name, Slug = d.Slug }, Ver = d.LatestCompatible });
                    }
                }
                var existing = Find(mod.Guid, mod.Id);
                j.Items.Add(new JobItem { Name = mod.Name, Version = ver.Version, Mod = mod, Ver = ver, Replace = existing, Replaces = existing?.Version, StaysDisabled = existing != null && !existing.Enabled });
                await PrepareConfirmApply(j);
            };
            return job;
        }

        private Job AddonJob(int addonId, int versionId, string name)
        {
            var job = new Job { Title = name ?? "Addon" };
            job.Run = async j =>
            {
                j.State = "preparing"; j.Message = "Reading addon info …";
                var versions = await _api.AddonVersions(addonId, j.Cts.Token);
                var info = _allAddons?.FirstOrDefault(a => a.Id == addonId);
                if (info == null || info.Description == null) try { info = await _api.Addon(addonId, j.Cts.Token); } catch { }
                if (info?.ModId > 0 && !_modCache.ContainsKey(info.ModId.Value)) try { _modCache[info.ModId.Value] = await _api.Mod(info.ModId.Value, j.Cts.Token); } catch { }
                var av = (versionId > 0 ? versions.FirstOrDefault(v => v.Id == versionId) : versions.FirstOrDefault()) ?? throw new Exception("This addon has no version.");
                var addonName = string.IsNullOrWhiteSpace(name) ? (Q(av.Link) ?? "Addon") : name;
                j.Title = $"{addonName} {av.Version}";
                var key = "addon:" + addonId;
                var existing = _entries.FirstOrDefault(e => e.Key == key);
                j.Items.Add(new JobItem
                {
                    Name = addonName, Version = av.Version, Key = key, Source = "sp-mod.com (addon)", Replace = existing, Replaces = existing?.Version, StaysDisabled = existing != null && !existing.Enabled,
                    Mod = new ApiMod { Id = 0, Name = addonName }, Ver = new ApiVersion { Version = av.Version, Link = av.Link, ContentLength = av.ContentLength },
                    Page = info?.DetailUrl ?? $"{SpModApi.Site}/addon/{addonId}", Instructions = info?.Description,
                    Parent = info?.ModId > 0 && _modCache.TryGetValue(info.ModId.Value, out var pm) ? pm.Name : null
                });
                await PrepareConfirmApply(j);
            };
            return job;

            static string Q(string link)
            {
                // https://sp-mod.com/addon/download/187/kma-ru-locale/1.0.0 -> "kma ru locale"
                try { var seg = new Uri(link).Segments; return seg.Length >= 5 ? Uri.UnescapeDataString(seg[4].Trim('/')).Replace('-', ' ') : null; } catch { return null; }
            }
        }

        private Job UpdateJob(List<InstalledEntry> list)
        {
            var job = new Job { Title = list.Count == 1 ? $"Update: {list[0].Name}" : $"Update: {list.Count} mods" };
            job.Run = async j =>
            {
                j.State = "preparing";
                foreach (var e in list)
                {
                    ApiMod mod = null;
                    if (e.ModId > 0) try { mod = await _api.Mod(e.ModId, j.Cts.Token); } catch { }
                    var ver = new ApiVersion { Version = e.Update.NewVersion, Link = e.Update.Link, ContentLength = e.Update.Size };
                    var item = new JobItem { Name = e.Name, Version = ver.Version, Mod = mod, Ver = ver, Replace = e, Replaces = e.Version, Key = e.Managed ? e.Key : null, StaysDisabled = !e.Enabled };
                    if (e.ModId > 0)
                        try
                        {
                            // what changed between the installed version and the new one (newest first, max 15)
                            var all = await _api.Versions(e.ModId, null, j.Cts.Token);
                            item.Changelog = all.Where(v => VersionUtil.Compare(v.Version, e.Version) > 0 && VersionUtil.Compare(v.Version, ver.Version) <= 0)
                                .OrderByDescending(v => v.Version, Comparer<string>.Create(VersionUtil.Compare)).Take(15)
                                .Select(v => new ChangelogEntry { Version = v.Version, Date = v.PublishedAt, Html = v.Description }).ToList();
                        }
                        catch (Exception ex) { Log("Changelog for " + e.Name + ": " + ex.Message); }
                    j.Items.Add(item);
                }
                await PrepareConfirmApply(j);
            };
            return job;
        }

        private Job FileJob(string file, string name)
        {
            var job = new Job { Title = "File: " + name };
            job.Run = async j =>
            {
                j.State = "preparing"; j.Message = "Unpacking …";
                var plan = await M.Prepare(file, null, Path.GetFileNameWithoutExtension(name), null, null, j.Cts.Token);
                var existing = plan.MainGuid != null ? Find(plan.MainGuid, 0) : null;
                if (existing?.Record != null) { M.Cleanup(plan); plan = await M.Prepare(file, null, Path.GetFileNameWithoutExtension(name), existing.Record, null, j.Cts.Token); }
                var display = plan.Plugins.FirstOrDefault()?.Name ?? plan.ServerMods.FirstOrDefault()?.Name ?? plan.ModName;
                var it = new JobItem { Name = display, Version = plan.MainVersion, Plan = plan, Replace = existing, Replaces = existing?.Version, Source = "File", StaysDisabled = existing != null && !existing.Enabled };
                j.Items.Add(it);
                Describe(it);
                await ConfirmAndApply(j);
            };
            return job;
        }

        // ================= images =================

        private static readonly System.Net.Http.HttpClient ImgHttp = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        /// <summary>Thumbnails through the manager (fallback when the page can't load them directly), cached on disk.</summary>
        private async Task<byte[]> Image(string url)
        {
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" ||
                !(u.Host.EndsWith("sp-mod.com") || u.Host.EndsWith("githubusercontent.com") || u.Host.EndsWith("imgur.com")))
                throw new HttpError(400, "bad image");
            string dir = Path.Combine(_mgr?.Game.ManagerDir ?? Path.GetTempPath(), "cache", "img");
            Directory.CreateDirectory(dir);
            string key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(url)));
            string file = Path.Combine(dir, key);
            if (File.Exists(file)) return await File.ReadAllBytesAsync(file);
            using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, u);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
            req.Headers.Referrer = new Uri(SpModApi.Site + "/");
            using var res = await ImgHttp.SendAsync(req, _stop.Token);
            if (!res.IsSuccessStatusCode) throw new HttpError(404, "image " + (int)res.StatusCode);
            var bytes = await res.Content.ReadAsByteArrayAsync();
            try { await File.WriteAllBytesAsync(file, bytes); } catch { }
            return bytes;
        }

        // ================= launch / export =================

        private object Launch()
        {
            var g = M.Game;
            var server = new[] { Path.Combine(g.ServerRoot, "SPT.Server.exe"), Path.Combine(g.Root, "SPT.Server.exe") }.FirstOrDefault(File.Exists);
            var launcher = new[] { Path.Combine(g.Root, "SPT.Launcher.exe"), Path.Combine(g.ServerRoot, "SPT.Launcher.exe") }.FirstOrDefault(File.Exists);
            if (server == null && launcher == null) throw new HttpError(404, "SPT.Server.exe / SPT.Launcher.exe not found.");
            if (server != null && !AnyRunning(ServerProcs))
                Process.Start(new ProcessStartInfo(server) { WorkingDirectory = Path.GetDirectoryName(server), UseShellExecute = true });
            if (launcher != null)
            {
                Task.Run(async () =>
                {
                    await Task.Delay(server != null ? 2500 : 0);
                    try { Process.Start(new ProcessStartInfo(launcher) { WorkingDirectory = Path.GetDirectoryName(launcher), UseShellExecute = true }); } catch (Exception e) { Log("Launcher: " + e.Message); }
                });
            }
            return new { server = server != null, launcher = launcher != null };
        }

        private string ExportText()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# Mods – SPT {_mgr?.Game.SptVersion} – {DateTime.Now:yyyy-MM-dd HH:mm}");
            foreach (var e in _entries.Where(e => !e.Core).OrderBy(e => e.Name))
                sb.AppendLine($"{(e.Enabled ? "[x]" : "[ ]")} {e.Name} {e.Version} ({e.KindText}){(e.ModId > 0 ? $"  {SpModApi.Site}/mod/{e.ModId}" : "")}");
            return sb.ToString();
        }

        private object Export(string format)
        {
            var list = _entries.Where(e => !e.Core).OrderBy(e => e.Name).Select(e => new
            {
                e.Name, e.Version, kind = e.KindText, enabled = e.Enabled, guids = e.Guids, sptModId = e.ModId,
                url = e.ModId > 0 ? $"{SpModApi.Site}/mod/{e.ModId}" : null, location = e.Roots
            }).ToList();
            if (format == "text") return new { text = ExportText() };
            return new { spt = _mgr?.Game.SptVersion, exported = DateTime.Now, mods = list };
        }
    }
}
