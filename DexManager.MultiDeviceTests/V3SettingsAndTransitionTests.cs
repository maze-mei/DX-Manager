using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using DexManager.Forms;
using DexManager.Models;
using DexManager.Services;
internal static partial class ExperimentalFrameRateIntegrationTests {
 static string ReadLiveLog(string path){using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))using(var reader=new StreamReader(stream))return reader.ReadToEnd();}
 static void V3DefaultsAndLogs(){
  var fresh=AppSettings.CreateDefault();fresh.EnsureDefaults();
  Check(!fresh.Features.MiniControlBarInsideWindow && !fresh.Features.MiniControlBarAutoHide &&
      !fresh.Features.RememberScrcpyWindowPosition && fresh.ScrcpyWindowPositions.Count == 0,
      "new window options are opt-in and start with no saved window coordinates");
  Check(fresh.VirtualDisplay.ActivationMode==DexDisplayMode.Native,"v3 fresh default is native DeX");
  Check(fresh.KeyMappings.ConvertEnterToShiftEnter,"new settings enable manual Enter switching");
  Check(!fresh.KeyMappings.AutoAppEnterEnabled&&!fresh.Features.AutoSaveSessionLogs,"v3 fresh AI, auto-log and remembered transition defaults are off");
  var prior=AppSettings.CreateDefault();prior.SchemaVersion=33;prior.KeyMappings.ConvertEnterToShiftEnter=false;prior.KeyMappings.AutoAppEnterEnabled=true;prior.EnsureDefaults();
  Check(prior.Features.AutoSaveSessionLogs&&prior.KeyMappings.AutoAppEnterEnabled,"existing private-test logging and explicit AI selection survive migration");
  prior.Features.AutoSaveSessionLogs=false;prior.EnsureDefaults();Check(!prior.Features.AutoSaveSessionLogs,"an opted-out v3 log choice is never migrated back on");
  var old=AppSettings.CreateDefault();old.SchemaVersion=28;old.KeyMappings.AppKeyProfiles=null;old.EnsureDefaults();
  Check(!old.Features.AutoSaveSessionLogs&&!old.KeyMappings.AutoAppEnterEnabled,"2.5 public migration does not opt into AI or automatic files");
  var versioned=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"DX Manager v3.0.0");
  using(var versionedLog=new LogService()){
   var io=(SettingsService)Activator.CreateInstance(typeof(SettingsService),Hidden,null,new object[]{versionedLog,versioned},null);
   io.Save(fresh);Check(io.Load().VirtualDisplay.ActivationMode==DexDisplayMode.Native,"versioned portable-folder settings save/load works");
   var savedPath=Path.Combine(versioned,"config","settings.json");
   var json=File.ReadAllText(savedPath);
   json=System.Text.RegularExpressions.Regex.Replace(json,"\"Features\"\\s*:\\s*\\{","\"Features\":{\"AutoSwitchToLegacyFor120Fps\":true,");
   Check(json.Contains("\"AutoSwitchToLegacyFor120Fps\":true"),"old automatic-switch JSON is actually present in the migration fixture");
   File.WriteAllText(savedPath,json);
   var migrated=io.Load();io.Save(migrated);
   Check(migrated.VirtualDisplay.ActivationMode==DexDisplayMode.Native && !File.ReadAllText(savedPath).Contains("AutoSwitchToLegacyFor120Fps"),"obsolete auto-switch JSON is ignored and removed on save");
  }
  var directory=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"v3-log-preference");
  using(var log=new LogService()){
   log.ConfigureAutomaticLogs(false,directory);log.Info("memory-only-before-enable");
   Check(string.IsNullOrEmpty(log.AutomaticLogDirectory),"default-off does not start an automatic writer");
   log.ConfigureAutomaticLogs(true,directory);log.Info("enabled-marker");Check(log.FlushAutomaticLogs(3000),"enabled automatic writer flushes");
   var files=Directory.GetFiles(log.AutomaticLogDirectory,"dxm-session-*.log");Check(files.Any(f=>ReadLiveLog(f).Contains("enabled-marker")),"enabled checkbox policy writes session files");
   log.ConfigureAutomaticLogs(false,directory);log.Info("disabled-marker");
   Check(string.IsNullOrEmpty(log.AutomaticLogDirectory)&&files.All(f=>!File.ReadAllText(f).Contains("disabled-marker")),"turning auto-save off stops further disk writes");
   Check(log.GetSessionEntries().Any(x=>x.Contains("disabled-marker")),"turning auto-save off keeps in-memory Log View");
  }
 }
 static void WindowPositionAndMiniBarUi(MainForm main, AppSettings settings, SettingsService store)
 {
  var old = AppSettings.CreateDefault();
  old.SchemaVersion = 34;
  old.ScrcpyWindowPositions = null;
  old.EnsureDefaults();
  Check(old.SchemaVersion == AppSettings.CurrentSchemaVersion && old.ScrcpyWindowPositions.Count == 0,
      "v3.0.1 settings migrate to an empty position list");
  var sample = AppSettings.CreateDefault();
  for (var mode = 0; mode < 4; mode++)
   sample.ScrcpyWindowPositions.Add(new ScrcpyWindowPosition
   {
    DeviceIdentity = "position-phone", Mode = mode, X = -1800 + mode * 20, Y = 120,
    MonitorName = "left-monitor", WorkAreaLeft = -1920, ClientWidth = 600, ClientHeight = 400
   });
  var clone = store.Clone(sample);
  Check(clone.ScrcpyWindowPositions.Count == 4 && clone.ScrcpyWindowPositions[3].Mode == 3,
      "DeX and all three app slots retain separate serialized position records");
  store.SaveAndApply(sample, clone);
  Check(sample.ScrcpyWindowPositions[0].X == -1800,
      "settings replacement preserves positions on monitors with negative coordinates");
  var tracker = typeof(MainForm).Assembly.GetType("DexManager.Services.ScrcpyWindowPositionService", true);
  var restore = tracker.GetMethod("RestorePosition", BindingFlags.NonPublic | BindingFlags.Static);
  var shifted = (System.Drawing.Point)restore.Invoke(null, new object[]
      { sample.ScrcpyWindowPositions[0], "left-monitor", new System.Drawing.Rectangle(-2560, 0, 2560, 1440) });
  Check(shifted.X == -2440 && shifted.Y == 120,
      "a changed monitor origin keeps the saved offset on the same monitor");
  var removed = (System.Drawing.Point)restore.Invoke(null, new object[]
      { sample.ScrcpyWindowPositions[0], "remaining-monitor", new System.Drawing.Rectangle(0, 40, 1280, 680) });
  Check(removed.X >= 0 && removed.X < 1280 && removed.Y >= 72 && removed.Y < 720,
      "an unavailable monitor is corrected into a visible working area");

  var manager = Field(main, "_miniControlBarManager");
  var barType = typeof(MainForm).Assembly.GetType("DexManager.Forms.MiniControlBarForm", true);
  var near = manager.GetType().GetMethod("IsPointerNearBar", BindingFlags.NonPublic | BindingFlags.Static);
  var client = new System.Drawing.Rectangle(100, 100, 800, 600);
  var barBounds = new System.Drawing.Rectangle(850, 110, 44, 350);
  Check((bool)near.Invoke(null, new object[] { client, barBounds, MiniControlBarSide.Right, new System.Drawing.Point(840, 500), true }),
      "auto-hide activation includes the selected client edge");
  Check(!(bool)near.Invoke(null, new object[] { client, barBounds, MiniControlBarSide.Right, new System.Drawing.Point(500, 400), true }),
      "moving in the middle of the app does not reveal an auto-hidden bar");

  foreach (var language in new[] { AppLanguage.English, AppLanguage.Korean })
  foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
  {
   settings.Language = language; settings.Theme = theme;
   settings.Features.MiniControlBarEnabled = true;
   LocalizationService.Apply(language); Call(main, "ApplyThemeSelection", theme);
   Call(main, "ShowSettingsForm");
   var preferences = (Form)Field(main, "_settingsForm");
   Set(preferences, "_settingsChanged", null);
   var inside = (CheckBox)Field(preferences, "_miniBarInsideBox");
   var autoHide = (CheckBox)Field(preferences, "_miniBarAutoHideBox");
   var remember = (CheckBox)Field(preferences, "_rememberWindowPositionBox");
   inside.Checked = true; autoHide.Checked = true; remember.Checked = true;
   Check(settings.Features.MiniControlBarInsideWindow && settings.Features.MiniControlBarAutoHide &&
       settings.Features.RememberScrcpyWindowPosition,
       "the three settings controls save their shared values in " + language + "/" + theme);
   store.UpdateAndSave(settings, candidate =>
   {
    candidate.ScrcpyWindowPositions.AddRange(sample.ScrcpyWindowPositions);
    candidate.ScrcpyWindowPositions.Add(new ScrcpyWindowPosition { DeviceIdentity = "another-phone", Mode = 0 });
   });
   var resetGeneration = settings.WindowPositionResetGeneration;
   var editors = (System.Collections.IDictionary)Field(preferences, "_storeEditors");
   ((Button)editors["ResetWindowPositionsButton"]).PerformClick();
   Check(settings.ScrcpyWindowPositions.Count == 0 && settings.Features.RememberScrcpyWindowPosition &&
       settings.WindowPositionResetGeneration == resetGeneration + 1,
       "the reset button clears every phone and mode while keeping position memory enabled");
   Check(store.Load().ScrcpyWindowPositions.Count == 0,
       "clearing saved window positions is persisted to the settings file");

   using (var bar = (Form)Activator.CreateInstance(barType, Hidden, null,
       new object[] { main.Handle, theme, "F8" }, null))
   {
    Call(bar, "SetAutoHide", true);
    var toggle = (CheckBox)Field(bar, "_autoHideToggle");
    barType.GetEvent("AutoHideChanged", Hidden).GetAddMethod(true).Invoke(bar, new object[]
        { new EventHandler((sender, args) => Call(manager, "Bar_AutoHideChanged", sender, args)) });
    toggle.Checked = false;
    Check(!settings.Features.MiniControlBarAutoHide && !autoHide.Checked,
        "the mini bar footer toggle updates the open settings checkbox");
    autoHide.Checked = true;
    Call(bar, "SetAutoHide", settings.Features.MiniControlBarAutoHide);
    Check(toggle.Checked, "the mini bar can reflect the value saved by settings");
    var area = (System.Drawing.Rectangle)Call(manager, "PositionBar", bar, main.Handle);
    Check(area.Contains(bar.Bounds), "inside placement keeps the complete bar within the scrcpy client area");
    bar.Show(main); Application.DoEvents();
    Check(toggle.Bottom <= bar.ClientSize.Height && toggle.Top >=
        ((Control)Field(bar, "_collapseButton")).Bottom,
        "the auto-hide switch stays below the collapse button");
    using (var bitmap = new System.Drawing.Bitmap(bar.Width, bar.Height))
    {
     bar.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, bar.Width, bar.Height));
     bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
         "mini-bar-" + language + "-" + theme + ".png"));
    }
    var body = (Panel)Field(bar, "_bodyPanel");
    Check(!body.AutoScroll && ((Control)Field(bar, "_autoHideToggle")).Bottom <= bar.Height &&
        body.Controls[body.Controls.Count - 1].Bottom <= body.Height, "all commands fit without a scrollbar");
    var tips = (ToolTip)Field(bar, "_toolTip");
    bar.Hide();
    Check(!tips.Active, "hiding the bar dismisses tooltip tracking");
    bar.Show();
    Check(tips.Active, "showing the bar re-enables hints");
    var collection = (System.Collections.IDictionary)Field(manager, "_bars");
    collection.Add("capture-fixture", bar);
    try
    {
     Application.DoEvents();
     Call(manager, "CaptureStarting", null, EventArgs.Empty);
     Check(!bar.Visible, "capture preparation hides an inside mini bar before reading screen pixels");
    }
    finally { collection.Remove("capture-fixture"); }
   }
   MiniBarAppearance(barType, language, theme);
   var cards = (System.Collections.IDictionary)Field(preferences, "_storeCards");
   var memoryCard = (Control)cards["GeneralRememberWindowPositionCard"];
   for (var parent = memoryCard.Parent; parent != null; parent = parent.Parent)
   {
    var scrolling = parent as ScrollableControl;
    if (scrolling != null && scrolling.AutoScroll) scrolling.ScrollControlIntoView(memoryCard);
   }
   Application.DoEvents();
   using (var bitmap = new System.Drawing.Bitmap(preferences.Width, preferences.Height))
   {
    preferences.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, preferences.Width, preferences.Height));
    bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
        "window-options-" + language + "-" + theme + ".png"));
   }
   inside.Checked = false; autoHide.Checked = false; remember.Checked = false;
   preferences.Close(); Application.DoEvents();
  }
 }
 static bool Transition(Action operation,bool accept,bool remember){
  bool shown=false;int visibleTicks=0;Exception failure=null;
  using(var timer=new System.Windows.Forms.Timer{Interval=25}){
   timer.Tick+=delegate{
    if(shown)return;
    var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.GetType().Name=="DesktopDialog");if(dialog==null||!dialog.Visible||dialog.ActiveControl==null)return;
    if(++visibleTicks<3)return;
    if(ReferenceEquals(dialog.ActiveControl,dialog.CancelButton) &&
       !((Control)dialog.CancelButton).Focused && visibleTicks<20){dialog.Activate();return;}
    shown=true;
    try{
     var check=Controls(dialog).OfType<CheckBox>().Single();check.Checked=remember;
     Check(dialog.AcceptButton==dialog.CancelButton,"native120 transition defaults Enter to Cancel");
     Check(((Control)dialog.CancelButton).Focused,"native120 Cancel owns focus; active="+(dialog.ActiveControl==null?"none":dialog.ActiveControl.Text));
     Check(Controls(dialog).Any(c=>c.Text.Contains("120")),"native120 transition explains frame-rate requirement");
     Check(check.Bottom<dialog.ClientSize.Height-60&&check.Width>350,"remembered-transition checkbox fits above the footer");
    }catch(Exception e){failure=e;}
    dialog.DialogResult=accept?DialogResult.OK:DialogResult.Cancel;dialog.Close();
   };
   timer.Start();operation();timer.Stop();
  }
  if(failure!=null)throw failure;return shown;
 }
 static bool Information(Action operation,string title,Action<Form> inspect=null,string capture=null){
  bool shown=false;Exception failure=null;
  using(var timer=new System.Windows.Forms.Timer{Interval=30}){
   timer.Tick+=delegate {
    if(shown)return;
    var dialog=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.GetType().Name=="DesktopDialog"&&x.Visible);
    if(dialog==null)return;shown=true;
    try {
     Check(dialog.Text==title,"information dialog has the localized title");
     Check(!Controls(dialog).OfType<CheckBox>().Any(),"information dialog requires no extra consent checkbox");
     if(inspect!=null)inspect(dialog);
     if(capture!=null)using(var bitmap=new System.Drawing.Bitmap(dialog.Width,dialog.Height)){
      dialog.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,bitmap.Width,bitmap.Height));
      bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,capture));
     }
    }catch(Exception error){failure=error;}
    dialog.DialogResult=DialogResult.OK;dialog.Close();
   };
   timer.Start();operation();timer.Stop();
  }
  if(failure!=null)throw failure;return shown;
 }
 static void V3EmbeddedDocumentation(MainForm main,AppSettings settings){
  foreach(var language in new[]{AppLanguage.English,AppLanguage.Korean})foreach(var theme in new[]{AppTheme.Light,AppTheme.Dark}){
   settings.Language=language;settings.Theme=theme;LocalizationService.Apply(language);Call(main,"ApplyThemeSelection",theme);
   using(var help=new HelpForm()){
    help.Show();Application.DoEvents();
    foreach(var topic in new[]{1,3,4}){
     Call(help,"ShowTopic",topic);Application.DoEvents();
     var text=string.Join("\n",Controls(help).Select(c=>c.Text));
     if(topic!=3) Check(text.Contains(language==AppLanguage.Korean?"네이티브 DeX":"Native DeX")&&text.Contains("30"),"actual embedded help explains native fixed grace in "+language+"/"+theme+" topic"+topic);
     if(topic==1) Check(text.Contains("120") && !text.Contains("60 FPS") && !text.Contains("60프레임") &&
         !text.Contains("휴대폰 단위 화면 커튼") && !text.Contains("Phone-wide screen curtain"),"current 120 FPS help without obsolete limits or duplicate card");
     if(topic==3) Check(text.Contains(language==AppLanguage.Korean?"접근성":"Accessibility") && text.Contains("Claude") && text.Contains("Scroll Lock"),"Companion help covers accessibility and manual Enter");
     var article=(FlowLayoutPanel)Field(help,"_article");
     Check(article.Controls.Cast<Control>().All(c=>c.Height>0&&c.Width<=article.ClientSize.Width),"long help blocks retain bounded width and positive height");
     using(var bitmap=new System.Drawing.Bitmap(help.Width,help.Height)){
      help.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,bitmap.Width,bitmap.Height));
      bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"native-grace-help-"+topic+"-"+language+"-"+theme+".png"));
     }
    }
    help.Close();
   }
   var docType=typeof(HelpForm).Assembly.GetType("DexManager.Forms.DocumentationForm",true);
   using(var guide=(Form)Activator.CreateInstance(docType,true)){
    guide.Show();Application.DoEvents();Call(guide,"SwitchDocument",1);
    var texts=(RichTextBox[])Field(guide,"_documents");
    var versionLabel="Windows v"+typeof(HelpForm).Assembly.GetName().Version.ToString(3);
    Check(texts.All(box=>box.Text.Contains(versionLabel)&&box.Text.Contains("30")&&box.Text.Contains("120")),"both embedded full guide and FAQ match the Windows version");
    Check(texts.All(box=>box.Text.Contains(language==AppLanguage.Korean?"접근성":"accessibility")),"both embedded documents include optional AI/accessibility instructions");
    Check(texts.All(box=>!box.Text.Contains("Real DeX")&&!box.Text.Contains("리얼 DeX")),"user-facing embedded manuals use the agreed Native DeX name");
    guide.Close();
   }
  }
 }
 static void V3SingleWindowNotices(MainForm form,AppSettings settings,DeviceRuntimeServiceSet runtime,DeviceRuntimeServiceSet other){
  var fps=Field(form,"_maxFpsBox");var index=fps.GetType().GetProperty("SelectedIndex");
  var native=Field(runtime.Dex,"_nativeDex");var original=Field(native,"_lease");
  try{
   Set(native,"_lease",new VirtualDisplayLease{IsNativeDex=true,NativeStartRequested=true,DisplayId=922,Serial="fixture-phone"});
   settings.VirtualDisplay.ActivationMode=DexDisplayMode.Native;
   foreach(var language in new[]{AppLanguage.English,AppLanguage.Korean})foreach(var theme in new[]{AppTheme.Light,AppTheme.Dark}){
    settings.Language=language;settings.Theme=theme;LocalizationService.Apply(language);Call(form,"ApplyThemeSelection",theme);
    for(int slot=1;slot<=3;slot++){
     Call(form,"DisplayMode",slot);index.SetValue(fps,1,null);
     Check(!Information(()=>index.SetValue(fps,2,null),"unused"),"single-window120 no longer shows an obsolete native60 limitation");
     Check((int)Call(form,"GetSelectedMaxFps")==120,"native coexisting single window retains120 selection");
    }
    Check(!Confirm(form,false,null,()=> (System.Threading.Tasks.Task<bool>)Call(form,"ConfirmSingleWindowFrameRateAsync",120,runtime.Dex),null),"native coexisting single-window120 still requires the ordinary experimental start consent");
   }
  }finally{
   Set(native,"_lease",original);foreach(var slot in settings.SingleWindowSlots)slot.MaxFps=60;
   settings.VirtualDisplay.ActivationMode=DexDisplayMode.Native;Call(form,"DisplayMode",0);Call(form,"LoadRunSettings");
  }
 }
 static void V3AiSetupNotices(MainForm form,AppSettings settings){
  foreach(var language in new[]{AppLanguage.English,AppLanguage.Korean})foreach(var theme in new[]{AppTheme.Light,AppTheme.Dark}){
   settings.Language=language;settings.Theme=theme;settings.KeyMappings.AutoAppEnterEnabled=false;
   LocalizationService.Apply(language);Call(form,"ApplyThemeSelection",theme);
   Check(!Information(()=>Call(form,"ShowSettingsForm"),"unused"),"opening settings never shows AI setup automatically");
   var preferences=(Form)Field(form,"_settingsForm");Set(preferences,"_settingsChanged",null);
   var ai=(CheckBox)Field(preferences,"_autoAppEnterBox");var manual=(CheckBox)Field(preferences,"_convertEnterBox");
   manual.Checked=true;
   Check(Information(()=>ai.Checked=true,LocalizationService.Get("Settings.AiEnterSetupTitle"),dialog=>{
    var body=LocalizationService.Get("Settings.AiEnterSetupBody");
    Check(Controls(dialog).Any(c=>c.Text==body),"AI setup displays the complete localized instructions");
    var steps=language==AppLanguage.Korean?new[]{"앱 전환 감지 카드","접근성 설정 열기","설치된 앱","사용 중"}:new[]{"App switch detection card","Open Accessibility settings","Installed apps","turn On"};
    var companionName=language==AppLanguage.Korean?"DX Companion 앱":"DX Companion app";
    Check(steps.All(body.Contains)&&body.Contains(companionName),"AI setup names every accessibility step and the shared Companion app");
   },"followup-ai-"+language+"-"+theme+".png"),"enabling AI shows setup in "+language+"/"+theme);
   Check(settings.KeyMappings.AutoAppEnterEnabled&&!settings.KeyMappings.ConvertEnterToShiftEnter&&!manual.Checked,"setup preserves AI/manual mutual exclusion");
   Check(!Information(()=>ai.Checked=false,"unused"),"disabling AI never shows setup");
   Set(preferences,"_loadingStoreValues",true);
   try {Check(!Information(()=>ai.Checked=true,"unused"),"loading an enabled AI control never shows setup");}
   finally {Set(preferences,"_loadingStoreValues",false);}
   Check(!settings.KeyMappings.AutoAppEnterEnabled,"programmatic control loading does not opt into AI");
   preferences.Close();
  }
 }
  static void V3SettingsAndTransitions(MainForm form,AppSettings settings,SettingsService service,LogService log){
   var fps=Field(form,"_maxFpsBox");var index=fps.GetType().GetProperty("SelectedIndex");
   var screen=(CheckBox)Field(form,"_turnScreenOffBox");
   foreach(var language in new[]{AppLanguage.English,AppLanguage.Korean})foreach(var theme in new[]{AppTheme.Light,AppTheme.Dark}){
    settings.Language=language;settings.Theme=theme;LocalizationService.Apply(language);Call(form,"ApplyThemeSelection",theme);
    settings.VirtualDisplay.ActivationMode=DexDisplayMode.Native;
    foreach(var preservedScreenChoice in new[]{false,true}){
     index.SetValue(fps,1,null);screen.Checked=preservedScreenChoice;index.SetValue(fps,2,null);
     Check((int)Call(form,"GetSelectedMaxFps")==120&&screen.Checked==preservedScreenChoice&&screen.Enabled,"native120 preserves the curtain option without switching backends");
     Call(form,"ApplyRunSettings",false);
     var launch=(DeviceRunSettingsProfile)Call(form,"PrepareNative120Start",Call(form,"CaptureSelectedRunSettings"));
     Check(launch.VirtualDisplay.ActivationMode==DexDisplayMode.Native&&settings.VirtualDisplay.ActivationMode==DexDisplayMode.Native,"120FPS keeps the selected native backend even with an old auto-switch preference");
     Check(service.Load().VirtualDisplay.ActivationMode==DexDisplayMode.Native,"native120 preparation preserves the saved backend");
     launch.VirtualDisplay.Dpi=333;
     Check(settings.VirtualDisplay.Dpi!=333,"native launch settings remain an isolated copy");
     index.SetValue(fps,1,null);
    }
   }
   var target=settings.GetOrCreateDeviceRunSettings("v3-background-phone");target.VirtualDisplay.ActivationMode=DexDisplayMode.Native;target.Scrcpy.MaxFps=120;
   Check(((DeviceRunSettingsProfile)Call(form,"PrepareNative120Start",target)).VirtualDisplay.ActivationMode==DexDisplayMode.Native,"background120 launch also stays native");
   target.VirtualDisplay.ActivationMode=DexDisplayMode.LegacyOverlay;
   Check(((DeviceRunSettingsProfile)Call(form,"PrepareNative120Start",target)).VirtualDisplay.ActivationMode==DexDisplayMode.LegacyOverlay,"explicit simulation remains available for120");
   Call(form,"ShowSettingsForm");var preferences=(Form)Field(form,"_settingsForm");Set(preferences,"_settingsChanged",null);
   var cards=(System.Collections.IDictionary)Field(preferences,"_storeCards");
   Check(!cards.Contains("ConnectionNative120AutoSwitch"),"obsolete automatic backend-switch setting is no longer shown");
   var save=(CheckBox)Field(preferences,"_autoSaveLogsBox");save.Checked=true;Check(settings.Features.AutoSaveSessionLogs,"automatic log child still saves its preference");
   save.Checked=false;Check(!settings.Features.AutoSaveSessionLogs,"automatic log saving can still be disabled");
   preferences.Close();settings.VirtualDisplay.ActivationMode=DexDisplayMode.Native;Call(form,"LoadRunSettings");
  }
}
