using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace AiUsageTaskbar
{
    /// <summary>What to draw for one service.</summary>
    public sealed class Row
    {
        public string Name;
        public Color Accent;
        public Usage Usage;
        public bool Stale;
        public string Error;
        public bool ShowFiveHour = true, ShowWeek = true;
    }

    /// <summary>Draws the capsules and the hover panel. Has no window code, so it can be tested alone.</summary>
    public static class Render
    {
        public static readonly Color CodexAccent = Color.FromArgb(56, 189, 248);
        public static readonly Color ClaudeAccent = Color.FromArgb(232, 135, 95);

        sealed class Theme
        {
            public Color Capsule, Panel, Text, Dim, Warn, Crit;
            public static Theme For(bool light)
            {
                return light
                    ? new Theme { Capsule = Color.FromArgb(22, 0, 0, 0), Panel = Color.FromArgb(250, 249, 249, 249), Text = Color.FromArgb(28, 28, 28), Dim = Color.FromArgb(80, 80, 80), Warn = Color.FromArgb(168, 92, 0), Crit = Color.FromArgb(200, 30, 30) }
                    : new Theme { Capsule = Color.FromArgb(38, 255, 255, 255), Panel = Color.FromArgb(250, 44, 44, 44), Text = Color.White, Dim = Color.FromArgb(208, 208, 208), Warn = Color.FromArgb(255, 180, 60), Crit = Color.FromArgb(255, 110, 110) };
            }
        }

        static Color Darken(Color c, bool light) { return light ? Color.FromArgb(c.R * 6 / 10, c.G * 6 / 10, c.B * 6 / 10) : c; }

        /// <summary>The number, or "–" when it is unknown or its window has since reset.</summary>
        public static string Percent(Window w, DateTime nowUtc)
        {
            if (w == null || (w.ResetsAtUtc.HasValue && w.ResetsAtUtc.Value <= nowUtc)) return "–";
            // Round down, so that 100 only shows when the limit is really reached.
            return ((int)Math.Floor(Math.Max(0, Math.Min(100, w.Percent)) + 1e-6)).ToString(CultureInfo.InvariantCulture);
        }

        static Color ValueColor(Window w, bool stale, Theme t)
        {
            if (stale || w == null) return t.Dim;
            return w.Percent >= 90 ? t.Crit : w.Percent >= 70 ? t.Warn : t.Text;
        }

        static Font F(float px, FontStyle s) { return new Font("Microsoft JhengHei UI", px, s, GraphicsUnit.Pixel); }

        static Graphics Begin(Bitmap b)
        {
            var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias; // ClearType can't be used on a transparent bitmap
            return g;
        }

        static float Width(Graphics g, string s, Font f) { return g.MeasureString(s, f, PointF.Empty, StringFormat.GenericTypographic).Width; }

        static void Text(Graphics g, string s, Font f, Color c, float x, float midY)
        {
            using (var b = new SolidBrush(c)) g.DrawString(s, f, b, x, midY - f.GetHeight(g) / 2, StringFormat.GenericTypographic);
        }

        static GraphicsPath Round(RectangleF r, float d)
        {
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Widest and narrowest change to each gap, at 100% scale.</summary>
        public const float MinExtra = -4, MaxExtra = 60;

        /// <summary>One capsule per service, side by side, with each label above its number.</summary>
        /// <param name="extra">Added to each gap, at 100% scale. This is how the user's width is kept, so it still fits when the shown items change.</param>
        public static Bitmap Bar(IList<Row> rows, float scale, bool light, DateTime nowUtc, float extra = 0)
        {
            var t = Theme.For(light);
            extra = Math.Max(MinExtra, Math.Min(MaxExtra, extra));
            float h = 40 * scale, gap = (7 + extra) * scale, space = 3 * scale, between = 4 * scale;
            float labelY = 12 * scale, valueY = 27 * scale;
            using (var name = F(11 * scale, FontStyle.Bold))
            using (var label = F(11 * scale, FontStyle.Regular))
            using (var value = F(14 * scale, FontStyle.Bold))
            using (var unit = F(10.5f * scale, FontStyle.Regular))
            using (var probe = new Bitmap(1, 1))
            using (var m = Begin(probe))
            {
                // Fixed columns, so the bar doesn't jump when a number changes. "100%" runs a little into the gaps.
                float percent = Width(m, "%", unit), number = Width(m, "88", value) + percent;
                Func<Row, List<float>> columns = r =>
                {
                    var c = new List<float>();
                    foreach (var five in Shown(r)) c.Add(Math.Max(number, Width(m, five ? "5h" : "週", label) + (c.Count == 0 ? Width(m, r.Name, name) + space : 0)));
                    return c;
                };
                float total = -between;
                foreach (var r in rows) { total += between + gap; foreach (var c in columns(r)) total += c + gap; }
                var bmp = new Bitmap(Math.Max(1, (int)Math.Ceiling(total)), (int)Math.Ceiling(h), PixelFormat.Format32bppPArgb);
                using (var g = Begin(bmp))
                {
                    float x = 0;
                    foreach (var r in rows)
                    {
                        var cols = columns(r); float w = gap; int i = 0;
                        foreach (var c in cols) w += c + gap;
                        using (var p = Round(new RectangleF(x, 0, w - 1, h - 1), 24 * scale))
                        using (var b = new SolidBrush(t.Capsule)) g.FillPath(b, p);
                        float left = x + gap;
                        foreach (var five in Shown(r))
                        {
                            var text = five ? "5h" : "週";
                            float center = left + cols[i] / 2, nameW = i == 0 ? Width(m, r.Name, name) + space : 0;
                            float at = center - (nameW + Width(m, text, label)) / 2;
                            if (i == 0) Text(g, r.Name, name, Darken(r.Accent, light), at, labelY);
                            Text(g, text, label, t.Dim, at + nameW, labelY);
                            var win = r.Usage == null ? null : five ? r.Usage.FiveHour : r.Usage.Week;
                            var s = Percent(win, nowUtc); var known = s != "–";
                            float sw = Width(m, s, value);
                            at = center - (sw + (known ? percent : 0)) / 2;
                            Text(g, s, value, ValueColor(win, r.Stale || !known, t), at, valueY);
                            if (known) Text(g, "%", unit, t.Dim, at + sw, valueY + scale);
                            left += cols[i++] + gap;
                        }
                        x += w + between;
                    }
                }
                return bmp;
            }
        }

        static IEnumerable<bool> Shown(Row r) { if (r.ShowFiveHour) yield return true; if (r.ShowWeek) yield return false; }

        /// <summary>How many gaps the width is spread over.</summary>
        public static int Gaps(IEnumerable<Row> rows)
        {
            int n = 0;
            foreach (var r in rows) n += 1 + (r.ShowFiveHour ? 1 : 0) + (r.ShowWeek ? 1 : 0);
            return n;
        }

        public static string ResetText(Window w, DateTime nowUtc)
        {
            if (w == null) return "沒有資料";
            if (!w.ResetsAtUtc.HasValue) return "尚未開始計算";
            var left = w.ResetsAtUtc.Value - nowUtc;
            if (left <= TimeSpan.Zero) return "已重置，等待更新";
            var span = left.TotalDays >= 1 ? string.Format("{0} 天 {1} 小時", (int)left.TotalDays, left.Hours)
                : left.TotalHours >= 1 ? string.Format("{0} 小時 {1} 分", (int)left.TotalHours, left.Minutes)
                : string.Format("{0} 分", Math.Max(1, (int)left.TotalMinutes));
            var local = w.ResetsAtUtc.Value.ToLocalTime();
            var day = local.Date == nowUtc.ToLocalTime().Date ? "" : local.ToString("M/d ", CultureInfo.InvariantCulture);
            return span + "後重置（" + day + local.ToString("HH:mm", CultureInfo.InvariantCulture) + "）";
        }

        public static Bitmap Panel(IList<Row> rows, float scale, bool light, DateTime nowUtc)
        {
            var t = Theme.For(light);
            float pad = 14 * scale, line = 21 * scale, meter = 5 * scale, w = 320 * scale;
            float block = line + 2 * (line + meter + 5 * scale) + line, sep = 10 * scale;
            var bmp = new Bitmap((int)w, (int)Math.Ceiling(pad * 2 + rows.Count * block + (rows.Count - 1) * sep), PixelFormat.Format32bppPArgb);
            using (var head = F(14 * scale, FontStyle.Bold))
            using (var text = F(12 * scale, FontStyle.Regular))
            using (var g = Begin(bmp))
            using (var bg = new SolidBrush(t.Panel))
            using (var shape = Round(new RectangleF(0, 0, bmp.Width - 1, bmp.Height - 1), 16 * scale))
            using (var border = new Pen(Color.FromArgb(60, 128, 128, 128)))
            {
                g.FillPath(bg, shape); g.DrawPath(border, shape);
                float y = pad, right = w - pad;
                foreach (var r in rows)
                {
                    var accent = Darken(r.Accent, light);
                    Text(g, r.Name, head, accent, pad, y + line / 2);
                    y += line;
                    foreach (var five in new[] { true, false })
                    {
                        var win = r.Usage == null ? null : five ? r.Usage.FiveHour : r.Usage.Week;
                        var s = Percent(win, nowUtc);
                        Text(g, (five ? "5 小時  " : "每週  ") + (s == "–" ? s : s + "%"), text, ValueColor(win, r.Stale || s == "–", t), pad, y + line / 2);
                        var reset = ResetText(win, nowUtc);
                        Text(g, reset, text, t.Dim, right - Width(g, reset, text), y + line / 2);
                        y += line;
                        using (var p = Round(new RectangleF(pad, y, w - 2 * pad, meter), meter)) using (var b = new SolidBrush(Color.FromArgb(50, 128, 128, 128))) g.FillPath(b, p);
                        if (win != null && s != "–" && win.Percent > 0)
                            using (var p = Round(new RectangleF(pad, y, Math.Max(meter, (w - 2 * pad) * (float)Math.Min(100, win.Percent) / 100), meter), meter))
                            using (var b = new SolidBrush(r.Stale ? t.Dim : win.Percent >= 70 ? ValueColor(win, false, t) : accent)) g.FillPath(b, p);
                        y += meter + 5 * scale;
                    }
                    var status = r.Error ?? (r.Usage == null ? "讀取中…" : "更新於 " + r.Usage.FetchedAtUtc.ToLocalTime().ToString(r.Stale ? "M/d HH:mm" : "HH:mm", CultureInfo.InvariantCulture) + (r.Stale ? "（可能不是最新）" : ""));
                    Text(g, status, text, r.Error != null ? t.Warn : t.Dim, pad, y + line / 2);
                    y += line + sep;
                }
            }
            return bmp;
        }
    }
}
