// ModStash 3.8.12
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http.Headers;
using System.Net.Http;
using System.Net;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace SptModManager.Core;

public class SpModApi
{
	public const string Site = "https://sp-mod.com";

	private static readonly string Base = Environment.GetEnvironmentVariable("SPMOD_API") ?? "https://sp-mod.com/api/v0";

	private readonly HttpClient _http;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
	{
		PropertyNameCaseInsensitive = true
	};

	private static readonly SemaphoreSlim Gate = new SemaphoreSlim(3, 3);

	private static DateTime _pauseUntil = DateTime.MinValue;

	private static readonly object PauseLock = new object();

	public Action<string> Retrying;

	private const long SegmentMin = 25165824L;

	private const int Segments = 8;

	private const long PieceSize = 8388608L;

	public static string Throttled
	{
		get
		{
			if (!(DateTime.UtcNow < _pauseUntil))
			{
				return SiteLimit.Waiting;
			}
			return "sp-mod.com asked us to slow down - waiting a moment ...";
		}
	}

	public List<string> FailedChecks { get; } = new List<string>();

	public SpModApi(string userAgent = "SPT-Mod-Manager/1.0")
	{
		HttpClientHandler handler = new HttpClientHandler
		{
			AllowAutoRedirect = true,
			MaxAutomaticRedirections = 10,
			AutomaticDecompression = DecompressionMethods.All
		};
		_http = new HttpClient(handler)
		{
			Timeout = TimeSpan.FromHours(3)
		};
		_http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
		_http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
	}

	private static TimeSpan RetryAfter(HttpResponseMessage res, int attempt)
	{
		RetryConditionHeaderValue retryAfter = res.Headers.RetryAfter;
		TimeSpan? timeSpan = retryAfter?.Delta;
		TimeSpan timeSpan2;
		if (!timeSpan.HasValue)
		{
			DateTimeOffset? dateTimeOffset = retryAfter?.Date;
			timeSpan2 = ((!dateTimeOffset.HasValue) ? TimeSpan.Zero : (dateTimeOffset.GetValueOrDefault() - DateTimeOffset.UtcNow));
		}
		else
		{
			timeSpan2 = timeSpan.GetValueOrDefault();
		}
		TimeSpan timeSpan3 = timeSpan2;
		if (timeSpan3 <= TimeSpan.Zero)
		{
			timeSpan3 = TimeSpan.FromSeconds(5 * (attempt + 1));
		}
		if (timeSpan3 > TimeSpan.FromSeconds(60L))
		{
			timeSpan3 = TimeSpan.FromSeconds(60L);
		}
		return timeSpan3;
	}

	private async Task<JsonElement> Get(string path, CancellationToken ct)
	{
		Exception last = null;
		if (SiteLimit.Kept(path) is string kept)
		{
			try
			{
				return JsonDocument.Parse(kept).RootElement;
			}
			catch
			{
			}
		}
		for (int attempt = 0; attempt < 3; attempt++)
		{
			TimeSpan timeSpan;
			lock (PauseLock)
			{
				timeSpan = _pauseUntil - DateTime.UtcNow;
			}
			if (timeSpan > TimeSpan.Zero)
			{
				await Task.Delay(timeSpan, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			await Gate.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
			try
			{
				await SiteLimit.Enter(ct).ConfigureAwait(continueOnCapturedContext: false);
				using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, Base + path);
				using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
				cts.CancelAfter(TimeSpan.FromSeconds(40L));
				using HttpResponseMessage res = await _http.SendAsync(req, cts.Token).ConfigureAwait(continueOnCapturedContext: false);
				if (res.StatusCode == HttpStatusCode.TooManyRequests)
				{
					string blocked = SiteLimit.TooMany(res, await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(continueOnCapturedContext: false));
					if (blocked != null)
					{
						throw new ApiException(blocked);
					}
					TimeSpan timeSpan2 = RetryAfter(res, attempt);
					lock (PauseLock)
					{
						DateTime dateTime = DateTime.UtcNow + timeSpan2;
						if (dateTime > _pauseUntil)
						{
							_pauseUntil = dateTime;
						}
					}
					last = new ApiException($"sp-mod.com is busy (too many requests). Try again in {(int)Math.Ceiling(timeSpan2.TotalSeconds)} seconds.");
					continue;
				}
				string json = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(continueOnCapturedContext: false);
				if (res.StatusCode >= HttpStatusCode.InternalServerError)
				{
					last = new ApiException($"sp-mod.com is not responding ({(int)res.StatusCode}).");
					await Task.Delay(800 * (attempt + 1), ct);
					continue;
				}
				JsonElement rootElement;
				try
				{
					rootElement = JsonDocument.Parse(json).RootElement;
				}
				catch (Exception inner)
				{
					throw new ApiException($"Unexpected answer from sp-mod.com ({(int)res.StatusCode}).", inner);
				}
				JsonElement value2;
				if (rootElement.TryGetProperty("success", out var value) && value.ValueKind == JsonValueKind.False)
				{
					// the block can come with any status
					if (rootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String && code.GetString() == "RATE_LIMITED")
					{
						throw new ApiException(SiteLimit.TooMany(res, json));
					}
					throw new ApiException(rootElement.TryGetProperty("message", out value2) ? value2.GetString() : "Error from sp-mod.com");
				}
				SiteLimit.Keep(path, json);
				return rootElement;
			}
			catch (ApiException)
			{
				throw;
			}
			catch (OperationCanceledException) when (ct.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex3)
			{
				last = ex3;
				await Task.Delay(800 * (attempt + 1), ct);
			}
			finally
			{
				Gate.Release();
			}
		}
		if (last is ApiException ex4)
		{
			throw ex4;
		}
		throw new ApiException("Cannot reach sp-mod.com: " + last?.Message, last);
	}

	private static T As<T>(JsonElement e)
	{
		return e.Deserialize<T>(Json);
	}

	private static ApiPage<T> PageOf<T>(JsonElement root)
	{
		ApiPage<T> apiPage = new ApiPage<T>();
		if (root.TryGetProperty("data", out var value) && value.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in value.EnumerateArray())
			{
				apiPage.Items.Add(As<T>(item));
			}
		}
		if (root.TryGetProperty("meta", out var value2))
		{
			apiPage.Page = ((!value2.TryGetProperty("current_page", out var value3)) ? 1 : value3.GetInt32());
			apiPage.LastPage = ((!value2.TryGetProperty("last_page", out var value4)) ? 1 : value4.GetInt32());
			apiPage.Total = (value2.TryGetProperty("total", out var value5) ? value5.GetInt32() : apiPage.Items.Count);
		}
		return apiPage;
	}

