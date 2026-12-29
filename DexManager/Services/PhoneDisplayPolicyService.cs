using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DexManager.Models;
using DexManager.Utils;

namespace DexManager.Services
{
    internal sealed class PhoneDisplaySession
    {
        internal string Key, Serial;
        internal bool HighRefresh, HideRequested;
    }

    // Pure phone-level intent: an explicit show wins over startup defaults until all windows close.
    internal sealed class PhoneDisplayIntent
    {
        private readonly HashSet<string> _sessions = new HashSet<string>();
        internal bool HighRefresh { get; private set; }
        internal bool Hidden { get; private set; }
        internal bool? ManualHidden { get; private set; }
        internal bool Update(IList<PhoneDisplaySession> sessions)
        {
            var newSession = sessions.Any(s => !_sessions.Contains(s.Key));
            _sessions.Clear(); foreach (var session in sessions) _sessions.Add(session.Key);
            HighRefresh = sessions.Any(s => s.HighRefresh);
            if (sessions.Count == 0) { ManualHidden = null; Hidden = false; }
            else Hidden = ManualHidden ?? sessions.Any(s => s.HideRequested);
            return newSession;
        }
        internal void SetVisible(bool visible) { ManualHidden = !visible; Hidden = !visible; }
        internal void ConnectionLost() { Hidden = false; }
    }

    public sealed class PhoneDisplayPolicyService : IDisposable
    {
        private static readonly object PoliciesSync = new object();
        private static readonly List<WeakReference> Policies = new List<WeakReference>();
        private readonly AdbService _adb;
        private readonly NativeDexSessionService _native;
        private readonly ScrcpyService _scrcpy;
        private readonly SingleWindowService _single;
        private readonly LogService _log;
        private readonly object _sync = new object(), _operations = new object(), _sessionScan = new object();
        private readonly PhoneDisplayIntent _intent = new PhoneDisplayIntent();
        private Func<bool> _nativeContext;
        private volatile PhoneDisplayController _controller;
        private string _serial, _controlSerial;
        private int _port;
        private long _revision, _commandRevision, _appliedCommandRevision;
        private bool _worker, _failed, _paused;
        private volatile bool _disposed, _lastHidden;

        internal PhoneDisplayPolicyService(AdbService adb, NativeDexSessionService native,
            ScrcpyService scrcpy, SingleWindowService single, LogService log)
        {
            _adb = adb; _native = native; _scrcpy = scrcpy; _single = single; _log = log;
            _nativeContext = () => native.HasActiveControl && native.HasRetainedDisplay;
            lock (PoliciesSync) { Policies.RemoveAll(p => !p.IsAlive); Policies.Add(new WeakReference(this)); }
        }

        // The interactive key hook belongs to the selected UI context; screen control must also
        // cover windows from the other phone tabs. Resolve their captured HWND/PID without ADB.
        internal static bool TryHandleShortcut(IntPtr window, Func<int, bool> down)
        {
            PhoneDisplayPolicyService[] policies;
            lock (PoliciesSync) policies = Policies.Select(p => p.Target as PhoneDisplayPolicyService).Where(p => p != null).ToArray();
            foreach (var policy in policies)
            {
                if (!policy._nativeContext()) continue;
                lock (policy._sync) if (policy._disposed || !policy._intent.HighRefresh) continue;
                if ((policy._scrcpy.IsScreenShortcut(window, down) || policy._single.IsScreenShortcut(window, down)) &&
                    policy.TryHandleScreenCommand(window, down(0x10))) return true;
            }
            return false;
        }

        internal bool SuppressAutomaticScreenOff
        {
            get
            {
                if (!_nativeContext()) return false;
                var required = ShouldUseCurtain(0);
                lock (_sync) return required || _intent.ManualHidden == false;
            }
        }
        internal bool ShouldUseCurtain(int pendingMaxFps)
        {
            return _nativeContext() && (FrameRateRules.RequiresScreenOn(pendingMaxFps) ||
                _scrcpy.RequiresPhoneScreenOn || _single.RequiresPhoneScreenOn);
        }
        internal void PrepareForStart(int maxFps)
        {
            if (!ShouldUseCurtain(maxFps)) lock (_operations) ReleaseController();
        }
        internal bool SamePhone(string first, string second) { return _native.IsSamePhone(first, second); }
        internal bool OwnsCurtainMode(string serial)
        {
            var lease = _native.RetainedLease;
            return lease != null && SamePhone(serial, lease.Serial) && ShouldUseCurtain(0);
        }
        internal bool IsHiddenForSerial(string serial)
        {
            if (!_nativeContext()) return false;
            string target;
            lock (_sync) { if (_disposed || !_intent.HighRefresh || !_intent.Hidden) return false; target = _serial; }
            return _native.IsSamePhone(serial, target);
        }

