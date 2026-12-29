using System;
using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DexManager.Utils;
using DexManager.Services;

namespace DexManager.Forms
{
    public sealed partial class MainForm
    {
        private ThemedSelectControl _codec;
        private CheckBox _pcAudio, _fullscreen, _vdDesktop;
        private Label _codecLabel;
        private bool _updatingPlayback;
        private static readonly Regex OptionTokens = new Regex(@"(?:[^\s""]|""[^""]*"")+");
        private void InitPlayback()
        {
            _codec=new ThemedSelectControl {CenterSelectedText=true,BackColor=_theme.CardBackground};
            foreach(var name in new[]{"H.264","H.265","AV1"})_codec.Items.Add(name);
            _codecLabel=new UiLabel {Text=LocalText("영상 코덱","Video codec"),TextAlign=ContentAlignment.MiddleLeft};
            _pcAudio=new CheckBox {Text=LocalText("PC에서 소리 재생","Play audio on PC"),BackColor=Color.Transparent};
            _fullscreen=new CheckBox {Text=LocalText("전체 화면 시작","Start fullscreen"),BackColor=Color.Transparent};
            _vdDesktop = new CheckBox { Text = LocalText("데스크톱 모드", "Desktop mode"), BackColor = Color.Transparent };
            _appCard.Controls.AddRange(new Control[]{_codec,_pcAudio,_fullscreen,_codecLabel,_vdDesktop});
            _vdDesktop.Click += delegate
            {
                if (_selectedMode <= 0) return;
                if (_vdDesktop.Checked && HasNoDecorations())
                {
                    _vdDesktop.Checked = false;
                    ShowDesktopNotice(LocalizationService.Get("Error.Scrcpy.VdDesktopConflict"), DesktopNoticeKind.Warning);
                    return;
                }
                EditPlayback(ScrcpyService.DesktopModeArgument, _vdDesktop.Checked ? ScrcpyService.DesktopModeArgument : "");
            };
            _codec.SelectionChangeCommitted+=delegate { EditPlayback("--video-codec",_codec.SelectedIndex==1?"--video-codec=h265":_codec.SelectedIndex==2?"--video-codec=av1":""); };
            _pcAudio.Click+=delegate {EditPlayback("--no-audio",_pcAudio.Checked?"":"--no-audio");};
            _fullscreen.Click+=delegate {EditPlayback("--fullscreen",_fullscreen.Checked?"--fullscreen":"");};
            _additionalArgumentsBox.TextChanged+=delegate {ReadPlayback();};
            _additionalArgumentsBox.VisibleChanged+=delegate {if(_desktopLayoutReady) LayoutDesktopContent();};
            ReadPlayback();
        }
        private void LayoutPlayback(int w)
        {
            foreach(Control c in new Control[]{_codecLabel,_codec,_pcAudio,_fullscreen}){c.Visible=_additionalArgumentsBox.Visible;c.ForeColor=_theme.TextPrimary;}
            Place(_codecLabel,24,166,108,38);Place(_codec,134,166,98,38);
            Place(_pcAudio,252,166,156,38);Place(_fullscreen,420,166,156,38);
            _vdDesktop.Visible = false; // Keep manual scrcpy argument support.
            _vdDesktop.ForeColor = _theme.TextPrimary;
            Place(_vdDesktop,580,166,Math.Min(190,w-604),38);
        }
        private bool HasNoDecorations()
        {
            foreach (Match token in OptionTokens.Matches(_additionalArgumentsBox.Text))
                if (token.Value.Trim('"') == "--no-vd-system-decorations") return true;
            return false;
        }
        private void ReadPlayback()
        {
            _updatingPlayback=true;
            _codec.SelectedIndex=0;_pcAudio.Checked=true;_fullscreen.Checked=false;_vdDesktop.Checked=false;
            var tokens=OptionTokens.Matches(_additionalArgumentsBox.Text);
            for(int i=0;i<tokens.Count;i++){
                var text=tokens[i].Value.Trim('"');
                if(text=="--no-audio" || text=="--no-audio-playback")_pcAudio.Checked=false;
                if(text=="-f"||text=="--fullscreen")_fullscreen.Checked=true;
                if(text==ScrcpyService.DesktopModeArgument)_vdDesktop.Checked=true;
                if(text=="--video-codec" && i+1<tokens.Count)text+="="+tokens[++i].Value.Trim('"');
                if(text.StartsWith("--video-codec="))_codec.SelectedIndex=text.EndsWith("h265")?1:text.EndsWith("av1")?2:0;
            }
            _updatingPlayback=false;
        }
        private void EditPlayback(string key,string replacement)
        {
            if(_updatingPlayback)return;
            var parts=new System.Collections.Generic.List<string>();
            var tokens=OptionTokens.Matches(_additionalArgumentsBox.Text);
            for(int i=0;i<tokens.Count;i++){
                var t=tokens[i].Value.Trim('"');
                if(t==key && key=="--video-codec"){i++;continue;}
                if(t==key || t.StartsWith(key+"=") || (key=="--fullscreen" && t=="-f") || (key=="--no-audio" && t=="--no-audio-playback"))continue;
                parts.Add(tokens[i].Value);
            }
            if(replacement.Length>0)parts.Add(replacement);
            _additionalArgumentsBox.Text=string.Join(" ",parts);
        }
        private static void CloseMirror(Process process)
        {
            try {if(!process.HasExited)process.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            process.Dispose();
        }
        private readonly System.Collections.Generic.Dictionary<string,SingleWindowService> _mirrorOwners =
            new System.Collections.Generic.Dictionary<string,SingleWindowService>(StringComparer.OrdinalIgnoreCase);
        private bool _mirrorDirty;
        private readonly System.Collections.Generic.Dictionary<string,string> _mirrorSerials =
            new System.Collections.Generic.Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);

