// ModStash 3.8.12
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SptModManager.Core
{
    /// <summary>
    /// Mod pictures handed over by the browser extension while the user browses sp-mod.com.
    /// ModStash only stores and shows them; it never requests them from the site itself.
    /// </summary>
    public static class SitePictures
    {
        const int MaxBytes = 3 * 1024 * 1024;
        static int _rev = Environment.TickCount & 0xFFFFFF;

        static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SPTModManager", "pictures");

        /// <summary>Returns null when the request is not about site pictures.</summary>
        public static Task TryHandle(HttpListenerContext ctx, string token)
        {
            string path = ctx.Request.Url?.AbsolutePath ?? "";
            bool ext = path is "/api/ext/pics" or "/api/ext/pic";
            if (!ext && path != "/api/pics" && !(path == "/api/img" && IsSite(ctx.Request.QueryString["u"]))) return null;
            return Task.Run(() => Run(ctx, token, path, ext));
        }

        static async Task Run(HttpListenerContext ctx, string token, string path, bool ext)
        {
            try
            {
                var req = ctx.Request;
                if (ext)
                {
                    string origin = req.Headers["Origin"] ?? "";
                    if (req.HttpMethod != "POST" || req.Headers["X-ModStash-Ext"] != "1" ||
                        !(origin.StartsWith("chrome-extension://") || origin.StartsWith("moz-extension://")))
                    { await Json(ctx, 403, new { error = "forbidden" }); return; }
                    byte[] body = await Body(req);
                    if (body == null) { await Json(ctx, 413, new { error = "too big" }); return; }
                    if (path == "/api/ext/pics")
                    {
                        var urls = JsonSerializer.Deserialize<string[]>(body) ?? [];
                        await Json(ctx, 200, new { missing = urls.Take(300).Where(u => IsSite(u) && !File.Exists(FileOf(u))).ToArray() });
                        return;
                    }
                    string url = req.QueryString["u"];
                    if (!IsSite(url) || TypeOf(body) == null) { await Json(ctx, 400, new { error = "bad picture" }); return; }
                    Directory.CreateDirectory(Dir);
                    string file = FileOf(url), tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    await File.WriteAllBytesAsync(tmp, body);
                    File.Move(tmp, file, true);
                    Interlocked.Increment(ref _rev);
                    await Json(ctx, 200, new { ok = true });
                    return;
                }
                if (req.Headers["X-Token"] != token && req.QueryString["t"] != token) { await Json(ctx, 403, new { error = "forbidden" }); return; }
                if (path == "/api/pics") { await Json(ctx, 200, new { rev = _rev }); return; }
                string f = FileOf(req.QueryString["u"]);
                byte[] pic = File.Exists(f) ? await File.ReadAllBytesAsync(f) : null;
                string type = pic == null ? null : TypeOf(pic);
                if (type == null) { await Json(ctx, 404, new { error = "no picture yet" }); return; }
                await Send(ctx, 200, pic, type, "private, max-age=86400");
            }
            catch (JsonException) { try { await Json(ctx, 400, new { error = "bad request" }); } catch { } }
            catch (Exception e) { try { await Json(ctx, 500, new { error = e.Message }); } catch { } }
        }

        static bool IsSite(string u) =>
            u is { Length: < 500 } && Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Scheme == "https" && x.IsDefaultPort &&
            x.Host == "files.sp-mod.com" && (x.AbsolutePath.StartsWith("/mods/") || x.AbsolutePath.StartsWith("/addons/"));

        static string FileOf(string u) => Path.Combine(Dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(u))));

        internal static string TypeOf(byte[] b)
        {
            if (b.Length < 16) return null;
            if (b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G') return "image/png";
            if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
            if (b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8') return "image/gif";
            if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
            if (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p' && b[8] == 'a' && b[9] == 'v' && b[10] == 'i') return "image/avif";
            return null;
        }

        internal static async Task<byte[]> Body(HttpListenerRequest req)
        {
            using var ms = new MemoryStream();
            var buf = new byte[81920]; int n;
            while ((n = await req.InputStream.ReadAsync(buf)) > 0) { if (ms.Length + n > MaxBytes) return null; ms.Write(buf, 0, n); }
            return ms.ToArray();
        }

        internal static Task Json(HttpListenerContext c, int code, object o) => Send(c, code, JsonSerializer.SerializeToUtf8Bytes(o), "application/json; charset=utf-8", "no-store");

        internal static async Task Send(HttpListenerContext c, int code, byte[] b, string type, string cache)
        {
            var r = c.Response;
            r.StatusCode = code; r.ContentType = type; r.Headers["Cache-Control"] = cache; r.Headers["X-Content-Type-Options"] = "nosniff"; r.ContentLength64 = b.Length;
            await r.OutputStream.WriteAsync(b);
            r.OutputStream.Close();
        }
    }
}
