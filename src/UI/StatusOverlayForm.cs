using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using PushToTalkMic.Core;

namespace PushToTalkMic.UI
{
    public sealed class StatusOverlayForm : Form
    {
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;
        private const int WM_NCHITTEST = 0x0084;
        private const int HTTRANSPARENT = -1;

        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;
        private const int ULW_ALPHA = 0x00000002;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd,
            IntPtr hdcDst,
            ref POINT pptDst,
            ref SIZE psize,
            IntPtr hdcSrc,
            ref POINT pprSrc,
            int crKey,
            ref BLENDFUNCTION pblend,
            int dwFlags);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int X,
            int Y,
            int cx,
            int cy,
            uint uFlags);

        private MicControlState _state = MicControlState.Disabled;
        private OverlayCorner _corner = OverlayCorner.BottomRight;
        private bool _shouldBeVisible;
        private bool _displayEventSubscribed;

        public StatusOverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            Size = new Size(124, 38);

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _displayEventSubscribed = true;
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(MA_NOACTIVATE);
                return;
            }

            if (m.Msg == WM_NCHITTEST)
            {
                m.Result = new IntPtr(HTTRANSPARENT);
                return;
            }

            base.WndProc(ref m);
        }

        public void UpdateDisplay(MicControlState state, OverlayCorner corner, bool visible)
        {
            if (IsDisposed)
            {
                return;
            }

            _state = state;
            _corner = corner;
            _shouldBeVisible = visible;

            if (!visible)
            {
                if (Visible)
                {
                    Hide();
                }
                return;
            }

            if (!IsHandleCreated)
            {
                CreateHandle();
            }

            RenderAndPosition();

            if (!Visible)
            {
                Show();
                RenderAndPosition();
                SetWindowPos(
                    Handle,
                    HWND_TOPMOST,
                    0,
                    0,
                    0,
                    0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }

        public void Reposition()
        {
            if (IsDisposed || !_shouldBeVisible)
            {
                return;
            }

            if (!IsHandleCreated)
            {
                return;
            }

            RenderAndPosition();
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            try
            {
                BeginInvoke(new MethodInvoker(Reposition));
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private float GetDpiScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IsHandleCreated ? Handle : IntPtr.Zero))
                {
                    float scale = g.DpiX / 96.0f;
                    if (scale < 1.0f) scale = 1.0f;
                    if (scale > 3.0f) scale = 3.0f;
                    return scale;
                }
            }
            catch
            {
                return 1.0f;
            }
        }

        private void RenderAndPosition()
        {
            float scale = GetDpiScale();
            string statusText;
            Color dotColor;
            Color dotHaloColor;
            Color borderColor;
            Color bgColor;

            switch (_state)
            {
                case MicControlState.Muted:
                    statusText = "静音中";
                    dotColor = Color.FromArgb(255, 239, 68, 68);
                    dotHaloColor = Color.FromArgb(90, 239, 68, 68);
                    borderColor = Color.FromArgb(160, 239, 68, 68);
                    bgColor = Color.FromArgb(228, 24, 24, 28);
                    break;
                case MicControlState.Talking:
                    statusText = "正在说话";
                    dotColor = Color.FromArgb(255, 34, 197, 94);
                    dotHaloColor = Color.FromArgb(115, 34, 197, 94);
                    borderColor = Color.FromArgb(180, 34, 197, 94);
                    bgColor = Color.FromArgb(232, 20, 30, 24);
                    break;
                default:
                    statusText = "已关闭";
                    dotColor = Color.FromArgb(255, 156, 163, 175);
                    dotHaloColor = Color.FromArgb(75, 156, 163, 175);
                    borderColor = Color.FromArgb(135, 156, 163, 175);
                    bgColor = Color.FromArgb(220, 32, 34, 38);
                    break;
            }

            int padX = (int)Math.Round(15 * scale);
            int padY = (int)Math.Round(8 * scale);
            int dotSize = (int)Math.Round(10 * scale);
            int gap = (int)Math.Round(8 * scale);
            int shadowPad = (int)Math.Round(4 * scale);

            using (Font textFont = new Font("Microsoft YaHei UI", 13.0f * scale, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                SizeF measured;
                using (Bitmap tmp = new Bitmap(1, 1, PixelFormat.Format32bppPArgb))
                using (Graphics mg = Graphics.FromImage(tmp))
                {
                    mg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    measured = mg.MeasureString(statusText, textFont, new PointF(0, 0), StringFormat.GenericTypographic);
                }

                int pillW = padX + dotSize + gap + (int)Math.Ceiling(measured.Width) + padX + (int)Math.Round(2 * scale);
                int minW = (int)Math.Round(104 * scale);
                if (pillW < minW) pillW = minW;

                int pillH = Math.Max((int)Math.Round(34 * scale), (int)Math.Ceiling(measured.Height) + padY * 2);
                int bmpW = pillW + shadowPad * 2;
                int bmpH = pillH + shadowPad * 2;

                using (Bitmap bmp = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        g.Clear(Color.Transparent);

                        RectangleF pillRect = new RectangleF(shadowPad, shadowPad, pillW, pillH);
                        float radius = pillH / 2.0f;

                        // Soft drop shadow
                        RectangleF shadowRect = new RectangleF(shadowPad, shadowPad + 1.5f * scale, pillW, pillH);
                        using (GraphicsPath shadowPath = CreatePillPath(shadowRect, radius))
                        using (SolidBrush shadowBrush = new SolidBrush(Color.FromArgb(72, 0, 0, 0)))
                        {
                            g.FillPath(shadowBrush, shadowPath);
                        }

                        // Pill background & crisp border
                        using (GraphicsPath pillPath = CreatePillPath(pillRect, radius))
                        {
                            using (SolidBrush bgBrush = new SolidBrush(bgColor))
                            {
                                g.FillPath(bgBrush, pillPath);
                            }

                            using (Pen borderPen = new Pen(borderColor, Math.Max(1.0f, 1.25f * scale)))
                            {
                                g.DrawPath(borderPen, pillPath);
                            }
                        }

                        // Status dot + halo
                        float dotX = pillRect.X + padX;
                        float dotY = pillRect.Y + (pillH - dotSize) / 2.0f;
                        float haloExtra = 2.6f * scale;
                        using (SolidBrush haloBrush = new SolidBrush(dotHaloColor))
                        {
                            g.FillEllipse(
                                haloBrush,
                                dotX - haloExtra,
                                dotY - haloExtra,
                                dotSize + haloExtra * 2f,
                                dotSize + haloExtra * 2f);
                        }

                        using (SolidBrush dotBrush = new SolidBrush(dotColor))
                        {
                            g.FillEllipse(dotBrush, dotX, dotY, dotSize, dotSize);
                        }

                        // Label text
                        float textX = dotX + dotSize + gap;
                        float textY = pillRect.Y + (pillH - measured.Height) / 2.0f;
                        using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(250, 250, 252)))
                        {
                            g.DrawString(statusText, textFont, textBrush, textX, textY, StringFormat.GenericTypographic);
                        }
                    }

                    Point targetPos = ComputeCornerLocation(bmpW, bmpH, scale);
                    ApplyLayeredBitmap(bmp, targetPos);
                }
            }
        }

        private Point ComputeCornerLocation(int width, int height, float scale)
        {
            Screen primary = Screen.PrimaryScreen;
            Rectangle wa = primary != null ? primary.WorkingArea : new Rectangle(0, 0, 1280, 720);
            int margin = (int)Math.Round(16 * scale);

            int x;
            int y;
            switch (_corner)
            {
                case OverlayCorner.TopRight:
                    x = wa.Right - width - margin;
                    y = wa.Top + margin;
                    break;
                case OverlayCorner.TopLeft:
                    x = wa.Left + margin;
                    y = wa.Top + margin;
                    break;
                case OverlayCorner.BottomLeft:
                    x = wa.Left + margin;
                    y = wa.Bottom - height - margin;
                    break;
                default:
                    x = wa.Right - width - margin;
                    y = wa.Bottom - height - margin;
                    break;
            }

            if (x < wa.Left) x = wa.Left;
            if (y < wa.Top) y = wa.Top;
            return new Point(x, y);
        }

        private void ApplyLayeredBitmap(Bitmap bitmap, Point location)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;

            try
            {
                memDc = CreateCompatibleDC(screenDc);
                hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);

                SIZE size = new SIZE();
                size.cx = bitmap.Width;
                size.cy = bitmap.Height;

                POINT pointSource = new POINT();
                pointSource.x = 0;
                pointSource.y = 0;

                POINT topPos = new POINT();
                topPos.x = location.X;
                topPos.y = location.Y;

                BLENDFUNCTION blend = new BLENDFUNCTION();
                blend.BlendOp = AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = AC_SRC_ALPHA;

                UpdateLayeredWindow(
                    Handle,
                    screenDc,
                    ref topPos,
                    ref size,
                    memDc,
                    ref pointSource,
                    0,
                    ref blend,
                    ULW_ALPHA);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                {
                    SelectObject(memDc, oldBitmap);
                }
                if (hBitmap != IntPtr.Zero)
                {
                    DeleteObject(hBitmap);
                }
                if (memDc != IntPtr.Zero)
                {
                    DeleteDC(memDc);
                }
                if (screenDc != IntPtr.Zero)
                {
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        private static GraphicsPath CreatePillPath(RectangleF rect, float radius)
        {
            float d = radius * 2f;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;

            GraphicsPath path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _displayEventSubscribed)
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                _displayEventSubscribed = false;
            }
            base.Dispose(disposing);
        }
    }
}
