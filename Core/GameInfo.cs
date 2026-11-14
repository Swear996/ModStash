using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SptModManager.Core
{
    /// <summary>Where the game, BepInEx and the SPT server live, and which SPT version is installed.</summary>
    public class GameInfo
    {
        public string Root;            // folder with EscapeFromTarkov.exe
        public string ServerRel;       // server folder relative to Root: "SPT", "SPT_Runtime" or "" (old layout)
        public string SptVersion;      // e.g. 4.1.6
        public string SptVersionSource;

        public string ServerRoot => string.IsNullOrEmpty(ServerRel) ? Root : Path.Combine(Root, ServerRel);
        public string ServerModsRel => Rel.Combine(ServerRel, "user/mods");
        public string ServerPatchersRel => Rel.Combine(ServerRel, "user/patchers");
        public string Abs(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
        public string ManagerDir => Path.Combine(Root, "SPTModManager");

        public static bool LooksLikeGame(string dir)
            => !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "EscapeFromTarkov.exe"));

        public static GameInfo Detect(string root, string manualSptVersion = null)
        {
            var g = new GameInfo { Root = Path.GetFullPath(root) };
            g.ServerRel = FindServer(g.Root);
            if (!string.IsNullOrWhiteSpace(manualSptVersion)) { g.SptVersion = manualSptVersion.Trim(); g.SptVersionSource = "manual"; }
            else DetectVersion(g);
            return g;
        }

        private static string FindServer(string root)
        {
            // folders that hold the server and its user/mods, most specific first
            foreach (var cand in new[] { "SPT", "SPT_Runtime", "SPT_Server", "Server" })
            {
                var d = Path.Combine(root, cand);
                if (Directory.Exists(Path.Combine(d, "user", "mods")) || File.Exists(Path.Combine(d, "SPT.Server.exe")) || Directory.Exists(Path.Combine(d, "SPT_Data")))
                    return cand;
            }
            foreach (var d in SafeDirs(root))
            {
                if (File.Exists(Path.Combine(d, "SPT.Server.exe")) || Directory.Exists(Path.Combine(d, "SPT_Data")))
                    return Path.GetFileName(d);
            }
            if (Directory.Exists(Path.Combine(root, "user", "mods")) || File.Exists(Path.Combine(root, "SPT.Server.exe"))) return "";
            return "SPT"; // SPT 4 default
        }

        private static IEnumerable<string> SafeDirs(string d)
        {
            try { return Directory.GetDirectories(d); } catch { return Array.Empty<string>(); }
        }

        private static readonly Regex VerRx = new Regex(@"(?<!\d)([34]\.\d{1,2}\.\d{1,2})(?!\d)", RegexOptions.Compiled);

        private static void DetectVersion(GameInfo g)
        {
            // 1) server config (SPT_Data/configs/core.json -> sptVersion)
            foreach (var p in new[] { Path.Combine(g.ServerRoot, "SPT_Data", "configs", "core.json"), Path.Combine(g.ServerRoot, "SPT_Data", "Server", "configs", "core.json") })
            {
                try
                {
                    if (!File.Exists(p)) continue;
                    using var doc = JsonDocument.Parse(File.ReadAllText(p), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (doc.RootElement.TryGetProperty("sptVersion", out var v) && VerRx.Match(v.GetString() ?? "") is { Success: true } m)
                    { g.SptVersion = m.Groups[1].Value; g.SptVersionSource = "core.json"; return; }
                }
                catch { }
            }
            // 2) the BepInEx log: "SPT 4.1.6 - 731d7a"
            try
            {
                var log = Path.Combine(g.Root, "BepInEx", "LogOutput.log");
                if (File.Exists(log))
                {
                    using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs);
                    for (int i = 0; i < 4000; i++)
                    {
                        var line = sr.ReadLine();
                        if (line == null) break;
                        if (!line.Contains("SPT", StringComparison.OrdinalIgnoreCase)) continue;
                        var m = Regex.Match(line, @"SPT[^\d]{0,12}([34]\.\d{1,2}\.\d{1,2})");
                        if (m.Success) { g.SptVersion = m.Groups[1].Value; g.SptVersionSource = "BepInEx log"; return; }
                    }
                }
            }
            catch { }
            // 3) the SPT client plugin's file version
            foreach (var p in new[] { Path.Combine(g.Root, "BepInEx", "plugins", "spt", "spt-core.dll"), Path.Combine(g.Root, "BepInEx", "plugins", "spt", "spt-common.dll") })
            {
                try
                {
                    if (!File.Exists(p)) continue;
                    var info = DllInspector.Inspect(p);
                    var v = info.Plugins.FirstOrDefault()?.Version ?? info.AssemblyVersion;
                    if (v != null && VerRx.Match(v) is { Success: true } m) { g.SptVersion = m.Groups[1].Value; g.SptVersionSource = "spt-core.dll"; return; }
                }
                catch { }
            }
        }
    }

    /// <summary>Relative paths inside the game folder, always with '/'.</summary>
    public static class Rel
    {
        public static string Norm(string p) => (p ?? "").Replace('\\', '/').Trim('/');
        public static string Combine(params string[] parts) => string.Join("/", parts.Select(Norm).Where(s => s.Length > 0));
        public static string First(string p) { p = Norm(p); int i = p.IndexOf('/'); return i < 0 ? p : p.Substring(0, i); }
        public static string Rest(string p) { p = Norm(p); int i = p.IndexOf('/'); return i < 0 ? "" : p.Substring(i + 1); }
        public static bool Under(string p, string dir) { p = Norm(p); dir = Norm(dir); return dir.Length == 0 || p.Equals(dir, StringComparison.OrdinalIgnoreCase) || p.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase); }
        public static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;
    }
}
