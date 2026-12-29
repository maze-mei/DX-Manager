using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DexManager.Utils;

namespace DexManager.Forms
{
    internal sealed partial class MiniControlBarForm
    {
        private const int BackgroundAlpha = 76;
        private bool _useLayeredSurface;
        private bool _surfaceDirty = true;

        internal void PresentLayeredSurface()
        {
            if (!_useLayeredSurface || !_surfaceDirty || !Visible || !IsHandleCreated) return;
            using (var surface = CreateLayeredSurface())
            {
                var screenDc = GetDC(IntPtr.Zero);
                var memoryDc = CreateCompatibleDC(screenDc);
                var bitmap = IntPtr.Zero;
                var previous = IntPtr.Zero;
                try
                {
                    if (screenDc == IntPtr.Zero || memoryDc == IntPtr.Zero)
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    var information = new SurfaceBitmapInfo
                    {
                        Size = Marshal.SizeOf(typeof(SurfaceBitmapInfo)),
                        Width = surface.Width,
                        Height = -surface.Height,
                        Planes = 1,
                        BitCount = 32
                    };
                    IntPtr pixels;
                    bitmap = CreateDIBSection(screenDc, ref information, 0, out pixels, IntPtr.Zero, 0);
                    if (bitmap == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                    var data = surface.LockBits(new Rectangle(Point.Empty, surface.Size),
                        ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        var row = new byte[surface.Width * 4];
                        for (var y = 0; y < surface.Height; y++)
                        {
                            Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                            Marshal.Copy(row, 0, IntPtr.Add(pixels, y * row.Length), row.Length);
                        }
                    }
                    finally { surface.UnlockBits(data); }
                    previous = SelectObject(memoryDc, bitmap);
                    if (previous == IntPtr.Zero || previous == new IntPtr(-1))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    var destination = new NativePoint { X = Left, Y = Top };
                    var source = new NativePoint();
                    var size = new SurfaceSize { Width = surface.Width, Height = surface.Height };
                    var blend = new SurfaceBlend { Operation = 0, Flags = 0, ConstantAlpha = 255, AlphaFormat = 1 };
                    if (!UpdateLayeredWindow(Handle, screenDc, ref destination, ref size,
                        memoryDc, ref source, 0, ref blend, 2))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    _surfaceDirty = false;
                }
                finally
                {
                    if (previous != IntPtr.Zero) SelectObject(memoryDc, previous);
                    if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                    if (memoryDc != IntPtr.Zero) DeleteDC(memoryDc);
                    if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        internal void UseOpaqueSurface()
        {
            if (!_useLayeredSurface) return;
            _useLayeredSurface = false;
            RecreateHandle();
            Invalidate(true);
        }

        private Bitmap CreateLayeredSurface()
        {
            var surface = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(surface))
            using (var path = CreateRoundedRectangle(ClientRectangle, CornerRadius))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.CompositingMode = CompositingMode.SourceCopy;
                using (var brush = new SolidBrush(Color.FromArgb(BackgroundAlpha, _theme.CardBackground)))
                    graphics.FillPath(brush, path);
                using (var border = new Pen(Color.FromArgb(BackgroundAlpha, _theme.CardBorder)))
                    graphics.DrawPath(border, path);
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.SetClip(path);
                if (!_collapsed)
                {
                    var bodyState = graphics.Save();
                    graphics.SetClip(new Rectangle(_bodyPanel.Location, _bodyPanel.ClientSize), CombineMode.Intersect);
                    var connectionState = graphics.Save();
                    graphics.TranslateTransform(_bodyPanel.Left + _connectionView.Left,
                        _bodyPanel.Top + _connectionView.Top);
                    _connectionView.DrawSurface(graphics);
                    graphics.Restore(connectionState);
                    foreach (var button in _commandButtons)
                        DrawSurfaceButton(graphics, button, _bodyPanel.Location);
                    graphics.Restore(bodyState);

                }
                DrawSurfaceButton(graphics, _collapseButton, Point.Empty);
                graphics.TranslateTransform(_autoHideToggle.Left, _autoHideToggle.Top);
                _autoHideToggle.DrawToggle(graphics);
            }
            return surface;
        }

        private static void DrawSurfaceButton(Graphics graphics, MiniControlButton button, Point offset)
        {
            var state = graphics.Save();
            graphics.TranslateTransform(offset.X + button.Left, offset.Y + button.Top);
            button.DrawSurface(graphics, BackgroundAlpha);
            graphics.Restore(state);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SurfaceSize { internal int Width, Height; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct SurfaceBlend { internal byte Operation, Flags, ConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)]
        private struct SurfaceBitmapInfo
        {
            internal int Size, Width, Height;
            internal short Planes, BitCount;
            internal int Compression, ImageSize, XPixelsPerMeter, YPixelsPerMeter, ColorsUsed, ColorsImportant;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr dc, ref SurfaceBitmapInfo information,
            uint colors, out IntPtr pixels, IntPtr section, uint offset);
        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr value);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr dc);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screenDc,
            ref NativePoint destination, ref SurfaceSize size, IntPtr sourceDc,
            ref NativePoint source, uint colorKey, ref SurfaceBlend blend, uint flags);
    }

    internal static class MiniBarIconPainter
    {
        private static readonly PointF[] OutlineOffsets = {
            new PointF(-1,0), new PointF(1,0), new PointF(0,-1), new PointF(0,1),
            new PointF(-0.7F,-0.7F), new PointF(0.7F,-0.7F), new PointF(-0.7F,0.7F), new PointF(0.7F,0.7F)
        };
        private static readonly PointF[] BodyOffsets = {
            new PointF(-0.2F,0), new PointF(0.2F,0), new PointF(0,-0.2F), new PointF(0,0.2F), PointF.Empty
        };
        // Reuse the existing alpha masks; no desktop capture or background sampling.
        internal static void DrawOutlined(Graphics graphics, Color foreground, Color outline, Action<Color> draw)
        {
            foreach (var offset in OutlineOffsets) DrawAt(graphics, offset, outline, draw);
            foreach (var offset in BodyOffsets) DrawAt(graphics, offset, foreground, draw);
        }
        private static void DrawAt(Graphics graphics, PointF offset, Color color, Action<Color> draw)
        {
            var state = graphics.Save();
            try { graphics.TranslateTransform(offset.X, offset.Y); draw(color); }
            finally { graphics.Restore(state); }
        }
    }
}
