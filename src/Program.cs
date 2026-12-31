using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AiUsageTaskbar
{
    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--check") return Check(args[1]);
            bool first;
            using (new Mutex(true, @"Local\AiUsageTaskbar", out first))
            {
                if (!first) return 0;
                Application.EnableVisualStyles();
                Application.Run(new App());
            }
            return 0;
        }

        /// <summary>Fetches once and writes what was found to a file, without tokens. For troubleshooting.</summary>
        static int Check(string path)
        {
            var sb = new StringBuilder(); int failed = 0;
            foreach (var s in new IUsageSource[] { new CodexSource(), new ClaudeSource() })
            {
                try
                {
                    var u = s.Fetch(); var now = DateTime.UtcNow;
                    sb.AppendFormat("{0}: 5h={1} ({2}) week={3} ({4}) at {5:s}Z\r\n", s.Name, Render.Percent(u.FiveHour, now), Render.ResetText(u.FiveHour, now), Render.Percent(u.Week, now), Render.ResetText(u.Week, now), u.FetchedAtUtc);
                }
                catch (Exception e) { failed++; sb.AppendFormat("{0}: {1}\r\n", s.Name, e.Message); }
            }
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            return failed;
        }
    }

    internal sealed class App : ApplicationContext
    {
        readonly State _state = State.Load();
        readonly List<Monitor> _monitors = new List<Monitor>();
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 500 };
        readonly ContextMenuStrip _menu = new ContextMenuStrip();
        BarWindow _bar; LayeredWindow _panel;
        string _drawn; Size _size; Point _at; DateTime _hoverSince = DateTime.MaxValue;

        public App()
        {
            if (SynchronizationContext.Current == null) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            foreach (var s in new IUsageSource[] { new CodexSource(), new ClaudeSource() })
            {
                Usage cached; _state.Last.TryGetValue(s.Name, out cached);
                _monitors.Add(new Monitor(s, cached, SynchronizationContext.Current, OnUsage));
            }
            var auto = new ToolStripMenuItem("開機時自動啟動");
            auto.Click += (o, e) => Autostart.Enabled = !Autostart.Enabled;
            _menu.Opening += (o, e) => auto.Checked = Autostart.Enabled;
            _menu.Items.Add("立即更新", null, (o, e) => { foreach (var m in _monitors) m.RefreshSoon(DateTime.UtcNow); });
            _menu.Items.Add(auto);
            _menu.Items.Add("登入 Claude…", null, (o, e) => SignIn());
            _menu.Items.Add("回到預設位置", null, (o, e) => { _state.Offset = null; _state.Save(); Layout(); });
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Codex 用量網頁", null, (o, e) => Process.Start("https://chatgpt.com/codex/settings/usage"));
            _menu.Items.Add("Claude 用量網頁", null, (o, e) => Process.Start("https://claude.ai/settings/usage"));
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("結束", null, (o, e) => ExitThread());
            _timer.Tick += (o, e) => Tick();
            _timer.Start();
            Tick();
        }

        static void SignIn()
        {
            if (!ClaudeCli.StartSignIn())
                MessageBox.Show("這台電腦找不到 Claude Code。請先安裝 Claude Code，再試一次。", "AI Usage Taskbar", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void OnUsage()
        {
            foreach (var m in _monitors) if (m.Usage != null) _state.Last[m.Source.Name] = m.Usage;
            _state.Save();
            Layout();
        }

        void Tick()
        {
            foreach (var m in _monitors) m.Tick(DateTime.UtcNow);
            Layout();
            var over = _bar != null && _bar.Visible && !_bar.Dragging && !_menu.Visible && new Rectangle(_at, _size).Contains(Cursor.Position);
            if (!over) { _hoverSince = DateTime.MaxValue; if (_panel != null) _panel.Hide(); }
            else if (_hoverSince == DateTime.MaxValue) _hoverSince = DateTime.UtcNow;
            else if (_panel != null && !_panel.Visible) ShowPanel();
        }

        List<Row> Rows()
        {
            var now = DateTime.UtcNow;
            return _monitors.Select(m => new Row { Name = m.Source.Name, Accent = m.Source is CodexSource ? Render.CodexAccent : Render.ClaudeAccent, Usage = m.Usage, Stale = m.IsStale(now), Error = m.Error }).ToList();
        }

        static bool LightTaskbar()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                return k != null && Equals(k.GetValue("SystemUsesLightTheme"), 1);
        }

        static bool FullscreenOn(Screen screen)
        {
            var h = Native.GetForegroundWindow(); Native.RECT r;
            if (h == IntPtr.Zero || !Native.GetWindowRect(h, out r)) return false;
            var cls = Native.ClassOf(h);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Windows.UI.Core.CoreWindow" || cls == "XamlExplorerHostIslandWindow") return false;
            return r.ToRectangle().Contains(screen.Bounds);
        }

        /// <summary>Follows the taskbar and redraws when something changed.</summary>
        void Layout()
        {
            var tray = Native.FindWindow("Shell_TrayWnd", null);
            Native.RECT tr;
            if (tray == IntPtr.Zero || !Native.GetWindowRect(tray, out tr)) return; // Explorer is restarting
            if (_bar == null || !_bar.Alive) CreateWindows(tray);
            if (_bar.Dragging) return;

            var bar = tr.ToRectangle(); var screen = Screen.FromRectangle(bar);
            // An auto-hidden taskbar slides away and leaves only a thin line on the screen.
            if (!Native.IsWindowVisible(tray) || Rectangle.Intersect(bar, screen.Bounds).Height < bar.Height / 2 || FullscreenOn(screen)) { _bar.Hide(); return; }

            var scale = Native.GetDpiForWindow(tray) / 96f; var light = LightTaskbar(); var now = DateTime.UtcNow;
            var rows = Rows();
            var key = scale + "|" + light + "|" + string.Join("|", rows.Select(r => r.Stale + ":" + (r.Usage == null ? "" : Render.Percent(r.Usage.FiveHour, now) + "/" + Render.Percent(r.Usage.Week, now))));
            if (key != _drawn || !_bar.Visible || At(bar, tray, scale) != _at)
                using (var bmp = Render.Bar(rows, scale, light, now))
                {
                    _size = bmp.Size; _at = At(bar, tray, scale); _drawn = key;
                    _bar.Draw(bmp, _at);
                }
            _bar.Show();
        }

        Point At(Rectangle bar, IntPtr tray, float scale)
        {
            int x;
            if (_state.Offset.HasValue) x = bar.Left + (int)(_state.Offset.Value * scale);
            else
            {
                // Just left of the notification area.
                Native.RECT n; var notify = Native.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
                x = (notify != IntPtr.Zero && Native.GetWindowRect(notify, out n) && n.Left > bar.Left ? n.Left : bar.Right) - _size.Width - (int)(8 * scale);
            }
            return new Point(Math.Max(bar.Left, Math.Min(x, bar.Right - _size.Width)), bar.Top + (bar.Height - _size.Height) / 2);
        }

        void CreateWindows(IntPtr tray)
        {
            if (_bar != null) _bar.Dispose();
            if (_panel != null) _panel.Dispose();
            _bar = new BarWindow(tray); _panel = new LayeredWindow(tray); _drawn = null;
            _bar.RightClick += () => { _panel.Hide(); _menu.Show(Cursor.Position, ToolStripDropDownDirection.AboveRight);
                Native.SetForegroundWindow(_menu.Handle); }; // the bar never takes focus, and without it Esc and outside clicks don't close the menu
            _bar.Moved += x =>
            {
                Native.RECT r; if (!Native.GetWindowRect(tray, out r)) return;
                _state.Offset = (int)Math.Round((x - r.Left) / (Native.GetDpiForWindow(tray) / 96f));
                _state.Save(); Layout();
            };
            _bar.DragStarted += () => _panel.Hide();
        }

        void ShowPanel()
        {
            var tray = Native.FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero || !_panel.Alive) return;
            var scale = Native.GetDpiForWindow(tray) / 96f; var area = Screen.FromPoint(_at).Bounds;
            using (var bmp = Render.Panel(Rows(), scale, LightTaskbar(), DateTime.UtcNow))
            {
                int gap = (int)(14 * scale), x = Math.Max(area.Left + gap, Math.Min(_at.X + (_size.Width - bmp.Width) / 2, area.Right - bmp.Width - gap));
                int y = _at.Y - bmp.Height - gap;
                if (y < area.Top) y = _at.Y + _size.Height + gap; // taskbar at the top
                _panel.Draw(bmp, new Point(x, y));
            }
            _panel.Show();
        }

        protected override void ExitThreadCore()
        {
            _timer.Stop();
            if (_panel != null) _panel.Dispose();
            if (_bar != null) _bar.Dispose();
            base.ExitThreadCore();
        }
    }

    /// <summary>The capsules: drag sideways to move, right-click for the menu.</summary>
    internal sealed class BarWindow : LayeredWindow
    {
        const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_MOUSEMOVE = 0x200, WM_RBUTTONUP = 0x205, WM_CAPTURECHANGED = 0x215, WM_MOUSEACTIVATE = 0x21;
        public event Action RightClick = delegate { };
        public event Action DragStarted = delegate { };
        public event Action<int> Moved = delegate { };
        bool _down; int _startX, _left, _top;
        public bool Dragging { get; private set; }

        public BarWindow(IntPtr owner) : base(owner) { }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();

        protected override void WndProc(ref Message m)
        {
            Native.RECT r;
            switch (m.Msg)
            {
                case WM_MOUSEACTIVATE: m.Result = new IntPtr(3); return; // MA_NOACTIVATE
                case WM_LBUTTONDOWN:
                    if (Native.GetWindowRect(Handle, out r)) { _down = true; _startX = Cursor.Position.X; _left = r.Left; _top = r.Top; SetCapture(Handle); }
                    return;
                case WM_MOUSEMOVE:
                    var dx = Cursor.Position.X - _startX;
                    if (_down && !Dragging && Math.Abs(dx) > 4) { Dragging = true; DragStarted(); }
                    if (Dragging) Native.SetWindowPos(Handle, IntPtr.Zero, _left + dx, _top, 0, 0, 1 | 4 | 0x10);
                    return;
                case WM_LBUTTONUP: ReleaseCapture(); return; // ends in WM_CAPTURECHANGED
                case WM_CAPTURECHANGED:
                    _down = false;
                    if (Dragging) { Dragging = false; if (Native.GetWindowRect(Handle, out r)) Moved(r.Left); }
                    return;
                case WM_RBUTTONUP: RightClick(); return;
            }
            base.WndProc(ref m);
        }
    }
}