        // A mirror can request the cover, but never owns a virtual display or 120 Hz lease.
        private volatile bool _mirrorHide;
        internal void SetMirrorHide(bool hide)
        {
            if (_mirrorHide == hide) return;
            _mirrorHide = hide;
            SessionsChanged();
        }

        internal void SessionsChanged()
        {
            // Process.Exited callbacks can run concurrently. Never publish an older scan last.
            lock (_sessionScan)
            {
                var sessions = _scrcpy.GetPhoneDisplaySessions().Concat(_single.GetPhoneDisplaySessions()).ToList();
                if (_mirrorHide && sessions.Any(s => s.HighRefresh))
                    sessions.Add(new PhoneDisplaySession { Key = "mirror", Serial = sessions[0].Serial, HideRequested = true });
                lock (_sync)
                {
                    if (_disposed) return;
                    if (_intent.Update(sessions)) _failed = false;
                    if (!_intent.HighRefresh) _appliedCommandRevision = _commandRevision;
                    _serial = sessions.Select(s => s.Serial).FirstOrDefault() ?? _serial;
                    QueueLocked();
                }
            }
        }

        internal void ControlAttached()
        {
            lock (_sync) _failed = false;
            SessionsChanged();
        }

        internal void ConfirmSingleRefresh(int fps, Func<bool> canceled)
        {
            if (FrameRateRules.RequiresScreenOn(fps) && ShouldUseCurtain(fps))
                _native.RequireHighRefresh(canceled);
        }

        internal void ControlLost()
        {
            lock (_sync)
            {
                if (_disposed) return;
                if (_intent.HighRefresh) _intent.ConnectionLost();
                _failed = true;
                QueueLocked();
            }
        }

