using System;
using System.Drawing;
using System.Windows.Forms;

namespace AiUsageTaskbar
{
    /// <summary>A borderless window with per-pixel transparency that never takes focus.</summary>
    internal class LayeredWindow : NativeWindow, IDisposable
    {
        const int WS_POPUP = unchecked((int)0x80000000), TOPMOST = 0x8, TOOLWINDOW = 0x80, LAYERED = 0x80000, NOACTIVATE = 0x8000000;
        const uint NOSIZE = 1, NOMOVE = 2, NOACTIVATE_POS = 0x10, SHOW = 0x40, HIDE = 0x80;
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        public bool Visible { get; private set; }

        /// <param name="owner">Windows keeps an owned window above its owner, even when the taskbar is clicked.</param>
        public LayeredWindow(IntPtr owner)
        {
            CreateHandle(new CreateParams { Caption = "AI Usage Taskbar", Parent = owner, Style = WS_POPUP, ExStyle = TOPMOST | TOOLWINDOW | LAYERED | NOACTIVATE });
        }

        /// <summary>False once Explorer restarts, because Windows destroys owned windows with their owner.</summary>
        public bool Alive { get { return Handle != IntPtr.Zero && Native.IsWindow(Handle); } }

        public void Draw(Bitmap bmp, Point at)
        {
            var screen = Native.GetDC(IntPtr.Zero);
            var dc = Native.CreateCompatibleDC(screen);
            var hbmp = bmp.GetHbitmap(Color.FromArgb(0));
            var old = Native.SelectObject(dc, hbmp);
            try
            {
                var pos = new Native.POINT { X = at.X, Y = at.Y };
                var size = new Native.SIZE { W = bmp.Width, H = bmp.Height };
                var zero = new Native.POINT();
                var blend = new Native.BLEND { Alpha = 255, Format = 1 };
                Native.UpdateLayeredWindow(Handle, screen, ref pos, ref size, dc, ref zero, 0, ref blend, 2);
            }
            finally
            {
                Native.SelectObject(dc, old); Native.DeleteObject(hbmp); Native.DeleteDC(dc); Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        public void Show() { Visible = true; Native.SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE_POS | SHOW); }
        public void Hide() { if (!Visible) return; Visible = false; Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, NOSIZE | NOMOVE | NOACTIVATE_POS | HIDE | 4); }
        public void Dispose() { if (Alive) DestroyHandle(); }
    }
}
