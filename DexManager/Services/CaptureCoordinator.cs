using System;
using System.Drawing;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Forms;
using DexManager.Forms;
using DexManager.Models;
using DexManager.Utils;

namespace DexManager.Services
{
    public sealed class CaptureCoordinator : IDisposable
    {
        private readonly HotkeyService _hotkeyService;
        private readonly CaptureService _captureService;
        private readonly ScrcpyService _scrcpyService;
        private readonly SingleWindowService _singleWindowService;
        private readonly AppSettings _settings;
        private readonly LogService _logService;
        private readonly Timer _pollTimer;
        private readonly Timer _timeoutTimer;
        private readonly CaptureHintOverlayForm _hintOverlay;
        private bool _waitingForCaptureChoice;
        private bool _leftButtonWasDown;
        private Point _mouseDownPoint;
        private bool _mouseDragCandidate;
        private IntPtr _captureWindowHandle;
        private string _captureSerial;
        private int _captureProcessId;
        private bool _started;
        private bool _disposed;

        public CaptureCoordinator(
            HotkeyService hotkeyService,
            CaptureService captureService,
            ScrcpyService scrcpyService,
            SingleWindowService singleWindowService,
            AppSettings settings,
            LogService logService)
        {
            _hotkeyService = hotkeyService;
            _captureService = captureService;
            _scrcpyService = scrcpyService;
            _singleWindowService = singleWindowService;
            _settings = settings;
            _logService = logService;

            _pollTimer = new Timer { Interval = 20 };
            _pollTimer.Tick += PollTimer_Tick;
            _timeoutTimer = new Timer
            {
                Interval = Math.Max(settings.Timing.CaptureWaitSeconds, 1) * 1000
            };
            _timeoutTimer.Tick += delegate
            {
                CancelCaptureMode(LocalizationService.Get(
                    "Capture.CancelReason.Timeout"));
            };
            _hotkeyService.CaptureHotkeyPressed += HotkeyService_CaptureHotkeyPressed;
            _hotkeyService.CaptureContextActive =
                IsCaptureHotkeyContextActive;
            _hintOverlay = new CaptureHintOverlayForm();
        }

        public event EventHandler<CaptureCompletedEventArgs> CaptureCompleted;
        public event EventHandler<CaptureFailedEventArgs> CaptureFailed;
        public event EventHandler CaptureModeStarted;
        internal event EventHandler CaptureStarting;
        private int _capturesInProgress;
        internal bool ShouldHideControls
        {
            get { return _waitingForCaptureChoice || _capturesInProgress > 0; }
        }
        public event EventHandler ExitHotkeyPressed;

        public void Start()
        {
            if (_started) return;
            _hotkeyService.ExitHotkeyPressed +=
                HotkeyService_ExitHotkeyPressed;
            try
            {
                ReloadHotkeys();
                _started = true;
            }
            catch
            {
                _hotkeyService.ExitHotkeyPressed -=
                    HotkeyService_ExitHotkeyPressed;
                throw;
            }
        }

        public void ReloadHotkeys()
        {
            _timeoutTimer.Interval = Math.Max(
                _settings.Timing.CaptureWaitSeconds,
                1) * 1000;
            Keys key;
            if (!Enum.TryParse(_settings.KeyMappings.CaptureHotkey, true, out key))
                key = Keys.F8;
            _hotkeyService.RegisterCaptureHotkey(key);
        }

        public void Stop()
        {
            EndCaptureMode();
            if (!_started)
            {
                _hotkeyService.UnregisterCaptureHotkey();
                return;
            }
            _hotkeyService.ExitHotkeyPressed -=
                HotkeyService_ExitHotkeyPressed;
            _hotkeyService.UnregisterCaptureHotkey();
            _started = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _hintOverlay.Dispose();
            _pollTimer.Dispose();
            _timeoutTimer.Dispose();
            _hotkeyService.Dispose();
        }

        private void HotkeyService_CaptureHotkeyPressed(object sender, EventArgs e)
        {
            if (!_waitingForCaptureChoice)
            {
                BeginCaptureMode();
                return;
            }

            var captureWindow = _captureWindowHandle;
            var captureSerial = _captureSerial;
            var captureProcessId = _captureProcessId;
            EndCaptureMode();
            RunCaptureAsync(delegate
            {
                return _captureService.CaptureWindow(
                    captureWindow,
                    captureSerial,
                    captureProcessId);
            });
        }