        // Called directly by the mini bar and by the physical key hook before scrcpy receives Alt+O.
        internal bool TryHandleScreenCommand(IntPtr window, bool visible)
        {
            string serial; int pid;
            if (!(_scrcpy.TryGetWindowTarget(window, out serial, out pid) ||
                _single.TryGetWindowTarget(window, out serial, out pid))) return false;
            return RequestVisibility(serial, visible, true);
        }
        internal bool RequestAutomaticHide(string serial)
        { return RequestVisibility(serial, false, false); }
        private bool RequestVisibility(string serial, bool visible, bool manual)
        {
            if (!ShouldUseCurtain(0)) return false;
            lock (_sync)
            {
                if (_disposed || !_intent.HighRefresh) return false;
                var rawShow = manual && visible && _failed && _controller == null;
                if (manual) { _intent.SetVisible(visible); if (!rawShow) _failed = false; _commandRevision++; }
                // Delayed startup reapply may never override a manual show.
                if (!manual && _intent.ManualHidden == false) return true;
                _serial = serial; QueueLocked(); return !rawShow;
            }
        }
        private void QueueLocked()
        {
            _revision++;
            if (_worker) return;
            _worker = true; ThreadPool.QueueUserWorkItem(delegate { Run(); });
        }
        private void Run()
        {
            while (true)
            {
                long revision, commandRevision; string serial; bool high, hidden, paused, failed;
                lock (_sync)
                {
                    if (_disposed) { _worker = false; return; }
                    revision = _revision; serial = _serial; high = _intent.HighRefresh;
                    commandRevision = _commandRevision;
                    hidden = _intent.Hidden; paused = _paused; failed = _failed;
                }
                high = high && _nativeContext();
                try
                {
                    lock (_operations)
                    {
                        lock (_sync) { if (_disposed) return; if (revision != _revision) continue; }
                        if (!high || paused || failed || (_lastHidden && !hidden && commandRevision == _appliedCommandRevision)) ReleaseController();
                        else if (!failed)
                        {
                            if (_controller == null && (hidden || commandRevision != _appliedCommandRevision)) StartController(serial);
                            lock (_sync)
                            {
                                if (_disposed || revision != _revision) continue;
                            }
                            if (_controller != null && (_lastHidden != hidden || commandRevision != _appliedCommandRevision))
                            {
                                if (hidden && _native.HasActiveControl)
                                    _native.RequireHighRefresh(() => _disposed, true);
                                lock (_sync) if (_disposed || revision != _revision) continue;
                                if (!ShouldUseCurtain(0)) { ReleaseController(); SessionsChanged(); continue; }
                                var applied = Wait(_controller.SetHidden(hidden), 3500);
                                _log.Diagnostic("PhoneCurtain", "serial=" + serial + ";" + _controller.LastState);
                                if (!applied) throw new InvalidOperationException("Curtain request was not confirmed. " + _controller.LastState);
                                if (_lastHidden != hidden)
                                    _log.Progress(DeviceLogFormatter.ForSerial(serial, LocalizationService.Get(
                                        hidden ? "Log.PhoneCurtain.Hidden" : "Log.PhoneCurtain.Shown")));
                                lock (_sync) { _lastHidden = hidden; _appliedCommandRevision = commandRevision; }
                            }
                        }
                    }
                }
                catch (Exception error)
                {
                    lock (_operations) ReleaseController();
                    lock (_sync)
                    {
                        if (_disposed) return;
                        if (revision != _revision) continue;
                        _failed = true;
                    }
                    var message = LocalizationService.Get("Error.PhoneCurtain.Unsupported");
                    _log.Warning(DeviceLogFormatter.ForSerial(serial,
                        error.Message == message ? message : message + " " + error.Message));
                }
                lock (_sync)
                {
                    if (_disposed || revision == _revision) { _worker = false; return; }
                }
            }
        }
        private static bool Wait(Task<bool> task, int timeout)
        { return task.Wait(timeout) && task.GetAwaiter().GetResult(); }
        private void StartController(string serial)
        {
            var lease = _native.RetainedLease;
            if (_disposed || _adb.IsProcessShutdownRequested || lease == null || !_nativeContext() ||
                !_native.IsSamePhone(lease.Serial, serial)) throw new OperationCanceledException();
            var jar = _native.EnsurePhoneHelper(serial);
            if (_disposed || !_nativeContext()) throw new OperationCanceledException();
            var token = NativeDexProtocol.NewToken();
            var launched = _adb.ShellForSerial(serial, "CLASSPATH=" + jar +
                " /system/bin/app_process / io.github.mazemei.dxmnativedex.PhoneDisplayServer launch " + token, false, 10000);
            if (!launched.IsSuccess || !(launched.StandardOutput ?? "").Contains("DXSC1|" + token + "|LAUNCHED|"))
                throw new InvalidOperationException("Phone curtain helper could not start.");
            if (_disposed || !_nativeContext()) throw new OperationCanceledException();
            var forward = _adb.ForwardPhoneDisplayForSerial(serial); int port;
            if (!forward.IsSuccess || !int.TryParse((forward.StandardOutput ?? "").Trim(), out port) || port < 1 || port > 65535)
                throw new InvalidOperationException("Phone curtain control tunnel could not open.");
            _port = port;
            _controlSerial = serial;
            if (_disposed || !_nativeContext()) throw new OperationCanceledException();
            _controller = new PhoneDisplayController(port, token, lease.NativeSessionToken);
            _controller.Disconnected += ControllerDisconnected;
            _controller.ScreenShown += ControllerScreenShown;
            _lastHidden = false;
            _log.Progress(DeviceLogFormatter.ForSerial(serial, LocalizationService.Get("Log.PhoneCurtain.Started")));
        }
        private void ControllerScreenShown(PhoneDisplayController controller)
        {
            lock (_sync)
            {
                if (_disposed || !ReferenceEquals(_controller, controller) || !_intent.Hidden) return;
                _intent.SetVisible(true);
                _lastHidden = false;
                _appliedCommandRevision = _commandRevision;
                QueueLocked();
            }
        }
        private void ControllerDisconnected(PhoneDisplayController controller)
        {
            lock (_sync)
            {
                if (_disposed || !ReferenceEquals(_controller, controller)) return;
                _intent.ConnectionLost(); _failed = true; QueueLocked();
            }
            _log.Progress(DeviceLogFormatter.ForSerial(_serial, LocalizationService.Get("Log.PhoneCurtain.Disconnected")));
        }
        private void ReleaseController()
        {
            var controller = _controller; _controller = null;
            if (controller != null)
            {
                controller.Disconnected -= ControllerDisconnected;
                controller.ScreenShown -= ControllerScreenShown;
                // EOF releases our overlay. SHOW is reserved for a user request, never a cleanup wake.
                controller.Dispose();
                if (!_disposed) _log.Progress(DeviceLogFormatter.ForSerial(_serial, LocalizationService.Get("Log.PhoneCurtain.Stopped")));
            }
            _lastHidden = false;
            var port = _port; var serial = _controlSerial; _port = 0; _controlSerial = null;
            if (port != 0 && !_adb.IsProcessShutdownRequested)
                try { _adb.RemoveNativeForwardForSerial(serial, port); } catch (Exception) { }
        }
        internal void BeforeNativeCreation()
        {
            lock (_sync) { if (_disposed) return; _paused = true; _revision++; }
            lock (_operations) ReleaseController();
        }
        internal void AfterNativeCreation()
        {
            lock (_sync) { if (_disposed) return; _paused = false; }
            SessionsChanged();
        }
        public void Dispose()
        {
            lock (_sync) { if (_disposed) return; _disposed = true; _revision++; }
            lock (PoliciesSync) Policies.RemoveAll(p => !p.IsAlive || ReferenceEquals(p.Target, this));
            // Closing the existing TCP channel releases the phone even after ADB shutdown begins.
            var controller = _controller;
            if (controller != null) controller.Dispose();
            ThreadPool.QueueUserWorkItem(delegate { lock (_operations) ReleaseController(); });
        }
    }
}
