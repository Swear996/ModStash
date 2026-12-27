using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using SptModManager.Core;

namespace SptModManager.App;

internal class HostForm : Form, IHostBridge
{
	private readonly Settings _settings;

	private readonly UiServer _server;

	private WebView2 _web;

	private const int Grip = 5;

	private bool _closeOk;

	private bool _stopping;

	private NotifyIcon _tray;

	private const int WM_NCLBUTTONDOWN = 161;

	private const int HTCAPTION = 2;

	private const int WM_NCHITTEST = 132;

	private string StartUrl => _server.Url + "?t=" + _server.Token;

	protected override CreateParams CreateParams
	{
		get
		{
			CreateParams createParams = base.CreateParams;
			createParams.Style |= 720896;
			createParams.ClassStyle |= 131072;
			return createParams;
		}
	}

	public HostForm(Settings settings)
	{
		_settings = settings;
		Text = "ModStash - v" + UiServer.AppVersion;
		Width = 1600;
		Height = 980;
		MinimumSize = new Size(1100, 700);
		StartPosition = FormStartPosition.CenterScreen;
		FormBorderStyle = FormBorderStyle.None;
		BackColor = Color.FromArgb(20, 21, 23);
		Padding = new Padding(5);
		base.DoubleBuffered = true;
		Resize += (object? s, EventArgs e) =>
		{
			UpdateFrame();
		};
		try
		{
			Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
		}
		catch
		{
		}
		Screen primaryScreen = Screen.PrimaryScreen;
		if (primaryScreen != null && primaryScreen.WorkingArea.Width >= 1900)
		{
			MaximizedBounds = primaryScreen.WorkingArea;
			WindowState = FormWindowState.Maximized;
		}
		_server = new UiServer(settings, this);
		_server.Start(Program.FindGame(settings));
		Program.WriteLog("UI on " + _server.Url);
		Shown += async (object? s, EventArgs e) =>
		{
			await InitWeb();
		};
		FormClosing += OnClosing;
	}

	private void OnClosing(object sender, FormClosingEventArgs e)
	{
		CloudService cloud = _server.Cloud;
		if (!_closeOk && (cloud.Busy || cloud.TunnelOpen || cloud.VmRunning))
		{
			((CancelEventArgs)e).Cancel = true;
			if (_stopping)
			{
				ToTray("Stopping the cloud server – ModStash closes by itself when it is off.");
				return;
			}
			if (!Visible)
			{
				FromTray();
			}
			if (_web?.CoreWebView2 != null)
			{
				string text = JsonSerializer.Serialize(new
				{
					busy = cloud.Busy,
					title = (cloud.Busy ? cloud.Title : null),
					tunnel = cloud.TunnelOpen,
					vm = cloud.VmRunning
				});
				try
				{
					_web.CoreWebView2.PostWebMessageAsString("askclose:" + text);
					return;
				}
				catch
				{
				}
			}
			TaskDialogButton taskDialogButton = new TaskDialogButton("Keep playing (tray)");
			TaskDialogButton taskDialogButton2 = new TaskDialogButton("Stop cloud server and close");
			TaskDialogButton taskDialogButton3 = new TaskDialogButton("Close anyway");
			TaskDialogPage taskDialogPage = new TaskDialogPage
			{
				Caption = "ModStash",
				Icon = TaskDialogIcon.Information,
				Heading = (cloud.Busy ? ("Tarkov Cloud is still working: " + cloud.Title) : "Your cloud server is still running"),
				Text = (cloud.TunnelOpen ? "ModStash holds the tunnel your game uses to reach the server.\n\n" : "") + "Keep playing: ModStash goes to the tray next to the clock, the tunnel stays open.\nStop: switches the cloud server off (saves your profile), then closes.\nClose anyway: the tunnel closes; the server switches itself off after a while."
			};
			((Collection<TaskDialogButton>)taskDialogPage.Buttons).Add(taskDialogButton);
			((Collection<TaskDialogButton>)taskDialogPage.Buttons).Add(taskDialogButton2);
			((Collection<TaskDialogButton>)taskDialogPage.Buttons).Add(taskDialogButton3);
			((Collection<TaskDialogButton>)taskDialogPage.Buttons).Add(TaskDialogButton.Cancel);
			taskDialogPage.DefaultButton = taskDialogButton;
			taskDialogPage.AllowCancel = true;
			TaskDialogPage page = taskDialogPage;
			TaskDialogButton taskDialogButton4 = TaskDialog.ShowDialog(this, page);
			if (taskDialogButton4 == taskDialogButton)
			{
				ToTray("Still running here – the tunnel stays open while you play. Double-click to open.");
			}
			else if (taskDialogButton4 == taskDialogButton2)
			{
				StopAndClose();
			}
			else if (taskDialogButton4 == taskDialogButton3)
			{
				_closeOk = true;
				BeginInvoke(Close);
			}
		}
		else
		{
			if (_tray != null)
			{
				_tray.Visible = false;
			}
			Program.SaveSettings(_settings);
			_server.Dispose();
		}
	}