        private void StopMirror(string identity)
        {
            Process process;
            if (string.IsNullOrEmpty(identity) || !_mirrors.TryGetValue(identity, out process)) return;
            SingleWindowService owner;
            if (_mirrorOwners.TryGetValue(identity, out owner))
            {
                _mirrorOwners.Remove(identity);
                try { owner.DetachMirror(process); }
                catch (Exception ex) { _logService.Warning("Mirror cleanup: " + ex.Message); }
            }
            CloseMirror(process);
            process.Dispose();
            _mirrors.Remove(identity);
            _mirrorSerials.Remove(identity);
            _logService.Info("MIRROR_STOP");
            if (!_exitInProgress && !IsDisposed && _mirrorMode && identity == _selectedDeviceIdentity) UpdateRunningState();
        }

        private void StartMirror()
        {
            var ctx = _selectedDeviceContext;
            var t = GetContextTransport(ctx);
            if (_exitInProgress || t == null || !t.IsAuthorized || string.IsNullOrEmpty(t.Serial) ||
                t.Serial.Contains("\"") || _mirrors.ContainsKey(ctx.Identity)) return;
            try { ApplyRunSettings(false); }
            catch (Exception ex) { ShowError(LocalizationService.Get("Error.ApplyLaunchSettings"), ex); return; }
            var options = GetSelectedDeviceRunSettings().MirrorOptions();
            var package = options.StartAppPackage;
            if (!string.IsNullOrEmpty(package) && !Regex.IsMatch(package, @"^[a-zA-Z0-9_.]+$")) {
                ShowError(LocalText("시작 앱 오류","Invalid start app"), new ArgumentException(package)); return;
            }
            var exe=ctx.Runtime.Scrcpy.ScrcpyPath;
            var args="--serial \""+t.Serial+"\" --display-id=0 --window-title \"DX Manager - "+
                GetContextDisplayName(ctx).Replace("\"","").Replace("\\","")+"\""+
                " --max-fps="+Math.Min(60,GetSelectedMaxFps())+" -b "+(int)_bitRateBox.Value+"M"+
                (options.UseHidKeyboard ? " -K" : "") + (options.UseHidMouse ? " -M" : "") +
                (options.TurnScreenOff && CanRequestRawScreenOff(ctx, 60) ? " -S --no-power-on" : "") +
                (options.StayAwake ? " --keep-active" : "") +
                (string.IsNullOrWhiteSpace(package) ? "" : " --start-app=" + (options.ForceStopStartApp ? "+" : "") + package);
            try {
                var start=new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)};
                start.EnvironmentVariables["ADB"]=_adbService.AdbPath;
                var viewer = ctx.Runtime.SingleWindows.StartMirrorViewer(start, t.Serial, options.AdditionalArguments);
                _mirrorOwners[ctx.Identity] = ctx.Runtime.SingleWindows;
                if (ctx.Runtime.PhoneDisplayPolicy != null)
                    ctx.Runtime.PhoneDisplayPolicy.SetMirrorHide(options.TurnScreenOff);
                _mirrorSerials[ctx.Identity] = t.Serial;
                _logService.Info("MIRROR_START keepActive=" + options.StayAwake);
                _mirrors[ctx.Identity]=viewer;UpdateRunningState();RefreshSensors();
            }catch(Exception ex){_logService.Warning(ex.Message);MessageBox.Show(this,ex.Message);}
        }
    }
}
