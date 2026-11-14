using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SptModManager.Core
{
    /// <summary>A mod the manager knows the files of (installed through it, or taken over the first time it was changed).</summary>
    public class ManagedMod
    {
        public string Key { get; set; }                 // stable id: "spmod:791" or "local:<path>"
        public int ModId { get; set; }                  // sp-mod.com id, 0 = unknown
        public string Guid { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Source { get; set; }              // "sp-mod.com", "Datei", "lokal"
        public List<string> Files { get; set; } = new List<string>();   // relative to the game folder ('/')
        public List<string> Roots { get; set; } = new List<string>();   // the mod folders it owns, e.g. BepInEx/plugins/SAIN
        public bool Enabled { get; set; } = true;
        public DateTime InstalledAt { get; set; } = DateTime.Now;
        public List<string> Dependencies { get; set; } = new List<string>(); // guids
    }

    public class StoreData
    {
        public int Format { get; set; } = 1;
        public List<ManagedMod> Mods { get; set; } = new List<ManagedMod>();
    }

    /// <summary>SPTModManager/state.json inside the game folder.</summary>
    public class Store
    {
        public static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true, PropertyNameCaseInsensitive = true };
        private readonly string _path;
        public StoreData Data { get; private set; } = new StoreData();

        public Store(GameInfo game)
        {
            _path = Path.Combine(game.ManagerDir, "state.json");
            Load();
        }

        public string FilePath => _path;

        public void Load()
        {
            try { if (File.Exists(_path)) Data = JsonSerializer.Deserialize<StoreData>(File.ReadAllText(_path), Json) ?? new StoreData(); }
            catch { Data = new StoreData(); }
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Json));
            if (File.Exists(_path)) File.Replace(tmp, _path, null); else File.Move(tmp, _path);
        }

        public string Snapshot() => JsonSerializer.Serialize(Data, Json);
        public void Restore(string json) { Data = JsonSerializer.Deserialize<StoreData>(json, Json) ?? new StoreData(); Save(); }

        public ManagedMod Find(string key) => Data.Mods.FirstOrDefault(m => m.Key == key);
        public ManagedMod ByGuid(string guid) => guid == null ? null : Data.Mods.FirstOrDefault(m => string.Equals(m.Guid, guid, StringComparison.OrdinalIgnoreCase));
        public ManagedMod ByModId(int id) => id <= 0 ? null : Data.Mods.FirstOrDefault(m => m.ModId == id);

        /// <summary>The managed mod that owns this file (if any).</summary>
        public ManagedMod Owner(string rel)
        {
            rel = Rel.Norm(rel);
            return Data.Mods.FirstOrDefault(m => m.Files.Contains(rel, Rel.Cmp));
        }
    }
}
