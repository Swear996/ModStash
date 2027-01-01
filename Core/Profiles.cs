// ModStash 3.8.12
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System;

namespace SptModManager.Core;

public class Profile
{
	public string Name { get; set; }

	public DateTime Created { get; set; }

	public DateTime Updated { get; set; }

	public List<ProfileMod> Mods { get; set; } = new List<ProfileMod>();
}

public class ProfileMod
{
	public string Name { get; set; }

	public List<string> Ids { get; set; } = new List<string>();

	public bool On { get; set; }
}

public class ProfilePreview
{
	public List<(InstalledEntry e, bool on)> Changes = new List<(InstalledEntry, bool)>();

	public List<string> Missing = new List<string>();

	public List<string> NotInProfile = new List<string>();
}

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
		try
		{
			if (File.Exists(_file))
			{
				Items = JsonSerializer.Deserialize<List<Profile>>(File.ReadAllText(_file)) ?? new List<Profile>();
			}
		}
		catch
		{
			Items = new List<Profile>();
		}
	}

	public void Save()
	{
		Directory.CreateDirectory(Path.GetDirectoryName(_file));
		string text = _file + ".tmp";
		File.WriteAllText(text, JsonSerializer.Serialize(Items, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		File.Move(text, _file, overwrite: true);
	}

	public Profile Get(string name)
	{
		return Items.FirstOrDefault((Profile p) => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
	}

	public static List<string> Ids(InstalledEntry e)
	{
		return e.Guids.Select((string g) => "g:" + g.ToLowerInvariant()).Concat(e.Roots.Select((string r) => "r:" + Rel.Norm(r).ToLowerInvariant())).Distinct()
			.ToList();
	}

	public Profile Snapshot(string name, IEnumerable<InstalledEntry> entries)
	{
		Profile profile = Get(name) ?? new Profile
		{
			Name = name.Trim(),
			Created = DateTime.Now
		};
		profile.Updated = DateTime.Now;
		profile.Mods = (from e in entries
			where !e.Core
			select new ProfileMod
			{
				Name = e.Name,
				Ids = Ids(e),
				On = e.Enabled
			}).ToList();
		if (!Items.Contains(profile))
		{
			Items.Add(profile);
		}
		Save();
		return profile;
	}

	public ProfilePreview Preview(Profile p, IEnumerable<InstalledEntry> entries)
	{
		ProfilePreview profilePreview = new ProfilePreview();
		List<InstalledEntry> list = entries.Where((InstalledEntry e) => !e.Core).ToList();
		HashSet<ProfileMod> matched = new HashSet<ProfileMod>();
		Dictionary<InstalledEntry, ProfileMod> pairs = new Dictionary<InstalledEntry, ProfileMod>();
		string[] array = new string[2] { "r:", "g:" };
		foreach (string pass in array)
		{
			foreach (InstalledEntry item in list.Where((InstalledEntry e) => !pairs.ContainsKey(e)))
			{
				List<string> ids = (from i in Ids(item)
					where i.StartsWith(pass)
					select i).ToList();
				ProfileMod profileMod = p.Mods.FirstOrDefault((ProfileMod m) => !matched.Contains(m) && m.Ids.Any(ids.Contains));
				if (profileMod != null)
				{
					matched.Add(profileMod);
					pairs[item] = profileMod;
				}
			}
		}
		foreach (InstalledEntry item2 in list)
		{
			if (!pairs.TryGetValue(item2, out var value))
			{
				profilePreview.NotInProfile.Add(item2.Name);
			}
			else if (value.On != item2.Enabled)
			{
				profilePreview.Changes.Add((item2, value.On));
			}
		}
		profilePreview.Missing = (from m in p.Mods
			where m.On && !matched.Contains(m)
			select m.Name).ToList();
		return profilePreview;
	}
}