	private static string Q(string s)
	{
		return Uri.EscapeDataString(s ?? "");
	}

	public async Task<ApiPage<ApiMod>> Search(string query, string sptVersion, string sort, int page, int perPage = 30, CancellationToken ct = default(CancellationToken), int categoryId = 0, bool fikaOnly = false, bool withVersions = false)
	{
		string text = $"/mods?per_page={perPage}&page={page}";
		if (withVersions)
		{
			text += "&include=versions,category";
		}
		if (categoryId > 0)
		{
			text = text + "&filter%5Bcategory_id%5D=" + categoryId;
		}
		if (fikaOnly)
		{
			text += "&filter%5Bfika_compatibility%5D=1";
		}
		if (!string.IsNullOrWhiteSpace(query))
		{
			text = text + "&query=" + Q(query.Trim());
		}
		if (!string.IsNullOrWhiteSpace(sptVersion))
		{
			text = text + "&filter%5Bspt_version%5D=" + Q(sptVersion);
		}
		if (!string.IsNullOrWhiteSpace(sort))
		{
			text = text + "&sort=" + Q(sort);
		}
		return PageOf<ApiMod>(await Get(text, ct));
	}

	public async Task<ApiMod> Mod(int id, CancellationToken ct = default(CancellationToken))
	{
		return As<ApiMod>((await Get($"/mod/{id}", ct)).GetProperty("data"));
	}

	public async Task<ApiAddon> Addon(int id, CancellationToken ct = default(CancellationToken))
	{
		return As<ApiAddon>((await Get($"/addon/{id}", ct)).GetProperty("data"));
	}

	public async Task<List<ApiMod>> ModsByGuid(IEnumerable<string> guids, CancellationToken ct = default(CancellationToken))
	{
		List<ApiMod> all = new List<ApiMod>();
		foreach (string[] item in guids.Where((string g) => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase).Chunk(40))
		{
			ApiPage<ApiMod> apiPage = PageOf<ApiMod>(await Get("/mods?per_page=100&include=category&filter%5Bguid%5D=" + Q(string.Join(",", item)), ct));
			all.AddRange(apiPage.Items);
		}
		return all;
	}

	public async Task<List<ApiVersion>> Versions(int modId, string sptVersion = null, CancellationToken ct = default(CancellationToken))
	{
		List<ApiVersion> list = new List<ApiVersion>();
		for (int page = 1; page <= 10; page++)
		{
			string text = $"/mod/{modId}/versions?per_page=50&page={page}&sort=-version";
			if (!string.IsNullOrWhiteSpace(sptVersion))
			{
				text = text + "&filter%5Bspt_version%5D=" + Q(sptVersion);
			}
			ApiPage<ApiVersion> apiPage = PageOf<ApiVersion>(await Get(text, ct));
			list.AddRange(apiPage.Items);
			if (apiPage.Page >= apiPage.LastPage)
			{
				break;
			}
		}
		return list;
	}

