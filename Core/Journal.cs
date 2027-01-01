// ModStash 3.8.11
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System;

namespace SptModManager.Core;

internal class DirCleaner
{
	private readonly GameInfo _g;

	public DirCleaner(GameInfo g)
	{
		_g = g;
	}

	public void Clean(string dir)
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			_g.Root,
			Path.Combine(_g.Root, "BepInEx"),
			Path.Combine(_g.Root, "BepInEx", "plugins"),
			Path.Combine(_g.Root, "BepInEx", "patchers"),
			Path.Combine(_g.Root, "BepInEx", "config"),
			_g.ServerRoot,
			Path.Combine(_g.ServerRoot, "user"),
			Path.Combine(_g.ServerRoot, "user", "mods"),
			Path.Combine(_g.ServerRoot, "user", "patchers"),
			_g.ManagerDir,
			Path.Combine(_g.ManagerDir, "disabled"),
			Path.Combine(_g.Root, "BepInEx", "plugins.disabled"),
			Path.Combine(_g.Root, "BepInEx", "patchers.disabled"),
			Path.Combine(_g.ServerRoot, "user", "mods.disabled"),
			Path.Combine(_g.ServerRoot, "user", "patchers.disabled")
		};
		try
		{
			while (!string.IsNullOrEmpty(dir) && dir.StartsWith(_g.Root, StringComparison.OrdinalIgnoreCase) && !hashSet.Contains(dir.TrimEnd(Path.DirectorySeparatorChar)) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
			{
				Directory.Delete(dir);
				dir = Path.GetDirectoryName(dir);
			}
		}
		catch
		{
		}
	}
}

public class Step
{
	public StepKind Kind { get; set; }

	public string Path { get; set; }

	public string Backup { get; set; }

	public string From { get; set; }
}

public enum StepKind
{
	Created,
	Replaced,
	Removed,
	Moved
}

public class Transaction : IDisposable
{
	private readonly GameInfo _game;

	private readonly Store _store;

	public readonly TxInfo Info;

	private readonly HashSet<string> _touched = new HashSet<string>(Rel.Cmp);

	private bool _committed;

	private int _sinceSave;

	public static Func<bool> BackupsOn = () => true;

	public static string BackupsDir(GameInfo g)
	{
		return Path.Combine(g.ManagerDir, "backups");
	}

	public Transaction(GameInfo game, Store store, string title)
	{
		_game = game;
		_store = store;
		string text = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
		Info = new TxInfo
		{
			Id = text,
			Title = title,
			Time = DateTime.Now,
			StateBefore = store.Snapshot()
		};
		Info.Folder = Path.Combine(BackupsDir(game), text);
		Directory.CreateDirectory(Path.Combine(Info.Folder, "files"));
		Save();
	}

	private string BackupPath(string rel)
	{
		return Path.Combine(Info.Folder, "files", rel.Replace('/', Path.DirectorySeparatorChar));
	}

	public void Write(string rel, string sourceFile)
	{
		rel = Rel.Norm(rel);
		string text = _game.Abs(rel);
		Directory.CreateDirectory(Path.GetDirectoryName(text));
		if (File.Exists(text))
		{
			if (_touched.Add(rel))
			{
				MoveIntoBackup(rel, text);
				Info.Steps.Add(new Step
				{
					Kind = StepKind.Replaced,
					Path = rel,
					Backup = rel
				});
			}
			else
			{
				File.Delete(text);
			}
		}
		else if (_touched.Add(rel))
		{
			Info.Steps.Add(new Step
			{
				Kind = StepKind.Created,
				Path = rel
			});
		}
		File.Copy(sourceFile, text, overwrite: true);
		MaybeSave();
	}

	public void Delete(string rel)
	{
		rel = Rel.Norm(rel);
		string text = _game.Abs(rel);
		if (File.Exists(text))
		{
			if (_touched.Add(rel))
			{
				MoveIntoBackup(rel, text);
				Info.Steps.Add(new Step
				{
					Kind = StepKind.Removed,
					Path = rel,
					Backup = rel
				});
			}
			else
			{
				File.Delete(text);
			}
			CleanDirs(Path.GetDirectoryName(text));
			MaybeSave();
		}
	}

