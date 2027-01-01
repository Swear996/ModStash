// ModStash 3.8.11
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using SptModManager.Core;

namespace SptModManager.App;

internal static class Program
{
	public static string AppData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SPTModManager");

	public static string SettingsFile => Path.Combine(AppData, "settings.json");

	public static string LogFile => Path.Combine(AppData, "manager.log");

	[STAThread]
	private static void Main()
	{
		Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
		Application.ThreadException += (object s, ThreadExceptionEventArgs e) =>
		{
			Crash(e.Exception);
		};
		AppDomain.CurrentDomain.UnhandledException += (object s, UnhandledExceptionEventArgs e) =>
		{
			Crash(e.ExceptionObject as Exception);
		};
		ApplicationConfiguration.Initialize();
		string[] commandLineArgs = Environment.GetCommandLineArgs();
		int num = Array.IndexOf(commandLineArgs, "--wait-pid");
		if (num > 0 && num + 1 < commandLineArgs.Length && int.TryParse(commandLineArgs[num + 1], out var result))
		{
			try
			{
				using Process process = Process.GetProcessById(result);
				process.WaitForExit(15000);
			}
			catch
			{
			}
		}
		SupportPackage.AppLogFile = LogFile;
		HostForm form = new HostForm(LoadSettings());
		SelfUpdate.Restart = (string exe) =>
		{
			Process.Start(new ProcessStartInfo(exe, $"--wait-pid {Environment.ProcessId}")
			{
				UseShellExecute = false
			});
			form.BeginInvoke(Application.Exit);
		};
		Application.Run(form);
	}

	public static void Crash(Exception e)
	{
		WriteLog("ERROR: " + e);
		MessageBox.Show("Unexpected error:\n\n" + e?.Message + "\n\nDetails are in:\n" + LogFile, "ModStash", MessageBoxButtons.OK, MessageBoxIcon.Hand);
	}

	public static void WriteLog(string line)
	{
		try
		{
			Directory.CreateDirectory(AppData);
			File.AppendAllText(LogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}{Environment.NewLine}");
		}
		catch
		{
		}
	}

	public static Settings LoadSettings()
	{
		try
		{
			if (File.Exists(SettingsFile))
			{
				return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) ?? new Settings();
			}
		}
		catch
		{
		}
		return new Settings();
	}

	public static void SaveSettings(Settings s)
	{
		try
		{
			Directory.CreateDirectory(AppData);
			File.WriteAllText(SettingsFile, JsonSerializer.Serialize(s, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		catch
		{
		}
	}

	public static string FindGame(Settings s)
	{
		if (GameInfo.LooksLikeGame(s.GamePath))
		{
			return s.GamePath;
		}
		for (DirectoryInfo directoryInfo = new DirectoryInfo(AppContext.BaseDirectory); directoryInfo != null; directoryInfo = directoryInfo.Parent)
		{
			if (GameInfo.LooksLikeGame(directoryInfo.FullName))
			{
				return directoryInfo.FullName;
			}
		}
		foreach (DriveInfo item in from d in DriveInfo.GetDrives()
			where d.DriveType == DriveType.Fixed && d.IsReady
			select d)
		{
			string[] array = new string[5] { "My Games", "Games", "SPT", "SPTarkov", "" };
			foreach (string text in array)
			{
				try
				{
					string text2 = Path.Combine(item.RootDirectory.FullName, text);
					if (!Directory.Exists(text2))
					{
						continue;
					}
					if (GameInfo.LooksLikeGame(text2))
					{
						return text2;
					}
					string[] directories = Directory.GetDirectories(text2);
					foreach (string text3 in directories)
					{
						string fileName = Path.GetFileName(text3);
						if ((!(text == "") || fileName.Contains("Tarkov", StringComparison.OrdinalIgnoreCase) || fileName.Contains("SPT", StringComparison.OrdinalIgnoreCase)) && GameInfo.LooksLikeGame(text3))
						{
							return text3;
						}
					}
				}
				catch
				{
				}
			}
		}
		return null;
	}
}
