using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SptModManager.Core
{
    /// <summary>ModStash's own updates, from the GitHub releases of the project.</summary>
    public static class SelfUpdate
    {
        /// <summary>"owner/repo" on GitHub. Empty = no update check. Settings.UpdateRepo overrides it.</summary>
        public const string DefaultRepo = "Swear996/ModStash";

        /// <summary>The ModStash page on SPT Forge (sp-mod.com). Empty = not published yet.</summary>
        public const string ForgePage = "";

        /// <summary>"full" (self-contained) or "lite" (needs the .NET 10 Desktop Runtime) – set by the app at start.</summary>
        public static string Variant = "lite";

        /// <summary>Set by the app: start the new exe and close this window.</summary>
        public static Action<string> Restart;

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

        public static string ApiBase = "https://api.github.com";   // tests point this elsewhere
        private static readonly HttpClient Http = CreateClient();
        private static HttpClient CreateClient()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("ModStash/" + UiServer.AppVersion);
            h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return h;
        }

        public static string RepoOf(Settings s)
        {
            var r = (string.IsNullOrWhiteSpace(s?.UpdateRepo) ? DefaultRepo : s.UpdateRepo).Trim();
            // accept a full link too: https://github.com/owner/repo(/releases…)
            if (r.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                var parts = new Uri(r).AbsolutePath.Trim('/').Split('/');
                r = parts.Length >= 2 ? parts[0] + "/" + parts[1] : "";
            }
            return r;
        }

        public static async Task<Release> Latest(string repo, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(repo)) return null;
            using var res = await Http.GetAsync($"{ApiBase}/repos/{repo}/releases/latest", ct);
            if (!res.IsSuccessStatusCode) throw new Exception($"GitHub answered {(int)res.StatusCode}");
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var d = doc.RootElement;
            var rel = new Release
            {
                Version = (d.TryGetProperty("tag_name", out var t) ? t.GetString() : "").TrimStart('v', 'V'),
                Notes = d.TryGetProperty("body", out var b) ? b.GetString() : "",
                Page = d.TryGetProperty("html_url", out var u) ? u.GetString() : $"https://github.com/{repo}/releases",
                Published = d.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String ? p.GetDateTime() : null
            };
            // the asset that fits this build: "…lite…" for the small one, otherwise the full one; a zip or a bare exe
            var assets = d.TryGetProperty("assets", out var a) ? a.EnumerateArray().Select(x => (name: x.GetProperty("name").GetString(), url: x.GetProperty("browser_download_url").GetString(), size: x.GetProperty("size").GetInt64())).ToList() : new();
            // normally one zip; if a release ever has several, prefer the one matching this build
            bool lite = Variant == "lite";
            var fit = assets.Where(x => x.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || x.name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            .OrderBy(x => x.name.Contains("lite", StringComparison.OrdinalIgnoreCase) == lite || !assets.Any(y => y.name.Contains("lite", StringComparison.OrdinalIgnoreCase)) ? 0 : 1)
                            .ThenBy(x => x.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault();
            if (fit.name != null) { rel.Asset = fit.name; rel.AssetUrl = fit.url; rel.Size = fit.size; }
            return rel;
        }

        public static bool IsNewer(Release r) => r != null && !string.IsNullOrEmpty(r.Version) && VersionUtil.Compare(r.Version, UiServer.AppVersion) > 0;

        /// <summary>Downloads the release and puts the new exe next to the running one; returns its path.</summary>
        public static async Task<string> Download(Release r, Action<double> progress, CancellationToken ct)
        {
            if (r?.AssetUrl == null) throw new Exception("This release has no download for your version of ModStash. Open the release page instead.");
            var dir = Path.Combine(Path.GetTempPath(), "ModStash-update-" + r.Version);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, r.Asset);
            using (var res = await Http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                res.EnsureSuccessStatusCode();
                long total = res.Content.Headers.ContentLength ?? r.Size, done = 0;
                using var src = await res.Content.ReadAsStreamAsync(ct);
                using var dst = File.Create(file);
                var buf = new byte[1 << 16]; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0) { await dst.WriteAsync(buf.AsMemory(0, n), ct); done += n; if (total > 0) progress?.Invoke((double)done / total); }
            }
            string exe = file;
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.OpenRead(file);
                var entry = zip.Entries.Where(e => e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                       .OrderBy(e => e.Name.StartsWith("ModStash", StringComparison.OrdinalIgnoreCase) ? 0 : 1).FirstOrDefault()
                            ?? throw new Exception("No .exe in the downloaded zip.");
                exe = Path.Combine(dir, entry.Name);
                entry.ExtractToFile(exe, true);
            }
            if (new FileInfo(exe).Length < 100_000) throw new Exception("The downloaded file is too small – download it by hand from the release page.");
            return exe;
        }

        /// <summary>Swaps the running exe for the new one (Windows lets you rename a running exe) and starts it.</summary>
        public static void Apply(string newExe)
        {
            var cur = Environment.ProcessPath ?? throw new Exception("Can't find my own exe.");
            var old = cur + ".old";
            try { if (File.Exists(old)) File.Delete(old); } catch { }
            File.Move(cur, old);
            try { File.Copy(newExe, cur, true); }
            catch { File.Move(old, cur); throw; }
            if (Restart != null) Restart(cur);
            else
            {
                Process.Start(new ProcessStartInfo(cur, $"--wait-pid {Environment.ProcessId}") { UseShellExecute = false });
                Environment.Exit(0);
            }
        }

        /// <summary>At start: remove the exe left from the last update.</summary>
        public static void CleanupOld()
        {
            var cur = Environment.ProcessPath;
            if (cur == null) return;
            for (int i = 0; i < 10; i++)
            {
                try { if (File.Exists(cur + ".old")) File.Delete(cur + ".old"); return; }
                catch { Thread.Sleep(300); }
            }
        }
    }

    /// <summary>One zip with everything needed to help someone: logs, mod list, problems, settings.
    /// The Windows user name is replaced in all texts.</summary>
    public static class SupportPackage
    {
        public static string AppLogFile;   // set by the app (%APPDATA%\SPTModManager\manager.log)

        public static string Build(GameInfo g, Settings settings, IEnumerable<InstalledEntry> entries, IEnumerable<string> uiLog, string modList)
        {
            var dir = Path.Combine(g.ManagerDir, "support");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"ModStash-support-{DateTime.Now:yyyy-MM-dd_HHmm}.zip");
            if (File.Exists(file)) File.Delete(file);
            var list = entries.ToList();
            using var zip = ZipFile.Open(file, ZipArchiveMode.Create);

            void Text(string name, string content) { if (content == null) return; var e = zip.CreateEntry(name, CompressionLevel.Optimal); using var w = new StreamWriter(e.Open(), new UTF8Encoding(false)); w.Write(Anon(content)); }
            void Tail(string name, string path, int maxBytes = 4 << 20)
            {
                try
                {
                    if (path == null || !File.Exists(path)) return;
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (fs.Length > maxBytes) fs.Seek(-maxBytes, SeekOrigin.End);
                    using var sr = new StreamReader(fs);
                    Text(name, (fs.Position > 0 ? "[… only the last part of the file …]\n" : "") + sr.ReadToEnd());
                }
                catch { }
            }

            var info = new StringBuilder();
            info.AppendLine($"ModStash {UiServer.AppVersion} ({SelfUpdate.Variant})");
            info.AppendLine($"Created: {DateTime.Now:yyyy-MM-dd HH:mm}");
            info.AppendLine($"Windows: {Environment.OSVersion} · .NET {Environment.Version}");
            info.AppendLine($"Game folder: {g.Root}");
            info.AppendLine($"Server folder: {g.ServerRoot}");
            info.AppendLine($"SPT: {g.SptVersion} ({g.SptVersionSource})");
            info.AppendLine($"Mods: {list.Count(e => !e.Core)} ({list.Count(e => !e.Core && e.Enabled)} enabled)");
            info.AppendLine($"Problems: {list.Sum(e => e.Problems.Count(p => p.Severity == "error"))} errors, {list.Sum(e => e.Problems.Count(p => p.Severity == "warn"))} warnings");
            Text("info.txt", info.ToString());
            Text("mods.txt", modList);

            var probs = new StringBuilder();
            foreach (var e in list.Where(e => e.Problems.Count > 0).OrderBy(e => e.Name))
            {
                probs.AppendLine($"## {e.Name} {e.Version} ({(e.Enabled ? "enabled" : "disabled")}) – {string.Join(", ", e.Roots)}");
                foreach (var p in e.Problems) probs.AppendLine($"  [{p.Severity}] {p.Title}{(p.Count > 1 ? $" ({p.Count}x)" : "")}\n      {p.Detail}\n      Fix: {p.Fix}");
                probs.AppendLine();
            }
            Text("problems.txt", probs.Length == 0 ? "No problems found." : probs.ToString());
            Text("settings.json", JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            Text("modstash-session-log.txt", string.Join("\n", uiLog ?? Enumerable.Empty<string>()));
            Tail("modstash-log.txt", AppLogFile, 2 << 20);
            Tail("state.json", Path.Combine(g.ManagerDir, "state.json"));
            Tail("profiles.json", Path.Combine(g.ManagerDir, "profiles.json"));
            Tail("BepInEx-LogOutput.log", g.Abs("BepInEx/LogOutput.log"));
            Tail("ModDoctor-report.txt", g.Abs("BepInEx/ModDoctor-report.txt"));
            Tail("Player.log", Doctor.PlayerLogPath());
            Tail("Player-prev.log", Path.Combine(Path.GetDirectoryName(Doctor.PlayerLogPath()), "Player-prev.log"), 2 << 20);
            try
            {
                var logDir = Path.Combine(g.ServerRoot, "user", "logs");
                if (Directory.Exists(logDir))
                    foreach (var f in new DirectoryInfo(logDir).GetFiles("*.log", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTime).Take(2))
                        Tail("server-" + f.Name, f.FullName);
            }
            catch { }
            return file;
        }

        private static string Anon(string s)
        {
            var user = Environment.UserName;
            if (string.IsNullOrEmpty(user) || user.Length < 2) return s;
            return s.Replace(@"\Users\" + user, @"\Users\<user>", StringComparison.OrdinalIgnoreCase)
                    .Replace("/Users/" + user, "/Users/<user>", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Settings files of a mod: BepInEx\config\&lt;GUID&gt;.cfg and config files inside its folders.</summary>
    public static class ModConfigs
    {
        private static readonly string[] Exts = { ".cfg", ".json", ".jsonc", ".json5", ".toml", ".yaml", ".yml", ".ini" };
        private static readonly string[] Skip = { "package.json", "manifest.json", "deps.json", "runtimeconfig.json" };
        public const long MaxSize = 2 << 20;

        public static List<string> Find(GameInfo g, InstalledEntry e, List<string> roots)
        {
            var res = new List<string>();
            void AddRel(string rel) { rel = Rel.Norm(rel); if (!res.Contains(rel, Rel.Cmp)) res.Add(rel); }
            var cfgDir = g.Abs("BepInEx/config");
            if (Directory.Exists(cfgDir))
            {
                var names = e.Guids.Concat(roots.Where(r => !r.Contains("/user/")).Select(r => Path.GetFileNameWithoutExtension(r))).Where(n => !string.IsNullOrWhiteSpace(n) && n.Length > 2).ToList();
                foreach (var f in Directory.EnumerateFiles(cfgDir, "*.cfg"))
                {
                    var b = Path.GetFileNameWithoutExtension(f);
                    if (names.Any(n => b.Equals(n, StringComparison.OrdinalIgnoreCase))) AddRel("BepInEx/config/" + Path.GetFileName(f));
                }
            }
            foreach (var root in roots)
            {
                var abs = g.Abs(root);
                if (!Directory.Exists(abs)) continue;
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(abs, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).ToList(); }
                catch { continue; }
                foreach (var f in files)
                {
                    var name = Path.GetFileName(f);
                    if (!Exts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) continue;
                    if (Skip.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase))) continue;
                    var relInRoot = Path.GetRelativePath(abs, f).Replace('\\', '/');
                    var lower = relInRoot.ToLowerInvariant();
                    bool looksLikeConfig = lower.Contains("config") || lower.Contains("setting") || lower.Contains("option") || Path.GetExtension(f).Equals(".cfg", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(f).Equals(".ini", StringComparison.OrdinalIgnoreCase);
                    if (!looksLikeConfig) continue;
                    try { if (new FileInfo(f).Length > MaxSize) continue; } catch { continue; }
                    AddRel(Rel.Combine(root, relInRoot));
                    if (res.Count >= 40) return res;
                }
            }
            return res;
        }

        public static void Save(GameInfo g, string rel, string text)
        {
            var abs = g.Abs(rel);
            var backup = Path.Combine(g.ManagerDir, "config-backups", DateTime.Now.ToString("yyyy-MM-dd_HHmmss"), rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(backup));
            if (File.Exists(abs)) File.Copy(abs, backup, true);
            // keep the file's line endings and BOM
            var old = File.Exists(abs) ? File.ReadAllBytes(abs) : Array.Empty<byte>();
            bool bom = old.Length >= 3 && old[0] == 0xEF && old[1] == 0xBB && old[2] == 0xBF;
            bool crlf = Encoding.UTF8.GetString(old).Contains("\r\n");
            text = text.Replace("\r\n", "\n");
            if (crlf) text = text.Replace("\n", "\r\n");
            var tmp = abs + ".modstash.tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(bom));
            File.Move(tmp, abs, true);
        }
    }
}