	public async Task<List<ApiDependency>> Dependencies(string guid, string version, string sptVersion, CancellationToken ct = default(CancellationToken))
	{
		JsonElement jsonElement = await Get("/mods/dependencies?mods=" + Q(guid + ":" + version) + "&spt_version=" + Q(sptVersion), ct);
		List<ApiDependency> list = new List<ApiDependency>();
		if (jsonElement.TryGetProperty("data", out var value) && value.ValueKind == JsonValueKind.Object)
		{
			foreach (JsonProperty item in value.EnumerateObject())
			{
				if (item.Value.ValueKind != JsonValueKind.Array)
				{
					continue;
				}
				foreach (JsonElement item2 in item.Value.EnumerateArray())
				{
					list.Add(As<ApiDependency>(item2));
				}
			}
		}
		return Flatten(list);
	}

	public async Task<Dictionary<string, List<ApiDependency>>> DependenciesMany(IEnumerable<(string guid, string version)> mods, string sptVersion, CancellationToken ct = default(CancellationToken))
	{
		Dictionary<string, List<ApiDependency>> res = new Dictionary<string, List<ApiDependency>>(StringComparer.OrdinalIgnoreCase);
		foreach ((string, string)[] chunk in mods.Where(((string guid, string version) m) => !string.IsNullOrEmpty(m.guid) && !string.IsNullOrEmpty(m.version)).Distinct().Chunk(40))
		{
			JsonElement jsonElement = await Get("/mods/dependencies?mods=" + Q(string.Join(",", chunk.Select(((string guid, string version) m) => m.guid + ":" + m.version))) + "&spt_version=" + Q(sptVersion), ct);
			(string, string)[] array = chunk;
			for (int num = 0; num < array.Length; num++)
			{
				(string, string) tuple = array[num];
				res[tuple.Item1 + ":" + tuple.Item2] = new List<ApiDependency>();
			}
			if (!jsonElement.TryGetProperty("data", out var value) || value.ValueKind != JsonValueKind.Object)
			{
				continue;
			}
			foreach (JsonProperty item in value.EnumerateObject())
			{
				if (item.Value.ValueKind == JsonValueKind.Array)
				{
					res[item.Name] = (from x in item.Value.EnumerateArray()
						select As<ApiDependency>(x) into x
						where x?.Guid != null
						select x).ToList();
				}
			}
		}
		return res;
	}

	private static List<ApiDependency> Flatten(List<ApiDependency> deps)
	{
		Dictionary<string, ApiDependency> seen = new Dictionary<string, ApiDependency>(StringComparer.OrdinalIgnoreCase);
		Walk(deps);
		return seen.Values.ToList();
		void Walk(IEnumerable<ApiDependency> list)
		{
			foreach (ApiDependency item in list ?? Enumerable.Empty<ApiDependency>())
			{
				if (item != null && item.Guid != null && !seen.ContainsKey(item.Guid))
				{
					seen[item.Guid] = item;
					Walk(item.Dependencies);
				}
			}
		}
	}