        private void HotkeyService_ExitHotkeyPressed(object sender, EventArgs e)
        {
            var handler = ExitHotkeyPressed;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        public void CaptureWindow(IntPtr windowHandle)
        {
            if (_disposed ||
                windowHandle == IntPtr.Zero ||
                !NativeMethods.IsWindow(windowHandle))
            {
                return;
            }

            string captureSerial;
            int captureProcessId;
            if (!TryResolveWindowTarget(
                    windowHandle,
                    out captureSerial,
                    out captureProcessId))
            {
                return;
            }
            _captureWindowHandle = windowHandle;
            _captureSerial = captureSerial;
            _captureProcessId = captureProcessId;
            if (NativeMethods.IsIconic(windowHandle))
                NativeMethods.ShowWindow(
                    windowHandle,
                    NativeMethods.SwRestore);
            NativeMethods.SetForegroundWindow(windowHandle);
            RunCaptureAsync(delegate
            {
                return _captureService.CaptureWindow(
                    windowHandle,
                    captureSerial,
                    captureProcessId);
            });
        }

        private void BeginCaptureMode()
        {
            if (!BringScrcpyToFront()) return;
            ReleaseScrcpyInputCapture();
            _waitingForCaptureChoice = true;
            _leftButtonWasDown = false;
            _mouseDragCandidate = false;
            _pollTimer.Start();
            _timeoutTimer.Start();
            _hintOverlay.ShowHint();
            _logService.Info(LocalizationService.Get(
                "Log.Capture.Waiting"));

            var handler = CaptureModeStarted;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private static void ReleaseScrcpyInputCapture()
        {
            NativeMethods.keybd_event(
                NativeMethods.VkLMenu,
                NativeMethods.AltScanCode,
                NativeMethods.KeyeventfScancode,
                UIntPtr.Zero);
            NativeMethods.keybd_event(
                NativeMethods.VkLMenu,
                NativeMethods.AltScanCode,
                NativeMethods.KeyeventfScancode | NativeMethods.KeyeventfKeyup,
                UIntPtr.Zero);
            NativeMethods.ReleaseCapture();
            NativeMethods.ClipCursor(IntPtr.Zero);
        }

        private bool BringScrcpyToFront()
        {
            var handle = GetPreferredScrcpyWindow();
            if (handle == IntPtr.Zero)
            {
                _logService.Warning(LocalizationService.Get(
                    "Log.Capture.ScrcpyWindowMissing"));
                return false;
            }

            string captureSerial;
            int captureProcessId;
            if (!TryResolveWindowTarget(
                    handle,
                    out captureSerial,
                    out captureProcessId))
            {
                _logService.Warning(LocalizationService.Get(
                    "Log.Capture.ScrcpyWindowMissing"));
                return false;
            }
            _captureWindowHandle = handle;
            _captureSerial = captureSerial;
            _captureProcessId = captureProcessId;
            if (NativeMethods.IsIconic(handle))
                NativeMethods.ShowWindow(handle, NativeMethods.SwRestore);
            NativeMethods.SetForegroundWindow(handle);
            return true;
        }

        private bool TryResolveWindowTarget(
            IntPtr handle,
            out string serial,
            out int processId)
        {
            return _scrcpyService.TryGetWindowTarget(
                handle,
                out serial,
                out processId) ||
                _singleWindowService.TryGetWindowTarget(
                    handle,
                    out serial,
                    out processId);
        }

        private IntPtr GetPreferredScrcpyWindow()
        {
            var foreground = NativeMethods.GetForegroundWindow();
            var dexHandle = _scrcpyService.MainWindowHandle;
            if (foreground != IntPtr.Zero &&
                (foreground == dexHandle ||
                    _singleWindowService.ContainsWindowHandle(foreground)))
            {
                return foreground;
            }

            if (dexHandle != IntPtr.Zero) return dexHandle;
            foreach (var handle in _singleWindowService.GetWindowHandles())
                return handle;
            return IntPtr.Zero;
        }

        private bool IsCaptureHotkeyContextActive()
        {
            if (_waitingForCaptureChoice) return true;
            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            return foreground == _scrcpyService.MainWindowHandle ||
                _singleWindowService.ContainsWindowHandle(foreground);
        }

        private void PollTimer_Tick(object sender, EventArgs e)
        {
            if ((NativeMethods.GetAsyncKeyState(NativeMethods.VkEscape) & 0x8000) != 0)
            {
                CancelCaptureMode("ESC");
                return;
            }

            var leftDown =
                (NativeMethods.GetAsyncKeyState(NativeMethods.VkLButton) & 0x8000) != 0;
            if (leftDown && !_leftButtonWasDown)
            {
                _mouseDownPoint = Cursor.Position;
                _mouseDragCandidate = true;
            }

            if (leftDown && _mouseDragCandidate)
            {
                var current = Cursor.Position;
                if (Math.Abs(current.X - _mouseDownPoint.X) >= 8 ||
                    Math.Abs(current.Y - _mouseDownPoint.Y) >= 8)
                {
                    var startPoint = _mouseDownPoint;
                    EndCaptureMode();
                    SelectRegionAndCapture(startPoint);
                    return;
                }
            }

            if (!leftDown && _leftButtonWasDown)
            {
                _mouseDragCandidate = false;
            }

            _leftButtonWasDown = leftDown;
        }

        private void SelectRegionAndCapture(Point startPoint)
        {
            var captureSerial = _captureSerial;
            using (var form = new RegionSelectionForm(
                startPoint,
                _settings.Timing.CaptureWaitSeconds))
            {
                if (form.ShowDialog() != DialogResult.OK) return;
                var rectangle = form.SelectedScreenRectangle;
                RunCaptureAsync(delegate
                {
                    return _captureService.CaptureRectangle(
                        rectangle,
                        "Drag",
                        captureSerial);
                });
            }
        }

        private void RunCaptureAsync(Func<CaptureResult> captureAction)
        {
            if (_disposed) return;
            _capturesInProgress++;
            var starting = CaptureStarting;
            if (starting != null) starting(this, EventArgs.Empty);
            Task.Run(delegate
            {
                System.Threading.Thread.Sleep(100);
                return captureAction();
            }).ContinueWith(task =>
            {
                _capturesInProgress--;
                if (_disposed)
                {
                    if (task.IsFaulted)
                    {
                        task.Exception.Handle(delegate { return true; });
                    }
                    return;
                }
                if (task.IsFaulted)
                {
                    var exception = task.Exception == null
                        ? new InvalidOperationException(
                            LocalizationService.Get(
                                "Error.Capture.Failed"))
                        : task.Exception.GetBaseException();
                    _logService.Error(
                        LocalizationService.Get(
                            "Log.Capture.Failed"),
                        exception);
                    RaiseFailed(exception);
                    return;
                }

                SystemSounds.Beep.Play();
                _hintOverlay.ShowMessage(
                    LocalizationService.Get("Capture.Saved"),
                    1800);
                var handler = CaptureCompleted;
                if (handler != null)
                    handler(this, new CaptureCompletedEventArgs(task.Result));
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        internal void CancelPendingCapture() { CancelCaptureMode("Tray"); }

        private void CancelCaptureMode(string reason)
        {
            if (!_waitingForCaptureChoice) return;
            EndCaptureMode();
            _logService.Info(LocalizationService.Format(
                "Log.Capture.Cancelled",
                reason));
        }

        private void EndCaptureMode()
        {
            _waitingForCaptureChoice = false;
            _pollTimer.Stop();
            _timeoutTimer.Stop();
            _hintOverlay.HideHint();
        }

        private void RaiseFailed(Exception exception)
        {
            var handler = CaptureFailed;
            if (handler != null)
                handler(this, new CaptureFailedEventArgs(exception));
        }
    }

    public sealed class CaptureCompletedEventArgs : EventArgs
    {
        public CaptureCompletedEventArgs(CaptureResult result)
        {
            Result = result;
        }

        public CaptureResult Result { get; private set; }
    }

    public sealed class CaptureFailedEventArgs : EventArgs
    {
        public CaptureFailedEventArgs(Exception exception)
        {
            Exception = exception;
        }

        public Exception Exception { get; private set; }
    }
}
