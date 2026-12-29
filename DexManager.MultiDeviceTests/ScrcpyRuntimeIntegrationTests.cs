using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DexManager.Forms;
using DexManager.Models;
using DexManager.Services;
using DexManager.Utils;

internal static class ScrcpyRuntimeIntegrationTests
{
    private static int checks;
    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception(name);
        checks++; Console.WriteLine("PASS " + name);
    }
    private static int Count(string text, string marker)
    {
        int count = 0, offset = 0;
        while ((offset = text.IndexOf(marker, offset, StringComparison.Ordinal)) >= 0)
        { count++; offset += marker.Length; }
        return count;
    }
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--version")
        {
            Console.WriteLine("scrcpy 5.2");
            return 0;
        }
        if (args.Length > 0 && args[0] == "--serial") return RunFakeScrcpy(args);
        if (args.Length > 0 && args[0] == "-s")
        {
            if (args.Contains("get-state")) Console.WriteLine("device");
            return 0;
        }
        if (args.Length > 0 && args[0] == "devices")
        {
            Console.WriteLine("List of devices attached\nfixture-usb\tdevice model:WindowFixture");
            return 0;
        }

        DeviceRuntimeServiceSet runtime = null;
        try
        {
            LocalizationService.Apply(AppLanguage.Korean);
            var scrcpy = args[0];
            var log = new LogService();
            var runner = new ProcessRunner(log);
            var adb = new AdbService(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "not-a-phone-adb.exe"), 1000, runner, log);
            var settings = AppSettings.CreateDefault();
            var store = new SettingsService(log);
            var path = new PathService(store, log, runner);
            var launch = new ScrcpyLaunchCoordinator();
            var factory = new DeviceRuntimeServiceFactory(scrcpy, adb.AdbPath, 3000,
                runner, adb, launch, store, settings, log, new DeviceRuntimeSessionRegistry());
            runtime = factory.Create();
            Check(runtime.Scrcpy.RuntimeInfo.MajorVersion == 5 && runtime.Scrcpy.RuntimeInfo.MinorVersion == 2 &&
                runtime.Scrcpy.RuntimeInfo.ReportedVersion == "5.2",
                "actual product detects the selected scrcpy full version 5.2");
            Check(runtime.Scrcpy.ReadReportedVersion() == "5.2",
                "diagnostics read the selected executable rather than a hard-coded version");
            var help = runner.Run(scrcpy, "--help", Path.GetDirectoryName(scrcpy), 5000, false);
            var helpText = (help.StandardOutput ?? "") + (help.StandardError ?? "");
            foreach (var option in new[] { "--hwdec", "--keep-active", "--display-id", "--new-display",
                "--no-vd-destroy-content", "--shortcut-mod", "--flex-display", "--vd-name", "--vd-desktop-mode" })
                Check(help.IsSuccess && helpText.Contains(option), "the official 5.2 client supports " + option);
            var dex = runtime.Scrcpy.BuildArguments(settings.Scrcpy, 31, "fixture-phone");
            Check(Count(dex, "--hwdec=auto") == 1, "DeX explicitly selects automatic hardware decoding once");
            var method = typeof(SingleWindowService).GetMethod("BuildArguments",
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                new[] { typeof(int), typeof(SingleWindowSlotSettings), typeof(string) }, null);
            for (var slot = 1; slot <= 3; slot++)
            {
                var options = settings.SingleWindowSlots[slot - 1];
                options.StartAppPackage = "com.android.settings";
                var command = (string)method.Invoke(runtime.SingleWindows,
                    new object[] { slot, options, "fixture-phone" });
                Check(Count(command, "--hwdec=auto") == 1,
                    "single-window " + slot + " explicitly selects auto decoding once");
                Check(!command.Contains("--vd-desktop-mode"), "desktop mode defaults off");
                options.AdditionalArguments = "--vd-desktop-mode --no-audio";
                command = (string)method.Invoke(runtime.SingleWindows,
                    new object[] { slot, options, "fixture-phone" });
                Check(Count(command, "--vd-desktop-mode") == 1 && command.Contains("--no-audio"),
                    "desktop mode opt-in on slot " + slot);
                bool incompatible = false;
                try { ScrcpyService.ValidateAdditionalArguments("--no-vd-system-decorations --vd-desktop-mode"); }
                catch (InvalidOperationException) { incompatible = true; }
                Check(incompatible, "incompatible system decoration settings rejected");
                options.AdditionalArguments = "--hwdec=disabled";
                command = (string)method.Invoke(runtime.SingleWindows,
                    new object[] { slot, options, "fixture-phone" });
                Check(!command.Contains("--hwdec=auto") && Count(command, "--hwdec=disabled") == 1,
                    "single-window " + slot + " preserves an explicit software-decoding override");
            }
            settings.Scrcpy.AdditionalArguments = "--hwdec=d3d11va";
            dex = runtime.Scrcpy.BuildArguments(settings.Scrcpy, 31, "fixture-phone");
            Check(!dex.Contains("--hwdec=auto") && Count(dex, "--hwdec=d3d11va") == 1,
                "DeX preserves an explicit decoder without duplicate arguments");
            settings.Scrcpy.AdditionalArguments = "--hwdec disabled";
            dex = runtime.Scrcpy.BuildArguments(settings.Scrcpy, 31, "fixture-phone");
            Check(!dex.Contains("--hwdec=auto") && dex.Contains("--hwdec disabled"),
                "space-separated explicit decoder overrides are also respected");
            var environment = new EnvironmentCheckService(adb, runtime.Scrcpy, path, log,
                store, settings, () => string.Empty);
            var entries = new List<EnvironmentCheckItem>();
            typeof(EnvironmentCheckService).GetMethod("AddScrcpyVersionCheck",
                BindingFlags.Instance | BindingFlags.NonPublic).Invoke(environment, new object[] { entries });
            Check(entries.Count == 1 && entries[0].Message == "5.2" &&
                entries[0].Status == EnvironmentCheckStatus.Passed,
                "environment inspection includes the actual complete scrcpy version");
            var field = typeof(ScrcpyService).GetField("_scrcpyPath",
                BindingFlags.Instance | BindingFlags.NonPublic);
            field.SetValue(runtime.Scrcpy, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "missing-scrcpy.exe"));
            entries.Clear();
            typeof(EnvironmentCheckService).GetMethod("AddScrcpyVersionCheck",
                BindingFlags.Instance | BindingFlags.NonPublic).Invoke(environment, new object[] { entries });
            Check(entries.Count == 1 && entries[0].Status == EnvironmentCheckStatus.Warning &&
                entries[0].Message.Contains("실패"),
                "an unreadable executable reports version failure without inventing a version");
            field.SetValue(runtime.Scrcpy, scrcpy);
            TestPhoneKeepActive();
            TestWindowPositionLifecycle();
            Console.WriteLine("PASS scrcpy runtime integration: " + checks);
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { if (runtime != null) { runtime.Scrcpy.Dispose(); runtime.SingleWindows.Dispose(); runtime.FileTransfers.Dispose(); runtime.PhoneTransfers.Dispose(); runtime.CompanionGuardian.Dispose(); } }
    }

    private const string FixtureDirectory = "DXM_KEEP_ACTIVE_TEST_DIRECTORY";

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }
    [DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    private static extern bool MoveFixtureWindow(IntPtr handle, IntPtr after,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "ClientToScreen")]
    private static extern bool ReadClientOrigin(IntPtr handle, ref ScreenPoint point);

    private static void TestWindowPositionLifecycle()
    {
        var directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "window-position-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        Environment.SetEnvironmentVariable(FixtureDirectory, directory);
        var executable = Assembly.GetExecutingAssembly().Location;
        try
        {
            using (var log = new LogService())
            {
                var settings = AppSettings.CreateDefault();
                settings.Features.RememberScrcpyWindowPosition = true;
                var store = (SettingsService)Activator.CreateInstance(typeof(SettingsService),
                    BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { log, directory }, null);
                var registry = new DeviceRuntimeSessionRegistry();
                var aliases = (Dictionary<string, string>)typeof(DeviceRuntimeSessionRegistry)
                    .GetField("_identityByTransport", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(registry);
                aliases["fixture-usb"] = "physical-position-phone";
                aliases["192.0.2.1:5555"] = "physical-position-phone";
                var runner = new ProcessRunner(log);
                var adb = new AdbService(executable, 1000, runner, log);
                using (var transfers = new FileTransferCoordinator(executable, settings, log, registry))
                using (var viewer = new ScrcpyService(executable, 4000, runner, adb,
                    new ScrcpyLaunchCoordinator(), transfers, log))
                {
                    var trackerType = typeof(ScrcpyService).Assembly.GetType(
                        "DexManager.Services.ScrcpyWindowPositionService", true);
                    var tracker = Activator.CreateInstance(trackerType,
                        BindingFlags.NonPublic | BindingFlags.Instance, null,
                        new object[] { settings, store, registry, log }, null);
                    typeof(ScrcpyService).GetProperty("WindowPositions",
                        BindingFlags.NonPublic | BindingFlags.Instance).SetValue(viewer, tracker, null);
                    viewer.Start(settings.Scrcpy, 31, "fixture-usb");
                    var handle = viewer.MainWindowHandle;
                    var area = Screen.FromHandle(handle).WorkingArea;
                    Check(MoveFixtureWindow(handle, IntPtr.Zero, area.Left + 80,
                        area.Top + 80, 0, 0, 0x15), "the fixture window moves through the ordinary Windows API");
                    var expected = new ScreenPoint();
                    Check(ReadClientOrigin(handle, ref expected),
                        "window tracking uses SDL-compatible client coordinates");
                    var cache = (System.Collections.IDictionary)trackerType.GetField("_windows",
                        BindingFlags.NonPublic | BindingFlags.Instance).GetValue(tracker);
                    Check(SpinWait.SpinUntil(() =>
                    {
                        if (cache.Count != 1) return false;
                        var entry = cache.Values.Cast<object>().Single();
                        var position = (ScrcpyWindowPosition)entry.GetType().GetField("LastPosition",
                            BindingFlags.NonPublic | BindingFlags.Instance).GetValue(entry);
                        return position != null && position.X == expected.X && position.Y == expected.Y;
                    }, 4000), "the existing window monitor observes a moved scrcpy window");

                    var process = (Process)typeof(ScrcpyService).GetField("_process",
                        BindingFlags.NonPublic | BindingFlags.Instance).GetValue(viewer);
                    Check(process.CloseMainWindow(), "the fixture closes using its own window close action");
                    Check(SpinWait.SpinUntil(() => settings.ScrcpyWindowPositions.Count == 1, 4000),
                        "closing the scrcpy window persists its last observed position");
                    var saved = store.Load().ScrcpyWindowPositions.Single();
                    Check(saved.DeviceIdentity == "physical-position-phone" && saved.Mode == 0 &&
                        saved.X == expected.X && saved.Y == expected.Y,
                        "position persistence retains the physical phone, DeX mode and exact client origin");
                    var arguments = viewer.BuildArguments(settings.Scrcpy, 31, "192.0.2.1:5555");
                    Check(arguments.Contains("--window-x=" + expected.X) &&
                        arguments.Contains("--window-y=" + expected.Y),
                        "a Wi-Fi launch restores the position saved for the same phone on USB");
                    Check(!viewer.BuildArguments(settings.Scrcpy, 31, "other-phone").Contains("--window-x"),
                        "another phone receives no position from this session");
                    settings.Scrcpy.AdditionalArguments = "--window-x=10 --window-y=20";
                    arguments = viewer.BuildArguments(settings.Scrcpy, 31, "fixture-usb");
                    Check(Count(arguments, "--window-x") == 1 && arguments.Contains("--window-x=10"),
                        "explicit advanced window coordinates keep precedence over remembered coordinates");
                    settings.Features.RememberScrcpyWindowPosition = false;
                    settings.Scrcpy.AdditionalArguments = string.Empty;
                    Check(!viewer.BuildArguments(settings.Scrcpy, 31, "fixture-usb").Contains("--window-x"),
                        "turning position memory off removes automatic launch coordinates");
                    settings.Features.RememberScrcpyWindowPosition = true;
                    using (var single = new SingleWindowService(executable, 4000, adb,
                        new ScrcpyLaunchCoordinator(), viewer.RuntimeInfo, transfers, log, registry))
                    {
                        typeof(SingleWindowService).GetProperty("WindowPositions",
                            BindingFlags.NonPublic | BindingFlags.Instance).SetValue(single, tracker, null);
                        var slot = settings.SingleWindowSlots[0];
                        slot.StartAppPackage = "com.android.settings";
                        single.Start(1, slot, "fixture-usb");
                        var appHandle = single.MainWindowHandle(1);
                        Check(MoveFixtureWindow(appHandle, IntPtr.Zero, area.Left + 160,
                            area.Top + 120, 0, 0, 0x15), "the app window moves independently of DeX");
                        var appOrigin = new ScreenPoint();
                        Check(ReadClientOrigin(appHandle, ref appOrigin), "the app window exposes its final client origin");
                        single.Stop(1);
                        var appPosition = settings.ScrcpyWindowPositions.Single(position => position.Mode == 1);
                        Check(appPosition.X == appOrigin.X && appPosition.Y == appOrigin.Y &&
                            settings.ScrcpyWindowPositions.Single(position => position.Mode == 0).X == expected.X,
                            "an explicit app-window stop saves its final position and retains the DeX position");
                        var builder = typeof(SingleWindowService).GetMethod("BuildArguments",
                            BindingFlags.Instance | BindingFlags.NonPublic, null,
                            new[] { typeof(int), typeof(SingleWindowSlotSettings), typeof(string) }, null);
                        var appArguments = (string)builder.Invoke(single,
                            new object[] { 1, slot, "192.0.2.1:5555" });
                        Check(appArguments.Contains("--window-x=" + appOrigin.X) &&
                            appArguments.Contains("--window-y=" + appOrigin.Y),
                            "the same app slot restores its own position over Wi-Fi");
                        settings.SingleWindowSlots[1].StartAppPackage = "com.android.settings";
                        var untouched = (string)builder.Invoke(single,
                            new object[] { 2, settings.SingleWindowSlots[1], "fixture-usb" });
                        Check(!untouched.Contains("--window-x"), "an unused app slot does not inherit another slot's position");
                    }
                    viewer.Start(settings.Scrcpy, 31, "fixture-usb");
                    var closingProcess = (Process)typeof(ScrcpyService).GetField("_process",
                        BindingFlags.NonPublic | BindingFlags.Instance).GetValue(viewer);
                    var saveGate = typeof(SettingsService).GetField("_saveSync",
                        BindingFlags.NonPublic | BindingFlags.Instance).GetValue(store);
                    Task delayedSave;
                    lock (saveGate)
                    {
                        delayedSave = Task.Run(() => trackerType.GetMethod("Save",
                            BindingFlags.NonPublic | BindingFlags.Instance).Invoke(tracker, new object[] { closingProcess }));
                        Check(SpinWait.SpinUntil(() => cache.Count == 0, 4000),
                            "a closing window snapshot can be held while reset saves its new generation");
                        store.UpdateAndSave(settings, candidate =>
                        {
                            candidate.ScrcpyWindowPositions.Clear();
                            candidate.WindowPositionResetGeneration++;
                        });
                    }
                    Check(delayedSave.Wait(4000) && settings.ScrcpyWindowPositions.Count == 0,
                        "a window save already in flight cannot restore positions cleared by reset");
                    viewer.Stop();
                }
            }
        }
        finally { Environment.SetEnvironmentVariable(FixtureDirectory, null); }
    }

    private static void TestPhoneKeepActive()
    {
        try
        {
            TestPhoneKeepActiveCase("192.0.2.1:5555", native: true, stayAwake: true, expectsHelper: true);
            TestPhoneKeepActiveCase("adb-Fixture._adb-tls-connect._tcp", native: true, stayAwake: true,
                expectsHelper: true, disconnect: true);
            TestPhoneKeepActiveCase("FIXTURE-USB", native: true, stayAwake: true, expectsHelper: false);
            TestPhoneKeepActiveCase("192.0.2.1:5555", native: false, stayAwake: true, expectsHelper: false);
            TestPhoneKeepActiveCase("192.0.2.1:5555", native: true, stayAwake: false, expectsHelper: false);
            TestPhoneKeepActiveCase("192.0.2.1:5555", native: true, stayAwake: true,
                expectsHelper: true, failViewer: true);
        }
        finally { Environment.SetEnvironmentVariable(FixtureDirectory, null); }
    }

    private static void TestPhoneKeepActiveCase(string serial, bool native, bool stayAwake,
        bool expectsHelper, bool disconnect = false, bool failViewer = false)
    {
        var directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "keep-active-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (failViewer) File.WriteAllText(Path.Combine(directory, "fail-viewer"), string.Empty);
        Environment.SetEnvironmentVariable(FixtureDirectory, directory);
        var executable = Assembly.GetExecutingAssembly().Location;
        using (var log = new LogService())
        {
            var runner = new ProcessRunner(log);
            var adb = new AdbService(executable, 1000, runner, log);
            var settings = AppSettings.CreateDefault();
            settings.Scrcpy.StayAwake = stayAwake;
            using (var transfers = new FileTransferCoordinator(executable, settings, log, new DeviceRuntimeSessionRegistry()))
            using (var viewer = new ScrcpyService(executable, 4000, runner, adb,
                new ScrcpyLaunchCoordinator(), transfers, log))
            {
                var start = typeof(ScrcpyService).GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic);
                var failed = false;
                try { start.Invoke(viewer, new object[] { settings.Scrcpy, 31, serial, false, native }); }
                catch (TargetInvocationException) when (failViewer) { failed = true; }
                if (failViewer)
                {
                    Check(failed && !viewer.IsRunning && File.Exists(Path.Combine(directory, "helper.txt")),
                        "viewer startup failure occurs after the control-only connection starts");
                    Check(SpinWait.SpinUntil(() => log.GetSessionEntries().Any(
                        line => line.Contains(LocalizationService.Get("Log.NativeWifiKeepActive.Stopped"))), 2000),
                        "failed viewer startup releases its keep-active process");
                    return;
                }
                Check(bool.Parse(File.ReadAllText(Path.Combine(directory, "viewer.txt"))) == expectsHelper,
                    "only eligible Native DeX Wi-Fi sessions start the control-only connection before the viewer");
                if (!expectsHelper) return;

                var helper = File.ReadAllLines(Path.Combine(directory, "helper.txt"));
                Check(helper[1] == serial && helper[2] == executable && helper.Contains("--display-id=0") &&
                    helper.Contains("--keep-active") && helper.Contains("--no-video") && helper.Contains("--no-audio") &&
                    helper.Contains("--no-window") && helper.Contains("--no-clipboard-autosync") &&
                    helper.Contains("--no-power-on") && !helper.Contains("-S"),
                    "helper uses the selected serial, direct ADB and only main-display activity");
                Check(log.GetSessionEntries().Any(line => line.Contains(LocalizationService.Get("Log.NativeWifiKeepActive.Started"))),
                    "readiness produces the four-second activity log");
                using (var process = Process.GetProcessById(int.Parse(helper[0])))
                {
                    if (disconnect) File.WriteAllText(Path.Combine(directory, "disconnect"), string.Empty);
                    else viewer.Stop();
                    Check(process.WaitForExit(3000), "viewer closure stops its own keep-active process");
                    var key = disconnect ? "Log.NativeWifiKeepActive.Disconnected" : "Log.NativeWifiKeepActive.Stopped";
                    Check(SpinWait.SpinUntil(() => log.GetSessionEntries().Count(
                        line => line.Contains(LocalizationService.Get(key))) == 1, 2000),
                        "keep-active logs its termination once");
                }
            }
        }
    }

    private static int RunFakeScrcpy(string[] args)
    {
        var directory = Environment.GetEnvironmentVariable(FixtureDirectory);
        if (args.Contains("--no-window"))
        {
            File.WriteAllLines(Path.Combine(directory, "helper.txt"),
                new[] { Process.GetCurrentProcess().Id.ToString(), args[1], Environment.GetEnvironmentVariable("ADB") }.Concat(args));
            Console.WriteLine("DEBUG: Server connected");
            Thread.Sleep(15000);
            return 0;
        }

        File.WriteAllText(Path.Combine(directory, "viewer.txt"), File.Exists(Path.Combine(directory, "helper.txt")).ToString());
        if (File.Exists(Path.Combine(directory, "fail-viewer"))) return 1;
        var disconnected = false;
        using (var window = new Form { Text = "Scrcpy test fixture", FormBorderStyle = FormBorderStyle.FixedToolWindow,
            StartPosition = FormStartPosition.Manual, Location = new Point(-10000, -10000) })
        using (var timer = new System.Windows.Forms.Timer { Interval = 50 })
        {
            var lifetime = Stopwatch.StartNew();
            timer.Tick += delegate
            {
                disconnected = File.Exists(Path.Combine(directory, "disconnect"));
                if (disconnected || lifetime.ElapsedMilliseconds > 15000) window.Close();
            };
            timer.Start();
            Application.Run(window);
        }
        return disconnected ? 2 : 0;
    }
}