	private async Task StopAndClose()
	{
		_stopping = true;
		CloudService c = _server.Cloud;
		ToTray("Stopping the cloud server (saves your profile) – ModStash closes when it is off.");
		try
		{
			if (c.Busy)
			{
				c.Cancel();
				await Task.Delay(1500);
			}
			await c.RunAndWait("stop", "Stop", TimeSpan.FromMinutes(10L));
		}
		catch (Exception ex)
		{
			Program.WriteLog("cloud stop: " + ex.Message);
		}
		_closeOk = true;
		BeginInvoke(Close);
	}

	private void ToTray(string tip)
	{
		if (_tray == null)
		{
			_tray = new NotifyIcon
			{
				Icon = (Icon ?? SystemIcons.Application),
				Text = "ModStash – Tarkov Cloud running"
			};
			ContextMenuStrip contextMenuStrip = new ContextMenuStrip();
			contextMenuStrip.Items.Add("Open ModStash", null, (object? s, EventArgs e) =>
			{
				FromTray();
			});
			contextMenuStrip.Items.Add("Stop cloud server and exit", null, (object? s, EventArgs e) =>
			{
				if (!_stopping)
				{
					StopAndClose();
				}
			});
			contextMenuStrip.Items.Add("Exit (close the tunnel)", null, (object? s, EventArgs e) =>
			{
				_closeOk = true;
				Close();
			});
			_tray.ContextMenuStrip = contextMenuStrip;
			_tray.DoubleClick += (object? s, EventArgs e) =>
			{
				FromTray();
			};
		}
		_tray.Visible = true;
		Hide();
		try
		{
			_tray.ShowBalloonTip(4000, "ModStash", tip, ToolTipIcon.Info);
		}
		catch
		{
		}
	}

	private void FromTray()
	{
		Show();
		if (WindowState == FormWindowState.Minimized)
		{
			WindowState = FormWindowState.Normal;
		}
		Activate();
		if (_tray != null && !_stopping)
		{
			_tray.Visible = false;
		}
	}

	private async Task InitWeb()
	{
		_ = 1;
		try
		{
			_web = new WebView2
			{
				Dock = DockStyle.Fill,
				DefaultBackgroundColor = Color.FromArgb(20, 21, 23)
			};
			Controls.Add(_web);
			CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPTModManager", "WebView2"));
			await _web.EnsureCoreWebView2Async(environment);
			CoreWebView2 coreWebView = _web.CoreWebView2;
			coreWebView.Settings.AreDevToolsEnabled = Debugger.IsAttached;
			coreWebView.Settings.IsStatusBarEnabled = false;
			coreWebView.Settings.AreDefaultContextMenusEnabled = true;
			coreWebView.Settings.IsZoomControlEnabled = true;
			coreWebView.NewWindowRequested += (object? s, CoreWebView2NewWindowRequestedEventArgs e) =>
			{
				e.Handled = true;
				OpenExternal(e.Uri);
			};
			coreWebView.NavigationStarting += (object? s, CoreWebView2NavigationStartingEventArgs e) =>
			{
				if (!e.Uri.StartsWith(_server.Url, StringComparison.OrdinalIgnoreCase))
				{
					e.Cancel = true;
					OpenExternal(e.Uri);
				}
			};
			coreWebView.WebMessageReceived += (object? s, CoreWebView2WebMessageReceivedEventArgs e) =>
			{
				OnPageMessage(e.TryGetWebMessageAsString());
			};
			_web.Source = new Uri(StartUrl);
		}
		catch (Exception ex)
		{
			Program.WriteLog("WebView2 not available: " + ex.Message);
			if (_web != null)
			{
				Controls.Remove(_web);
				((Component)_web).Dispose();
				_web = null;
			}
			Label label = new Label
			{
				Dock = DockStyle.Fill,
				ForeColor = Color.Gainsboro,
				Font = new Font("Segoe UI", 11f),
				TextAlign = ContentAlignment.MiddleCenter,
				Text = "The Microsoft Edge WebView2 runtime is missing, so the manager opened in your web browser instead.\n\nKeep this window open while you use it.\n\nTo get the built-in window, install WebView2:\nhttps://go.microsoft.com/fwlink/p/?LinkId=2124703"
			};
			Controls.Add(label);
			FormBorderStyle = FormBorderStyle.Sizable;
			Padding = new Padding(0);
			Width = 720;
			Height = 300;
			WindowState = FormWindowState.Normal;
			OpenExternal(StartUrl);
		}
	}

