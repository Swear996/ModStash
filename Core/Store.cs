// ModStash 3.8.12
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System;

namespace SptModManager.Core;

public class Store
{
	public static readonly JsonSerializerOptions Json = new JsonSerializerOptions
	{
		WriteIndented = true,
		PropertyNameCaseInsensitive = true
	};

	private readonly string _path;

	public StoreData Data { get; private set; } = new StoreData();

	public string FilePath => _path;

	public Store(GameInfo game)
	{
		_path = Path.Combine(game.ManagerDir, "state.json");
		Load();
	}

	public void Load()
	{
		try
		{
			if (File.Exists(_path))
			{
				Data = JsonSerializer.Deserialize<StoreData>(File.ReadAllText(_path), Json) ?? new StoreData();
			}
		}
		catch
		{
			Data = new StoreData();
		}
	}

	public void Save()
	{
		Directory.CreateDirectory(Path.GetDirectoryName(_path));
		string text = _path + ".tmp";
		File.WriteAllText(text, JsonSerializer.Serialize(Data, Json));
		if (File.Exists(_path))
		{
			File.Replace(text, _path, null);
		}
		else
		{
			File.Move(text, _path);
		}
	}

	public string Snapshot()
	{
		return JsonSerializer.Serialize(Data, Json);
	}

	public void Restore(string json)
	{
		Data = JsonSerializer.Deserialize<StoreData>(json, Json) ?? new StoreData();
		Save();
	}

	public ManagedMod Find(string key)
	{
		return Data.Mods.FirstOrDefault((ManagedMod m) => m.Key == key);
	}

	public ManagedMod ByGuid(string guid)
	{
		if (guid != null)
		{
			return Data.Mods.FirstOrDefault((ManagedMod m) => string.Equals(m.Guid, guid, StringComparison.OrdinalIgnoreCase));
		}
		return null;
	}

	public ManagedMod ByModId(int id)
	{
		if (id > 0)
		{
			return Data.Mods.FirstOrDefault((ManagedMod m) => m.ModId == id);
		}
		return null;
	}

	public ManagedMod Owner(string rel)
	{
		rel = Rel.Norm(rel);
		return Data.Mods.FirstOrDefault((ManagedMod m) => m.Files.Contains(rel, Rel.Cmp));
	}
}

public class ManagedMod
{
	public string Key { get; set; }

	public int ModId { get; set; }

	public string Guid { get; set; }

	public string Name { get; set; }

	public string Version { get; set; }

	public string Source { get; set; }

	public List<string> Files { get; set; } = new List<string>();

	public List<string> Roots { get; set; } = new List<string>();

	public bool Enabled { get; set; } = true;

	public DateTime InstalledAt { get; set; } = DateTime.Now;

	public List<string> Dependencies { get; set; } = new List<string>();

	public Dictionary<string, string> Shipped { get; set; } = new Dictionary<string, string>();
}

public class StoreData
{
	public int Format { get; set; } = 1;

	public List<ManagedMod> Mods { get; set; } = new List<ManagedMod>();
}
