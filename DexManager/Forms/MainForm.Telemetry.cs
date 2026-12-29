using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using DexManager.Services;
using DexManager.Models;
using DexManager.Utils;

namespace DexManager.Forms
{
    public sealed partial class MainForm
    {
        private sealed class MonitorEntry {
            public string Serial, Usb;
            public volatile string Speed;
            public SensorStream Stream;
        }
        private readonly Dictionary<string,MonitorEntry> _sensors=new Dictionary<string,MonitorEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string,Process> _mirrors=new Dictionary<string,Process>(StringComparer.OrdinalIgnoreCase);
        private readonly ViewerTitles _viewerTitles=new ViewerTitles();
        private Task _titleWork;
        private Timer _sensorTimer;
        private ThemedButton _mirrorAction;
        private RoundedPanel _phonePanel;
        private readonly Label[] _values=new Label[6];
        private readonly ToolTip _temperatureTip=new ToolTip();
        private bool _canToggle;
        private Label _panelMode;
        private Panel _tempMarker;
        private readonly Panel[] _marks=new Panel[4];
        private bool _charging;
        private bool _longLink;
        private static int PanelWidth(int width,int x) { return Math.Min(302,Math.Max(188,width-x-218)); }
        private Panel Mark(int i)
        {
            var panel=new Panel { BackColor=Color.Transparent,ForeColor=_theme.Accent };
            panel.Paint+=delegate(object sender,PaintEventArgs e) {
                var g=e.Graphics;
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.ScaleTransform(panel.Width/12f,panel.Height/16f);
                using(var ink=new SolidBrush(i==3?Color.FromArgb(255,111,46):panel.ForeColor))
                using(var pen=new Pen(panel.ForeColor,1.25f)){
                    if(i==0){g.FillRectangle(ink,1,5,9,6);g.FillRectangle(ink,10,7,1.4f,2);}
                    if(i==2){g.DrawArc(pen,1,5,6,6,65,230);g.DrawArc(pen,5,5,6,6,245,230);g.DrawLine(pen,4,8,8,8);}
                    if(i==3)g.FillPolygon(ink,new[]{new Point(7,0),new Point(2,9),new Point(5,9),new Point(4,16),new Point(11,6),new Point(7,6)});
                }
            };
            _phonePanel.Controls.Add(panel);
            return panel;
        }
        private void AlignReadings()
        {
            if(_marks[3]==null)return;
            var w=_phonePanel.Width;
            var edge=Math.Min(DesktopPixels(54),w/5);
            for(int i=0;i<6;i++){
                int col=i%3, center=col==0?edge:col==1?w/2:w-edge;
                var label=_values[i];
                var icon=i<3 || (i==3 && _charging)?_marks[i]:null;
                int gap=icon==null?0:DesktopPixels(16);
                int limit=col==1?w-edge*2:edge*2-2;
                int tw=Math.Min(limit-gap,TextRenderer.MeasureText(label.Text,label.Font,Size.Empty,TextFormatFlags.NoPadding).Width+DesktopPixels(4));
                int y=DesktopPixels(i<3?30:47),h=DesktopPixels(i<3?17:22);
                int x=center-(tw+gap)/2;
                if(icon!=null)icon.SetBounds(x,y+(h-DesktopPixels(16))/2,DesktopPixels(12),DesktopPixels(16));
                label.SetBounds(x+gap,y,tw,h);
            }
            _marks[3].Visible=_charging;
        }
        private static string LocalText(string ko,string en) {return LocalizationService.IsKorean?ko:en;}
        private void InitializePhonePanel()
        {
            _phonePanel=new RoundedPanel { Radius=12,BackColor=Color.Transparent,FillColor=_theme.CardSoft,BorderColor=_theme.ControlBorder };
            _statusCard.Controls.Add(_phonePanel);
            _indicatorStatus.Parent=_phonePanel;
            _indicatorStatus.Font=UiFonts.Pixels(12F);
            _indicatorDot.Parent=_phonePanel;
            for(int i=0;i<6;i++){
                var label=new UiLabel {AutoSize=false,TextAlign=ContentAlignment.MiddleCenter,BackColor=Color.Transparent,Font=UiFonts.Pixels(i<3?11F:14F)};
                _phonePanel.Controls.Add(label); _values[i]=label;
                if(i%3==1) label.Click+=ToggleTemperature;
            }
            _panelMode=new UiLabel { AutoSize=false, TextAlign=ContentAlignment.MiddleRight,Font=UiFonts.Pixels(11),BackColor=Color.Transparent,ForeColor=_theme.Accent };
            _tempMarker=new Panel { BackColor=Color.Transparent,ForeColor=_theme.Accent,Cursor=Cursors.Hand };
            _tempMarker.Paint+=delegate(object o,PaintEventArgs e) {
                var g=e.Graphics;
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.ScaleTransform(_tempMarker.Width/12F,_tempMarker.Height/16F);
                using(var pen=new Pen(_tempMarker.ForeColor,1.3F))
                using(var brush=new SolidBrush(_tempMarker.ForeColor)){
                    g.DrawEllipse(pen,3,8,6,6);
                    g.DrawLine(pen,4,9,4,3);g.DrawLine(pen,8,9,8,3);g.DrawArc(pen,4,1,4,4,180,180);
                    g.FillEllipse(brush,4,9,4,4);g.DrawLine(pen,6,11,6,5);
                }
            };
            _tempMarker.Click+=ToggleTemperature;
            _phonePanel.Controls.AddRange(new Control[]{_tempMarker,_panelMode});
            _marks[0]=Mark(0);_marks[1]=_tempMarker;_marks[2]=Mark(2);_marks[3]=Mark(3);
            _mirrorAction=CreateSidebarButton(LocalText("휴대폰 미러링","Mirror phone"),0,false,false);
            _mirrorAction.Symbol=UiSymbol.Phone; _mirrorAction.Click+=delegate { SaveCurrentModeBeforeSwitch(); DisplayMode(MirrorPage); };
            _sidebar.Controls.AddRange(new Control[]{_mirrorAction});
            InitPlayback();
            ShowSensor(null,null);
            _sensorTimer=new Timer {Interval=1000};
            _sensorTimer.Tick+=delegate {try {RefreshSensors();} catch(Exception e){_logService.Warning("Telemetry: "+e.GetType().Name);}};
            Disposed+=delegate {StopSensors(); _sensorTimer.Dispose(); _temperatureTip.Dispose();};
        }
        private void LayoutPhonePanel(int width,int x)
        {
            var w=PanelWidth(width,x);
            Place(_phonePanel,x+10,112,w,78);
            Place(_indicatorDot,12,8,16,16);
            Place(_indicatorStatus,34,5,w-120,22);
            Place(_panelMode,w-84,5,70,22);
            _panelMode.Text=_mirrorMode?LocalText("미러링","Mirror"):_selectedMode==0?"DeX":LocalText("단일창 ","Window ")+_selectedMode;
            AlignReadings();
            LayoutPlayback(width);
        }
        private void StopSensors()
        {
            if(_sensorTimer!=null)_sensorTimer.Stop();
            foreach(var m in _sensors.Values)m.Stream.Dispose();
            _sensors.Clear();
            foreach (var id in _mirrors.Keys.ToArray()) StopMirror(id);
        }
        private void ToggleTemperature(object sender,EventArgs e)
        {
            if(!_canToggle || _selectedDeviceContext==null)return;
            var identity=_selectedDeviceContext.Identity;
            try{_settingsService.UpdateAndSave(_settings,candidate=>{
                var profile=candidate.GetOrCreateDeviceRunSettings(identity);
                profile.PreferBatteryTemperature=!profile.PreferBatteryTemperature;
            });}catch(Exception ex){_logService.Warning(ex.Message);}
            RefreshSensors();
        }
        private void RefreshSensors()
        {
            if(_exitInProgress || IsDisposed)return;
            var live=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var windows=new Dictionary<IntPtr,Tuple<int,string>>();
            bool shown=false;
            foreach(var id in _mirrors.Keys.ToArray())
            {
                var owner = GetAllDeviceContexts().FirstOrDefault(c => c.Identity == id);
                if (_mirrors[id].HasExited || owner == null || owner.Device == null ||
                    !owner.Device.Transports.Any(t => t.IsAuthorized && t.Serial == _mirrorSerials[id]))
                    StopMirror(id);
            }
            foreach(var ctx in GetAllDeviceContexts()){
                if(string.IsNullOrEmpty(ctx.Identity) || ctx.Runtime==null)continue;
                var handles=new Dictionary<IntPtr,int>();
                int pid; string serial;
                var dex=ctx.Runtime.Scrcpy;var hwnd=dex.MainWindowHandle;
                if(hwnd!=IntPtr.Zero && dex.TryGetWindowTarget(hwnd,out serial,out pid))handles[hwnd]=pid;
                var single=ctx.Runtime.SingleWindows;
                Process mirror;
                if (_mirrors.TryGetValue(ctx.Identity, out mirror)) single.ObserveMirror(mirror);
                foreach(var h in single.GetWindowHandles())if(single.TryGetWindowTarget(h,out serial,out pid))handles[h]=pid;
                var selected=ctx==_selectedDeviceContext;
                if(!selected && handles.Count==0)continue;
                var transport=GetContextTransport(ctx);
                string suffix="";
                if(transport!=null && transport.IsAuthorized && ctx.Device.IsConnected){
                    live.Add(ctx.Identity);
                    var usb=ctx.Device.SelectAuthorizedTransport(DeviceTransportKind.Usb,null);
                    var usbSerial=usb==null?"":usb.Serial;
                    MonitorEntry entry;
                    if(!_sensors.TryGetValue(ctx.Identity,out entry) || entry.Serial!=transport.Serial || entry.Usb!=usbSerial){
                        if(entry!=null)entry.Stream.Dispose();
                        entry=new MonitorEntry {Serial=transport.Serial,Usb=usbSerial,
                            Stream=new SensorStream(_adbService,transport.Serial,msg=>_logService.Info(msg))};
                        _sensors[ctx.Identity]=entry;
                        if(usbSerial.Length>0)Task.Run(()=>ReadSpeed(entry));
                    }
                    suffix=ShowSensor(ctx,entry);
                    shown|=selected;
                }
                foreach(var h in handles)windows[h.Key]=Tuple.Create(h.Value,suffix);
            }
            foreach(var id in _sensors.Keys.Where(k=>!live.Contains(k)).ToArray()){_sensors[id].Stream.Dispose();_sensors.Remove(id);}
            if(!shown)ShowSensor(null,null);
            if(_titleWork==null || _titleWork.IsCompleted)_titleWork=Task.Run(()=>_viewerTitles.Update(windows));
        }
        private void ReadSpeed(MonitorEntry entry)
        {
            try{
                var rate=_adbService.ShellForSerial(entry.Usb,"cat /sys/class/udc/*/current_speed",false,4000).StandardOutput.Trim();
                switch(rate){case "super-speed-plus":entry.Speed="10 Gbps";break;case "super-speed":entry.Speed="5 Gbps";break;
                    case "high-speed":entry.Speed="480 Mbps";break;case "full-speed":entry.Speed="12 Mbps";break;case "low-speed":entry.Speed="1.5 Mbps";break;}
            }catch(Exception ex){_logService.Warning("USB: "+ex.GetType().Name);}
        }
        private string ShowSensor(DeviceUiContext ctx,MonitorEntry entry)
        {
            var line=entry==null?null:entry.Stream.Latest;
            var v=(line??"DXT1||||||||").Split('|');
            Func<int,int?> read=i=>{int n;return int.TryParse(v[i],out n)?(int?)n:null;};
            var groups=new[]{read(6),read(7),read(8)}.Where(n=>n>=1000 && n<=125000).Select(n=>n.Value).ToArray();
            var profile=ctx==null?null:_settings.DeviceRunSettingsProfiles.FirstOrDefault(p=>p.DeviceIdentity==ctx.Identity);
            bool soc=groups.Length>0 && (profile==null || !profile.PreferBatteryTemperature);
            var scale=read(2)??100;
            var level=read(1);
            var battery=level>=0 && scale>0 && level<=scale?(read(3)==2?"⚡ ":"")+Math.Round(level.Value*100.0/scale)+"%":"—";
            var temp=soc?groups.Average()/1000:read(4)/10.0;
            var degrees=temp.HasValue?temp.Value.ToString("F1",CultureInfo.InvariantCulture)+" °C":"—";
            if(ctx==null || ctx==_selectedDeviceContext){
                if (_phonePanel.FillColor!=_theme.CardSoft) _phonePanel.FillColor=_theme.CardSoft;
                if (_phonePanel.BorderColor!=_theme.ControlBorder) _phonePanel.BorderColor=_theme.ControlBorder;
                _canToggle=groups.Length>0;
                _values[0].Text=LocalText("배터리","Battery");
                _values[1].Text=(soc || line==null?"SoC ":"")+ (soc || line==null?LocalText("온도","temp."):LocalText("배터리 온도","Battery temp."));
                _values[2].Text=LocalText("연결","Connect");
                _charging=battery.StartsWith("⚡",StringComparison.Ordinal);
                _values[3].Text=_charging?battery.Substring(2):battery;_values[4].Text=degrees;
                _values[5].Text=ctx==null?"—":entry.Speed==null?_transportBadge.Text:entry.Speed+(_headerWifiConnected?" + Wi-Fi":"");
                for(int i=0;i<6;i++)_values[i].ForeColor=i<3?_theme.TextSecondary:_theme.TextPrimary;
                var status=read(5);
                _tempMarker.ForeColor=!status.HasValue?_theme.Accent:status==0?Color.SeaGreen:status==1?Color.Goldenrod:status==2?Color.DarkOrange:Color.IndianRed;
                foreach(int i in new[]{1,4}){
                    _values[i].Cursor=_canToggle?Cursors.Hand:Cursors.Default;
                    var tip=LocalText("CPU·GPU·메모리 평균 추정값 / 배터리 온도 전환","Switch estimated CPU/GPU/memory average and battery temperature");
                    if(_temperatureTip.GetToolTip(_values[i])!=tip)_temperatureTip.SetToolTip(_values[i],tip);
                }
                _panelMode.Text=_mirrorMode?LocalText("미러링","Mirror"):_selectedMode==0?"DeX":LocalText("단일창 ","Window ")+_selectedMode;
                if(_longLink!=(_values[5].Text.Length>13)){
                    _longLink=!_longLink;
                    _values[5].Font=UiFonts.Pixels(_longLink?11F:14F);
                }
                AlignReadings();
                _mirrorAction.Enabled=ctx!=null;
                _mirrorAction.Text=LocalText("휴대폰 미러링","Mirror phone");
            }
            var parts=new List<string>();
            if(battery!="—")parts.Add(battery);if(degrees!="—")parts.Add((soc?"SoC ":"BAT ")+degrees);
            return parts.Count==0?"":" | "+string.Join(" · ",parts);
        }
    }
}
