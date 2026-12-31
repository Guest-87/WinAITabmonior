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

    /// <summary>A menu that gets no taskbar button of its own while it has the focus.</summary>
    internal sealed class BarMenu : ContextMenuStrip
    {
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle = (p.ExStyle | 0x80) & ~0x40000; return p; } }
    }

    internal sealed class App : ApplicationContext
    {
        readonly State _state = State.Load();
        readonly List<Monitor> _monitors = new List<Monitor>();
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 500 };
        readonly ContextMenuStrip _menu = new BarMenu();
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
            _menu.Items.Add(ShownMenu());
            _menu.Items.Add(Choice("數字代表", new[] { "已用", "剩餘" }, () => _state.Remaining ? 1 : 0, i => _state.Remaining = i == 1));
            _menu.Items.Add(WidthMenu());
            _menu.Items.Add(FontMenu());
            _menu.Items.Add(Choice("字型大小", new[] { "小", "中", "大" }, () => _state.Text.Size, i => _state.Text.Size = i));
            _menu.Items.Add(Choice("字重", new[] { "標準", "粗體" }, () => _state.Text.Bold ? 1 : 0, i => _state.Text.Bold = i == 1));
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

        static string ItemKey(string name, bool five) { return name + (five ? ".5h" : ".week"); }
        bool IsShown(string name, bool five) { return !_state.Hidden.Contains(ItemKey(name, five)); }

        /// <summary>One checkbox for each number. An AI with both turned off disappears.</summary>
        ToolStripMenuItem ShownMenu()
        {
            var menu = new ToolStripMenuItem("顯示項目"); var items = new List<ToolStripMenuItem>();
            Action sync = () =>
            {
                foreach (var i in items) i.Checked = !_state.Hidden.Contains((string)i.Tag);
                // The last one can't be turned off, or there would be nothing left to right-click.
                foreach (var i in items) i.Enabled = !i.Checked || items.Count(j => j.Checked) > 1;
            };
            foreach (var m in _monitors)
                foreach (var five in new[] { true, false })
                {
                    var item = new ToolStripMenuItem(m.Source.Name + (five ? "　5 小時" : "　每週")) { Tag = ItemKey(m.Source.Name, five) };
                    item.Click += (o, e) =>
                    {
                        var key = (string)item.Tag;
                        if (!_state.Hidden.Remove(key)) _state.Hidden.Add(key);
                        _state.Save(); sync(); Layout();
                    };
                    items.Add(item); menu.DropDownItems.Add(item);
                }
            menu.DropDownOpening += (o, e) => sync();
            StayOpen(menu);
            return menu;
        }

        ToolStripMenuItem WidthMenu()
        {
            var menu = new ToolStripMenuItem("寬度");
            Action<float> set = x => { _state.Extra = Math.Max(Render.MinExtra, Math.Min(Render.MaxExtra, x)); _state.Save(); Layout(); };
            menu.DropDownItems.Add("加寬", null, (o, e) => set(_state.Extra + 2));
            menu.DropDownItems.Add("縮窄", null, (o, e) => set(_state.Extra - 2));
            menu.DropDownItems.Add("預設寬度", null, (o, e) => set(0));
            menu.DropDownItems.Add(new ToolStripSeparator());
            menu.DropDownItems.Add(new ToolStripMenuItem("也可以拖曳小工具的左右邊緣") { Enabled = false });
            StayOpen(menu);
            return menu;
        }

        /// <summary>A submenu where exactly one entry is checked.</summary>
        ToolStripMenuItem Choice(string title, string[] names, Func<int> get, Action<int> set)
        {
            var menu = new ToolStripMenuItem(title);
            Action sync = () => { for (int i = 0; i < names.Length; i++) ((ToolStripMenuItem)menu.DropDownItems[i]).Checked = i == get(); };
            for (int n = 0; n < names.Length; n++)
            {
                int i = n;
                menu.DropDownItems.Add(names[i], null, (o, e) => { set(i); _state.Save(); sync(); Layout(); });
            }
            menu.DropDownOpening += (o, e) => sync();
            StayOpen(menu);
            return menu;
        }

        ToolStripMenuItem FontMenu()
        {
            string[] common = { "Yu Gothic UI", "Microsoft JhengHei UI", "Segoe UI", "Segoe UI Variable Text", "Noto Sans TC", "Bahnschrift", "Consolas", "Cascadia Mono", "Arial" };
            string[] installed;
            using (var all = new System.Drawing.Text.InstalledFontCollection()) installed = all.Families.Select(f => f.Name).ToArray();
            var names = common.Where(n => installed.Contains(n)).ToArray();
            var menu = Choice("字型", names, () => Array.IndexOf(names, _state.Text.Family), i => _state.Text.Family = names[i]);
            menu.DropDownItems.Add(new ToolStripSeparator());
            var more = new ToolStripMenuItem("更多字型…");
            more.Click += (o, e) => { _menu.Close(ToolStripDropDownCloseReason.CloseCalled); PickFont(); };
            menu.DropDownItems.Add(more);
            menu.DropDownOpening += (o, e) => { var other = Array.IndexOf(names, _state.Text.Family) < 0; more.Checked = other; more.Text = other ? "更多字型…（" + _state.Text.Family + "）" : "更多字型…"; };
            return menu;
        }

        void PickFont()
        {
            using (var current = new Font(_state.Text.Family, 12))
            using (var d = new FontDialog { ShowEffects = false, AllowScriptChange = false, Font = current })
                try
                {
                    // Only the family is used. Size and weight have their own menus.
                    if (d.ShowDialog() != DialogResult.OK) return;
                    _state.Text.Family = d.Font.FontFamily.Name; _state.Save(); Layout();
                }
                catch (ArgumentException) { MessageBox.Show("這個字型不能使用，請選擇 TrueType 字型。", "AI Usage Taskbar"); }
        }

        /// <summary>Keeps the menu open after a click inside this submenu, so that several choices take one visit.</summary>
        void StayOpen(ToolStripMenuItem sub)
        {
            ToolStripDropDownClosingEventHandler keep = (o, e) =>
            {
                if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && sub.DropDown.Visible && sub.DropDown.Bounds.Contains(Cursor.Position)) e.Cancel = true;
            };
            sub.DropDown.Closing += keep; _menu.Closing += keep;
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
            foreach (var m in _monitors) if (IsShown(m.Source.Name, true) || IsShown(m.Source.Name, false)) m.Tick(DateTime.UtcNow);
            Layout();
            var over = _bar != null && _bar.Visible && !_bar.Dragging && !_menu.Visible && new Rectangle(_at, _size).Contains(Cursor.Position);
            if (!over) { _hoverSince = DateTime.MaxValue; if (_panel != null) _panel.Hide(); }
            else if (_hoverSince == DateTime.MaxValue) _hoverSince = DateTime.UtcNow;
            else if (_panel != null && !_panel.Visible) ShowPanel();
        }

        List<Row> Rows()
        {
            var now = DateTime.UtcNow;
            return _monitors.Where(m => IsShown(m.Source.Name, true) || IsShown(m.Source.Name, false)).Select(m => new Row { Remaining = _state.Remaining, ShortName = m.Source is ClaudeSource ? "Claud" : null, ShowFiveHour = IsShown(m.Source.Name, true), ShowWeek = IsShown(m.Source.Name, false), Name = m.Source.Name, Accent = m.Source is CodexSource ? Render.CodexAccent : Render.ClaudeAccent, Usage = m.Usage, Stale = m.IsStale(now), Error = m.Error }).ToList();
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
            var key = scale + "|" + light + "|" + _state.Extra + "|" + _state.Remaining + "|" + _state.Text.Family + _state.Text.Size + _state.Text.Bold + "|" + string.Join("|", rows.Select(r => r.Name + r.ShowFiveHour + r.ShowWeek + r.Stale + ":" + (r.Usage == null ? "" : Render.Percent(r.Usage.FiveHour, now) + "/" + Render.Percent(r.Usage.Week, now))));
            if (key != _drawn || !_bar.Visible || At(bar, tray, scale) != _at)
                using (var bmp = Render.Bar(rows, scale, light, now, _state.Extra, _state.Text))
                {
                    _size = bmp.Size; _at = At(bar, tray, scale); _drawn = key;
                    _bar.Draw(bmp, _at);
                }
            _bar.Show();
        }

        Point At(Rectangle bar, IntPtr tray, float scale)
        {
            // Never over the notification area, also when the bar grows at a place the user chose earlier.
            Native.RECT n; var notify = Native.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            int end = notify != IntPtr.Zero && Native.GetWindowRect(notify, out n) && n.Left > bar.Left ? n.Left : bar.Right;
            int x = _state.Offset.HasValue ? bar.Left + (int)(_state.Offset.Value * scale) : end - _size.Width - (int)(8 * scale);
            return new Point(Math.Max(bar.Left, Math.Min(x, end - _size.Width)), bar.Top + (bar.Height - _size.Height) / 2);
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
            _bar.Resizing += (left, right, fromLeft) =>
            {
                var scale = Native.GetDpiForWindow(tray) / 96f; var rows = Rows(); var light = LightTaskbar(); var now = DateTime.UtcNow;
                int natural; using (var b = Render.Bar(rows, scale, light, now, 0, _state.Text)) natural = b.Width;
                _state.Extra = Math.Max(Render.MinExtra, Math.Min(Render.MaxExtra, (right - left - natural) / scale / Render.Gaps(rows)));
                using (var b = Render.Bar(rows, scale, light, now, _state.Extra, _state.Text))
                {
                    _size = b.Size; _at = new Point(fromLeft ? right - b.Width : left, _at.Y);
                    _bar.Draw(b, _at);
                }
            };
            _bar.Resized += fromLeft =>
            {
                Native.RECT r;
                // The default place is fixed at its right end, so only a pull on that end needs a place of its own.
                if ((_state.Offset.HasValue || !fromLeft) && Native.GetWindowRect(tray, out r)) _state.Offset = (int)Math.Round((_at.X - r.Left) / (Native.GetDpiForWindow(tray) / 96f));
                _state.Save(); _drawn = null; Layout();
            };
        }

        void ShowPanel()
        {
            var tray = Native.FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero || !_panel.Alive) return;
            var scale = Native.GetDpiForWindow(tray) / 96f; var area = Screen.FromPoint(_at).Bounds;
            using (var bmp = Render.Panel(Rows(), scale, LightTaskbar(), DateTime.UtcNow, _state.Text.Family))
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

    /// <summary>The capsules: drag sideways to move, drag an end to change the width, right-click for the menu.</summary>
    internal sealed class BarWindow : LayeredWindow
    {
        const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_MOUSEMOVE = 0x200, WM_RBUTTONUP = 0x205, WM_CAPTURECHANGED = 0x215, WM_MOUSEACTIVATE = 0x21, WM_SETCURSOR = 0x20;
        enum Part { Middle, Left, Right }
        public event Action RightClick = delegate { };
        public event Action DragStarted = delegate { };
        public event Action<int> Moved = delegate { };
        /// <summary>Wanted left and right edge, and whether the left one is being pulled.</summary>
        public event Action<int, int, bool> Resizing = delegate { };
        public event Action<bool> Resized = delegate { };
        bool _down; int _startX; Native.RECT _start; Part _part;
        public bool Dragging { get; private set; }

        public BarWindow(IntPtr owner) : base(owner) { }

        static Part PartAt(Native.RECT r, int x)
        {
            int grip = Math.Max(5, (r.Bottom - r.Top) / 6);
            return x < r.Left + grip ? Part.Left : x >= r.Right - grip ? Part.Right : Part.Middle;
        }

        protected override void WndProc(ref Message m)
        {
            Native.RECT r;
            switch (m.Msg)
            {
                case WM_MOUSEACTIVATE: m.Result = new IntPtr(3); return; // MA_NOACTIVATE
                case WM_SETCURSOR:
                    if (!Native.GetWindowRect(Handle, out r)) break;
                    Cursor.Current = PartAt(r, Cursor.Position.X) == Part.Middle ? Cursors.Default : Cursors.SizeWE;
                    m.Result = new IntPtr(1); return;
                case WM_LBUTTONDOWN:
                    if (Native.GetWindowRect(Handle, out _start)) { _down = true; _startX = _start.Left + (short)((long)m.LParam & 0xFFFF); /* where the click was, as the pointer may have moved on */ _part = PartAt(_start, _startX); Native.SetCapture(Handle); }
                    return;
                case WM_MOUSEMOVE:
                    var dx = Cursor.Position.X - _startX;
                    if (_down && !Dragging && Math.Abs(dx) > 4) { Dragging = true; DragStarted(); }
                    if (!Dragging) return;
                    if (_part == Part.Middle) Native.SetWindowPos(Handle, IntPtr.Zero, _start.Left + dx, _start.Top, 0, 0, 1 | 4 | 0x10);
                    else if (_part == Part.Left) Resizing(_start.Left + dx, _start.Right, true);
                    else Resizing(_start.Left, _start.Right + dx, false);
                    return;
                case WM_LBUTTONUP: Native.ReleaseCapture(); return; // ends in WM_CAPTURECHANGED
                case WM_CAPTURECHANGED:
                    _down = false;
                    if (!Dragging) return;
                    Dragging = false;
                    if (_part != Part.Middle) Resized(_part == Part.Left);
                    else if (Native.GetWindowRect(Handle, out r)) Moved(r.Left);
                    return;
                case WM_RBUTTONUP: RightClick(); return;
            }
            base.WndProc(ref m);
        }
    }
}
