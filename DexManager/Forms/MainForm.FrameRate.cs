using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using DexManager.Models;
using DexManager.Services;

namespace DexManager.Forms
{
    public sealed partial class MainForm
    {
        private bool? _turnScreenOffBeforeHighFps;
        private int _displayedMaxFps = 60;
        private bool _experimentalFpsDialogOpen;
        private sealed class ExperimentalFpsOption
        {
            public override string ToString() { return StoreUiText.Get("ExperimentalFpsOption", "120 (Experimental)"); }
        }

        private void MaxFpsSelectionChanged(object sender, EventArgs e)
        {
            if (_loadingRunSettings) return;
            var next = GetSelectedMaxFps();
            _displayedMaxFps = next;
            ApplyFrameRateScreenOffPolicy();
            MarkRunSettingsDirty();
        }

        private bool SingleWindowUsesNativeCurtain(DexOrchestrator orchestrator)
        {
            if (_activeRuntime != null && ReferenceEquals(_activeRuntime.Dex, orchestrator) && _activeRuntime.PhoneDisplayPolicy != null)
                return _activeRuntime.PhoneDisplayPolicy.ShouldUseCurtain(120);
            return orchestrator != null && orchestrator.HasActiveNativeDisplay;
        }

        private void ApplyFrameRateScreenOffPolicy()
        {
            if (_turnScreenOffBox == null || _maxFpsBox == null) return;
            var native = _selectedMode == 0
                ? GetSelectedDeviceRunSettings().VirtualDisplay.ActivationMode == DexDisplayMode.Native
                : SingleWindowUsesNativeCurtain(_orchestrator);
            var off = _turnScreenOffBox.Checked;
            var previous = _turnScreenOffBeforeHighFps;
            var fps = GetSelectedMaxFps();
            FrameRateRules.ApplyScreenOffPolicy(fps, native, ref off, ref previous);
            var loading = _loadingRunSettings;
            _loadingRunSettings = true;
            try
            {
                _turnScreenOffBeforeHighFps = previous;
                _turnScreenOffBox.Checked = off;
                _turnScreenOffBox.Enabled = FrameRateRules.AllowsScreenOffOption(fps, native);
            }
            finally { _loadingRunSettings = loading; }
        }

        private DeviceRunSettingsProfile PrepareNative120Start(DeviceRunSettingsProfile profile)
        {
            // Preserve the selected backend and isolate this launch from saved phone settings.
            var launch=new DeviceRunSettingsProfile {
                DeviceIdentity=profile.DeviceIdentity,
                VirtualDisplay=AppSettings.CloneVirtualDisplay(profile.VirtualDisplay),
                Scrcpy=AppSettings.CloneScrcpy(profile.Scrcpy)
            };
            FrameRateRules.Normalize(launch.Scrcpy, launch.VirtualDisplay.ActivationMode == DexDisplayMode.Native);
            return launch;
        }

        // All UI start/restart paths use this one gate. No device calls occur in the dialog.
        private Task<bool> ConfirmExperimentalFrameRateAsync(int fps)
        {
            return ConfirmDexFrameRateAsync(fps, GetSelectedDeviceRunSettings().VirtualDisplay.ActivationMode);
        }

        private Task<bool> ConfirmDexFrameRateAsync(int fps, DexDisplayMode mode)
        {
            return ConfirmDexFrameRateForDeviceAsync(fps, mode, _selectedDeviceIdentity);
        }

        private Task<bool> ConfirmDexFrameRateForDeviceAsync(int fps, DexDisplayMode mode, string identity)
        {
            return ConfirmExperimentalFrameRateCore(fps, mode == DexDisplayMode.Native, identity, 0);
        }

        private Task<bool> ConfirmSingleWindowFrameRateAsync(int fps, DexOrchestrator orchestrator)
        {
            return ConfirmSingleWindowFrameRateForDeviceAsync(fps, orchestrator, _selectedDeviceIdentity, Math.Max(1, _selectedMode));
        }

        private Task<bool> ConfirmSingleWindowFrameRateForDeviceAsync(int fps, DexOrchestrator orchestrator, string identity, int mode)
        {
            return ConfirmExperimentalFrameRateCore(fps, SingleWindowUsesNativeCurtain(orchestrator), identity, mode);
        }

        private static string ExperimentalFrameRateBody(bool nativeCurtain)
        { return ExperimentalFrameRateBodyForMode(nativeCurtain, 0); }

        private static string ExperimentalFrameRateBodyForMode(bool nativeCurtain, int mode)
        {
            var prefix = nativeCurtain ? "ExperimentalFps" : "ExperimentalFpsLegacy";
            return string.Join(Environment.NewLine + Environment.NewLine,
                new[] { "Screen", "Risk", "Care", "Limit" }.Select(key => StoreUiText.Get(
                    mode > 0 && key == "Screen" ? (nativeCurtain ? "ExperimentalFpsSingleNativeScreenWarning" :
                        "ExperimentalFpsSingleScreenWarning") : prefix + key + "Warning", "")));
        }

        private Task<bool> ConfirmExperimentalFrameRateCore(int fps, bool nativeCurtain, string identity, int mode)
        {
            if (_exitInProgress || IsDisposed || Disposing) return Task.FromResult(false);
            if (!FrameRateRules.RequiresScreenOn(fps)) return Task.FromResult(true);
            var consent = new ExperimentalFrameRateConsentService(System.IO.Path.GetDirectoryName(_settingsService.SettingsFilePath));
            if (consent.IsAccepted(identity, mode, nativeCurtain)) return Task.FromResult(true);
            if (_experimentalFpsDialogOpen || !IsHandleCreated) return Task.FromResult(false);
            _experimentalFpsDialogOpen = true;
            try
            {
                if (!Visible || WindowState == FormWindowState.Minimized) RequestWindowActivation();
                var body = ExperimentalFrameRateBodyForMode(nativeCurtain, mode);
                using (var dialog = new DesktopDialog(
                    StoreUiText.Get("ExperimentalFpsWarningTitle", "Experimental 120 FPS"),
                    body, true, MessageBoxButtons.OKCancel, MessageBoxDefaultButton.Button2,
                    StoreUiText.Get("ExperimentalFpsWarningRead", "I have read this warning.")))
                {
                    dialog.SetPrimaryButtonText(StoreUiText.Get("ExperimentalFpsWarningAccept", "Start at 120 FPS"));
                    dialog.SetCancelButtonText(LocalizationService.Get("Common.Cancel"));
                    var accepted = dialog.ShowDialog(this) == DialogResult.OK && dialog.OptionChecked &&
                        !_exitInProgress && !IsDisposed && Visible;
                    if (accepted && !string.IsNullOrWhiteSpace(identity))
                    {
                        string error;
                        if (!consent.TryAccept(identity, mode, nativeCurtain, out error))
                            _logService.Warning(StoreUiText.Get("ExperimentalFpsConsentSaveFailed", "Could not save the 120 FPS acknowledgement.") + " " + error);
                    }
                    return Task.FromResult(accepted);
                }
            }
            catch (Exception exception)
            {
                _logService.Error("120 FPS confirmation could not be shown; start cancelled.", exception);
                return Task.FromResult(false);
            }
            finally { _experimentalFpsDialogOpen = false; }
        }

    }
}