	[DllImport("user32.dll")]
	private static extern bool ReleaseCapture();

	[DllImport("user32.dll")]
	private static extern nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

	private void OnPageMessage(string msg)
	{
		if (msg == null)
		{
			return;
		}
		switch (msg.Length)
		{
		case 3:
			switch (msg[1])
			{
			case 'i':
				if (msg == "min")
				{
					WindowState = FormWindowState.Minimized;
				}
				break;
			case 'a':
				if (msg == "max")
				{
					ToggleMax();
				}
				break;
			}
			break;
		case 5:
			switch (msg[0])
			{
			case 'c':
				if (msg == "close")
				{
					Close();
				}
				break;
			case 'h':
				if (msg == "hello")
				{
					SendState();
				}
				break;
			}
			break;
		case 10:
			switch (msg[6])
			{
			case 'k':
				if (msg == "close:keep")
				{
					ToTray("Still running here – the tunnel stays open while you play. Double-click to open.");
				}
				break;
			case 's':
				if (msg == "close:stop" && !_stopping)
				{
					StopAndClose();
				}
				break;
			}
			break;
		case 4:
			if (msg == "drag" && WindowState != FormWindowState.Maximized)
			{
				ReleaseCapture();
				SendMessage(Handle, 161, 2, IntPtr.Zero);
			}
			break;
		case 9:
			if (msg == "close:now")
			{
				_closeOk = true;
				BeginInvoke(Close);
			}
			break;
		case 6:
		case 7:
		case 8:
			break;
		}
	}

	private void ToggleMax()
	{
		if (WindowState == FormWindowState.Maximized)
		{
			WindowState = FormWindowState.Normal;
			return;
		}
		MaximizedBounds = Screen.FromHandle(Handle).WorkingArea;
		WindowState = FormWindowState.Maximized;
	}

	private void UpdateFrame()
	{
		if (FormBorderStyle == FormBorderStyle.None)
		{
			Padding = ((WindowState == FormWindowState.Maximized) ? new Padding(0) : new Padding(5));
		}
		SendState();
	}

	private void SendState()
	{
		try
		{
			_web?.CoreWebView2?.PostWebMessageAsString((WindowState == FormWindowState.Maximized) ? "state:max" : "state:normal");
		}
		catch
		{
		}
	}

	protected override void WndProc(ref Message m)
	{
		if (m.Msg == 132 && WindowState == FormWindowState.Normal && FormBorderStyle == FormBorderStyle.None)
		{
			base.WndProc(ref m);
			Point point = PointToClient(new Point((short)m.LParam, (short)((long)m.LParam >> 16)));
			bool flag = point.X < 5;
			bool flag2 = point.X >= ClientSize.Width - 5;
			bool flag3 = point.Y < 5;
			bool flag4 = point.Y >= ClientSize.Height - 5;
			if (flag3 & flag)
			{
				m.Result = 13;
			}
			else if (flag3 & flag2)
			{
				m.Result = 14;
			}
			else if (flag4 & flag)
			{
				m.Result = 16;
			}
			else if (flag4 & flag2)
			{
				m.Result = 17;
			}
			else if (flag)
			{
				m.Result = 10;
			}
			else if (flag2)
			{
				m.Result = 11;
			}
			else if (flag3)
			{
				m.Result = 12;
			}
			else if (flag4)
			{
				m.Result = 15;
			}
		}
		else
		{
			base.WndProc(ref m);
		}
	}

	public string PickFolder(string title)
	{
		string result = null;
		if (InvokeRequired)
		{
			Invoke(Ask);
		}
		else
		{
			Ask();
		}
		return result;
		void Ask()
		{
			using FolderBrowserDialog folderBrowserDialog = new FolderBrowserDialog
			{
				Description = title,
				UseDescriptionForTitle = true,
				ShowNewFolderButton = false
			};
			if (GameInfo.LooksLikeGame(_settings.GamePath))
			{
				folderBrowserDialog.InitialDirectory = _settings.GamePath;
			}
			if (folderBrowserDialog.ShowDialog(this) == DialogResult.OK)
			{
				result = folderBrowserDialog.SelectedPath;
			}
		}
	}

	public void OpenExternal(string urlOrPath)
	{
		try
		{
			if (File.Exists(urlOrPath))
			{
				Process.Start("explorer.exe", "/select,\"" + urlOrPath + "\"");
				return;
			}
			Process.Start(new ProcessStartInfo(urlOrPath)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex)
		{
			Program.WriteLog("open failed: " + ex.Message);
		}
	}

	public void SaveSettings(Settings s)
	{
		Program.SaveSettings(s);
	}
}
