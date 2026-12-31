using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;

namespace AiUsageTaskbar
{
    /// <summary>What to draw for one service.</summary>
    public sealed class Row
    {
        public string Name;
        /// <summary>Shown on the taskbar, where space is short. Null means Name.</summary>
        public string ShortName;
        public string BarName { get { return ShortName ?? Name; } }
        public Color Accent;
        public Usage Usage;
        public bool Stale;
        public string Error;
        public bool ShowFiveHour = true, ShowWeek = true;
        /// <summary>Show what is left instead of what is used. Colors go by use either way.</summary>
        public bool Remaining;
    }

    /// <summary>The user's text settings.</summary>
    public sealed class TextStyle
    {
        public string Family { get; set; }
        /// <summary>0 small, 1 medium, 2 large.</summary>
        public int Size { get; set; }
        public bool Bold { get; set; }
        public TextStyle() { Family = "Yu Gothic UI"; Size = 2; Bold = true; }
        public float Factor { get { return Size <= 0 ? 0.9f : Size == 1 ? 1f : 1.12f; } }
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
        public static string Percent(Window w, DateTime nowUtc, bool remaining = false)
        {
            if (w == null || (w.ResetsAtUtc.HasValue && w.ResetsAtUtc.Value <= nowUtc)) return "–";
            // Used rounds down, so that 100 used (or 0 left) only shows when the limit is really reached.
            int used = (int)Math.Floor(Math.Max(0, Math.Min(100, w.Percent)) + 1e-6);
            return (remaining ? 100 - used : used).ToString(CultureInfo.InvariantCulture);
        }

        static Color ValueColor(Window w, bool stale, Theme t)
        {
            if (stale || w == null) return t.Dim;
            return w.Percent >= 90 ? t.Crit : w.Percent >= 70 ? t.Warn : t.Text;
        }

        // Kept, because a Font goes on using its family.
        static readonly Dictionary<string, FontFamily> Families = new Dictionary<string, FontFamily>();

        static Font F(string family, float px, bool bold)
        {
            FontFamily f;
            if (!Families.TryGetValue(family ?? "", out f))
            {
                try { f = new FontFamily(family ?? ""); }
                catch (ArgumentException) { f = new FontFamily(GenericFontFamilies.SansSerif); } // not installed
                Families[family ?? ""] = f;
            }
            var s = bold ? FontStyle.Bold : FontStyle.Regular;
            // Some families lack a regular or a bold style.
            if (!f.IsStyleAvailable(s)) s = f.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : f.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Italic;
            return new Font(f, px, s, GraphicsUnit.Pixel);
        }

        static Graphics Begin(Bitmap b)
        {
            var g = Graphics.FromImage(b);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // ClearType can't be used on a transparent bitmap
            return g;
        }

        static float Width(Graphics g, string s, Font f) { return g.MeasureString(s, f, PointF.Empty, StringFormat.GenericTypographic).Width; }

        static void Text(Graphics g, string s, Font f, Color c, float x, float midY)
        {
            using (var b = new SolidBrush(c)) g.DrawString(s, f, b, x, Snap(f, midY - f.GetHeight(g) / 2), StringFormat.GenericTypographic);
        }

        /// <summary>Moves text up or down so that its baseline falls on a whole pixel, which keeps small text sharp.</summary>
        static float Snap(Font f, float y)
        {
            float baseline = y + f.Size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);
            return y + (float)Math.Round(baseline) - baseline;
        }

        /// <summary>Centers the visible letters vertically. Centering the line instead leaves them off-center, because fonts add uneven space.</summary>
        static void MidText(Graphics g, string s, Font f, Color c, float x, float midY)
        {
            var r = Ink(s, f);
            using (var b = new SolidBrush(c)) g.DrawString(s, f, b, x, Snap(f, midY - r.Y - r.Height / 2), StringFormat.GenericTypographic);
        }

        /// <summary>Puts the first letter over the tens digit and the second over the ones digit. Letters too wide for that move apart evenly.</summary>
        static void LabelOver(Graphics g, string two, Font f, Color c, float mid, float digit, float minGap, float midY)
        {
            RectangleF a = Ink(two.Substring(0, 1), f), b = Ink(two.Substring(1), f);
            float half = Math.Max(digit, a.Width / 2 + minGap + b.Width / 2) / 2;
            Text(g, two.Substring(0, 1), f, c, mid - half - a.X - a.Width / 2, midY);
            Text(g, two.Substring(1), f, c, mid + half - b.X - b.Width / 2, midY);
        }

