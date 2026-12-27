using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace SptModManager.Core;

public sealed class CloudService : IDisposable
{
	private sealed class Tunnel
	{
		private Process _p;

		private string _exe;

		private string _args;

		private volatile bool _wanted;

		private int _fails;

		private Action<string> _log = (string _) =>
		{
		};

		public bool IsOpen
		{
			get
			{
				Process p = _p;
				if (p != null)
				{
					return !HasExited(p);
				}
				return false;
			}
		}

		public event Action<string> Changed;

		public void Open(string exe, string args, Action<string> log)
		{
			Close();
			_log = log ?? ((Action<string>)((string _) =>
			{
			}));
			_exe = exe;
			_args = args;
			_wanted = true;
			_fails = 0;
			Launch();
		}

		private void Launch()
		{
			try
			{
				ProcessStartInfo startInfo = new ProcessStartInfo(_exe, _args)
				{
					UseShellExecute = false,
					CreateNoWindow = true,
					RedirectStandardInput = true,
					RedirectStandardError = true,
					RedirectStandardOutput = true
				};
				Process p = new Process
				{
					StartInfo = startInfo,
					EnableRaisingEvents = true
				};
				DateTime started = DateTime.Now;
				p.ErrorDataReceived += (object s, DataReceivedEventArgs e) =>
				{
					if (!string.IsNullOrWhiteSpace(e.Data))
					{
						_log("tunnel: " + e.Data);
					}
				};
				p.Exited += (object? s, EventArgs e) =>
				{
					if (_wanted && p == _p)
					{
						if ((DateTime.Now - started).TotalMinutes > 2.0)
						{
							_fails = 0;
						}
						if (++_fails > 6)
						{
							_wanted = false;
							Changed?.Invoke("Tunnel closed and could not reconnect - click Play again.");
						}
						else
						{
							Changed?.Invoke($"Tunnel dropped - reconnecting ({_fails}/6)...");
							Task.Delay(TimeSpan.FromSeconds(Math.Min(20, 3 * _fails))).ContinueWith((Task _) =>
							{
								if (_wanted)
								{
									Launch();
								}
							});
						}
					}
				};
				p.Start();
				p.BeginErrorReadLine();
				p.BeginOutputReadLine();
				_p = p;
			}
			catch (Exception ex)
			{
				Changed?.Invoke("Could not open the tunnel: " + ex.Message);
			}
		}

		public void Close()
		{
			_wanted = false;
			Process p = _p;
			_p = null;
			try
			{
				if (p != null && !HasExited(p))
				{
					p.Kill(entireProcessTree: true);
				}
			}
			catch
			{
			}
		}
	}

	private sealed class LogStream
	{
		private Process _p;

		private readonly ConcurrentQueue<string> _q = new ConcurrentQueue<string>();

		private DateTime _lastRead = DateTime.Now;

		public string Source { get; private set; }

		public bool Running
		{
			get
			{
				Process p = _p;
				if (p != null)
				{
					return !HasExited(p);
				}
				return false;
			}
		}

		public void Start(string source, string ip, string user, string key)
		{
			Stop();
			string result;
			while (_q.TryDequeue(out result))
			{
			}
			Source = source;
			_lastRead = DateTime.Now;
			string text = ((source == "headless") ? "sudo docker logs -f --tail 400 fika-headless 2>&1" : "sudo journalctl -u spt-server -f -n 400 -o cat --no-pager");
			ProcessStartInfo processStartInfo = new ProcessStartInfo("ssh")
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8
			};
			string[] array = new string[16]
			{
				"-i",
				key,
				"-o",
				"StrictHostKeyChecking=no",
				"-o",
				"UserKnownHostsFile=NUL",
				"-o",
				"BatchMode=yes",
				"-o",
				"LogLevel=ERROR",
				"-o",
				"ServerAliveInterval=20",
				"-o",
				"ConnectTimeout=10",
				user + "@" + ip,
				text
			};
			foreach (string item in array)
			{
				processStartInfo.ArgumentList.Add(item);
			}
			Process p = new Process
			{
				StartInfo = processStartInfo,
				EnableRaisingEvents = true
			};
			p.OutputDataReceived += (object s, DataReceivedEventArgs e) =>
			{
				if (e.Data != null)
				{
					Enq(e.Data);
				}
			};
			p.ErrorDataReceived += (object s, DataReceivedEventArgs e) =>
			{
				if (!string.IsNullOrWhiteSpace(e.Data))
				{
					Enq("\u001b[31m" + e.Data);
				}
			};
			p.Start();
			p.StandardInput.Close();
			p.BeginOutputReadLine();
			p.BeginErrorReadLine();
			_p = p;
			Task.Run(async () =>
			{
				while (_p == p && !HasExited(p))
				{
					await Task.Delay(5000);
					if (DateTime.Now - _lastRead > TimeSpan.FromSeconds(30L) && _p == p)
					{
						Stop();
						break;
					}
				}
			});
		}

