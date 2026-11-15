using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SptModManager.Core
{
    // ---------- what sp-mod.com (Forge API v0) returns ----------

    public class ApiMod
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("guid")] public string Guid { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("slug")] public string Slug { get; set; }
        [JsonPropertyName("teaser")] public string Teaser { get; set; }
        [JsonPropertyName("description")] public string Description { get; set; }
        [JsonPropertyName("thumbnail")] public string Thumbnail { get; set; }
        [JsonPropertyName("downloads")] public long Downloads { get; set; }
        [JsonPropertyName("endorsements_count")] public long Endorsements { get; set; }
        [JsonPropertyName("favourites_count")] public long Favourites { get; set; }
        [JsonPropertyName("detail_url")] public string DetailUrl { get; set; }
        [JsonPropertyName("fika_compatibility")] public bool? Fika { get; set; }
        [JsonPropertyName("cheat_notice")] public bool CheatNotice { get; set; }
        [JsonPropertyName("contains_ads")] public bool ContainsAds { get; set; }
        [JsonPropertyName("updated_at")] public DateTime? UpdatedAt { get; set; }
        [JsonPropertyName("published_at")] public DateTime? PublishedAt { get; set; }
        [JsonPropertyName("owner")] public ApiUser Owner { get; set; }
        [JsonPropertyName("category")] public ApiCategory Category { get; set; }
        [JsonPropertyName("category_id")] public int? CategoryId { get; set; }
        [JsonPropertyName("featured")] public bool Featured { get; set; }
        [JsonPropertyName("versions")] public List<ApiVersion> Versions { get; set; }

        public string Author => Owner?.Name ?? "";
        public string Page => DetailUrl ?? $"{SpModApi.Site}/mod/{Id}/{Slug}";
    }

    public class ApiUser { [JsonPropertyName("name")] public string Name { get; set; } }
    public class ApiCategory
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; }
        [JsonPropertyName("slug")] public string Slug { get; set; }
    }

    public class ApiAddon
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("slug")] public string Slug { get; set; }
        [JsonPropertyName("teaser")] public string Teaser { get; set; }
        [JsonPropertyName("description")] public string Description { get; set; }
        [JsonPropertyName("thumbnail")] public string Thumbnail { get; set; }
        [JsonPropertyName("downloads")] public long Downloads { get; set; }
        [JsonPropertyName("detail_url")] public string DetailUrl { get; set; }
        [JsonPropertyName("contains_ads")] public bool ContainsAds { get; set; }
        [JsonPropertyName("mod_id")] public int? ModId { get; set; }
        [JsonPropertyName("is_detached")] public bool Detached { get; set; }
        [JsonPropertyName("updated_at")] public DateTime? UpdatedAt { get; set; }
        [JsonPropertyName("published_at")] public DateTime? PublishedAt { get; set; }
        [JsonPropertyName("owner")] public ApiUser Owner { get; set; }
        [JsonPropertyName("mod")] public ApiMod Mod { get; set; }
    }

    public class ApiAddonVersion
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; }
        [JsonPropertyName("description")] public string Description { get; set; }
        [JsonPropertyName("link")] public string Link { get; set; }
        [JsonPropertyName("content_length")] public long? ContentLength { get; set; }
        [JsonPropertyName("mod_version_constraint")] public string ModConstraint { get; set; }
        [JsonPropertyName("published_at")] public DateTime? PublishedAt { get; set; }
    }

    public class ApiVersion
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; }
        [JsonPropertyName("description")] public string Description { get; set; }
        [JsonPropertyName("link")] public string Link { get; set; }
        [JsonPropertyName("content_length")] public long? ContentLength { get; set; }
        [JsonPropertyName("spt_version_constraint")] public string SptConstraint { get; set; }
        [JsonPropertyName("fika_compatibility")] public string Fika { get; set; }
        [JsonPropertyName("published_at")] public DateTime? PublishedAt { get; set; }
        [JsonPropertyName("downloads")] public long Downloads { get; set; }
        [JsonPropertyName("spt_versions")] public List<string> SptVersions { get; set; }
    }

    public class ApiDependency
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("guid")] public string Guid { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("slug")] public string Slug { get; set; }
        [JsonPropertyName("latest_compatible_version")] public ApiVersion LatestCompatible { get; set; }
        [JsonPropertyName("conflict")] public bool Conflict { get; set; }
        [JsonPropertyName("dependencies")] public List<ApiDependency> Dependencies { get; set; }
    }

    public class ApiUpdate
    {
        public string Guid, Name, CurrentVersion, NewVersion, Link, Reason;
        public int ModId;
        public long? Size;
    }

    public class ApiPage<T>
    {
        public List<T> Items = new List<T>();
        public int Page, LastPage, Total;
    }

    public class ApiException : Exception { public ApiException(string m, Exception inner = null) : base(m, inner) { } }

    /// <summary>Client for sp-mod.com (runs The Forge, public API v0, no account needed).</summary>
    public partial class SpModApi
    {
        public const string Site = "https://sp-mod.com";
        private static readonly string Base = Environment.GetEnvironmentVariable("SPMOD_API") ?? (Site + "/api/v0");
        private readonly HttpClient _http;
        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        public SpModApi(string userAgent = "SPT-Mod-Manager/1.0")
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 10, AutomaticDecompression = DecompressionMethods.All };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        // sp-mod.com rate-limits (HTTP 429). All API calls share one gate: at most 3 at a time, and after a 429
        // everyone waits until the time the server asked for, instead of hammering it and failing.
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(3, 3);
        private static DateTime _pauseUntil = DateTime.MinValue;
        private static readonly object PauseLock = new object();
        /// <summary>Set while ModStash is waiting because sp-mod.com asked it to slow down (shown in the UI).</summary>
        public static string Throttled => DateTime.UtcNow < _pauseUntil ? "sp-mod.com asked us to slow down - waiting a moment ..." : null;

        private static TimeSpan RetryAfter(HttpResponseMessage res, int attempt)
        {
            var ra = res.Headers.RetryAfter;
            TimeSpan wait = ra?.Delta ?? (ra?.Date is DateTimeOffset d ? d - DateTimeOffset.UtcNow : TimeSpan.Zero);
            if (wait <= TimeSpan.Zero) wait = TimeSpan.FromSeconds(5 * (attempt + 1));
            if (wait > TimeSpan.FromSeconds(60)) wait = TimeSpan.FromSeconds(60);
            return wait;
        }

        private async Task<JsonElement> Get(string path, CancellationToken ct)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                TimeSpan pause;
                lock (PauseLock) pause = _pauseUntil - DateTime.UtcNow;
                if (pause > TimeSpan.Zero) await Task.Delay(pause, ct).ConfigureAwait(false);

                await Gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, Base + path);
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(40));
                    using var res = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
                    if ((int)res.StatusCode == 429)
                    {
                        var wait = RetryAfter(res, attempt);
                        lock (PauseLock) { var until = DateTime.UtcNow + wait; if (until > _pauseUntil) _pauseUntil = until; }
                        last = new ApiException($"sp-mod.com is busy (too many requests). Try again in {(int)Math.Ceiling(wait.TotalSeconds)} seconds.");
                        continue;   // waits at the top of the loop
                    }
                    string body = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    if ((int)res.StatusCode >= 500) { last = new ApiException($"sp-mod.com is not responding ({(int)res.StatusCode})."); await Task.Delay(800 * (attempt + 1), ct); continue; }
                    JsonElement root;
                    try { root = JsonDocument.Parse(body).RootElement; }
                    catch (Exception e) { throw new ApiException($"Unexpected answer from sp-mod.com ({(int)res.StatusCode}).", e); }
                    if (root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False)
                        throw new ApiException(root.TryGetProperty("message", out var m) ? m.GetString() : "Error from sp-mod.com");
                    return root;
                }
                catch (ApiException) { throw; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception e) { last = e; await Task.Delay(800 * (attempt + 1), ct); }
                finally { Gate.Release(); }
            }
            if (last is ApiException ae) throw ae;
            throw new ApiException("Cannot reach sp-mod.com: " + last?.Message, last);
        }

        private static T As<T>(JsonElement e) => e.Deserialize<T>(Json);

        private static ApiPage<T> PageOf<T>(JsonElement root)
        {
            var p = new ApiPage<T>();
            if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array)
                foreach (var x in d.EnumerateArray()) p.Items.Add(As<T>(x));
            if (root.TryGetProperty("meta", out var meta))
            {
                p.Page = meta.TryGetProperty("current_page", out var a) ? a.GetInt32() : 1;
                p.LastPage = meta.TryGetProperty("last_page", out var b) ? b.GetInt32() : 1;
                p.Total = meta.TryGetProperty("total", out var c) ? c.GetInt32() : p.Items.Count;
            }
            return p;
        }

        private static string Q(string s) => Uri.EscapeDataString(s ?? "");

        /// <summary>sort: "-downloads", "-updated_at", "-created_at", "name"</summary>
        public async Task<ApiPage<ApiMod>> Search(string query, string sptVersion, string sort, int page, int perPage = 30, CancellationToken ct = default,
            int categoryId = 0, bool fikaOnly = false, bool withVersions = false)
        {
            var url = $"/mods?per_page={perPage}&page={page}";
            if (withVersions) url += "&include=versions,category";
            if (categoryId > 0) url += "&filter%5Bcategory_id%5D=" + categoryId;
            if (fikaOnly) url += "&filter%5Bfika_compatibility%5D=1";
            if (!string.IsNullOrWhiteSpace(query)) url += "&query=" + Q(query.Trim());
            if (!string.IsNullOrWhiteSpace(sptVersion)) url += "&filter%5Bspt_version%5D=" + Q(sptVersion);
            if (!string.IsNullOrWhiteSpace(sort)) url += "&sort=" + Q(sort);
            return PageOf<ApiMod>(await Get(url, ct));
        }

        public async Task<ApiMod> Mod(int id, CancellationToken ct = default)
            => As<ApiMod>((await Get($"/mod/{id}", ct)).GetProperty("data"));

        public async Task<ApiAddon> Addon(int id, CancellationToken ct = default)
            => As<ApiAddon>((await Get($"/addon/{id}", ct)).GetProperty("data"));

        public async Task<List<ApiMod>> ModsByGuid(IEnumerable<string> guids, CancellationToken ct = default)
        {
            var all = new List<ApiMod>();
            foreach (var chunk in guids.Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase).Chunk(40))
            {
                var p = PageOf<ApiMod>(await Get($"/mods?per_page=100&include=category&filter%5Bguid%5D={Q(string.Join(",", chunk))}", ct));
                all.AddRange(p.Items);
            }
            return all;
        }

        /// <summary>All versions, newest first. With sptVersion: only the ones made for it.</summary>
        public async Task<List<ApiVersion>> Versions(int modId, string sptVersion = null, CancellationToken ct = default)
        {
            var list = new List<ApiVersion>();
            for (int page = 1; page <= 10; page++)
            {
                var url = $"/mod/{modId}/versions?per_page=50&page={page}&sort=-version";
                if (!string.IsNullOrWhiteSpace(sptVersion)) url += "&filter%5Bspt_version%5D=" + Q(sptVersion);
                var p = PageOf<ApiVersion>(await Get(url, ct));
                list.AddRange(p.Items);
                if (p.Page >= p.LastPage) break;
            }
            return list;
        }

        /// <summary>Everything this mod version needs (recursive), each with the newest version made for sptVersion.</summary>
        public async Task<List<ApiDependency>> Dependencies(string guid, string version, string sptVersion, CancellationToken ct = default)
        {
            var root = await Get($"/mods/dependencies?mods={Q(guid + ":" + version)}&spt_version={Q(sptVersion)}", ct);
            var res = new List<ApiDependency>();
            if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object)
                foreach (var p in d.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Array)
                        foreach (var x in p.Value.EnumerateArray()) res.Add(As<ApiDependency>(x));
            return Flatten(res);
        }

        /// <summary>Direct dependencies of many mods in one request: key "guid:version".</summary>
        public async Task<Dictionary<string, List<ApiDependency>>> DependenciesMany(IEnumerable<(string guid, string version)> mods, string sptVersion, CancellationToken ct = default)
        {
            var res = new Dictionary<string, List<ApiDependency>>(StringComparer.OrdinalIgnoreCase);
            foreach (var chunk in mods.Where(m => !string.IsNullOrEmpty(m.guid) && !string.IsNullOrEmpty(m.version)).Distinct().Chunk(40))
            {
                var root = await Get($"/mods/dependencies?mods={Q(string.Join(",", chunk.Select(m => m.guid + ":" + m.version)))}&spt_version={Q(sptVersion)}", ct);
                foreach (var m in chunk) res[m.guid + ":" + m.version] = new List<ApiDependency>();
                if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object)
                    foreach (var p in d.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.Array)
                            res[p.Name] = p.Value.EnumerateArray().Select(x => As<ApiDependency>(x)).Where(x => x?.Guid != null).ToList();
            }
            return res;
        }

        private static List<ApiDependency> Flatten(List<ApiDependency> deps)
        {
            var seen = new Dictionary<string, ApiDependency>(StringComparer.OrdinalIgnoreCase);
            void Walk(IEnumerable<ApiDependency> list)
            {
                foreach (var d in list ?? Enumerable.Empty<ApiDependency>())
                {
                    if (d?.Guid == null || seen.ContainsKey(d.Guid)) continue;
                    seen[d.Guid] = d;
                    Walk(d.Dependencies);
                }
            }
            Walk(deps);
            return seen.Values.ToList();
        }

        /// <summary>Update check for installed mods (guid -> installed version).</summary>
        public async Task<(List<ApiUpdate> updates, List<ApiUpdate> upToDate, List<ApiUpdate> incompatible, List<ApiUpdate> blocked)> Updates(
            IDictionary<string, string> installed, string sptVersion, CancellationToken ct = default)
        {
            var ups = new List<ApiUpdate>(); var ok = new List<ApiUpdate>(); var bad = new List<ApiUpdate>(); var blocked = new List<ApiUpdate>();
            foreach (var chunk in installed.Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)).Chunk(40))
            {
                string mods = string.Join(",", chunk.Select(kv => kv.Key + ":" + kv.Value));
                var root = await Get($"/mods/updates?mods={Q(mods)}&spt_version={Q(sptVersion)}", ct);
                if (!root.TryGetProperty("data", out var d)) continue;
                if (d.TryGetProperty("updates", out var u))
                    foreach (var x in u.EnumerateArray()) ups.Add(ReadUpdate(x));
                if (d.TryGetProperty("blocked_updates", out var bl))
                    foreach (var x in bl.EnumerateArray()) blocked.Add(ReadUpdate(x));
                if (d.TryGetProperty("up_to_date", out var o))
                    foreach (var x in o.EnumerateArray()) ok.Add(ReadFlat(x));
                if (d.TryGetProperty("incompatible_with_spt", out var i))
                    foreach (var x in i.EnumerateArray()) bad.Add(x.TryGetProperty("current_version", out _) ? ReadUpdate(x) : ReadFlat(x));
            }
            return (ups, ok, bad, blocked);
        }

        private static string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        private static int Int(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

        private static ApiUpdate ReadUpdate(JsonElement x)
        {
            var cur = x.TryGetProperty("current_version", out var c) ? c : default;
            var rec = x.TryGetProperty("recommended_version", out var r) ? r : default;
            return new ApiUpdate
            {
                Guid = Str(cur, "guid"), Name = Str(cur, "name"), ModId = Int(cur, "mod_id"), CurrentVersion = Str(cur, "version"),
                NewVersion = Str(rec, "version"), Link = Str(rec, "link"),
                Size = rec.ValueKind == JsonValueKind.Object && rec.TryGetProperty("content_length", out var cl) && cl.ValueKind == JsonValueKind.Number ? cl.GetInt64() : (long?)null,
                Reason = Str(x, "update_reason") ?? Str(x, "reason")
            };
        }

        private static ApiUpdate ReadFlat(JsonElement x) => new ApiUpdate
        {
            Guid = Str(x, "guid"), Name = Str(x, "name"), ModId = Int(x, "mod_id"), CurrentVersion = Str(x, "version")
        };

        public async Task<List<ApiCategory>> Categories(CancellationToken ct = default)
            => PageOf<ApiCategory>(await Get("/mod-categories?per_page=100", ct)).Items;

        public async Task<ApiPage<ApiAddon>> Addons(string query, string sort, int page, int perPage = 24, int modId = 0, CancellationToken ct = default)
        {
            var url = $"/addons?per_page={perPage}&page={page}";
            if (!string.IsNullOrWhiteSpace(query)) url += "&query=" + Q(query.Trim());
            if (!string.IsNullOrWhiteSpace(sort)) url += "&sort=" + Q(sort);
            if (modId > 0) url += "&filter%5Bmod_id%5D=" + modId;
            return PageOf<ApiAddon>(await Get(url, ct));
        }

        public async Task<List<ApiAddonVersion>> AddonVersions(int addonId, CancellationToken ct = default)
            => PageOf<ApiAddonVersion>(await Get($"/addon/{addonId}/versions?per_page=50&sort=-version", ct)).Items;

        public async Task<List<ApiMod>> ModsById(IEnumerable<int> ids, CancellationToken ct = default)
        {
            var all = new List<ApiMod>();
            foreach (var chunk in ids.Where(i => i > 0).Distinct().Chunk(40))
                all.AddRange(PageOf<ApiMod>(await Get($"/mods?per_page=100&filter%5Bid%5D={string.Join(",", chunk)}&include=versions,category", ct)).Items);
            return all;
        }

        public async Task<List<string>> SptVersions(CancellationToken ct = default)
        {
            var p = PageOf<JsonElement>(await Get("/spt/versions?per_page=100", ct));
            return p.Items.Select(e => Str(e, "version")).Where(v => v != null).ToList();
        }

        /// <summary>Downloads a version's file into folder. Returns the file path, or throws when the link is a web page
        /// (some mods are hosted on sites that need a click in the browser).</summary>
        public async Task<string> Download(string link, string folder, IProgress<(long done, long? total)> progress, CancellationToken ct = default)
        {
            // GitHub and other hosts answer 502/503/429 now and then: try again a few times before giving up
            int[] waits = { 2, 5, 10, 20 };
            for (int attempt = 0; ; attempt++)
            {
                try { return await DownloadOnce(link, folder, progress, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (NeedsBrowserException) { throw; }
                catch (Exception e) when (attempt < waits.Length && IsTransient(e))
                {
                    Retrying?.Invoke($"{e.Message} – retrying in {waits[attempt]} s (attempt {attempt + 2} of {waits.Length + 1})");
                    await Task.Delay(TimeSpan.FromSeconds(waits[attempt]), ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Called when a download is retried (for the status line).</summary>
        public Action<string> Retrying;

        private static bool IsTransient(Exception e)
            => e is TransientDownloadException || e is HttpRequestException || e is IOException || e is TaskCanceledException;

        private async Task<string> DownloadOnce(string link, string folder, IProgress<(long done, long? total)> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(folder);
            using var req = new HttpRequestMessage(HttpMethod.Get, link);
            req.Headers.Accept.Clear();
            req.Headers.Accept.ParseAdd("*/*");
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int code = (int)res.StatusCode;
            if (code >= 500 || code == 429 || code == 408) throw new TransientDownloadException($"Download failed ({code}) from {res.RequestMessage?.RequestUri?.Host}.");
            if (!res.IsSuccessStatusCode) throw new ApiException($"Download failed ({code}) from {res.RequestMessage?.RequestUri?.Host}.");
            var type = res.Content.Headers.ContentType?.MediaType ?? "";
            var finalUri = res.RequestMessage?.RequestUri;
            if (type.Contains("html"))
                throw new NeedsBrowserException(finalUri?.ToString() ?? link);

            string name = res.Content.Headers.ContentDisposition?.FileNameStar ?? res.Content.Headers.ContentDisposition?.FileName;
            name = name?.Trim('"');
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(finalUri?.AbsolutePath ?? "");
            if (string.IsNullOrWhiteSpace(name) || name.Length > 120) name = "download";
            foreach (var bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
            string path = Path.Combine(folder, name);

            long? total = res.Content.Headers.ContentLength;
            string part = path + ".part";
            // big files: several connections at once (GitHub and others often limit the speed per connection)
            if (total is long size && size >= SegmentMin && res.Headers.AcceptRanges.Contains("bytes") && finalUri != null)
            {
                res.Dispose();
                await DownloadSegmented(link, finalUri, part, size, progress, ct).ConfigureAwait(false);
                if (File.Exists(path)) File.Delete(path);
                File.Move(part, path);
                return path;
            }
            await using (var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = File.Create(part))
            {
                var buf = new byte[1 << 16];
                long done = 0; int n; var last = DateTime.MinValue;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    done += n;
                    if ((DateTime.UtcNow - last).TotalMilliseconds > 150) { progress?.Report((done, total)); last = DateTime.UtcNow; }
                }
                progress?.Report((done, total));
                if (total is long t && t > 0 && done < t) throw new TransientDownloadException($"Download stopped at {done} of {t} bytes.");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(part, path);
            return path;
        }
    }

    public partial class SpModApi
    {
        private const long SegmentMin = 24L << 20;      // from 24 MB on
        private const int Segments = 6;

        private async Task DownloadSegmented(string link, Uri uri, string part, long size, IProgress<(long done, long? total)> progress, CancellationToken ct)
        {
            using (var f = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) f.SetLength(size);
            long chunk = (size + Segments - 1) / Segments;
            var got = new long[Segments];
            var current = uri;
            var uriLock = new SemaphoreSlim(1, 1);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            async Task<Uri> Refresh(Uri failed)
            {
                // signed GitHub asset links expire after a few minutes: ask the original link again
                await uriLock.WaitAsync(cts.Token).ConfigureAwait(false);
                try
                {
                    if (current != failed) return current;
                    using var r = new HttpRequestMessage(HttpMethod.Get, link);
                    r.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
                    using var res = await _http.SendAsync(r, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                    current = res.RequestMessage?.RequestUri ?? current;
                    return current;
                }
                finally { uriLock.Release(); }
            }

            async Task Segment(int i)
            {
                long start = i * chunk, end = Math.Min(size, start + chunk) - 1;
                if (start > end) return;
                int[] waits = { 1, 3, 6, 12, 20 };
                for (int attempt = 0; ; attempt++)
                {
                    var u = current;
                    try
                    {
                        if (start + got[i] > end) return;
                        using var req = new HttpRequestMessage(HttpMethod.Get, u);
                        req.Headers.Accept.ParseAdd("*/*");
                        req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(start + got[i], end);
                        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                        int code = (int)res.StatusCode;
                        if (code == 403 || code == 410 || code == 401) { await Refresh(u).ConfigureAwait(false); throw new TransientDownloadException($"Link expired ({code})."); }
                        if (code >= 500 || code == 429 || code == 408) throw new TransientDownloadException($"Download failed ({code}).");
                        if (code != 206) throw new ApiException($"The server did not send the requested part ({code}).");
                        await using var src = await res.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                        await using var dst = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1 << 16, true);
                        dst.Seek(start + got[i], SeekOrigin.Begin);
                        var buf = new byte[1 << 16]; int n;
                        while ((n = await src.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
                        {
                            int take = (int)Math.Min(n, end - (start + got[i]) + 1);
                            if (take <= 0) break;
                            await dst.WriteAsync(buf.AsMemory(0, take), cts.Token).ConfigureAwait(false);
                            Interlocked.Add(ref got[i], take);
                        }
                        if (start + got[i] <= end) throw new TransientDownloadException("Connection closed early.");
                        return;
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw; }
                    catch (Exception e) when (attempt < waits.Length && (IsTransient(e)))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(waits[attempt]), cts.Token).ConfigureAwait(false);
                    }
                }
            }

            var tasks = Enumerable.Range(0, Segments).Select(i => Segment(i)).ToList();
            var all = Task.WhenAll(tasks);
            while (!all.IsCompleted)
            {
                await Task.WhenAny(all, Task.Delay(200, ct)).ConfigureAwait(false);
                progress?.Report((got.Sum(), size));
                if (tasks.Any(t => t.IsFaulted)) cts.Cancel();     // one part failed for good: stop the others
            }
            try { await all.ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                var err = tasks.FirstOrDefault(t => t.IsFaulted)?.Exception?.InnerException;
                if (err != null) throw err;
                throw;
            }
            progress?.Report((size, size));
        }
    }

    public class TransientDownloadException : Exception { public TransientDownloadException(string m) : base(m) { } }

    /// <summary>The download link leads to a web page (Google Drive, MEGA, …): the user has to download it in the browser.</summary>
    public class NeedsBrowserException : Exception
    {
        public string Url;
        public NeedsBrowserException(string url) : base("This download only works in the browser: " + url) { Url = url; }
    }
}
