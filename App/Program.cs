using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using SptModManager.Core;

namespace SptModManager.App
{
    internal static class Program
    {
        public static string AppData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SPTModManager");
        public static string SettingsFile => Path.Combine(AppData, "settings.json");
        public static string LogFile => Path.Combine(AppData, "manager.log");

        [STAThread]
        private static void Main()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Crash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Crash(e.ExceptionObject as Exception);
            ApplicationConfiguration.Initialize();
            // after a self-update: wait until the old ModStash has closed (it still holds the WebView2 data folder)
            var args = Environment.GetCommandLineArgs();
            int wi = Array.IndexOf(args, "--wait-pid");
            if (wi > 0 && wi + 1 < args.Length && int.TryParse(args[wi + 1], out var pid))
                try { using var old = Process.GetProcessById(pid); old.WaitForExit(15000); } catch { }
            SupportPackage.AppLogFile = LogFile;
            var form = new HostForm(LoadSettings());
            SelfUpdate.Restart = exe =>
            {
                Process.Start(new ProcessStartInfo(exe, $"--wait-pid {Environment.ProcessId}") { UseShellExecute = false });
                form.BeginInvoke(new Action(Application.Exit));
            };
            Application.Run(form);
        }

        public static void Crash(Exception e)
        {
            WriteLog("ERROR: " + e);
            MessageBox.Show("Unexpected error:\n\n" + e?.Message + "\n\nDetails are in:\n" + LogFile, "ModStash", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        public static void WriteLog(string line)
        {
            try { Directory.CreateDirectory(AppData); File.AppendAllText(LogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}{Environment.NewLine}"); } catch { }
        }

        public static Settings LoadSettings()
        {
            try { if (File.Exists(SettingsFile)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) ?? new Settings(); } catch { }
            return new Settings();
        }

        public static void SaveSettings(Settings s)
        {
            try { Directory.CreateDirectory(AppData); File.WriteAllText(SettingsFile, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true })); } catch { }
        }

        /// <summary>The game folder: saved one, the folder the exe is in (or above), or the usual places.</summary>
        public static string FindGame(Settings s)
        {
            if (GameInfo.LooksLikeGame(s.GamePath)) return s.GamePath;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (GameInfo.LooksLikeGame(d.FullName)) return d.FullName;
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                foreach (var baseDir in new[] { "My Games", "Games", "SPT", "SPTarkov", "" })
                {
                    try
                    {
                        var root = Path.Combine(drive.RootDirectory.FullName, baseDir);
                        if (!Directory.Exists(root)) continue;
                        if (GameInfo.LooksLikeGame(root)) return root;
                        foreach (var sub in Directory.GetDirectories(root))
                        {
                            var name = Path.GetFileName(sub);
                            if (baseDir == "" && !(name.Contains("Tarkov", StringComparison.OrdinalIgnoreCase) || name.Contains("SPT", StringComparison.OrdinalIgnoreCase))) continue;
                            if (GameInfo.LooksLikeGame(sub)) return sub;
                        }
                    }
                    catch { }
                }
            }
            return null;
        }
    }

    /// <summary>The window: runs the local service and shows its UI in WebView2 (built into Windows 10/11).
    /// Without WebView2 the UI opens in the default browser instead.</summary>
    internal class HostForm : Form, IHostBridge
    {
        private readonly Settings _settings;
        private readonly UiServer _server;
        private WebView2 _web;

        private const int Grip = 5;   // resize border around the page

        public HostForm(Settings settings)
        {
            _settings = settings;
            Text = "ModStash - v" + UiServer.AppVersion;
            Width = 1600; Height = 980; MinimumSize = new Size(1100, 700);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.None;          // no Windows title bar: the app draws its own (minimize / maximize / close)
            BackColor = Color.FromArgb(20, 21, 23);           // invisible frame (same colour as the page) you can grab to resize
            Padding = new Padding(Grip);
            DoubleBuffered = true;
            Resize += (s, e) => UpdateFrame();
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (Screen.PrimaryScreen is Screen sc && sc.WorkingArea.Width >= 1900) { MaximizedBounds = sc.WorkingArea; WindowState = FormWindowState.Maximized; }

            _server = new UiServer(settings, this);
            _server.Start(Program.FindGame(settings));
            Program.WriteLog("UI on " + _server.Url);

            Shown += async (s, e) => await InitWeb();
            FormClosing += (s, e) => { Program.SaveSettings(_settings); _server.Dispose(); };
        }

        private string StartUrl => _server.Url + "?t=" + _server.Token;

        private async Task InitWeb()
        {
            try
            {
                _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(20, 21, 23) };
                Controls.Add(_web);
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPTModManager", "WebView2"));
                await _web.EnsureCoreWebView2Async(env);
                var core = _web.CoreWebView2;
                core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.IsZoomControlEnabled = true;
                core.NewWindowRequested += (s, e) => { e.Handled = true; OpenExternal(e.Uri); };
                core.NavigationStarting += (s, e) =>
                {
                    if (!e.Uri.StartsWith(_server.Url, StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; OpenExternal(e.Uri); }
                };
                core.WebMessageReceived += (s, e) => OnPageMessage(e.TryGetWebMessageAsString());
                _web.Source = new Uri(StartUrl);
            }
            catch (Exception ex)
            {
                Program.WriteLog("WebView2 not available: " + ex.Message);
                if (_web != null) { Controls.Remove(_web); _web.Dispose(); _web = null; }
                var info = new Label
                {
                    Dock = DockStyle.Fill, ForeColor = Color.Gainsboro, Font = new Font("Segoe UI", 11f), TextAlign = ContentAlignment.MiddleCenter,
                    Text = "The Microsoft Edge WebView2 runtime is missing, so the manager opened in your web browser instead.\n\n" +
                           "Keep this window open while you use it.\n\nTo get the built-in window, install WebView2:\nhttps://go.microsoft.com/fwlink/p/?LinkId=2124703"
                };
                Controls.Add(info);
                FormBorderStyle = FormBorderStyle.Sizable; Padding = new Padding(0);   // normal window here: nothing draws our own buttons
                Width = 720; Height = 300; WindowState = FormWindowState.Normal;
                OpenExternal(StartUrl);
            }
        }

        // ---------- own window frame ----------

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2, WM_NCHITTEST = 0x84;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x00020000 | 0x00010000 | 0x00080000;   // minimize / maximize box + system menu: taskbar click minimizes, Win+arrows snap
                cp.ClassStyle |= 0x00020000;                        // drop shadow
                return cp;
            }
        }

        private void OnPageMessage(string msg)
        {
            switch (msg)
            {
                case "min": WindowState = FormWindowState.Minimized; break;
                case "max": ToggleMax(); break;
                case "close": Close(); break;
                case "drag":
                    if (WindowState == FormWindowState.Maximized) return;
                    ReleaseCapture();
                    SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                    break;
                case "hello": SendState(); break;
            }
        }

        private void ToggleMax()
        {
            if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
            else { MaximizedBounds = Screen.FromHandle(Handle).WorkingArea; WindowState = FormWindowState.Maximized; }
        }

        private void UpdateFrame()
        {
            if (FormBorderStyle == FormBorderStyle.None) Padding = WindowState == FormWindowState.Maximized ? new Padding(0) : new Padding(Grip);
            SendState();
        }

        private void SendState()
        {
            try { _web?.CoreWebView2?.PostWebMessageAsString(WindowState == FormWindowState.Maximized ? "state:max" : "state:normal"); } catch { }
        }

        /// <summary>Resizing at the window edges (the page covers the rest; the edges are checked here).</summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal && FormBorderStyle == FormBorderStyle.None)
            {
                base.WndProc(ref m);
                var p = PointToClient(new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16))));
                bool l = p.X < Grip, r = p.X >= ClientSize.Width - Grip, t = p.Y < Grip, b = p.Y >= ClientSize.Height - Grip;
                if (t && l) m.Result = (IntPtr)13; else if (t && r) m.Result = (IntPtr)14; else if (b && l) m.Result = (IntPtr)16; else if (b && r) m.Result = (IntPtr)17;
                else if (l) m.Result = (IntPtr)10; else if (r) m.Result = (IntPtr)11; else if (t) m.Result = (IntPtr)12; else if (b) m.Result = (IntPtr)15;
                return;
            }
            base.WndProc(ref m);
        }

        // ---------- IHostBridge ----------

        public string PickFolder(string title)
        {
            string result = null;
            void Ask()
            {
                using var dlg = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = false };
                if (GameInfo.LooksLikeGame(_settings.GamePath)) dlg.InitialDirectory = _settings.GamePath;
                if (dlg.ShowDialog(this) == DialogResult.OK) result = dlg.SelectedPath;
            }
            if (InvokeRequired) Invoke(Ask); else Ask();
            return result;
        }

        public void OpenExternal(string urlOrPath)
        {
            try
            {
                if (File.Exists(urlOrPath)) Process.Start("explorer.exe", $"/select,\"{urlOrPath}\"");
                else Process.Start(new ProcessStartInfo(urlOrPath) { UseShellExecute = true });
            }
            catch (Exception e) { Program.WriteLog("open failed: " + e.Message); }
        }

        public void SaveSettings(Settings s) => Program.SaveSettings(s);
    }
}