	public async Task<(List<ApiUpdate> updates, List<ApiUpdate> upToDate, List<ApiUpdate> incompatible, List<ApiUpdate> blocked)> Updates(IDictionary<string, string> installed, string sptVersion, CancellationToken ct = default(CancellationToken))
	{
		List<ApiUpdate> ups = new List<ApiUpdate>();
		List<ApiUpdate> ok = new List<ApiUpdate>();
		List<ApiUpdate> bad = new List<ApiUpdate>();
		List<ApiUpdate> blocked = new List<ApiUpdate>();
		FailedChecks.Clear();
		foreach (KeyValuePair<string, string>[] item in installed.Where((KeyValuePair<string, string> kv) => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)).Chunk(40))
		{
			List<KeyValuePair<string, string>> safe = item.Where((KeyValuePair<string, string> kv) => kv.Key.IndexOfAny(new char[2] { ',', ':' }) < 0 && kv.Value.IndexOfAny(new char[2] { ',', ':' }) < 0).ToList();
			if (safe.Count == 0)
			{
				continue;
			}
			string s = string.Join(",", safe.Select((KeyValuePair<string, string> kv) => kv.Key.Trim() + ":" + kv.Value.Trim()));
			JsonElement jsonElement;
			try
			{
				jsonElement = await Get("/mods/updates?mods=" + Q(s) + "&spt_version=" + Q(sptVersion), ct);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex2)
			{
				FailedChecks.Add(ex2.Message + " (" + string.Join(", ", safe.Take(3).Select((KeyValuePair<string, string> kv) =>
				{
					KeyValuePair<string, string> keyValuePair = kv;
					return keyValuePair.Key;
				})) + " …)");
				continue;
			}
			if (!jsonElement.TryGetProperty("data", out var value))
			{
				continue;
			}
			if (value.TryGetProperty("updates", out var value2))
			{
				foreach (JsonElement item2 in value2.EnumerateArray())
				{
					ups.Add(ReadUpdate(item2));
				}
			}
			if (value.TryGetProperty("blocked_updates", out var value3))
			{
				foreach (JsonElement item3 in value3.EnumerateArray())
				{
					blocked.Add(ReadUpdate(item3));
				}
			}
			if (value.TryGetProperty("up_to_date", out var value4))
			{
				foreach (JsonElement item4 in value4.EnumerateArray())
				{
					ok.Add(ReadFlat(item4));
				}
			}
			if (!value.TryGetProperty("incompatible_with_spt", out var value5))
			{
				continue;
			}
			foreach (JsonElement item5 in value5.EnumerateArray())
			{
				bad.Add(item5.TryGetProperty("current_version", out var _) ? ReadUpdate(item5) : ReadFlat(item5));
			}
		}
		return (updates: ups, upToDate: ok, incompatible: bad, blocked: blocked);
	}

	private static string Str(JsonElement e, string name)
	{
		if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
		{
			return null;
		}
		return value.GetString();
	}

	private static int Int(JsonElement e, string name)
	{
		if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
		{
			return 0;
		}
		return value.GetInt32();
	}

	private static ApiUpdate ReadUpdate(JsonElement x)
	{
		JsonElement e = (x.TryGetProperty("current_version", out var value) ? value : default(JsonElement));
		JsonElement e2;
		if (!x.TryGetProperty("recommended_version", out var value2) || value2.ValueKind != JsonValueKind.Object)
		{
			e2 = (x.TryGetProperty("latest_version", out var value3) ? value3 : default(JsonElement));
		}
		else
		{
			e2 = value2;
		}
		JsonElement value4;
		return new ApiUpdate
		{
			Guid = Str(e, "guid"),
			Name = Str(e, "name"),
			ModId = Int(e, "mod_id"),
			CurrentVersion = Str(e, "version"),
			NewVersion = Str(e2, "version"),
			Link = Str(e2, "link"),
			Size = ((e2.ValueKind == JsonValueKind.Object && e2.TryGetProperty("content_length", out value4) && value4.ValueKind == JsonValueKind.Number) ? new long?(value4.GetInt64()) : ((long?)null)),
			Reason = (Str(x, "update_reason") ?? Str(x, "reason") ?? Str(x, "block_reason"))
		};
	}

	private static ApiUpdate ReadFlat(JsonElement x)
	{
		return new ApiUpdate
		{
			Guid = Str(x, "guid"),
			Name = Str(x, "name"),
			ModId = Int(x, "mod_id"),
			CurrentVersion = Str(x, "version")
		};
	}

	public async Task<List<ApiCategory>> Categories(CancellationToken ct = default(CancellationToken))
	{
		return PageOf<ApiCategory>(await Get("/mod-categories?per_page=100", ct)).Items;
	}

	public async Task<ApiPage<ApiAddon>> Addons(string query, string sort, int page, int perPage = 24, int modId = 0, CancellationToken ct = default(CancellationToken))
	{
		string text = $"/addons?per_page={perPage}&page={page}&include=versions";
		if (!string.IsNullOrWhiteSpace(query))
		{
			text = text + "&query=" + Q(query.Trim());
		}
		if (!string.IsNullOrWhiteSpace(sort))
		{
			text = text + "&sort=" + Q(sort);
		}
		if (modId > 0)
		{
			text = text + "&filter%5Bmod_id%5D=" + modId;
		}
		return PageOf<ApiAddon>(await Get(text, ct));
	}

	public async Task<List<ApiAddonVersion>> AddonVersions(int addonId, CancellationToken ct = default(CancellationToken))
	{
		return PageOf<ApiAddonVersion>(await Get($"/addon/{addonId}/versions?per_page=50&sort=-version", ct)).Items;
	}

	public async Task<List<ApiMod>> ModsById(IEnumerable<int> ids, CancellationToken ct = default(CancellationToken))
	{
		List<ApiMod> all = new List<ApiMod>();
		foreach (int[] item in ids.Where((int i) => i > 0).Distinct().Chunk(40))
		{
			List<ApiMod> list = all;
			list.AddRange(PageOf<ApiMod>(await Get("/mods?per_page=100&filter%5Bid%5D=" + string.Join(",", item) + "&include=versions,category", ct)).Items);
		}
		return all;
	}

	/// <summary>
	/// Mod ids in the site's own "Recently Updated" order, newest first, from its public RSS feed.
	/// The API's answers can be more than 15 minutes old, the feed is always current.
	/// </summary>
	public async Task<List<int>> NewestIds(string sptVersion, CancellationToken ct = default(CancellationToken))
	{
		string site = Base.Substring(0, Base.IndexOf("/api/", StringComparison.Ordinal));
		using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, site + "/mods/rss?order=updated&versions=" + Q(string.IsNullOrWhiteSpace(sptVersion) ? "all" : sptVersion));
		req.Headers.Accept.ParseAdd("application/rss+xml");
		req.Headers.Accept.ParseAdd("text/xml");
		using HttpResponseMessage res = await _http.SendAsync(req, ct).ConfigureAwait(continueOnCapturedContext: false);
		res.EnsureSuccessStatusCode();
		System.Xml.Linq.XDocument feed = System.Xml.Linq.XDocument.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(continueOnCapturedContext: false));
		return (from item in feed.Descendants("item")
			select System.Text.RegularExpressions.Regex.Match(item.Element("link")?.Value ?? "", "/mod/(\\d+)") into m
			where m.Success
			select int.Parse(m.Groups[1].Value)).Distinct().ToList();
	}

	public async Task<List<string>> SptVersions(CancellationToken ct = default(CancellationToken))
	{
		return (from e in PageOf<JsonElement>(await Get("/spt/versions?per_page=100", ct)).Items
			select Str(e, "version") into v
			where v != null
			select v).ToList();
	}

	public async Task<string> Download(string link, string folder, IProgress<(long done, long? total)> progress, CancellationToken ct = default(CancellationToken))
	{
		int[] waits = new int[4] { 2, 5, 10, 20 };
		int attempt = 0;
		while (true)
		{
			try
			{
				return await DownloadOnce(link, folder, progress, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (OperationCanceledException) when (ct.IsCancellationRequested)
			{
				throw;
			}
			catch (NeedsBrowserException)
			{
				throw;
			}
			catch (Exception ex3) when (attempt < waits.Length && IsTransient(ex3))
			{
				Retrying?.Invoke($"{ex3.Message} – retrying in {waits[attempt]} s (attempt {attempt + 2} of {waits.Length + 1})");
				await Task.Delay(TimeSpan.FromSeconds(waits[attempt]), ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			attempt++;
		}
	}

	private static bool IsTransient(Exception e)
	{
		if (!(e is TransientDownloadException) && !(e is HttpRequestException) && !(e is IOException))
		{
			return e is TaskCanceledException;
		}
		return true;
	}

	private async Task<string> DownloadOnce(string link, string folder, IProgress<(long done, long? total)> progress, CancellationToken ct)
	{
		Directory.CreateDirectory(folder);
		using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, link);
		req.Headers.Accept.Clear();
		req.Headers.Accept.ParseAdd("*/*");
		using HttpResponseMessage res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(continueOnCapturedContext: false);
		int statusCode = (int)res.StatusCode;
		if (statusCode >= 500 || statusCode == 429 || statusCode == 408)
		{
			throw new TransientDownloadException($"Download failed ({statusCode}) from {res.RequestMessage?.RequestUri?.Host}.");
		}
		if (!res.IsSuccessStatusCode)
		{
			throw new ApiException($"Download failed ({statusCode}) from {res.RequestMessage?.RequestUri?.Host}.");
		}
		string? obj = res.Content.Headers.ContentType?.MediaType ?? "";
		Uri uri = res.RequestMessage?.RequestUri;
		if (obj.Contains("html"))
		{
			throw new NeedsBrowserException(uri?.ToString() ?? link);
		}
		string text = (res.Content.Headers.ContentDisposition?.FileNameStar ?? res.Content.Headers.ContentDisposition?.FileName)?.Trim('"');
		if (string.IsNullOrWhiteSpace(text))
		{
			text = Path.GetFileName(uri?.AbsolutePath ?? "");
		}
		if (string.IsNullOrWhiteSpace(text) || text.Length > 120)
		{
			text = "download";
		}
		char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
		foreach (char oldChar in invalidFileNameChars)
		{
			text = text.Replace(oldChar, '_');
		}
		string path = Path.Combine(folder, text);
		long? total = res.Content.Headers.ContentLength;
		string part = path + ".part";
		if (uri != null && (uri.Host.EndsWith("github.com") || uri.Host.EndsWith("githubusercontent.com") || Environment.GetEnvironmentVariable("SPMOD_SEGMENTED") == "1") && total.HasValue)
		{
			long valueOrDefault = total.GetValueOrDefault();
			if (valueOrDefault >= 25165824 && res.Headers.AcceptRanges.Contains("bytes") && uri != null)
			{
				res.Dispose();
				await DownloadSegmented(link, uri, part, valueOrDefault, progress, ct).ConfigureAwait(continueOnCapturedContext: false);
				if (File.Exists(path))
				{
					File.Delete(path);
				}
				File.Move(part, path);
				return path;
			}
		}
		await using (Stream src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(continueOnCapturedContext: false))
		{
			await using FileStream dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1048576, useAsync: true);
			byte[] buf = new byte[1048576];
			long done = 0L;
			DateTime last = DateTime.MinValue;
			using CancellationTokenSource stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
			while (true)
			{
				stall.CancelAfter(TimeSpan.FromSeconds(60L));
				int n;
				try
				{
					n = await src.ReadAsync(buf, stall.Token).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (OperationCanceledException) when (!ct.IsCancellationRequested)
				{
					throw new TransientDownloadException("No data for 60 s.");
				}
				if (n <= 0)
				{
					break;
				}
				await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(continueOnCapturedContext: false);
				done += n;
				if ((DateTime.UtcNow - last).TotalMilliseconds > 150.0)
				{
					progress?.Report((done, total));
					last = DateTime.UtcNow;
				}
			}
			progress?.Report((done, total));
			if (total.HasValue)
			{
				long valueOrDefault2 = total.GetValueOrDefault();
				if (valueOrDefault2 > 0 && done < valueOrDefault2)
				{
					throw new TransientDownloadException($"Download stopped at {done} of {valueOrDefault2} bytes.");
				}
			}
		}
		if (File.Exists(path))
		{
			File.Delete(path);
		}
		File.Move(part, path);
		return path;
	}

	private async Task DownloadSegmented(string link, Uri uri, string part, long size, IProgress<(long done, long? total)> progress, CancellationToken ct)
	{
		using (FileStream fileStream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
		{
			fileStream.SetLength(size);
		}
		int pieces = (int)((size + 8388608 - 1) / 8388608);
		long[] got = new long[pieces];
		int next = -1;
		Uri current = uri;
		SemaphoreSlim uriLock = new SemaphoreSlim(1, 1);
		CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
		try
		{
			List<Task> tasks = (from _ in Enumerable.Range(0, Math.Min(8, pieces))
				select Worker()).ToList();
			Task all = Task.WhenAll(tasks);
			while (!all.IsCompleted)
			{
				await Task.WhenAny(all, Task.Delay(200, ct)).ConfigureAwait(continueOnCapturedContext: false);
				progress?.Report((got.Sum(), size));
				if (tasks.Any((Task t) => t.IsFaulted))
				{
					cts.Cancel();
				}
			}
			try
			{
				await all.ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (OperationCanceledException) when (!ct.IsCancellationRequested)
			{
				Exception ex2 = tasks.FirstOrDefault((Task t) => t.IsFaulted)?.Exception?.InnerException;
				if (ex2 != null)
				{
					throw ex2;
				}
				throw;
			}
			progress?.Report((size, size));
		}
		finally
		{
			if (cts != null)
			{
				((IDisposable)cts).Dispose();
			}
		}
		async Task Piece(int i, FileStream dst, byte[] buf)
		{
			long start = (long)i * 8388608L;
			long end = Math.Min(size, start + 8388608) - 1;
			int[] waits = new int[5] { 1, 3, 6, 12, 20 };
			int attempt = 0;
			while (true)
			{
				Uri u = current;
				long before = got[i];
				try
				{
					if (start + got[i] > end)
					{
						break;
					}
					using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, u);
					req.Headers.Accept.ParseAdd("*/*");
					req.Headers.Range = new RangeHeaderValue(start + got[i], end);
					using CancellationTokenSource pieceCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
					pieceCts.CancelAfter(TimeSpan.FromMinutes(3L));
					using HttpResponseMessage res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, pieceCts.Token).ConfigureAwait(continueOnCapturedContext: false);
					int code = (int)res.StatusCode;
					if (code == 403 || code == 410 || code == 401)
					{
						await Refresh(u).ConfigureAwait(continueOnCapturedContext: false);
						throw new TransientDownloadException($"Link expired ({code}).");
					}
					if (code < 500)
					{
						switch (code)
						{
						default:
							throw new ApiException($"The server did not send the requested part ({code}).");
						case 206:
						{
							await using Stream src = await res.Content.ReadAsStreamAsync(pieceCts.Token).ConfigureAwait(continueOnCapturedContext: false);
							dst.Seek(start + got[i], SeekOrigin.Begin);
							int num;
							while ((num = await src.ReadAsync(buf, pieceCts.Token).ConfigureAwait(continueOnCapturedContext: false)) > 0)
							{
								int take = (int)Math.Min(num, end - (start + got[i]) + 1);
								if (take <= 0)
								{
									break;
								}
								await dst.WriteAsync(buf.AsMemory(0, take), cts.Token).ConfigureAwait(continueOnCapturedContext: false);
								Interlocked.Add(ref got[i], take);
							}
							if (start + got[i] <= end)
							{
								throw new TransientDownloadException("Connection closed early.");
							}
							return;
						}
						case 408:
						case 429:
							break;
						}
					}
					throw new TransientDownloadException($"Download failed ({code}).");
				}
				catch (OperationCanceledException) when (cts.IsCancellationRequested)
				{
					throw;
				}
				catch (Exception ex4) when (got[i] > before && (IsTransient(ex4) || ex4 is OperationCanceledException))
				{
					attempt = -1;
				}
				catch (Exception ex5) when (attempt < waits.Length && (IsTransient(ex5) || ex5 is OperationCanceledException))
				{
					await Task.Delay(TimeSpan.FromSeconds(waits[attempt]), cts.Token).ConfigureAwait(continueOnCapturedContext: false);
				}
				attempt++;
			}
		}
		async Task<Uri> Refresh(Uri failed)
		{
			await uriLock.WaitAsync(cts.Token).ConfigureAwait(continueOnCapturedContext: false);
			try
			{
				if (current != failed)
				{
					return current;
				}
				using HttpRequestMessage r = new HttpRequestMessage(HttpMethod.Get, link);
				r.Headers.Range = new RangeHeaderValue(0L, 0L);
				using HttpResponseMessage httpResponseMessage = await _http.SendAsync(r, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(continueOnCapturedContext: false);
				current = httpResponseMessage.RequestMessage?.RequestUri ?? current;
				return current;
			}
			finally
			{
				uriLock.Release();
			}
		}
		async Task Worker()
		{
			await using FileStream dst = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 65536, useAsync: true);
			byte[] buf = new byte[65536];
			int i;
			while ((i = Interlocked.Increment(ref next)) < pieces)
			{
				await Piece(i, dst, buf).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
	}
}

public class ApiAddon
{
	[JsonPropertyName("id")]
	public int Id { get; set; }

	[JsonPropertyName("name")]
	public string Name { get; set; }

	[JsonPropertyName("slug")]
	public string Slug { get; set; }

	[JsonPropertyName("teaser")]
	public string Teaser { get; set; }

	[JsonPropertyName("description")]
	public string Description { get; set; }

	[JsonPropertyName("thumbnail")]
	public string Thumbnail { get; set; }

	[JsonPropertyName("downloads")]
	public long Downloads { get; set; }

	[JsonPropertyName("detail_url")]
	public string DetailUrl { get; set; }

	[JsonPropertyName("contains_ads")]
	public bool ContainsAds { get; set; }

	[JsonPropertyName("mod_id")]
	public int? ModId { get; set; }

	[JsonPropertyName("is_detached")]
	public bool Detached { get; set; }

	[JsonPropertyName("updated_at")]
	public DateTime? UpdatedAt { get; set; }

	[JsonPropertyName("published_at")]
	public DateTime? PublishedAt { get; set; }

	[JsonPropertyName("owner")]
	public ApiUser Owner { get; set; }

	[JsonPropertyName("mod")]
	public ApiMod Mod { get; set; }

	[JsonPropertyName("versions")]
	public List<ApiAddonVersion> Versions { get; set; }
}

public class ApiAddonVersion
{
	[JsonPropertyName("id")]
	public int Id { get; set; }

	[JsonPropertyName("version")]
	public string Version { get; set; }

	[JsonPropertyName("description")]
	public string Description { get; set; }

	[JsonPropertyName("link")]
	public string Link { get; set; }

	[JsonPropertyName("content_length")]
	public long? ContentLength { get; set; }

	[JsonPropertyName("mod_version_constraint")]
	public string ModConstraint { get; set; }

	[JsonPropertyName("published_at")]
	public DateTime? PublishedAt { get; set; }
}

public class ApiCategory
{
	[JsonPropertyName("id")]
	public int Id { get; set; }

	[JsonPropertyName("title")]
	public string Title { get; set; }

	[JsonPropertyName("slug")]
	public string Slug { get; set; }
}

public class ApiDependency
{
	[JsonPropertyName("id")]
	public int Id { get; set; }

	[JsonPropertyName("guid")]
	public string Guid { get; set; }

	[JsonPropertyName("name")]
	public string Name { get; set; }

	[JsonPropertyName("slug")]
	public string Slug { get; set; }

	[JsonPropertyName("latest_compatible_version")]
	public ApiVersion LatestCompatible { get; set; }

	[JsonPropertyName("conflict")]
	public bool Conflict { get; set; }

	[JsonPropertyName("dependencies")]
	public List<ApiDependency> Dependencies { get; set; }
}

public class ApiException : Exception
{
	public ApiException(string m, Exception inner = null)
		: base(m, inner)
	{
	}
}

public class ApiMod
{
	[JsonPropertyName("id")]
	public int Id { get; set; }

	[JsonPropertyName("guid")]
	public string Guid { get; set; }

	[JsonPropertyName("name")]
	public string Name { get; set; }

	[JsonPropertyName("slug")]
	public string Slug { get; set; }

	[JsonPropertyName("teaser")]
	public string Teaser { get; set; }

	[JsonPropertyName("description")]
	public string Description { get; set; }

	[JsonPropertyName("thumbnail")]
	public string Thumbnail { get; set; }

	[JsonPropertyName("downloads")]
	public long Downloads { get; set; }

	[JsonPropertyName("endorsements_count")]
	public long Endorsements { get; set; }

	[JsonPropertyName("favourites_count")]
	public long Favourites { get; set; }

	[JsonPropertyName("detail_url")]
	public string DetailUrl { get; set; }

	[JsonPropertyName("fika_compatibility")]
	public bool? Fika { get; set; }

	[JsonPropertyName("cheat_notice")]
	public bool CheatNotice { get; set; }

	[JsonPropertyName("contains_ads")]
	public bool ContainsAds { get; set; }

	[JsonPropertyName("updated_at")]
	public DateTime? UpdatedAt { get; set; }

	[JsonPropertyName("published_at")]
	public DateTime? PublishedAt { get; set; }

	[JsonPropertyName("owner")]
	public ApiUser Owner { get; set; }

	[JsonPropertyName("category")]
	public ApiCategory Category { get; set; }

	[JsonPropertyName("category_id")]
	public int? CategoryId { get; set; }

	[JsonPropertyName("featured")]
	public bool Featured { get; set; }

	[JsonPropertyName("versions")]
	public List<ApiVersion> Versions { get; set; }

	public string Author => Owner?.Name ?? "";

	public string Page => DetailUrl ?? $"{"https://sp-mod.com"}/mod/{Id}/{Slug}";
}

public class ApiPage<T>
{
	public List<T> Items = new List<T>();

	public int Page;

	public int LastPage;

	public int Total;
}

public class ApiUpdate
{
	public string Guid;

	public string Name;

	public string CurrentVersion;

	public string NewVersion;

	public string Link;

	public string Reason;

	public int ModId;

	public long? Size;
}

public class ApiUser
{
	[JsonPropertyName("name")]
	public string Name { get; set; }
}

public class ApiVersion
{
	[JsonPropertyName("id")]
	public int Id { get; set; }

	[JsonPropertyName("version")]
	public string Version { get; set; }

	[JsonPropertyName("description")]
	public string Description { get; set; }

	[JsonPropertyName("link")]
	public string Link { get; set; }

	[JsonPropertyName("content_length")]
	public long? ContentLength { get; set; }

	[JsonPropertyName("spt_version_constraint")]
	public string SptConstraint { get; set; }

	[JsonPropertyName("fika_compatibility")]
	public string Fika { get; set; }

	[JsonPropertyName("published_at")]
	public DateTime? PublishedAt { get; set; }

	[JsonPropertyName("created_at")]
	public DateTime? CreatedAt { get; set; }

	[JsonPropertyName("downloads")]
	public long Downloads { get; set; }

	[JsonPropertyName("spt_versions")]
	public List<string> SptVersions { get; set; }

	/// <summary>One version can have several files, each for other SPT versions.</summary>
	[JsonPropertyName("builds")]
	public List<ApiBuild> Builds { get; set; }

	/// <summary>The build the user picked by hand. 0 = the one that fits the installed SPT.</summary>
	[JsonIgnore]
	public int PickedBuild { get; set; }

	/// <summary>A copy (the original can be cached) that downloads the picked build.</summary>
	public ApiVersion WithBuild(int build)
	{
		if (Builds?.Any((ApiBuild b) => b.Id == build && !string.IsNullOrEmpty(b.Link)) != true)
		{
			throw new Exception($"This file of version {Version} is no longer on sp-mod.com.");
		}
		ApiVersion copy = (ApiVersion)MemberwiseClone();
		copy.PickedBuild = build;
		return copy;
	}

	/// <summary>The file made for this SPT version. Null when the version has only one file or none fits.</summary>
	public ApiBuild BuildFor(string sptVersion)
	{
		if (PickedBuild > 0 && Builds?.FirstOrDefault((ApiBuild b) => b.Id == PickedBuild && !string.IsNullOrEmpty(b.Link)) is ApiBuild picked)
		{
			return picked;
		}
		return Builds?.FirstOrDefault((ApiBuild b) => !string.IsNullOrEmpty(b.Link) && VersionUtil.Satisfies(b.SptConstraint, sptVersion))
			?? Builds?.FirstOrDefault((ApiBuild b) => !string.IsNullOrEmpty(b.Link) && VersionUtil.SameMinor(b.SptConstraint, sptVersion));
	}
}

public class ApiBuild
{
	[JsonPropertyName("id")]
	public int Id { get; set; }

	[JsonPropertyName("link")]
	public string Link { get; set; }

	[JsonPropertyName("content_length")]
	public long? ContentLength { get; set; }

	[JsonPropertyName("spt_version_constraint")]
	public string SptConstraint { get; set; }
}

public class NeedsBrowserException : Exception
{
	public string Url;

	public NeedsBrowserException(string url)
		: base("This download only works in the browser: " + url)
	{
		Url = url;
	}
}

public class TransientDownloadException : Exception
{
	public TransientDownloadException(string m)
		: base(m)
	{
	}
}