		private void Enq(string l)
		{
			_q.Enqueue(l);
			string result;
			while (_q.Count > 20000 && _q.TryDequeue(out result))
			{
			}
		}

		public List<string> Drain(int max = 3000)
		{
			_lastRead = DateTime.Now;
			List<string> list = new List<string>();
			string result;
			while (list.Count < max && _q.TryDequeue(out result))
			{
				list.Add(result);
			}
			return list;
		}

		public void Stop()
		{
			Process p = _p;
			_p = null;
			try
			{
				if (p != null && !HasExited(p))
				{
					p.Kill(entireProcessTree: true);
				}
			}
			catch
			{
			}
		}
	}

	public const string ScriptsVersion = "1.1.16";

	private readonly Settings _settings;

	private readonly Action<string> _log;

	private readonly Action _save;

	public static readonly string[] Keys = new string[12]
	{
		"Project", "Account", "ProfileId", "GamePath", "LocalHeadless", "Machine", "Zone", "SshKeyFile", "SptPort", "UploadLimitMbit",
		"IdleMinutes", "DiskGB"
	};

	private static readonly string[] NumberKeys = new string[4] { "SptPort", "UploadLimitMbit", "IdleMinutes", "DiskGB" };

	private static readonly Regex CfgLine = new Regex("^\\s*\\$(\\w+)\\s*=\\s*(.*?)\\s*(#.*)?$");

	private readonly List<(long Seq, string Text)> _out = new List<(long, string)>();

	private long _seq;

	private Process _p;

	private readonly Stopwatch _clock = new Stopwatch();

	private static readonly HashSet<string> Actions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"play", "stop", "update", "syncconfigs", "restart", "files", "log", "getlogs", "backup", "tocloud",
		"tolocal", "create", "upload", "growdisk", "sshkey", "switchserver", "speedtest", "conncheck", "verify"
	};

	private static readonly HashSet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "-LimitMbit", "-SizeGB", "-AllowGrow", "-NewProject", "-NewAccount" };

	private JsonObject _status;

	private string _statusErr;

	private DateTime _statusAt = DateTime.MinValue;

	private int _statusBusy;

	private readonly Tunnel _tunnel = new Tunnel();

	private readonly LogStream _console = new LogStream();

	public string Home => null;

	public string ConfigPath
	{
		get
		{
			if (Home != null)
			{
				return Path.Combine(Home, "tarkov-cloud.config.ps1");
			}
			return null;
		}
	}

	public string ScriptPath
	{
		get
		{
			if (Home != null)
			{
				return Path.Combine(Home, "TarkovCloud.ps1");
			}
			return null;
		}
	}

	public bool Ready
	{
		get
		{
			if (Home != null)
			{
				return File.Exists(ConfigPath);
			}
			return false;
		}
	}

	public bool ServerInCloud
	{
		get
		{
			if (Home != null)
			{
				return File.Exists(Path.Combine(Home, "server-in-cloud.flag"));
			}
			return false;
		}
	}

	public bool TunnelOpen => _tunnel.IsOpen;

	public bool Busy
	{
		get
		{
			if (_p != null)
			{
				return !HasExited(_p);
			}
			return false;
		}
	}

	public string Title { get; private set; }

	public string Action { get; private set; }

	public int? LastExit { get; private set; }

	public string LastAction { get; private set; }

	public bool VmRunning => _status?["vm"]?.ToString() == "RUNNING";

	public event Action<string, int> Finished;

	public CloudService(Settings settings, Action<string> log, Action save)
	{
		_settings = settings;
		_log = log ?? ((Action<string>)((string _) =>
		{
		}));
		_save = save ?? ((Action)(() =>
		{
		}));
		_tunnel.Changed += (string msg) =>
		{
			if (msg != null)
			{
				Add("##Yellow## " + msg);
			}
		};
	}

	public static bool LooksLikeCloudFolder(string dir)
	{
		if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
		{
			return File.Exists(Path.Combine(dir, "tarkov-cloud.config.ps1"));
		}
		return false;
	}

	public void AutoDetect(string gameRoot)
	{
		if (_settings.CloudFolder != null)
		{
			_settings.CloudFolder = null;
			_save();
		}
	}

	public void UseFolder(string dir, string gameRoot)
	{
		if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
		{
			throw new InvalidOperationException("That folder does not exist.");
		}
		if (Busy)
		{
			throw new InvalidOperationException("Wait until \"" + Title + "\" has finished.");
		}
		bool flag = LooksLikeCloudFolder(dir);
		if (!flag && Directory.EnumerateFileSystemEntries(dir).Any() && !Directory.Exists(Path.Combine(dir, "HeadlessGame")))
		{
			throw new InvalidOperationException("That folder is not empty and has no tarkov-cloud.config.ps1. Pick your TarkovCloud folder (e.g. D:\\TarkovCloud-GC) or a new empty folder.");
		}
		_settings.CloudFolder = dir;
		_save();
		Install(gameRoot);
		_log("Tarkov Cloud folder: " + dir + (flag ? "" : " (new)"));
	}

	private void SafeInstall()
	{
		try
		{
			Install(null);
		}
		catch (Exception ex)
		{
			_log("Tarkov Cloud: could not write the scripts: " + ex.Message);
		}
	}

	public void Install(string gameRoot)
	{
		if (Home == null)
		{
			return;
		}
		WriteIfChanged(ScriptPath, Resource("cloud/TarkovCloud.ps1"));
		Directory.CreateDirectory(Path.Combine(Home, "Headless-Tools"));
		WriteIfChanged(Path.Combine(Home, "Headless-Tools", "Build-FikaHeadless.ps1"), Resource("cloud/Build-FikaHeadless.ps1"));
		WriteBytesIfChanged(Path.Combine(Home, "Headless-Tools", "TarkovCloud.HeadlessGuard.dll"), ResourceBytes("cloud/TarkovCloud.HeadlessGuard.dll"));
		if (!File.Exists(ConfigPath))
		{
			string text = Resource("cloud/tarkov-cloud.config.ps1").Replace("\r\n", "\n").Replace("\n", "\r\n");
			if (!string.IsNullOrEmpty(gameRoot))
			{
				text = Regex.Replace(text, "(?m)^\\$GamePath\\s*=.*$", "$GamePath   = \"" + gameRoot.Replace("\"", "`\"") + "\"");
			}
			File.WriteAllText(ConfigPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		}
	}

	private static void WriteIfChanged(string path, string text)
	{
		text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
		if (!File.Exists(path) || !(File.ReadAllText(path) == text))
		{
			File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		}
	}

	private static void WriteBytesIfChanged(string path, byte[] data)
	{
		if (!File.Exists(path) || !((ReadOnlySpan<byte>)File.ReadAllBytes(path).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)data))
		{
			File.WriteAllBytes(path, data);
		}
	}

	private static byte[] ResourceBytes(string name)
	{
		using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
		using MemoryStream memoryStream = new MemoryStream();
		stream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}

	private static string Resource(string name)
	{
		using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
		using StreamReader streamReader = new StreamReader(stream, Encoding.UTF8);
		return streamReader.ReadToEnd();
	}

	public JsonObject ReadConfig()
	{
		JsonObject jsonObject = new JsonObject();
		if (!Ready)
		{
			return jsonObject;
		}
		string[] array = File.ReadAllLines(ConfigPath);
		foreach (string input in array)
		{
			Match match = CfgLine.Match(input);
			if (match.Success && Keys.Contains(match.Groups[1].Value))
			{
				string value = match.Groups[2].Value;
				if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
				{
					string value2 = match.Groups[1].Value;
					string text = value;
					jsonObject[value2] = text.Substring(1, text.Length - 1 - 1).Replace("`\"", "\"");
				}
				else if (Regex.IsMatch(value, "^-?\\d+$"))
				{
					jsonObject[match.Groups[1].Value] = value;
				}
				else
				{
					jsonObject[match.Groups[1].Value] = "";
				}
			}
		}
		return jsonObject;
	}

	public void SaveConfig(JsonObject values)
	{
		if (!Ready)
		{
			throw new InvalidOperationException("Choose your TarkovCloud folder first.");
		}
		List<string> list = File.ReadAllLines(ConfigPath).ToList();
		string[] keys = Keys;
		foreach (string k in keys)
		{
			if (values == null || !values.ContainsKey(k))
			{
				continue;
			}
			string text = (values[k]?.ToString() ?? "").Trim();
			int num = list.FindIndex((string l) =>
			{
				Match match2 = CfgLine.Match(l);
				return match2.Success && match2.Groups[1].Value == k;
			});
			if (!(text == "") || num < 0 || CfgLine.Match(list[num]).Groups[2].Value.StartsWith("\""))
			{
				if (NumberKeys.Contains(k) && text != "" && !Regex.IsMatch(text, "^\\d+$"))
				{
					throw new InvalidOperationException(k + " must be a number.");
				}
				string text2 = ((NumberKeys.Contains(k) && text != "") ? text : ("\"" + text.Replace("`", "``").Replace("\"", "`\"") + "\""));
				if (num >= 0)
				{
					Match match = CfgLine.Match(list[num]);
					list[num] = "$" + k + " = " + text2 + (match.Groups[3].Success ? ("   " + match.Groups[3].Value) : "");
				}
				else
				{
					list.Add("$" + k + " = " + text2);
				}
			}
		}
		File.WriteAllLines(ConfigPath, list, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
	}

	public void Add(string line)
	{
		lock (_out)
		{
			_out.Add((++_seq, line));
			if (_out.Count > 6000)
			{
				_out.RemoveRange(0, 1000);
			}
		}
	}

	public object Lines(long since)
	{
		lock (_out)
		{
			long num = ((_out.Count > 0) ? _out[0].Seq : (_seq + 1));
			List<string> lines = (from x in _out
				where x.Seq > since
				select x.Text).ToList();
			return new
			{
				seq = _seq,
				reset = (since > 0 && since < num - 1),
				lines = lines
			};
		}
	}

	private static bool HasExited(Process p)
	{
		try
		{
			return p.HasExited;
		}
		catch
		{
			return true;
		}
	}

	private ProcessStartInfo Psi(IEnumerable<string> args)
	{
		ProcessStartInfo processStartInfo = new ProcessStartInfo("powershell.exe")
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			WorkingDirectory = Home,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8
		};
		foreach (string item in new string[5] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ScriptPath }.Concat(args))
		{
			processStartInfo.ArgumentList.Add(item);
		}
		processStartInfo.Environment["TARKOVCLOUD_GUI"] = "1";
		return processStartInfo;
	}

	public void Run(string action, string title, IList<string> extra)
	{
		if (!Ready)
		{
			throw new InvalidOperationException("Choose your TarkovCloud folder first (Cloud › Settings).");
		}
		if (!Actions.Contains(action ?? ""))
		{
			throw new InvalidOperationException("Unknown action: " + action);
		}
		if (extra == null)
		{
			extra = new List<string>();
		}
		for (int i = 0; i < extra.Count; i++)
		{
			if (extra[i].StartsWith("-") && !Flags.Contains(extra[i]))
			{
				throw new InvalidOperationException("Unknown option: " + extra[i]);
			}
		}
		lock (_out)
		{
			if (Busy)
			{
				throw new InvalidOperationException("\"" + Title + "\" is still running.");
			}
			Install(null);
			bool flag;
			switch (action)
			{
			case "stop":
			case "tolocal":
			case "switchserver":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				_tunnel.Close();
			}
			Title = title ?? action;
			Action = action;
			Process p = new Process
			{
				StartInfo = Psi(new string[2] { "-Action", action }.Concat(extra)),
				EnableRaisingEvents = true
			};
			p.OutputDataReceived += (object s, DataReceivedEventArgs e) =>
			{
				if (e.Data != null)
				{
					OnLine(e.Data);
				}
			};
			p.ErrorDataReceived += (object s, DataReceivedEventArgs e) =>
			{
				if (!string.IsNullOrWhiteSpace(e.Data))
				{
					Add("##Err## " + e.Data);
				}
			};
			p.Exited += (object? s, EventArgs e) =>
			{
				try
				{
					p.WaitForExit();
				}
				catch
				{
				}
				_clock.Stop();
				int num;
				try
				{
					num = p.ExitCode;
				}
				catch
				{
					num = -1;
				}
				LastExit = num;
				LastAction = action;
				Add($"##END## {num}|{(int)_clock.Elapsed.TotalSeconds}");
				_log($"Tarkov Cloud: {title} finished ({num})");
				_statusAt = DateTime.MinValue;
				try
				{
					Finished?.Invoke(action, num);
				}
				catch
				{
				}
			};
			Add("##BEGIN## " + Title);
			_clock.Restart();
			p.Start();
			p.StandardInput.Close();
			p.BeginOutputReadLine();
			p.BeginErrorReadLine();
			_p = p;
			_log("Tarkov Cloud: " + Title);
		}
	}

	private void OnLine(string l)
	{
		if (l.StartsWith("##TUNNEL## "))
		{
			string[] array = l.Substring(11).Split('|', 2);
			_tunnel.Open(array[0], (array.Length > 1) ? array[1] : "", _log);
			Add("##TUNNELOPEN##");
		}
		else
		{
			Add(l);
		}
	}

	public void Cancel()
	{
		try
		{
			if (Busy)
			{
				_p.Kill(entireProcessTree: true);
				Add("##Yellow## Cancelled.");
			}
		}
		catch
		{
		}
	}

	public async Task<int> RunAndWait(string action, string title, TimeSpan timeout)
	{
		TaskCompletionSource<int> done = new TaskCompletionSource<int>();
		Finished += H;
		try
		{
			Run(action, title, null);
			return (await Task.WhenAny(done.Task, Task.Delay(timeout)) == done.Task) ? done.Task.Result : (-1);
		}
		finally
		{
			Finished -= H;
		}
		void H(string a, int c)
		{
			if (a == action)
			{
				done.TrySetResult(c);
			}
		}
	}

	public object Status(TimeSpan maxAge, bool force = false)
	{
		if (Ready && (force || DateTime.Now - _statusAt > maxAge) && !Busy)
		{
			RefreshStatus();
		}
		return new
		{
			data = _status,
			error = _statusErr,
			at = ((_statusAt == DateTime.MinValue) ? ((DateTime?)null) : new DateTime?(_statusAt)),
			refreshing = (_statusBusy == 1)
		};
	}

	public async Task RefreshStatus()
	{
		if (Interlocked.Exchange(ref _statusBusy, 1) == 1)
		{
			return;
		}
		try
		{
			Install(null);
			Process p = Process.Start(Psi(new string[2] { "-Action", "statusjson" }));
			try
			{
				p.StandardInput.Close();
				Task<string> outTask = p.StandardOutput.ReadToEndAsync();
				p.StandardError.ReadToEndAsync();
				await Task.WhenAny(Task.Run(() => p.WaitForExit(90000)), Task.Delay(95000));
				string text = await outTask;
				string text2 = (from l in text.Split('\n')
					select l.Trim()).LastOrDefault((string l) => l.StartsWith("JSON "));
				if (text2 != null)
				{
					_status = JsonNode.Parse(text2.Substring(5)) as JsonObject;
					_statusErr = null;
					return;
				}
				_statusErr = (from l in text.Split('\n')
					select l.Trim()).FirstOrDefault((string l) => l.StartsWith("##Red## "))?.Substring(8) ?? "Could not read the status.";
			}
			finally
			{
				if (p != null)
				{
					((IDisposable)p).Dispose();
				}
			}
		}
		catch (Exception ex)
		{
			_statusErr = ex.Message;
		}
		finally
		{
			_statusAt = DateTime.Now;
			Interlocked.Exchange(ref _statusBusy, 0);
		}
	}

	public void CloseTunnel()
	{
		_tunnel.Close();
	}

	public object Console(string source)
	{
		if (string.IsNullOrEmpty(source) || source == "stop")
		{
			_console.Stop();
			return new
			{
				state = "stopped"
			};
		}
		string text = _status?["ip"]?.ToString();
		if (string.IsNullOrEmpty(text) || !VmRunning)
		{
			return new
			{
				state = "off"
			};
		}
		string key = Environment.ExpandEnvironmentVariables((_status?["key"]?.ToString() ?? "").Replace("$env:USERPROFILE", "%USERPROFILE%"));
		_console.Start((source == "headless") ? "headless" : "spt", text, _status?["user"]?.ToString() ?? "tarkov", key);
		return new
		{
			state = "live",
			source = source,
			ip = text
		};
	}

	public object ConsoleLines()
	{
		return new
		{
			running = _console.Running,
			source = _console.Source,
			lines = _console.Drain()
		};
	}

	public void Dispose()
	{
		Cancel();
		_tunnel.Close();
		_console.Stop();
	}
}
