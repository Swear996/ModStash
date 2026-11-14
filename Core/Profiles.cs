using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SptModManager.Core
{
    public class ProfileMod
    {
        public string Name { get; set; }
        public List<string> Ids { get; set; } = new List<string>();   // "g:<guid>" and "r:<folder>" – any match counts
        public bool On { get; set; }
    }

    public class Profile
    {
        public string Name { get; set; }
        public DateTime Created { get; set; }
        public DateTime Updated { get; set; }
        public List<ProfileMod> Mods { get; set; } = new List<ProfileMod>();
    }

    public class ProfilePreview
    {
        public List<(InstalledEntry e, bool on)> Changes = new List<(InstalledEntry, bool)>();
        public List<string> Missing = new List<string>();    // in the profile, not installed any more
        public List<string> NotInProfile = new List<string>(); // installed later – left as they are
    }

    /// <summary>Mod combinations: which mods are on and off. Stored in SPTModManager\profiles.json in the game folder.
    /// Mods are recognised by GUID or folder, so they still match after an update.</summary>
    public class ProfileStore
    {
        private readonly string _file;
        public List<Profile> Items { get; private set; } = new List<Profile>();

        public ProfileStore(GameInfo g)
        {
            _file = Path.Combine(g.ManagerDir, "profiles.json");
            Load();
        }

        public void Load()
        {
            try { if (File.Exists(_file)) Items = JsonSerializer.Deserialize<List<Profile>>(File.ReadAllText(_file)) ?? new List<Profile>(); }
            catch { Items = new List<Profile>(); }
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Items, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _file, true);
        }

        public Profile Get(string name) => Items.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        public static List<string> Ids(InstalledEntry e)
            => e.Guids.Select(g => "g:" + g.ToLowerInvariant()).Concat(e.Roots.Select(r => "r:" + Rel.Norm(r).ToLowerInvariant())).Distinct().ToList();

        public Profile Snapshot(string name, IEnumerable<InstalledEntry> entries)
        {
            var p = Get(name) ?? new Profile { Name = name.Trim(), Created = DateTime.Now };
            p.Updated = DateTime.Now;
            p.Mods = entries.Where(e => !e.Core).Select(e => new ProfileMod { Name = e.Name, Ids = Ids(e), On = e.Enabled }).ToList();
            if (!Items.Contains(p)) Items.Add(p);
            Save();
            return p;
        }

        public ProfilePreview Preview(Profile p, IEnumerable<InstalledEntry> entries)
        {
            var res = new ProfilePreview();
            var list = entries.Where(e => !e.Core).ToList();
            var matched = new HashSet<ProfileMod>();
            var pairs = new Dictionary<InstalledEntry, ProfileMod>();
            // folders first (exact), then GUIDs – one profile entry per installed mod, so duplicates don't steal each other's state
            foreach (var pass in new[] { "r:", "g:" })
                foreach (var e in list.Where(e => !pairs.ContainsKey(e)))
                {
                    var ids = Ids(e).Where(i => i.StartsWith(pass)).ToList();
                    var pm = p.Mods.FirstOrDefault(m => !matched.Contains(m) && m.Ids.Any(ids.Contains));
                    if (pm == null) continue;
                    matched.Add(pm); pairs[e] = pm;
                }
            foreach (var e in list)
            {
                if (!pairs.TryGetValue(e, out var pm)) { res.NotInProfile.Add(e.Name); continue; }
                if (pm.On != e.Enabled) res.Changes.Add((e, pm.On));
            }
            res.Missing = p.Mods.Where(m => m.On && !matched.Contains(m)).Select(m => m.Name).ToList();
            return res;
        }
    }
}
