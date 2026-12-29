using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using DexManager.Models;

internal static partial class ExperimentalFrameRateIntegrationTests
{
    private sealed class AlphaReferenceForm : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var parameters = base.CreateParams; parameters.ExStyle |= 0x08000080; return parameters; }
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct AppearancePoint { public int X, Y; }
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(AppearancePoint point);
    [DllImport("user32.dll", EntryPoint="SendMessageW")]
    private static extern IntPtr SendAppearanceMouse(IntPtr window,int message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "GetDC")]
    private static extern IntPtr GetAppearanceScreenDc(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "ReleaseDC")]
    private static extern int ReleaseAppearanceScreenDc(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "BitBlt", SetLastError = true)]
    private static extern bool CaptureAppearancePixels(IntPtr target, int x, int y,
        int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);

    private static void MiniBarAppearance(Type barType, AppLanguage language, AppTheme theme)
    {
        var working = Screen.PrimaryScreen.WorkingArea;
        var backdropColor = Color.FromArgb(20, 80, 140);
        var desktopVisible = false;
        using (var backdrop = new Form
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(working.Left + 100, working.Top + 50),
            ClientSize = new Size(240, 430),
            BackColor = backdropColor,
            ShowInTaskbar = false,
            TopMost = false
        })
        {
            backdrop.Show(); backdrop.Activate(); Application.DoEvents();
            using (var reference = new AlphaReferenceForm { FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual, Location = backdrop.PointToScreen(new Point(110, 12)),
                Size = new Size(60, 60), BackColor = Color.Red, Opacity = 0.5, ShowInTaskbar = false })
            using (var bar = (Form)Activator.CreateInstance(barType, Hidden, null,
                new object[] { backdrop.Handle, theme, "F8", true }, null))
            {
                bar.Location = backdrop.PointToScreen(new Point(30, 12));
                reference.Show(backdrop);
                bar.Show(backdrop); Application.DoEvents();
                Call(bar, "PresentLayeredSurface");
                Application.DoEvents(); Thread.Sleep(100);
                using (var surface = (Bitmap)Call(bar, "CreateLayeredSurface"))
                using (var actual = new Bitmap(backdrop.ClientSize.Width, backdrop.ClientSize.Height))
                {
                    var sample = surface.GetPixel(22, 32);
                    Check(sample.A == 76, "inside mini bar background uses 30-percent alpha");
                    var opaquePixels = 0;
                    for (var y = 34; y < 70; y++)
                    for (var x = 4; x < 40; x++)
                        if (surface.GetPixel(x, y).A == 255) opaquePixels++;
                    Check(opaquePixels > 8, "inside mini bar keeps icon strokes fully opaque");
                    var origin = backdrop.PointToScreen(Point.Empty);
                    using (var graphics = Graphics.FromImage(actual))
                    {
                        var targetDc = graphics.GetHdc();
                        var screenDc = GetAppearanceScreenDc(IntPtr.Zero);
                        try
                        {
                            if (!CaptureAppearancePixels(targetDc, 0, 0, actual.Width, actual.Height,
                                screenDc, origin.X, origin.Y, 0x40CC0020))
                                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                        }
                        finally
                        {
                            ReleaseAppearanceScreenDc(IntPtr.Zero, screenDc);
                            graphics.ReleaseHdc(targetDc);
                        }
                    }
                    var observed = actual.GetPixel(bar.Left - origin.X + 22, bar.Top - origin.Y + 32);
                    var referencePixel = actual.GetPixel(132, 44);
                    var expected = Color.FromArgb(
                        (sample.R * sample.A + backdropColor.R * (255 - sample.A)) / 255,
                        (sample.G * sample.A + backdropColor.G * (255 - sample.A)) / 255,
                        (sample.B * sample.A + backdropColor.B * (255 - sample.A)) / 255);
                    actual.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        "mini-bar-composited-" + language + "-" + theme + ".png"));
                    desktopVisible = actual.GetPixel(220, 90).ToArgb() == backdropColor.ToArgb();
                    if (!desktopVisible)
                        Console.WriteLine("SKIP desktop composition/hit-test comparison: another foreground window covers the test backdrop; buffer alpha and native message clicks are still verified.");
                    else if (referencePixel.ToArgb() != backdropColor.ToArgb())
                        Check(Math.Abs(observed.R - expected.R) < 8 &&
                            Math.Abs(observed.G - expected.G) < 8 && Math.Abs(observed.B - expected.B) < 8,
                            "desktop composition matches the translucent background");
                    else
                    {
                        var referencePoint = reference.PointToScreen(new Point(22, 32));
                        Check(WindowFromPoint(new AppearancePoint { X = referencePoint.X, Y = referencePoint.Y }) == reference.Handle,
                            "the standard alpha reference window is present despite its omission from screen capture");
                        Console.WriteLine("SKIP compositor pixel comparison: this capture omits standard alpha tool windows with this no-activate style.");
                    }
                    using (var rendered = new Bitmap(100, bar.Height + 24))
                    {
                        using (var graphics = Graphics.FromImage(rendered))
                        {
                            graphics.Clear(backdropColor);
                            graphics.DrawImageUnscaled(surface, 28, 12);
                        }
                        rendered.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                            "mini-bar-alpha-render-" + language + "-" + theme + ".png"));
                    }
                }
                var toggle = (Control)Field(bar, "_autoHideToggle");
                var track = (Rectangle)toggle.GetType().GetProperty("ToggleBounds", Hidden).GetValue(toggle, null);
                Check(track.Width == 27 && track.Height == 14,
                    "the mini bar switch renders at seventy percent of the original size");
                var hitPoint = toggle.PointToScreen(new Point(track.Left + track.Width / 2,
                    track.Top + track.Height / 2));
                if (desktopVisible) Check(WindowFromPoint(new AppearancePoint { X = hitPoint.X, Y = hitPoint.Y }) == toggle.Handle,
                    "the layered footer switch remains a Windows mouse target");
                var checkBox=(CheckBox)toggle;var initial=checkBox.Checked;int changes=0;
                checkBox.CheckedChanged+=delegate {changes++;};
                var coordinate=new IntPtr(((track.Top+track.Height/2)<<16)|(track.Left+track.Width/2));
                SendAppearanceMouse(toggle.Handle,0x0021,backdrop.Handle,new IntPtr(0x02010001));
                SendAppearanceMouse(toggle.Handle,0x0201,new IntPtr(1),coordinate);
                SendAppearanceMouse(toggle.Handle,0x0202,IntPtr.Zero,coordinate);
                Check(checkBox.Checked!=initial&&changes==1,"native mouse down/up toggles the non-activating mini-bar switch exactly once");
                SendAppearanceMouse(toggle.Handle,0x0201,new IntPtr(1),coordinate);
                SendAppearanceMouse(toggle.Handle,0x0202,IntPtr.Zero,coordinate);
                Check(checkBox.Checked==initial&&changes==2,"a second native click turns auto-hide back off");
                var button = (Control)((System.Collections.IList)Field(bar, "_commandButtons"))[0];
                hitPoint = button.PointToScreen(new Point(2, 2));
                if (desktopVisible) Check(WindowFromPoint(new AppearancePoint { X = hitPoint.X, Y = hitPoint.Y }) == button.Handle,
                    "the full command button area remains clickable over a translucent background");
            }
            using (var outside = (Form)Activator.CreateInstance(barType, Hidden, null,
                new object[] { backdrop.Handle, theme, "F8" }, null))
            {
                Check(!(bool)Field(outside, "_useLayeredSurface") && outside.Opacity == 1,
                    "outside placement retains the ordinary opaque window rendering");
                outside.Show();Application.DoEvents();
                var check=(CheckBox)Field(outside,"_autoHideToggle");var before=check.Checked;
                var point=new IntPtr((check.Height/2<<16)|(check.Width/2));
                SendAppearanceMouse(check.Handle,0x0201,new IntPtr(1),point);
                SendAppearanceMouse(check.Handle,0x0202,IntPtr.Zero,point);
                Check(check.Checked!=before,"native click also toggles the opaque outside mini bar");
            }
        }
    }
}