	public void Move(string fromRel, string toRel)
	{
		fromRel = Rel.Norm(fromRel);
		toRel = Rel.Norm(toRel);
		string text = _game.Abs(fromRel);
		string text2 = _game.Abs(toRel);
		if (File.Exists(text))
		{
			if (File.Exists(text2))
			{
				Delete(toRel);
			}
			Directory.CreateDirectory(Path.GetDirectoryName(text2));
			File.Move(text, text2);
			Info.Steps.Add(new Step
			{
				Kind = StepKind.Moved,
				From = fromRel,
				Path = toRel
			});
			CleanDirs(Path.GetDirectoryName(text));
			MaybeSave();
		}
	}

	private void MoveIntoBackup(string rel, string abs)
	{
		string text = BackupPath(rel);
		Directory.CreateDirectory(Path.GetDirectoryName(text));
		if (File.Exists(text))
		{
			File.Delete(text);
		}
		try
		{
			Info.BackupBytes += new FileInfo(abs).Length;
		}
		catch
		{
		}
		File.Move(abs, text);
	}

	public void CleanDirs(string dir)
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			_game.Root,
			Path.Combine(_game.Root, "BepInEx"),
			Path.Combine(_game.Root, "BepInEx", "plugins"),
			Path.Combine(_game.Root, "BepInEx", "patchers"),
			Path.Combine(_game.Root, "BepInEx", "config"),
			_game.ServerRoot,
			Path.Combine(_game.ServerRoot, "user"),
			Path.Combine(_game.ServerRoot, "user", "mods"),
			Path.Combine(_game.ServerRoot, "user", "patchers"),
			_game.ManagerDir,
			Path.Combine(_game.ManagerDir, "disabled"),
			Path.Combine(_game.Root, "BepInEx", "plugins.disabled"),
			Path.Combine(_game.Root, "BepInEx", "patchers.disabled"),
			Path.Combine(_game.ServerRoot, "user", "mods.disabled"),
			Path.Combine(_game.ServerRoot, "user", "patchers.disabled")
		};
		try
		{
			while (!string.IsNullOrEmpty(dir) && dir.StartsWith(_game.Root, StringComparison.OrdinalIgnoreCase) && !hashSet.Contains(dir.TrimEnd(Path.DirectorySeparatorChar)) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
			{
				Directory.Delete(dir);
				dir = Path.GetDirectoryName(dir);
			}
		}
		catch
		{
		}
	}

	private void MaybeSave()
	{
		if (++_sinceSave >= 200)
		{
			_sinceSave = 0;
			Save();
		}
	}

	private void Save()
	{
		try
		{
			File.WriteAllText(Path.Combine(Info.Folder, "journal.json"), JsonSerializer.Serialize(Info, Store.Json));
		}
		catch
		{
		}
	}

	public void Commit()
	{
		Info.Done = true;
		_committed = true;
		if (!BackupsOn())
		{
			try
			{
				string path = Path.Combine(Info.Folder, "files");
				if (Directory.Exists(path))
				{
					Directory.Delete(path, recursive: true);
				}
			}
			catch
			{
			}
			Info.NoBackup = true;
			Info.BackupBytes = 0L;
		}
		Save();
		if (!Info.Steps.Any())
		{
			_ = Info.BackupBytes;
		}
	}

	public void Dispose()
	{
		if (_committed)
		{
			return;
		}
		try
		{
			Rollback(_game, _store, Info);
		}
		catch
		{
		}
		try
		{
			Directory.Delete(Info.Folder, recursive: true);
		}
		catch
		{
		}
	}

	public static List<string> Rollback(GameInfo game, Store store, TxInfo tx)
	{
		List<string> list = new List<string>();
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		for (int num = tx.Steps.Count - 1; num >= 0; num--)
		{
			Step step = tx.Steps[num];
			string text = game.Abs(step.Path);
			try
			{
				switch (step.Kind)
				{
				case StepKind.Created:
					if (File.Exists(text))
					{
						File.Delete(text);
					}
					hashSet.Add(Path.GetDirectoryName(text));
					break;
				case StepKind.Replaced:
				case StepKind.Removed:
				{
					string text3 = Path.Combine(tx.Folder, "files", step.Backup.Replace('/', Path.DirectorySeparatorChar));
					if (!File.Exists(text3))
					{
						list.Add("Backup missing: " + step.Path);
						break;
					}
					Directory.CreateDirectory(Path.GetDirectoryName(text));
					if (File.Exists(text))
					{
						File.Delete(text);
					}
					File.Move(text3, text);
					break;
				}
				case StepKind.Moved:
				{
					string text2 = game.Abs(step.From);
					if (!File.Exists(text))
					{
						list.Add("Missing: " + step.Path);
						break;
					}
					Directory.CreateDirectory(Path.GetDirectoryName(text2));
					if (File.Exists(text2))
					{
						File.Delete(text2);
					}
					File.Move(text, text2);
					hashSet.Add(Path.GetDirectoryName(text));
					break;
				}
				}
			}
			catch (Exception ex)
			{
				list.Add(step.Path + ": " + ex.Message);
			}
		}
		if (tx.StateBefore != null)
		{
			store.Restore(tx.StateBefore);
		}
		DirCleaner dirCleaner = new DirCleaner(game);
		foreach (string item in hashSet.OrderByDescending((string x) => x.Length))
		{
			dirCleaner.Clean(item);
		}
		return list;
	}

	public static List<TxInfo> History(GameInfo game)
	{
		List<TxInfo> list = new List<TxInfo>();
		string path = BackupsDir(game);
		if (!Directory.Exists(path))
		{
			return list;
		}
		string[] directories = Directory.GetDirectories(path);
		foreach (string text in directories)
		{
			try
			{
				string path2 = Path.Combine(text, "journal.json");
				if (File.Exists(path2))
				{
					TxInfo txInfo = JsonSerializer.Deserialize<TxInfo>(File.ReadAllText(path2), Store.Json);
					txInfo.Folder = text;
					list.Add(txInfo);
				}
			}
			catch
			{
			}
		}
		return list.OrderByDescending((TxInfo t) => t.Time).ToList();
	}

	public static void MarkUndone(TxInfo tx)
	{
		tx.Undone = true;
		try
		{
			File.WriteAllText(Path.Combine(tx.Folder, "journal.json"), JsonSerializer.Serialize(tx, Store.Json));
		}
		catch
		{
		}
	}

	public static (int count, long bytes) BackupSize(GameInfo game)
	{
		string path = BackupsDir(game);
		if (!Directory.Exists(path))
		{
			return (count: 0, bytes: 0L);
		}
		long item = 0L;
		try
		{
			item = new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum((FileInfo f) => f.Length);
		}
		catch
		{
		}
		return (count: History(game).Count, bytes: item);
	}

	public static int DeleteAll(GameInfo game)
	{
		int num = 0;
		foreach (TxInfo item in History(game))
		{
			try
			{
				Directory.Delete(item.Folder, recursive: true);
				num++;
			}
			catch
			{
			}
		}
		return num;
	}

	public static void Prune(GameInfo game, int keep)
	{
		foreach (TxInfo item in History(game).Skip(Math.Max(1, keep)))
		{
			try
			{
				Directory.Delete(item.Folder, recursive: true);
			}
			catch
			{
			}
		}
	}
}

public class TxInfo
{
	public string Folder;

	public string Id { get; set; }

	public string Title { get; set; }

	public DateTime Time { get; set; }

	public bool Done { get; set; }

	public bool Undone { get; set; }

	public List<Step> Steps { get; set; } = new List<Step>();

	public string StateBefore { get; set; }

	public long BackupBytes { get; set; }

	public bool NoBackup { get; set; }

	public bool Undoable
	{
		get
		{
			if (NoBackup)
			{
				return !Steps.Any((Step s) => s.Kind == StepKind.Removed || s.Kind == StepKind.Replaced);
			}
			return true;
		}
	}

	public string Summary => $"{Enumerable.Count(Steps, (Step s) => s.Kind == StepKind.Created)} new, {Enumerable.Count(Steps, (Step s) => s.Kind == StepKind.Replaced)} replaced, {Enumerable.Count(Steps, (Step s) => s.Kind == StepKind.Removed)} removed, {Enumerable.Count(Steps, (Step s) => s.Kind == StepKind.Moved)} moved";
}
