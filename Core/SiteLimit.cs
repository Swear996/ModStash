// ModStash 3.8.12
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System;

namespace SptModManager.Core;

/// <summary>
/// sp-mod.com blocks an address for an hour after more than 50 API requests in a minute. Every API request goes through here,
/// stays well below that and remembers the count over restarts. While blocked nothing is sent.
/// </summary>
public static class SiteLimit
{
	private const int PerMinute = 35;

	private sealed class Saved
	{
		public List<DateTime> Sent { get; set; } = new List<DateTime>();

		public DateTime BlockedUntil { get; set; }
	}

	private static readonly object Sync = new object();

	private static Saved _s;

	private static DateTime _waitingUntil;

	public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SPTModManager");

	private static string FilePath => Path.Combine(Folder, "site-limit.json");

	private static string CacheDir => Path.Combine(Folder, "site-answers");

	/// <summary>What to tell the user while the site blocks this address, or null.</summary>
	public static string Blocked
	{
		get
		{
			lock (Sync)
			{
				Load();
				return (_s.BlockedUntil > DateTime.UtcNow) ? $"sp-mod.com has blocked this PC for up to 1 hour after too many requests. Trying again at {_s.BlockedUntil.ToLocalTime():HH:mm}. Your installed mods still work." : null;
			}
		}
	}

	/// <summary>How long until the site may be asked again.</summary>
	public static TimeSpan BlockedFor
	{
		get
		{
			lock (Sync)
			{
				Load();
				TimeSpan t = _s.BlockedUntil - DateTime.UtcNow;
				return (t > TimeSpan.Zero) ? t : TimeSpan.Zero;
			}
		}
	}

	public static string Waiting => (DateTime.UtcNow < _waitingUntil) ? "Waiting a moment so sp-mod.com does not block this PC ..." : null;

	/// <summary>Waits until one more request is fine. Throws while the site blocks this address.</summary>
	public static async Task Enter(CancellationToken ct)
	{
		while (true)
		{
			if (Blocked is string text)
			{
				throw new ApiException(text);
			}
			TimeSpan wait;
			lock (Sync)
			{
				DateTime now = DateTime.UtcNow;
				_s.Sent.RemoveAll((DateTime t) => now - t > TimeSpan.FromSeconds(62L) || t > now);
				if (_s.Sent.Count < PerMinute)
				{
					_s.Sent.Add(now);
					Save();
					return;
				}
				wait = _s.Sent.Min() + TimeSpan.FromSeconds(62L) - now + TimeSpan.FromMilliseconds(50L);
				_waitingUntil = now + wait;
			}
			await Task.Delay(wait, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	/// <summary>Reads a "too many requests" answer. Returns the text for the user when the address is blocked, null for a short break.</summary>
	public static string TooMany(HttpResponseMessage res, string body)
	{
		TimeSpan t = res.Headers.RetryAfter?.Delta ?? ((res.Headers.RetryAfter?.Date is DateTimeOffset d) ? (d - DateTimeOffset.UtcNow) : TimeSpan.Zero);
		bool block = body != null && Regex.IsMatch(body, "RATE_LIMITED|is blocked", RegexOptions.IgnoreCase);
		if (!block && t <= TimeSpan.FromSeconds(90L))
		{
			return null;
		}
		// the site does not say when the hour began: one single request every ten minutes finds out
		if (t <= TimeSpan.Zero || t > TimeSpan.FromHours(2L))
		{
			t = TimeSpan.FromMinutes(10L);
		}
		lock (Sync)
		{
			Load();
			_s.BlockedUntil = DateTime.UtcNow + t;
			Save();
		}
		return Blocked;
	}

	/// <summary>An answer kept from a short while ago, also from before a restart.</summary>
	public static string Kept(string path)
	{
		try
		{
			TimeSpan age = KeepFor(path);
			if (age == TimeSpan.Zero)
			{
				return null;
			}
			string f = CacheFile(path);
			DateTime at = File.GetLastWriteTimeUtc(f);
			return (File.Exists(f) && DateTime.UtcNow - at < age && at <= DateTime.UtcNow.AddMinutes(1.0)) ? File.ReadAllText(f) : null;
		}
		catch
		{
			return null;
		}
	}

	public static void Keep(string path, string json)
	{
		if (KeepFor(path) == TimeSpan.Zero)
		{
			return;
		}
		try
		{
			Directory.CreateDirectory(CacheDir);
			foreach (string f in Directory.GetFiles(CacheDir))
			{
				if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(1.0))
				{
					File.Delete(f);
				}
			}
			string file = CacheFile(path);
			string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
			File.WriteAllText(tmp, json);
			File.Move(tmp, file, overwrite: true);
		}
		catch
		{
		}
	}

	private static TimeSpan KeepFor(string path)
	{
		if (path.StartsWith("/mod-categories") || path.StartsWith("/spt/versions"))
		{
			return TimeSpan.FromHours(20L);
		}
		if (path.StartsWith("/mods/updates") || path.StartsWith("/mods/dependencies") || path.Contains("filter%5Bid%5D=") || path.Contains("filter%5Bguid%5D="))
		{
			return TimeSpan.FromMinutes(10L);
		}
		return TimeSpan.Zero;
	}

	private static string CacheFile(string path)
	{
		return Path.Combine(CacheDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))).Substring(0, 32) + ".json");
	}

	private static void Load()
	{
		if (_s != null)
		{
			return;
		}
		try
		{
			_s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath));
		}
		catch
		{
		}
		_s ??= new Saved();
		_s.Sent ??= new List<DateTime>();
		if (_s.BlockedUntil > DateTime.UtcNow.AddHours(2.0))
		{
			_s.BlockedUntil = DateTime.MinValue;
		}
	}

	private static void Save()
	{
		try
		{
			Directory.CreateDirectory(Folder);
			File.WriteAllText(FilePath, JsonSerializer.Serialize(_s));
		}
		catch
		{
		}
	}
}
