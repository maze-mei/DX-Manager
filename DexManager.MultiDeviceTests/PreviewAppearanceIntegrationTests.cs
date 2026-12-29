using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using DexManager.Forms;
using DexManager.Models;
using DexManager.Services;
using DexManager.Utils;

internal static class PreviewAppearanceIntegrationTests
{
    private const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    private static int checks;
    private static readonly Assembly Product=typeof(MainForm).Assembly;
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(IntPtr window);
    private static void CreateHiddenControlTree(Control root)
    {
        var unused=root.Handle;
        foreach(Control child in root.Controls)CreateHiddenControlTree(child);
    }
    private static void Check(bool ok,string text){if(!ok)throw new Exception(text);checks++;Console.WriteLine("PASS "+text);}
    private static object Field(object obj,string name){return obj.GetType().GetField(name,Hidden).GetValue(obj);}
    private static object Call(object obj,string name,params object[] args){return obj.GetType().GetMethod(name,Hidden).Invoke(obj,args);}
    private static double Luminance(Color color)
    {
        Func<byte,double> linear=v=>{var n=v/255.0;return n<=0.04045?n/12.92:Math.Pow((n+0.055)/1.055,2.4);};
        return 0.2126*linear(color.R)+0.7152*linear(color.G)+0.0722*linear(color.B);
    }
    private static double Contrast(Color a,Color b)
    {var x=Luminance(a);var y=Luminance(b);return (Math.Max(x,y)+0.05)/(Math.Min(x,y)+0.05);}
    private static Color Composite(Color front,Color back)
    {
        var alpha=front.A/255.0;
        return Color.FromArgb((int)Math.Round(front.R*alpha+back.R*(1-alpha)),
            (int)Math.Round(front.G*alpha+back.G*(1-alpha)),(int)Math.Round(front.B*alpha+back.B*(1-alpha)));
    }
    private static void ConsentProbe(bool repeat)
    {
        var directory=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"consent-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var service=new PortableOnboardingService(directory);
        Check(PortableOnboardingService.RepeatNoticeForUiReview==repeat,"the entry application config selects preview replay="+repeat);
        Check(service.ShouldShowNoticeForLaunch(),"fresh users still see the first-use notice");
        string error;Check(service.TryAccept(out error),"acceptance is saved to the isolated fixture");
        var receipt=Path.Combine(directory,"onboarding.json");var bytes=File.ReadAllBytes(receipt);
        Check(!service.RequiresNotice(),"preview replay does not invalidate an existing acceptance");
        Check(new PortableOnboardingService(directory).ShouldShowNoticeForLaunch()==repeat,"second launch follows the preview/release policy");
        Check(new PortableOnboardingService(directory).ShouldShowNoticeForLaunch()==repeat,"later launches retain the same policy");
        Check(bytes.SequenceEqual(File.ReadAllBytes(receipt)),"replaying a notice does not reset or rewrite acceptance");
        using (var log = new LogService())
        {
            log.ConfigureAutomaticLogs(false,directory);
            log.Info("preview session fixture");
            log.ConfigureAutomaticLogs(false,directory);
            log.Diagnostic("Test","preview details fixture");
        }
        var logs=Path.Combine(directory,"logs");
        if (repeat)
        {
            Check(File.ReadAllText(Directory.GetFiles(logs,"dxm-session-*.log").Single()).Contains("preview session fixture"),"preview saves the session when exiting");
            Check(File.ReadAllText(Directory.GetFiles(logs,"dxm-diagnostic-*.log").Single()).Contains("preview details fixture"),"preview saves detail records after settings refresh");
        }
        else Check(!Directory.Exists(logs),"ordinary release honors disabled automatic logging");
    }
    private static void FrameConsentStorage()
    {
        var directory=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fps-consent-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);var service=new ExperimentalFrameRateConsentService(directory);string error;
        Check(!service.IsAccepted("serial:phone-a",0,false),"120FPS consent starts unread");
        Check(!service.TryAccept("transport:192.0.2.3:5555",0,false,out error),"a transient network address cannot own an acknowledgement");
        Check(service.TryAccept("serial:phone-a",0,false,out error),"a read warning is saved for its captured phone and mode");
        Check(new ExperimentalFrameRateConsentService(directory).IsAccepted("SERIAL:PHONE-A",0,false),"120FPS consent survives a new service/launch with canonical identity");
        Check(!service.IsAccepted("serial:phone-b",0,false),"another phone still requires its warning");
        Check(!service.IsAccepted("serial:phone-a",1,false),"another launch slot still requires its warning");
        Check(!service.IsAccepted("serial:phone-a",0,true),"Native and simulated warnings are acknowledged independently");
        var before=File.ReadAllBytes(service.StatePath);
        Check(service.TryAccept("serial:phone-a",0,false,out error)&&before.SequenceEqual(File.ReadAllBytes(service.StatePath)),"repeated acknowledgement does not rewrite the receipt");
        Check(service.TryAccept("serial:phone-a",0,true,out error)&&service.IsAccepted("serial:phone-a",0,false),"saving Native consent preserves simulated consent");
        var tasks=Enumerable.Range(0,12).Select(i=>Task.Run(()=>{string failure;return service.TryAccept("parallel-phone-"+i,i%4,i%2==0,out failure);})).ToArray();
        Task.WaitAll(tasks);
        Check(tasks.All(t=>t.Result)&&Enumerable.Range(0,12).All(i=>service.IsAccepted("parallel-phone-"+i,i%4,i%2==0)),"parallel per-phone acknowledgements do not lose each other's records");
        Check(!service.TryAccept("",0,false,out error)&&!service.TryAccept("phone",4,false,out error),"unknown phone/mode never creates a global bypass");
        var badRoot=Path.Combine(directory,"corrupt");Directory.CreateDirectory(badRoot);
        var bad=new ExperimentalFrameRateConsentService(badRoot);File.WriteAllText(bad.StatePath,"{invalid");
        Check(!bad.IsAccepted("phone",0,false),"corrupt receipts never silently accept a warning");
        before=File.ReadAllBytes(bad.StatePath);
        Check(!bad.TryAccept("phone",0,false,out error)&&before.SequenceEqual(File.ReadAllBytes(bad.StatePath)),"failed receipt parsing preserves the file and reports a save failure");
        File.WriteAllText(bad.StatePath,"{\"SchemaVersion\":99,\"Acceptances\":[]}");before=File.ReadAllBytes(bad.StatePath);
        Check(!bad.TryAccept("phone",0,false,out error)&&before.SequenceEqual(File.ReadAllBytes(bad.StatePath)),"an unknown future receipt format is not overwritten");
        var blocked=Path.Combine(directory,"not-a-directory");File.WriteAllText(blocked,"fixture");
        Check(!new ExperimentalFrameRateConsentService(blocked).TryAccept("phone",0,false,out error)&&!string.IsNullOrEmpty(error),"unwritable receipt locations report failure without storing consent");
    }
    private static void MiniBars()
    {
        var barType=Product.GetType("DexManager.Forms.MiniControlBarForm");
        var manager=Product.GetType("DexManager.Services.MiniControlBarManager");
        foreach(var mainTheme in new[]{AppTheme.Light,AppTheme.Dark,AppTheme.Auto})
        {
            var settings=AppSettings.CreateDefault();settings.Theme=mainTheme;
            using(var actual=(Form)manager.GetMethod("CreateMiniBar",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{settings,IntPtr.Zero}))
            {
                Check((bool)Field(actual,"_theme").GetType().GetProperty("IsDark").GetValue(Field(actual,"_theme"),null),"runtime mini bar stays dark with main theme "+mainTheme);
                var toggle=Field(actual,"_autoHideToggle");var palette=toggle.GetType().GetProperty("ThemeOverride",Hidden).GetValue(toggle,null);
                Check((bool)palette.GetType().GetProperty("IsDark").GetValue(palette,null),"mini bar footer also stays dark with main theme "+mainTheme);
            }
        }
        var renderer=Product.GetType("DexManager.Forms.FluentIconRenderer");
        var enabled=renderer.GetField("Enabled",BindingFlags.Static|BindingFlags.NonPublic);
        foreach(var useMasks in new[]{true,false})
        {
            enabled.SetValue(null,useMasks);
            foreach(var theme in new[]{AppTheme.Light,AppTheme.Dark})
            using(var bar=(Form)Activator.CreateInstance(barType,Hidden,null,new object[]{IntPtr.Zero,theme,"F8",true},null))
            {
                barType.GetMethod("SetConnectionState",Hidden).Invoke(bar,new object[]{true,true});
                using(var surface=(Bitmap)barType.GetMethod("CreateLayeredSurface",Hidden).Invoke(bar,null))
                {
                    var body=(Control)Field(bar,"_bodyPanel");
                    var buttons=(IList)Field(bar,"_commandButtons");
                    var first=(Control)buttons[0];var icon=new Rectangle(body.Left+first.Left+4,body.Top+first.Top+4,first.Width-8,first.Height-8);
                    int dark=0,light=0;
                    for(int y=icon.Top;y<icon.Bottom;y++)for(int x=icon.Left;x<icon.Right;x++)
                    {
                        var pixel=surface.GetPixel(x,y);if(pixel.A<240)continue;
                        if(pixel.R<20&&pixel.G<20&&pixel.B<20)dark++;
                        if(pixel.R>235&&pixel.G>235&&pixel.B>235)light++;
                    }
                    Check(dark>8&&light>8,"opaque foreground and opposite outline render in "+theme+"; masks="+useMasks);
                    var background=surface.GetPixel(first.Left+body.Left+2,first.Top+body.Top+2);
                    Check(background.A==76,"the inside background retains30 percent opacity");
                    using(var sheet=new Bitmap(300,surface.Height+48))
                    using(var graphics=Graphics.FromImage(sheet))
                    {
                        graphics.Clear(Color.FromArgb(110,110,110));
                        int column=0;
                        foreach(var scene in new[]{Color.Black,Color.FromArgb(34,34,34),Color.White})
                        using(var composed=new Bitmap(surface.Width,surface.Height))
                        using(var g=Graphics.FromImage(composed))
                        {
                            g.Clear(scene);g.DrawImageUnscaled(surface,0,0);
                            int visible=0;var backdrop=Composite(background,scene);
                            for(int y=icon.Top;y<icon.Bottom;y++)for(int x=icon.Left;x<icon.Right;x++)
                                if(Contrast(composed.GetPixel(x,y),backdrop)>=4.5)visible++;
                            Check(visible>12,"command contrast survives "+scene+"; "+theme+"; masks="+useMasks);
                            var connection=(Control)Field(bar,"_connectionView");var area=new Rectangle(body.Left+connection.Left,body.Top+connection.Top,connection.Width,connection.Height);
                            int header=0;for(int y=area.Top;y<area.Bottom;y++)for(int x=area.Left;x<area.Right;x++)
                                if(Contrast(composed.GetPixel(x,y),backdrop)>=4.5)header++;
                            Check(header>6,"connection icons remain visible on "+scene+"; "+theme);
                            graphics.DrawImageUnscaled(composed,28+column*96,40);
                            using(var brush=new SolidBrush(Color.White))graphics.DrawString(column==0?"Black":column==1?"Letterbox":"White",SystemFonts.MessageBoxFont,brush,10+column*96,10);
                            column++;
                        }
                        sheet.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"minibar-contrast-"+theme+"-"+(useMasks?"masks":"vectors")+".png"),ImageFormat.Png);
                    }
                }
            }
        }
        enabled.SetValue(null,true);
        using(var outside=(Form)Activator.CreateInstance(barType,Hidden,null,new object[]{IntPtr.Zero,AppTheme.Light,"F8",false},null))
        {
            var button=(Control)((IList)Field(outside,"_commandButtons"))[0];
            using(var image=new Bitmap(button.Width,button.Height))using(var graphics=Graphics.FromImage(image))
            {
                button.GetType().GetMethod("DrawSurface",Hidden).Invoke(button,new object[]{graphics,255});
                Check(image.GetPixel(2,2).A==255,"outside mini bar remains opaque");
                int minimum=255;for(int y=0;y<image.Height;y++)for(int x=0;x<image.Width;x++)
                {var c=image.GetPixel(x,y);minimum=Math.Min(minimum,Math.Min(c.R,Math.Min(c.G,c.B)));}
                Check(button.ForeColor.ToArgb()==Color.FromArgb(99,100,102).ToArgb()&&minimum>=90&&minimum<200,
                    "outside icons keep ordinary theme gray without the new black/white outline");
            }
        }
    }
    private static void FramePolicies()
    {
        foreach(var original in new[]{false,true})
        {
            bool off=original;bool? backup=null;
            FrameRateRules.ApplyScreenOffPolicy(120,false,ref off,ref backup);
            Check(!off&&backup==original,"simulated120 remembers and disables the screen-off preference "+original);
            FrameRateRules.ApplyScreenOffPolicy(120,false,ref off,ref backup);
            Check(!off&&backup==original,"repeated simulated120 projection preserves the backup");
            FrameRateRules.ApplyScreenOffPolicy(60,false,ref off,ref backup);
            Check(off==original&&!backup.HasValue,"returning to60 restores the exact preference");
            FrameRateRules.ApplyScreenOffPolicy(120,false,ref off,ref backup);
            FrameRateRules.ApplyScreenOffPolicy(120,true,ref off,ref backup);
            Check(off==original&&!backup.HasValue,"switching to Native120 restores the curtain preference");
        }
        foreach(var language in new[]{AppLanguage.Korean,AppLanguage.English})
        {
            LocalizationService.Apply(language);
            var build=typeof(MainForm).GetMethod("ExperimentalFrameRateBody",BindingFlags.Static|BindingFlags.NonPublic);
            var legacy=(string)build.Invoke(null,new object[]{false});var native=(string)build.Invoke(null,new object[]{true});
            var curtain=language==AppLanguage.Korean?"커튼":"curtain";
            Check(!legacy.Contains(curtain)&&!legacy.Contains(language==AppLanguage.Korean?"네이티브":"Native DeX")&&legacy.Contains("120"),"simulated warning excludes Native curtain text in "+language);
            Check(legacy.Contains(language==AppLanguage.Korean?"비활성화":"disables"),"simulated warning explains the disabled screen-off option in "+language);
            if(language==AppLanguage.Korean)
                Check(legacy.Contains("보조 디스플레이 모드의 120프레임은")&&legacy.Contains("30 또는 60 프레임을 선택하면 폰 화면 끄기 옵션이 활성화됩니다."),"the requested Korean simulated-mode wording is exact");
            Check(native.Contains(curtain)&&native!=legacy,"Native warning keeps its own curtain explanation in "+language);
            var byMode=typeof(MainForm).GetMethod("ExperimentalFrameRateBodyForMode",BindingFlags.Static|BindingFlags.NonPublic);
            var singleNative=(string)byMode.Invoke(null,new object[]{true,1});
            var singleStandalone=(string)byMode.Invoke(null,new object[]{false,2});
            var singleName=language==AppLanguage.Korean?"단일창":"single-window";
            Check(singleNative.Contains(singleName)&&singleNative.Contains(curtain)&&singleNative!=native,"active Native single window explains shared curtain");
            Check(singleStandalone.Contains(singleName)&&!singleStandalone.Contains(curtain),"standalone single window retains its own policy");
            foreach(var variant in new[]{"Native","Simulated","SingleNative","SingleStandalone"})
            using(var dialog=(Form)Activator.CreateInstance(Product.GetType("DexManager.Forms.DesktopDialog"),BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,
                new object[]{language==AppLanguage.Korean?"120 FPS 사용 경고":"120 FPS warning",variant=="SingleNative"?singleNative:variant=="SingleStandalone"?singleStandalone:variant=="Native"?native:legacy,true,MessageBoxButtons.OKCancel,MessageBoxDefaultButton.Button2,
                    language==AppLanguage.Korean?"이 경고를 읽었습니다.":"I have read this warning."},null))
            using(var image=new Bitmap(dialog.Width,dialog.Height))
            {
                var option=(CheckBox)Field(dialog,"_option");var primary=(Button)Field(dialog,"_primaryButton");
                Check(!option.Checked&&!primary.Enabled,"120FPS start is disabled until the warning acknowledgement is checked");
                option.Checked=true;Check(primary.Enabled&&(bool)dialog.GetType().GetProperty("OptionChecked").GetValue(dialog,null),"reading the warning enables120FPS start");
                option.Checked=false;
                dialog.GetType().GetMethod("SetPrimaryButtonText").Invoke(dialog,new object[]{language==AppLanguage.Korean?"확인하고 120 FPS 사용":"Use120 FPS"});
                dialog.GetType().GetMethod("SetCancelButtonText").Invoke(dialog,new object[]{LocalizationService.Get("Common.Cancel")});
                // Allow child painting while the native top-level window stays hidden.
                var unusedHandle=dialog.Handle;
                var visibleState=typeof(Control).GetMethod("SetState",BindingFlags.Instance|BindingFlags.NonPublic);
                visibleState.Invoke(dialog,new object[]{2,true});
                try
                {
                    CreateHiddenControlTree(dialog);dialog.PerformLayout();
                    Check(!IsWindowVisible(dialog.Handle),"warning rendering never displays a desktop window");
                    dialog.DrawToBitmap(image,new Rectangle(Point.Empty,dialog.Size));
                }
                finally { visibleState.Invoke(dialog,new object[]{2,false}); }
                image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"warning-"+language+"-"+variant+".png"),ImageFormat.Png);
            }
        }
        var log=new LogService();var settingsUi=AppSettings.CreateDefault();var fixture=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fps-ui-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        var service=(SettingsService)Activator.CreateInstance(typeof(SettingsService),Hidden,null,new object[]{log,fixture},null);
        var runner=new ProcessRunner(log);runner.BlockNewProcessesForWindowsShutdown();
        var adb=new AdbService("unused-adb.exe",1000,runner,log);var path=new PathService(service,log,runner);
        var wifi=new WirelessAdbService(adb,service,settingsUi,log);var registry=new PhysicalDeviceRegistry();
        var sessions=new DeviceRuntimeSessionRegistry();var launch=new ScrcpyLaunchCoordinator();
        var factory=new DeviceRuntimeServiceFactory("unused-scrcpy.exe","unused-adb.exe",1000,runner,adb,launch,service,settingsUi,log,sessions);var runtime=factory.Create();
        using(var monitor=new DeviceMonitorService(adb,wifi,registry,log,1000,1000))
        using(var hotkeys=new HotkeyService(log,settingsUi))
        using(var capture=new CaptureCoordinator(hotkeys,new CaptureService(adb,service,settingsUi,log),runtime.Scrcpy,runtime.SingleWindows,settingsUi,log))
        using(var autoHide=new AutoHideService(runtime.Scrcpy,runtime.SingleWindows,log,60))
        using(var keys=new KeyMappingService(runtime.Scrcpy,runtime.SingleWindows,adb,settingsUi,settingsUi.KeyMappings,log))
        using(var form=new MainForm(service,settingsUi,log,adb,wifi,runtime.Scrcpy,runtime.SingleWindows,runtime.ScreenOff,launch,monitor,runtime.Dex,capture,autoHide,new AutoStartService(log),
            new EnvironmentCheckService(adb,runtime.Scrcpy,path,log,service,settingsUi,()=>"fixture"),keys,runtime.FileTransfers,runtime.PhoneTransfers,sessions,runtime,registry,factory,path,new CaptureService(adb,service,settingsUi,log),false))
        {
            var fps=Field(form,"_maxFpsBox");var index=fps.GetType().GetProperty("SelectedIndex");var box=(CheckBox)Field(form,"_turnScreenOffBox");
            settingsUi.VirtualDisplay.ActivationMode=DexDisplayMode.Native;Call(form,"DisplayMode",0);
            index.SetValue(fps,1,null);box.Checked=true;index.SetValue(fps,2,null);
            Check(box.Checked&&box.Enabled,"Native120 UI permits the curtain option");
            Call(form,"ApplyRunSettings",false);settingsUi.VirtualDisplay.ActivationMode=DexDisplayMode.LegacyOverlay;Call(form,"DisplayMode",0);
            Check(!box.Checked&&!box.Enabled,"changing to simulated120 clears and disables the real checkbox");
            index.SetValue(fps,1,null);Check(box.Checked&&box.Enabled,"the real UI restores the previous choice at60");
            Call(form,"DisplayMode",1);index.SetValue(fps,1,null);box.Checked=true;index.SetValue(fps,2,null);
            Check(!box.Checked&&!box.Enabled,"standalone120 single-window UI also requires the phone screen on");
            runtime.PhoneDisplayPolicy.GetType().GetField("_nativeContext",Hidden).SetValue(runtime.PhoneDisplayPolicy,new Func<bool>(()=>true));
            Call(form,"UpdateRunningState");Check(box.Checked&&box.Enabled,"starting Native DeX makes the selected120 single-window curtain option available");
            runtime.PhoneDisplayPolicy.GetType().GetField("_nativeContext",Hidden).SetValue(runtime.PhoneDisplayPolicy,new Func<bool>(()=>false));
            Call(form,"UpdateRunningState");Check(!box.Checked&&!box.Enabled,"ending Native DeX restores the standalone120 screen-on restriction");
            var consents=new ExperimentalFrameRateConsentService(Path.GetDirectoryName(service.SettingsFilePath));string error;
            Check(consents.TryAccept("captured-phone",0,false,out error),"the auto-start fixture has simulated consent for its own phone");
            form.GetType().GetField("_experimentalFpsDialogOpen",Hidden).SetValue(form,true);
            Check(((Task<bool>)Call(form,"ConfirmDexFrameRateForDeviceAsync",120,DexDisplayMode.LegacyOverlay,"captured-phone")).GetAwaiter().GetResult(),"remembered120 consent bypasses popup activation for automatic start/reconnect");
            Check(!((Task<bool>)Call(form,"ConfirmDexFrameRateForDeviceAsync",120,DexDisplayMode.Native,"captured-phone")).GetAwaiter().GetResult(),"simulated consent cannot skip an unread Native warning");
            Check(!((Task<bool>)Call(form,"ConfirmDexFrameRateForDeviceAsync",120,DexDisplayMode.LegacyOverlay,"other-phone")).GetAwaiter().GetResult(),"a selected UI phone cannot borrow the captured auto-start phone's consent");
            runtime.PhoneDisplayPolicy.GetType().GetField("_nativeContext",Hidden).SetValue(runtime.PhoneDisplayPolicy,new Func<bool>(()=>true));
            Check(consents.TryAccept("captured-phone",2,true,out error),"the app-slot fixture stores Native consent separately");
            Check(((Task<bool>)Call(form,"ConfirmSingleWindowFrameRateForDeviceAsync",120,runtime.Dex,"captured-phone",2)).GetAwaiter().GetResult(),"an acknowledged app slot restarts without a warning regardless of the selected UI slot");
            Check(!((Task<bool>)Call(form,"ConfirmSingleWindowFrameRateForDeviceAsync",120,runtime.Dex,"captured-phone",1)).GetAwaiter().GetResult(),"another app slot still needs its own120 acknowledgement");
        }
        runtime.PhoneDisplayPolicy.Dispose();runtime.ScreenOff.Dispose();runtime.SingleWindows.Dispose();runtime.Scrcpy.Dispose();log.Dispose();
    }
    [STAThread]private static int Main(string[] args)
    {
        try
        {
            if(args.Length==2&&args[0]=="--consent")ConsentProbe(bool.Parse(args[1]));
            else {Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);FrameConsentStorage();MiniBars();FramePolicies();}
            Console.WriteLine("Preview appearance/policy checks passed: "+checks);return 0;
        }
        catch(Exception error){Console.WriteLine(error);return 1;}
    }
}
