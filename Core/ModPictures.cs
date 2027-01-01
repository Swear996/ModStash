// ModStash 3.8.12
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SptModManager.Core
{
    /// <summary>
    /// Pictures the user picked for installed mods, mostly mods that are not on sp-mod.com.
    /// They are kept per mod GUID in SPTModManager\mod-pictures in the game folder, so they survive updates of the mod.
    /// </summary>
    public static class ModPictures
    {
        const int MaxBytes = 3 * 1024 * 1024;

        static string Dir(GameInfo g) => Path.Combine(g.ManagerDir, "mod-pictures");

        static string Safe(string s) => Regex.Replace(s ?? "", @"[^A-Za-z0-9._-]", "_").Trim('.', '_');

        static IEnumerable<string> Names(InstalledEntry e) => e.Guids.Append(e.Key).Select(Safe).Where(n => n.Length is > 0 and < 150).Distinct(StringComparer.OrdinalIgnoreCase);

        /// <summary>All own pictures: file name without ending to full path.</summary>
        public static Dictionary<string, string> All(GameInfo g)
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try { if (g != null && Directory.Exists(Dir(g))) foreach (string f in Directory.EnumerateFiles(Dir(g))) if (!f.EndsWith(".tmp")) found[Path.GetFileNameWithoutExtension(f)] = f; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return found;
        }

        /// <summary>Address of the mod's own picture, or null. The page adds its token.</summary>
        public static string UrlOf(InstalledEntry e, Dictionary<string, string> all)
        {
            foreach (string n in Names(e))
                if (all.TryGetValue(n, out string f)) return "/api/modpic?n=" + Uri.EscapeDataString(n) + "&v=" + File.GetLastWriteTimeUtc(f).Ticks;
            return null;
        }

        /// <summary>Returns null when the request is not about own pictures.</summary>
        public static Task TryHandle(HttpListenerContext ctx, string token, GameInfo game, Func<string, InstalledEntry> find)
        {
            if (ctx.Request.Url?.AbsolutePath != "/api/modpic") return null;
            return Task.Run(() => Run(ctx, token, game, find));
        }

        static async Task Run(HttpListenerContext ctx, string token, GameInfo game, Func<string, InstalledEntry> find)
        {
            try
            {
                var req = ctx.Request;
                bool read = req.HttpMethod == "GET";
                if (req.Headers["X-Token"] != token && !(read && req.QueryString["t"] == token)) { await SitePictures.Json(ctx, 403, new { error = "forbidden" }); return; }
                if (game == null) { await SitePictures.Json(ctx, 400, new { error = "Choose your SPT game folder first." }); return; }
                if (read)
                {
                    byte[] pic = All(game).TryGetValue(req.QueryString["n"] ?? "", out string f) ? await File.ReadAllBytesAsync(f) : null;
                    string t = pic == null ? null : SitePictures.TypeOf(pic);
                    if (t == null) await SitePictures.Json(ctx, 404, new { error = "no picture" });
                    else await SitePictures.Send(ctx, 200, pic, t, "private, max-age=86400");
                    return;
                }
                InstalledEntry e = find(req.QueryString["key"]);
                if (e == null || e.Core) { await SitePictures.Json(ctx, 404, new { error = "This mod is not installed any more." }); return; }
                if (req.HttpMethod == "DELETE") { Remove(e, game); await SitePictures.Json(ctx, 200, new { ok = true }); return; }
                byte[] body = await SitePictures.Body(req);
                if (body == null) { await SitePictures.Json(ctx, 413, new { error = "The picture is too big (3 MB at most)." }); return; }
                string type = SitePictures.TypeOf(body);
                if (type == null) { await SitePictures.Json(ctx, 400, new { error = "This is not a picture ModStash can show (PNG, JPG, WEBP, GIF or AVIF)." }); return; }
                Directory.CreateDirectory(Dir(game));
                string name = Names(e).First(), tmp = Path.Combine(Dir(game), Guid.NewGuid().ToString("N") + ".tmp");
                await File.WriteAllBytesAsync(tmp, body);
                Remove(e, game);
                File.Move(tmp, Path.Combine(Dir(game), name + "." + type["image/".Length..].Replace("jpeg", "jpg")), true);
                await SitePictures.Json(ctx, 200, new { ok = true });
            }
            catch (Exception x) { try { await SitePictures.Json(ctx, 500, new { error = x.Message }); } catch { } }
        }

        static void Remove(InstalledEntry e, GameInfo game)
        {
            var all = All(game);
            foreach (string n in Names(e)) if (all.TryGetValue(n, out string f)) File.Delete(f);
        }
    }
}
