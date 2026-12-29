using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DexManager.Models;
using DexManager.Services;
using DexManager.Utils;

internal static class WirelessResponsivenessIntegrationTests
{
    private static int checks;
    private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool value, string name) { if (!value) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
    private static int FakeAdb(string[] args)
    {
        if (args[0] == "devices") { Console.WriteLine("List of devices attached"); return 0; }
        if (args[0] == "mdns") { Console.WriteLine("List of discovered mdns services"); return 0; }
        if (args[0] == "connect")
        {
            using (var started = EventWaitHandle.OpenExisting(Environment.GetEnvironmentVariable("DXM_WIRELESS_TEST_EVENT"))) started.Set();
            Thread.Sleep(700);
            Console.Error.WriteLine("fixture connection refused"); return 1;
        }
        return 1;
    }
    private static int Main(string[] args)
    {
        if (args.Length > 0) return FakeAdb(args);
        var eventName = "Local\\DXManager-WirelessFixture-" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable("DXM_WIRELESS_TEST_EVENT", eventName);
        var runner = new ProcessRunner(new LogService());
        try
        {
            using (var started = new EventWaitHandle(false, EventResetMode.AutoReset, eventName))
            {
                var settings = AppSettings.CreateDefault();
                settings.Connection.Mode = AdbConnectionMode.Wireless;
                settings.Connection.WirelessHost = "192.0.2.45";
                settings.Connection.WirelessPort = 37201;
                settings.Connection.AutoReconnect = true;
                settings.GetOrCreateDeviceWirelessConnection("fixture-A", true);
                var log = new LogService(); var store = new SettingsService(log);
                // Every subprocess is this fixture; it cannot reach a phone or an ADB server.
                var adb = new AdbService(Assembly.GetExecutingAssembly().Location, 15000, runner, log);
                var wifi = new WirelessAdbService(adb, store, settings, log);
                // Keep the TCP preflight local too. Exercise both probe outcomes.
                var probe = typeof(WirelessAdbService).GetProperty("ReconnectProbe", Hidden);
                probe.SetValue(wifi, new Func<string, bool>(endpoint => false), null);
                wifi.InitializeTarget();
                Check(!wifi.TryReconnect(false) && !started.WaitOne(0), "unreachable endpoint skips adb connect");
                typeof(WirelessAdbService).GetField("_nextReconnectAttemptUtc", Hidden).SetValue(wifi, DateTime.MinValue);
                probe.SetValue(wifi, new Func<string, bool>(endpoint => endpoint == "192.0.2.45:37201"), null);
                int probes = 0;
                probe.SetValue(wifi, new Func<string,bool>(endpoint => { ++probes; return true; }), null);
                var initial = settings.FindDeviceWirelessConnection("fixture-A");
                initial.Mode = AdbConnectionMode.Usb;
                Check(!wifi.TryReconnect(false) && probes == 0, "USB profile never probes a saved Wi-Fi address");
                initial.Mode = AdbConnectionMode.Wireless;
                initial.AutoReconnect = false;
                Check(!wifi.TryReconnect(false) && probes == 0, "disabled auto reconnect skips TCP preflight");
                initial.AutoReconnect = true;
                var reconnect = Task.Run(() => wifi.TryReconnect(false));
                Check(started.WaitOne(5000), "actual auto reconnect reaches the simulated slow ADB command");
                var elapsed = Stopwatch.StartNew();
                var serial = wifi.SelectedSerial;
                var profile = wifi.GetDeviceProfile("fixture-A", false);
                wifi.IsTransitionGenerationCurrent(0);
                elapsed.Stop();
                Check(elapsed.ElapsedMilliseconds < 250, "UI state/profile reads do not wait for the network operation");
                Check(serial == "192.0.2.45:37201" && profile.DeviceIdentity == "fixture-A", "read state remains scoped to the selected phone");
                Check(reconnect.Wait(8000) && !reconnect.Result, "failed reconnect completes without a spurious connection");
                var due = (DateTime)typeof(WirelessAdbService).GetField("_nextReconnectAttemptUtc", Hidden).GetValue(wifi);
                Check((due - DateTime.UtcNow).TotalSeconds >= 4, "five-second retry interval starts after failure completes");
                Check(!wifi.TryReconnect(false) && !started.WaitOne(0), "cooldown prevents immediate repeat connect commands");

                wifi.SynchronizeTargetWithSettings();
                reconnect = Task.Run(() => wifi.TryReconnect(false));
                Check(started.WaitOne(5000), "explicit settings synchronization allows a fresh connection attempt");
                settings.Connection.Mode = AdbConnectionMode.Usb;
                profile.Mode = AdbConnectionMode.Usb;
                elapsed.Restart(); wifi.SynchronizeTargetWithSettings(); elapsed.Stop();
                Check(elapsed.ElapsedMilliseconds < 250 && wifi.SelectedSerial.Length == 0,
                    "USB selection updates immediately during the slow reconnect");
                Check(reconnect.Wait(8000) && !reconnect.Result, "old connection attempt cannot restore the cleared target");
                Check(wifi.SelectedSerial.Length == 0 && profile.Mode == AdbConnectionMode.Usb,
                    "failed background work preserves the changed USB policy");
                var old = settings.GetOrCreateDeviceWirelessConnection("fixture-B",false);
                old.Mode=AdbConnectionMode.Wireless;old.AutoReconnect=true;old.WirelessHost="192.0.2.80";old.WirelessPort=5555;
                settings.GetOrCreateDeviceRunSettings("fixture-A").LastSuccess.SavedAtUtc="2026-12-13T03:18:08Z";
                settings.GetOrCreateDeviceRunSettings("fixture-B").LastSuccess.SavedAtUtc="2026-10-16T10:48:31Z";
                wifi.SynchronizeTargetWithSettings();
                Check(!wifi.IsWirelessMode && !wifi.TryReconnect(true) && !started.WaitOne(0),
                    "USB startup ignores an older phone's saved wireless endpoint");
                var missing=typeof(WirelessAdbService).GetMethod("HasMissingReconnectTarget",Hidden);
                var registry=new DeviceRegistrySnapshot();
                Check(!(bool)missing.Invoke(wifi,new object[]{registry}) && !wifi.TryReconnect(false,registry) && !started.WaitOne(0),
                    "USB loss/reboot cannot trigger the old profile from the monitor");
                var accept=typeof(WirelessAdbService).GetMethod("AcceptWirelessTransport",Hidden);
                Check(!(bool)accept.Invoke(wifi,new object[]{"fixture-A","adb-serial-pair._adb-tls-connect._tcp"}) &&
                    !(bool)accept.Invoke(wifi,new object[]{"fixture-A","192.0.2.45:37201"}),"USB-only device rejects mDNS and TCP transports");
                profile.Mode=AdbConnectionMode.Wireless;
                var snapshots=(System.Collections.IList)typeof(WirelessAdbService).GetMethod("GetReconnectSnapshots",Hidden).Invoke(wifi,null);
                Check(snapshots.Count==1 && snapshots[0].GetType().GetProperty("DeviceIdentity").GetValue(snapshots[0],null).ToString()=="fixture-A",
                    "switching the current phone to Wi-Fi does not reactivate retired wireless profiles");
                Check((bool)accept.Invoke(wifi,new object[]{"fixture-B","192.0.2.80:5555"}) &&
                    (bool)missing.Invoke(wifi,new object[]{registry}),"an active second Wi-Fi phone remains eligible after disconnect");
            }
            Console.WriteLine("PASS wireless responsiveness integration: " + checks); return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { runner.BeginShutdown(); Environment.SetEnvironmentVariable("DXM_WIRELESS_TEST_EVENT", null); }
    }
}
