using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DexManager.Models;
using DexManager.Services;
using DexManager.Utils;

internal static partial class ExperimentalFrameRateIntegrationTests
{
    private static object NewPhoneIntent()
    { return Activator.CreateInstance(typeof(ScrcpyService).Assembly.GetType("DexManager.Services.PhoneDisplayIntent"), true); }
    private static object PhoneSession(string key, bool high, bool hidden)
    {
        var type = typeof(ScrcpyService).Assembly.GetType("DexManager.Services.PhoneDisplaySession");
        var session = Activator.CreateInstance(type, true);
        Set(session, "Key", key); Set(session, "Serial", "phone-A");
        Set(session, "HighRefresh", high); Set(session, "HideRequested", hidden); return session;
    }
    private static void PhoneSessions(object state, params object[] sessions)
    {
        var type = typeof(ScrcpyService).Assembly.GetType("DexManager.Services.PhoneDisplaySession");
        var list = (IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(type));
        foreach (var session in sessions) list.Add(session);
        Call(state, "Update", list);
    }
    private static bool PhoneFlag(object state, string name)
    { return (bool)state.GetType().GetProperty(name, Hidden).GetValue(state, null); }

    private sealed class CurtainPeer : IDisposable
    {
        internal readonly TcpListener Listener = new TcpListener(IPAddress.Loopback, 0);
        internal readonly ConcurrentQueue<string> Commands = new ConcurrentQueue<string>();
        internal readonly ManualResetEvent Released = new ManualResetEvent(false);
        internal bool WrongVersion;
        internal bool FlagOnly;
        internal volatile bool Hidden;
        private TcpClient _client;
        private readonly Task _task;
        private const string Token = "0123456789abcdef0123456789abcdef";
        internal CurtainPeer(bool wrongVersion = false)
        {
            WrongVersion = wrongVersion; Listener.Start();
            _task = Task.Run(delegate {
                try
                {
                    using (var client = Listener.AcceptTcpClient())
                    {
                        _client = client;
                        using (var reader = new StreamReader(client.GetStream(), Encoding.ASCII))
                        using (var writer = new StreamWriter(client.GetStream(), Encoding.ASCII) { AutoFlush = true })
                        {
                            if (reader.ReadLine() != "DXSC1|" + Token + "|ATTACH|" + Token) throw new IOException("Expected token-authenticated attach.");
                            writer.WriteLine("DXSC1|" + Token + "|READY|3");
                            string line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                Commands.Enqueue(line); var fields = line.Split('|');
                                if (fields[2] == "PING") writer.WriteLine("DXSC1|" + Token + "|PONG|" + (Hidden ? "HIDDEN" : "SHOWN"));
                                else
                                {
                                    Hidden = fields[4] == "HIDE";
                                    writer.WriteLine("DXSC1|" + Token + "|ACK|" + (WrongVersion ? "999999" : fields[3]) + "|" + (Hidden ? "HIDDEN" : "SHOWN") +
                                        "|overlay=" + (Hidden && !FlagOnly ? "true" : "false") + ";touchSinkSubmitted=true;interactive=true");
                                }
                            }
                        }
                    }
                }
                catch (Exception) { }
                finally { Hidden = false; Released.Set(); }
            });
        }
        internal object Connect()
        {
            return Activator.CreateInstance(typeof(ScrcpyService).Assembly.GetType("DexManager.Services.PhoneDisplayController"),
                ExperimentalFrameRateIntegrationTests.Hidden, null, new object[] { ((IPEndPoint)Listener.LocalEndpoint).Port, Token, Token }, null);
        }
        internal Task<bool> SetHidden(object control, bool hidden)
        { return (Task<bool>)Call(control, "SetHidden", hidden); }
        public void Dispose()
        {
            if (_client != null) _client.Close(); Listener.Stop();
            _task.Wait(3000); Released.Dispose();
        }
    }
    private static void PhoneDisplayPolicyTests()
    {
        var shortcut = typeof(ScrcpyService).Assembly.GetType("DexManager.Services.ScrcpyScreenShortcut");
        var parse = shortcut.GetMethod("Parse",BindingFlags.Static|BindingFlags.NonPublic);
        var matches = shortcut.GetMethod("Matches",BindingFlags.Static|BindingFlags.NonPublic);
        var defaults=(int[])parse.Invoke(null,new object[]{null});
        Func<int,bool> leftAlt=key=>key==0xA4;
        Func<int,bool> altCtrl=key=>key==0xA4||key==0xA2;
        Check((bool)matches.Invoke(null,new object[]{defaults,leftAlt}),"default scrcpy Alt+O modifier is intercepted for the curtain");
        Check(!(bool)matches.Invoke(null,new object[]{defaults,altCtrl}),"ordinary Ctrl+Alt+O is left to the Android app");
        var custom=(int[])parse.Invoke(null,new object[]{"--shortcut-mod=\"lctrl+lalt,ralt\" --video-codec=h265"});
        var chosen=(int[])shortcut.GetMethod("PreferredKeys",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{custom});
        Check(chosen.SequenceEqual(new[]{0xA2,0xA4}),"mini bar uses all keys in the first configured scrcpy combination");
        Check((bool)matches.Invoke(null,new object[]{custom,altCtrl}),"custom combined scrcpy modifiers also route screen commands through the curtain");
        Check((bool)matches.Invoke(null,new object[]{custom,new Func<int,bool>(key=>key==0xA5)}),"custom right-Alt modifier is supported");
        Check(!(bool)matches.Invoke(null,new object[]{custom,leftAlt}),"a different custom shortcut never consumes a normal Alt+O press");
        var phone = NewPhoneIntent(); var other = NewPhoneIntent();
        var dex = PhoneSession("dex:100", true, true); var app = PhoneSession("single:200", false, true);
        PhoneSessions(phone, dex, app); PhoneSessions(other, PhoneSession("dex:300", false, false));
        Check(PhoneFlag(phone,"HighRefresh") && PhoneFlag(phone,"Hidden"), "120 DeX and 60 single window share one curtain intent");
        Check(!PhoneFlag(other,"HighRefresh") && !PhoneFlag(other,"Hidden"), "another phone has independent screen policy");
        Call(phone,"SetVisible",true); PhoneSessions(phone,dex,app,PhoneSession("single:201",true,true));
        Check(!PhoneFlag(phone,"Hidden"), "manual show survives another same-phone 120 window's startup hide");
        Call(phone,"SetVisible",false); PhoneSessions(phone,dex,app);
        Check(PhoneFlag(phone,"Hidden"), "manual hide applies to all same-phone windows");
        Call(phone,"ConnectionLost");
        Check(!PhoneFlag(phone,"Hidden"), "connection loss immediately releases the cover");
        PhoneSessions(phone,dex,app);
        Check(PhoneFlag(phone,"Hidden"), "reconnecting preserves an actual manual hide");
        Call(phone,"SetVisible",true);
        Call(phone,"ConnectionLost");
        PhoneSessions(phone,app);
        Check(!PhoneFlag(phone,"HighRefresh") && !PhoneFlag(phone,"Hidden"), "last120 exit preserves explicit show for a remaining60 window");
        PhoneSessions(phone); PhoneSessions(phone,dex);
        Check(PhoneFlag(phone,"Hidden"), "a new phone session restores startup preferences after all windows close");
        using (var first = new CurtainPeer()) using (var second = new CurtainPeer())
        {
            var a=first.Connect(); var b=second.Connect();
            try
            {
                Check(first.SetHidden(a,true).GetAwaiter().GetResult() && first.Hidden && !second.Hidden, "captured phone curtain command never reaches a different controller");
                Check(first.SetHidden(a,false).GetAwaiter().GetResult() && !first.Hidden, "screen-on acknowledgement releases the same phone curtain");
                Check(second.SetHidden(b,true).GetAwaiter().GetResult() && second.Hidden, "second phone can independently use a curtain");
                ((IDisposable)b).Dispose();
                Check(second.Released.WaitOne(3000) && !second.Hidden, "closing the PC channel releases the phone-side curtain");
                Check(first.SetHidden(a,true).GetAwaiter().GetResult(), "another phone's disconnect does not stop this phone's channel");
            }
            finally { ((IDisposable)a).Dispose(); ((IDisposable)b).Dispose(); }
            Check(first.Released.WaitOne(3000), "normal controller disposal closes its existing socket");
        }
        using (var bad = new CurtainPeer(true))
        {
            var control=bad.Connect();
            try { Check(!bad.SetHidden(control,true).GetAwaiter().GetResult(), "a stale curtain acknowledgement is never accepted"); }
            finally { ((IDisposable)control).Dispose(); }
            Check(bad.Released.WaitOne(3000) && !bad.Hidden, "protocol failure closes the channel and releases the curtain");
        }
        using (var flags = new CurtainPeer { FlagOnly=true })
        {
            var control=flags.Connect();
            try { Check(!flags.SetHidden(control,true).GetAwaiter().GetResult(), "a curtain flag without a committed black surface is rejected"); }
            finally { ((IDisposable)control).Dispose(); }
        }
        using (var hardware = new CurtainPeer())
        {
            var control=hardware.Connect();int released=0;
            Action<object> onShown=ignored=>Interlocked.Increment(ref released);
            var shown=control.GetType().GetEvent("ScreenShown",Hidden);
            shown.GetAddMethod(true).Invoke(control,new object[]{Delegate.CreateDelegate(shown.EventHandlerType,onShown.Target,onShown.Method)});
            try
            {
                Check(hardware.SetHidden(control,true).GetAwaiter().GetResult(), "surface curtain starts before hardware-state recovery");
                hardware.Hidden=false;
                Check(SpinWait.SpinUntil(()=>released==1,2500), "phone-side curtain removal is reported to the PC");
                Thread.Sleep(600);
                Check(released==1,"phone-side show is reported once without repeatedly re-hiding the phone");
            }
            finally { ((IDisposable)control).Dispose(); }
        }
        PhoneDisplayCoordinatorTest();
    }

    private static void PhoneDisplayCoordinatorTest()
    {
        var settings=AppSettings.CreateDefault();var log=new LogService();var runner=new ProcessRunner(log);
        runner.BlockNewProcessesForWindowsShutdown();
        var adb=new AdbService("unused-adb.exe",1000,runner,log);var store=new SettingsService(log);
        var registry=new DeviceRuntimeSessionRegistry();var factory=new DeviceRuntimeServiceFactory("unused-scrcpy.exe","unused-adb.exe",1000,
            runner,adb,new ScrcpyLaunchCoordinator(),store,settings,log,registry);
        var runtime=factory.Create();
        using(var peer=new CurtainPeer())
        using(var child=Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,"--hold") {UseShellExecute=false,CreateNoWindow=true}))
        {
            var policy=runtime.PhoneDisplayPolicy;
            try
            {
                var nativeContext=true;
                Set(policy,"_nativeContext",new Func<bool>(()=>nativeContext));
                var request=new ScrcpySettings { MaxFps=120,TurnScreenOff=true };
                Check(!runtime.Scrcpy.BuildArguments(request,1,"phone-A").Contains("-S"),"a fresh Native120 launch reserves screen-off for the curtain before its process starts");
                var appRequest=settings.SingleWindowSlots[0];appRequest.MaxFps=120;appRequest.TurnScreenOff=true;appRequest.StartAppPackage="test.app";
                Check(!((string)Call(runtime.SingleWindows,"BuildArguments",1,appRequest,"phone-A")).Contains("-S"),"a single window with active Native120 shares the curtain startup path");
                Set(runtime.Scrcpy,"_process",child);Set(runtime.Scrcpy,"_targetSerial","phone-A");
                Set(runtime.Scrcpy,"_runningMaxFps",120);Set(runtime.Scrcpy,"_turnScreenOffRequested",true);
                Set(runtime.Scrcpy,"_mainWindowHandle",new IntPtr(0x12345));
                Set(policy,"_controller",peer.Connect());
                Call(policy,"SessionsChanged");
                Check(SpinWait.SpinUntil(()=>peer.Hidden,3000),"actual phone coordinator applies the120 startup curtain over its existing channel");
                var route=typeof(PhoneDisplayPolicyService).GetMethod("TryHandleShortcut",BindingFlags.Static|BindingFlags.NonPublic);
                Func<int,bool> altShift=key=>key==0xA4||key==0x10;
                Check(!(bool)route.Invoke(null,new object[]{new IntPtr(0x12346),altShift}),"global curtain routing never consumes a shortcut from an unrelated window");
                Check((bool)route.Invoke(null,new object[]{new IntPtr(0x12345),altShift}),"global shortcut routing finds a background phone independently of the selected tab");
                Check(SpinWait.SpinUntil(()=>!peer.Hidden,3000),"actual coordinator sends screen-on without changing refresh demand");
                var processes=(IDictionary<int,Process>)Field(runtime.SingleWindows,"_processes");
                processes[1]=child;
                ((IDictionary<int,string>)Field(runtime.SingleWindows,"_targetSerials"))[1]="phone-A";
                ((IDictionary<int,int>)Field(runtime.SingleWindows,"_runningMaxFps"))[1]=120;
                ((IDictionary<int,bool>)Field(runtime.SingleWindows,"_screenOffRequests"))[1]=true;
                Check(((IList)Call(runtime.SingleWindows,"GetPhoneDisplaySessions")).Count==0,"a pending app process cannot count as a ready120 window");
                ((IDictionary<int,int>)Field(runtime.SingleWindows,"_runningMaxFps"))[1]=60;
                ((IDictionary<int,IntPtr>)Field(runtime.SingleWindows,"_windowHandles"))[1]=new IntPtr(0x6789);
                Call(policy,"SessionsChanged");Thread.Sleep(150);
                Check(!peer.Hidden&&peer.Commands.Count(c=>c.EndsWith("|HIDE"))==1,"starting a60 window cannot re-hide a manually shown phone");
                Set(runtime.Scrcpy,"_process",null);Call(policy,"SessionsChanged");
                Check(peer.Released.WaitOne(3000)&&!peer.Hidden,"last120 exit releases the actual coordinator's channel while60 remains");
                Check(peer.Commands.Count(c=>c.EndsWith("|SHOW"))==1,"passive cleanup does not send an extra power-on command");
                Check((bool)policy.GetType().GetProperty("SuppressAutomaticScreenOff",Hidden).GetValue(policy,null),"manual show still blocks the remaining60 window's delayed raw screen-off");
                nativeContext=false;
                Set(runtime.Scrcpy,"_process",child);Call(policy,"SessionsChanged");
                Check(!policy.GetType().GetMethod("ShouldUseCurtain",Hidden).Invoke(policy,new object[]{120}).Equals(true),"simulated120 never selects the Native curtain");
                Check(!runtime.Scrcpy.BuildArguments(request,1,"phone-A").Contains("-S"),"simulated120 blocks the startup screen-off argument even with a saved true preference");
                Check(!((string)Call(runtime.SingleWindows,"BuildArguments",1,appRequest,"phone-A")).Contains("-S"),"a standalone120 single window also blocks startup screen-off");
                Check(!(bool)Call(policy,"TryHandleScreenCommand",new IntPtr(0x12345),false),"simulated120 leaves Alt+O and mini bar screen commands to scrcpy");
                Check(!(bool)policy.GetType().GetProperty("SuppressAutomaticScreenOff",Hidden).GetValue(policy,null),"an old Native manual-show preference never blocks simulated screen-off");
                appRequest.MaxFps=60;
                Check(!((string)Call(runtime.SingleWindows,"BuildArguments",1,appRequest,"phone-A")).Contains("-S"),"a60 window cannot turn off the phone while simulated120 is running");
                Set(runtime.Scrcpy,"_process",null);
                Check(((string)Call(runtime.SingleWindows,"BuildArguments",1,appRequest,"phone-A")).Contains("-S"),"ordinary60 screen-off resumes after the last simulated120 window exits");
                using(var keys=new KeyMappingService(runtime.Scrcpy,runtime.SingleWindows,adb,settings,settings.KeyMappings,log))
                {
                    var inputType=typeof(ScrcpyService).Assembly.GetType("DexManager.Utils.LowLevelKeyboardInput");
                    var input=Activator.CreateInstance(inputType);
                    inputType.GetField("VirtualKey").SetValue(input,(uint)0x4F);inputType.GetField("Flags").SetValue(input,(uint)0x10);
                    var memory=Marshal.AllocHGlobal(Marshal.SizeOf(input));
                    try
                    {
                        Set(keys,"_ownedEnters",3);
                        inputType.GetField("VirtualKey").SetValue(input,(uint)0x0D);
                        inputType.GetField("Flags").SetValue(input,(uint)1);
                        Check((bool)Call(keys,"ReleaseOwnedKey",input)&&(int)Field(keys,"_ownedEnters")==1,"numpad key-up keeps the main Enter press owned");
                        inputType.GetField("Flags").SetValue(input,(uint)0);
                        Check((bool)Call(keys,"ReleaseOwnedKey",input)&&(int)Field(keys,"_ownedEnters")==0,"main Enter releases independently");
                        inputType.GetField("VirtualKey").SetValue(input,(uint)0x4F);inputType.GetField("Flags").SetValue(input,(uint)0x10);
                        Marshal.StructureToPtr(input,memory,false);Set(keys,"_screenCommandHeld",true);
                        var result=(IntPtr)Call(keys,"HookCallback",0,new IntPtr(0x105),memory);
                        Check(result==new IntPtr(1)&&!(bool)Field(keys,"_screenCommandHeld"),"a macro-generated screen key release is consumed with its owned press");
                    }
                    finally {Marshal.FreeHGlobal(memory);}
                }
                nativeContext=true;
                Set(runtime.Scrcpy,"_process",child);
                using(var lost=new CurtainPeer())
                {
                    Set(policy,"_controller",lost.Connect());
                    Call(policy,"SessionsChanged");
                    Call(policy,"TryHandleScreenCommand",new IntPtr(0x12345),false);
                    Check(SpinWait.SpinUntil(()=>lost.Hidden,3000),"a manual hide is active before Native loss");
                    Call(policy,"ControlLost");
                    Check(lost.Released.WaitOne(3000)&&!lost.Hidden,"losing Native control releases the independent curtain channel");
                }
                var operations=Field(policy,"_operations");
                lock(operations)
                {
                    var close=Task.Run(()=>policy.Dispose());
                    Check(close.Wait(1500),"shutdown never waits on the curtain I/O lock");
                }
            }
            finally
            {
                policy.Dispose();Set(runtime.Scrcpy,"_process",null);
                ((IDictionary<int,Process>)Field(runtime.SingleWindows,"_processes")).Clear();
                if(!child.HasExited)child.Kill();child.WaitForExit();
                runtime.ScreenOff.Dispose();runtime.SingleWindows.Dispose();runtime.Scrcpy.Dispose();
            }
        }
        log.Dispose();
    }
}