        /// <summary>The area the letters really cover when drawn at 0,0.</summary>
        static RectangleF Ink(string s, Font f)
        {
            using (var p = new GraphicsPath())
            {
                p.AddString(s, f.FontFamily, (int)f.Style, f.Size, PointF.Empty, StringFormat.GenericTypographic);
                return p.GetBounds();
            }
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
        public const float MinExtra = -2, MaxExtra = 60;

        /// <summary>One capsule per service, side by side: the name on the left, then each label above its number.</summary>
        /// <param name="extra">Added to each gap, at 100% scale. This is how the user's width is kept, so it still fits when the shown items change.</param>
        public static Bitmap Bar(IList<Row> rows, float scale, bool light, DateTime nowUtc, float extra = 0, TextStyle style = null)
        {
            var t = Theme.For(light);
            style = style ?? new TextStyle(); float fs = scale * style.Factor;
            extra = Math.Max(MinExtra, Math.Min(MaxExtra, extra));
            float h = 40 * scale, gap = (5 + extra) * scale, between = 4 * scale;
            float labelY = 12 * scale, valueY = 27 * scale;
            using (var name = F(style.Family, 12.5f * fs, style.Bold))
            using (var label = F(style.Family, 11 * fs, style.Bold))
            using (var value = F(style.Family, 14 * fs, style.Bold))
            using (var unit = F(style.Family, 10.5f * fs, style.Bold))
            using (var probe = new Bitmap(1, 1))
            using (var m = Begin(probe))
            {
                // Fixed columns, so the bar doesn't jump when a number changes. "100%" runs a little into the gaps.
                float percent = Width(m, "%", unit), number = Width(m, "88", value) + percent;
                // One name width for all, so that the capsules match.
                float names = rows.Select(r => Width(m, r.BarName, name)).DefaultIfEmpty(0).Max();
                Func<Row, float> size = r => gap + names + gap + Shown(r).Count() * (number + gap);
                float total = rows.Sum(size) + between * (rows.Count - 1);
                var bmp = new Bitmap(Math.Max(1, (int)Math.Ceiling(total)), (int)Math.Ceiling(h), PixelFormat.Format32bppPArgb);
                using (var g = Begin(bmp))
                {
                    g.Clear(Color.FromArgb(1, 0, 0, 0)); // invisible, but lets the space between the capsules take clicks
                    float x = 0;
                    foreach (var r in rows)
                    {
                        float w = size(r);
                        using (var p = Round(new RectangleF(x, 0, w - 1, h - 1), 24 * scale))
                        using (var b = new SolidBrush(t.Capsule)) g.FillPath(b, p);
                        MidText(g, r.BarName, name, Darken(r.Accent, light), x + gap, (h - 1) / 2);
                        float center = x + gap + names + gap + number / 2;
                        foreach (var five in Shown(r))
                        {
                            var win = r.Usage == null ? null : five ? r.Usage.FiveHour : r.Usage.Week;
                            var s = Percent(win, nowUtc, r.Remaining); var known = s != "–";
                            if (s.Length == 1 && known) s = "0" + s;
                            // "100%" is drawn a little smaller, so that the bar keeps its width and nothing touches.
                            float fit = Math.Min(1, (number + gap / 2) / (Width(m, s, value) + percent));
                            using (var vf = new Font(value.FontFamily, value.Size * fit, value.Style, GraphicsUnit.Pixel))
                            using (var uf = new Font(unit.FontFamily, unit.Size * fit, unit.Style, GraphicsUnit.Pixel))
                            {
                                // The number and its % sign are centered in the column as one.
                                float sw = Width(m, s, vf); var ink = Ink(s, vf);
                                float at = (float)Math.Round(center - (ink.X + (known ? sw + Ink("%", uf).Right : ink.Right)) / 2);
                                LabelOver(g, five ? "5h" : "WK", label, t.Dim, at + sw / 2, Width(m, "8", value), scale, labelY);
                                Text(g, s, vf, ValueColor(win, r.Stale || !known, t), at, valueY);
                                if (known) Text(g, "%", uf, t.Dim, at + sw, valueY + scale);
                            }
                            center += number + gap;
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
            foreach (var r in rows) n += 2 + (r.ShowFiveHour ? 1 : 0) + (r.ShowWeek ? 1 : 0);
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

        public static Bitmap Panel(IList<Row> rows, float scale, bool light, DateTime nowUtc, string family = "Yu Gothic UI")
        {
            var t = Theme.For(light);
            float pad = 14 * scale, line = 21 * scale, meter = 5 * scale, w = 320 * scale;
            float block = line + 2 * (line + meter + 5 * scale) + line, sep = 10 * scale;
            var bmp = new Bitmap((int)w, (int)Math.Ceiling(pad * 2 + rows.Count * block + (rows.Count - 1) * sep), PixelFormat.Format32bppPArgb);
            using (var head = F(family, 14 * scale, true))
            using (var text = F(family, 12 * scale, false))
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
                        var s = Percent(win, nowUtc, r.Remaining);
                        Text(g, (five ? "5 小時  " : "每週  ") + (s == "–" ? s : (r.Remaining ? "剩餘 " : "已用 ") + s + "%"), text, ValueColor(win, r.Stale || s == "–", t), pad, y + line / 2);
                        var reset = ResetText(win, nowUtc);
                        Text(g, reset, text, t.Dim, right - Width(g, reset, text), y + line / 2);
                        y += line;
                        using (var p = Round(new RectangleF(pad, y, w - 2 * pad, meter), meter)) using (var b = new SolidBrush(Color.FromArgb(50, 128, 128, 128))) g.FillPath(b, p);
                        float shown = win == null ? 0 : (float)Math.Max(0, Math.Min(100, r.Remaining ? 100 - win.Percent : win.Percent));
                        if (s != "–" && shown > 0)
                            using (var p = Round(new RectangleF(pad, y, Math.Max(meter, (w - 2 * pad) * shown / 100), meter), meter))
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
