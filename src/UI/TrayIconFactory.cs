using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using PushToTalkMic.Core;

namespace PushToTalkMic.UI
{
    public static class TrayIconFactory
    {
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon CreateTrayIcon(MicControlState state)
        {
            using (Bitmap bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.Clear(Color.Transparent);

                    Color badgeFill;
                    Color badgeBorder;
                    switch (state)
                    {
                        case MicControlState.Muted:
                            badgeFill = Color.FromArgb(255, 220, 38, 38);
                            badgeBorder = Color.FromArgb(255, 153, 27, 27);
                            break;
                        case MicControlState.Talking:
                            badgeFill = Color.FromArgb(255, 22, 163, 74);
                            badgeBorder = Color.FromArgb(255, 21, 128, 61);
                            break;
                        default:
                            badgeFill = Color.FromArgb(255, 107, 114, 128);
                            badgeBorder = Color.FromArgb(255, 75, 85, 99);
                            break;
                    }

                    using (SolidBrush bgBrush = new SolidBrush(badgeFill))
                    {
                        g.FillEllipse(bgBrush, 1.5f, 1.5f, 29f, 29f);
                    }

                    using (Pen borderPen = new Pen(badgeBorder, 1.5f))
                    {
                        g.DrawEllipse(borderPen, 1.5f, 1.5f, 29f, 29f);
                    }

                    // Draw crisp white microphone silhouette
                    DrawMicrophoneGlyph(g, Color.White);

                    if (state == MicControlState.Talking)
                    {
                        // Crisp sound-wave arcs on both sides of the capsule
                        using (Pen wavePen = new Pen(Color.FromArgb(235, 255, 255, 255), 1.8f))
                        {
                            wavePen.StartCap = LineCap.Round;
                            wavePen.EndCap = LineCap.Round;
                            g.DrawArc(wavePen, 3.8f, 8.2f, 6.2f, 10.6f, 130f, 100f);
                            g.DrawArc(wavePen, 22.0f, 8.2f, 6.2f, 10.6f, -50f, 100f);
                        }
                    }
                    else if (state == MicControlState.Muted)
                    {
                        // High-contrast diagonal mute slash (dark casing + bright white strike)
                        using (Pen casingPen = new Pen(Color.FromArgb(255, 185, 28, 28), 4.4f))
                        {
                            casingPen.StartCap = LineCap.Round;
                            casingPen.EndCap = LineCap.Round;
                            g.DrawLine(casingPen, 7.2f, 7.2f, 24.8f, 24.8f);
                        }
                        using (Pen slashPen = new Pen(Color.White, 2.3f))
                        {
                            slashPen.StartCap = LineCap.Round;
                            slashPen.EndCap = LineCap.Round;
                            g.DrawLine(slashPen, 7.2f, 7.2f, 24.8f, 24.8f);
                        }
                    }
                }

                return BitmapToClonedIcon(bmp);
            }
        }

        public static Icon CreateAppIcon()
        {
            return CreateTrayIcon(MicControlState.Talking);
        }

        private static void DrawMicrophoneGlyph(Graphics g, Color color)
        {
            using (SolidBrush fgBrush = new SolidBrush(color))
            using (GraphicsPath capsule = CreateRoundedRectPath(12.2f, 6.2f, 7.6f, 11.4f, 3.8f))
            {
                g.FillPath(fgBrush, capsule);
            }

            using (Pen standPen = new Pen(color, 2.0f))
            {
                standPen.StartCap = LineCap.Round;
                standPen.EndCap = LineCap.Round;

                // U-shaped cradle around lower part of capsule
                g.DrawArc(standPen, 9.5f, 9.8f, 13.0f, 10.8f, 0f, 180f);
                // Vertical stem
                g.DrawLine(standPen, 16.0f, 20.6f, 16.0f, 24.6f);
                // Horizontal base
                g.DrawLine(standPen, 12.2f, 24.8f, 19.8f, 24.8f);
            }
        }

        private static GraphicsPath CreateRoundedRectPath(float x, float y, float width, float height, float radius)
        {
            float d = radius * 2f;
            if (d > width) d = width;
            if (d > height) d = height;

            GraphicsPath path = new GraphicsPath();
            path.AddArc(x, y, d, d, 180f, 90f);
            path.AddArc(x + width - d, y, d, d, 270f, 90f);
            path.AddArc(x + width - d, y + height - d, d, d, 0f, 90f);
            path.AddArc(x, y + height - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private static Icon BitmapToClonedIcon(Bitmap bmp)
        {
            IntPtr hIcon = bmp.GetHicon();
            try
            {
                using (Icon tempIcon = Icon.FromHandle(hIcon))
                {
                    return (Icon)tempIcon.Clone();
                }
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
    }
}
