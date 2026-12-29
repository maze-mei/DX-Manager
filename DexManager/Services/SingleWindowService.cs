using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using DexManager.Models;
using DexManager.Utils;

namespace DexManager.Services
{
    public sealed class SingleWindowService : IDisposable
    {
        private const int WindowMonitorIntervalMs = 100;
        private const int GracefulStopWaitMs = 500;
        private const int ForcedStopWaitMs = 1000;
        private static readonly Regex NewDisplayIdRegex = new Regex(
            @"New display:.*\(id=(\d+)\)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private readonly object _syncRoot = new object();
        private readonly object _processStartSync = new object();
        private readonly string _scrcpyPath;
        private readonly int _processTimeoutMs;
        private readonly AdbService _adbService;
        private readonly ScrcpyLaunchCoordinator _launchCoordinator;
        private readonly FileTransferCoordinator _fileTransferCoordinator;
        private readonly LogService _logService;
        private readonly ScrcpyRuntimeInfo _runtimeInfo;
        private readonly DeviceRuntimeSessionRegistry _runtimeSessions;
        private bool _unsupportedFlexDisplayLogged;
        private readonly Dictionary<int, Process> _processes =
            new Dictionary<int, Process>();
        private readonly Dictionary<int, bool> _stayAwakeRequests =
            new Dictionary<int, bool>();
        private readonly Dictionary<int, bool> _screenOffRequests =
            new Dictionary<int, bool>();
        private readonly Dictionary<int, string> _targetSerials =
            new Dictionary<int, string>();
        private readonly Dictionary<int, int> _displayIds =
            new Dictionary<int, int>();
        private readonly Dictionary<int, IntPtr> _windowHandles =
            new Dictionary<int, IntPtr>();
        private readonly Dictionary<int, string> _fileTransferSessionIds =
            new Dictionary<int, string>();
        private readonly HashSet<int> _stoppingSlots = new HashSet<int>();
        private int _shutdownRequested;
        private int _disposed;
        private string _deviceDisplayName = string.Empty;

        public SingleWindowService(
            string scrcpyPath,
            int processTimeoutMs,
            AdbService adbService,
            ScrcpyLaunchCoordinator launchCoordinator,
            ScrcpyRuntimeInfo runtimeInfo,
            FileTransferCoordinator fileTransferCoordinator,
            LogService logService,
            DeviceRuntimeSessionRegistry runtimeSessions)
        {
            if (string.IsNullOrWhiteSpace(scrcpyPath))
                throw new ArgumentException(
                    LocalizationService.Get(
                        "Error.Scrcpy.PathEmpty"),
                    "scrcpyPath");

            _scrcpyPath = Path.GetFullPath(scrcpyPath);
            _processTimeoutMs = Math.Max(processTimeoutMs, 1000);
            _adbService = adbService ??
                throw new ArgumentNullException("adbService");
            _launchCoordinator = launchCoordinator ??
                throw new ArgumentNullException("launchCoordinator");
            _runtimeInfo = runtimeInfo ??
                throw new ArgumentNullException("runtimeInfo");
            _fileTransferCoordinator = fileTransferCoordinator ??
                throw new ArgumentNullException("fileTransferCoordinator");
            _logService = logService ??
                throw new ArgumentNullException("logService");
            _runtimeSessions = runtimeSessions ??
                throw new ArgumentNullException("runtimeSessions");
        }

        public event EventHandler RunningChanged;
        internal ScrcpyWindowPositionService WindowPositions { get; set; }

        public string DeviceDisplayName
        {
            get
            {
                lock (_syncRoot) return _deviceDisplayName;
            }
            set
            {
                lock (_syncRoot)
                    _deviceDisplayName = (value ?? string.Empty).Trim();
            }
        }

        public void RequestShutdown()
        {
            lock (_processStartSync)
                Interlocked.Exchange(ref _shutdownRequested, 1);
        }

        public bool IsRunning(int slot)
        {
            lock (_syncRoot)
            {
                Process process;
                if (!_processes.TryGetValue(slot, out process)) return false;
                return IsProcessRunning(process);
            }
        }

        public int RunningCount
        {
            get
            {
                lock (_syncRoot)
                {
                    var count = 0;
                    foreach (var process in _processes.Values)
                    {
                        if (IsProcessRunning(process)) count++;
                    }
                    return count;
                }
            }
        }

        public bool IsStayAwakeRequested
        {
            get
            {
                lock (_syncRoot)
                {
                    foreach (var item in _processes)
                    {
                        bool requested;
                        if (IsProcessRunning(item.Value) &&
                            _stayAwakeRequests.TryGetValue(
                                item.Key,
                                out requested) &&
                            requested)
                        {
                            return true;
                        }
                    }
                    return false;
                }
            }
        }

        private readonly Dictionary<int, int> _runningMaxFps = new Dictionary<int, int>();
        private readonly Dictionary<int, string> _startedPackages = new Dictionary<int, string>();
        internal bool IsStartPackageRunning(string package)
        {
            lock (_syncRoot)
            {
                foreach (var entry in _processes)
                {
                    string started;
                    if (_startedPackages.TryGetValue(entry.Key, out started) && started == package &&
                        IsProcessRunning(entry.Value)) return true;
                }
                return false;
            }
        }
        private readonly Dictionary<int, int[]> _screenShortcutModifiers = new Dictionary<int, int[]>();
        internal int[] ShortcutKeys(IntPtr window, int pid)
        {
            var mirror = MatchMirror(window);
            if (mirror != null && mirror.Pid == pid) return ScrcpyScreenShortcut.PreferredKeys(mirror.Modifiers);
            lock (_syncRoot)
            {
                foreach (var pair in _processes)
                {
                    IntPtr handle; int[] alternatives;
                    if (_windowHandles.TryGetValue(pair.Key, out handle) && handle == window &&
                        IsProcessRunning(pair.Value) && pair.Value.Id == pid &&
                        _screenShortcutModifiers.TryGetValue(pair.Key, out alternatives))
                        return ScrcpyScreenShortcut.PreferredKeys(alternatives);
                }
                return null;
            }
        }
        internal bool IsScreenShortcut(IntPtr window, Func<int, bool> down)
        {
            var mirror = MatchMirror(window);
            if (mirror != null) return ScrcpyScreenShortcut.Matches(mirror.Modifiers, down);
            lock (_syncRoot)
            {
                foreach (var pair in _processes)
                {
                    IntPtr handle; int[] alternatives;
                    if (!IsProcessRunning(pair.Value) || !_windowHandles.TryGetValue(pair.Key, out handle) || handle != window) continue;
                    return ScrcpyScreenShortcut.Matches(_screenShortcutModifiers.TryGetValue(pair.Key, out alternatives) ?
                        alternatives : ScrcpyScreenShortcut.Parse(null), down);
                }
            }
            return false;
        }
        internal Func<bool> CanTurnPhoneScreenOff { get; set; }
        internal PhoneDisplayPolicyService PhoneDisplayPolicy { get; set; }
        internal IList<PhoneDisplaySession> GetPhoneDisplaySessions()
        {
            var sessions = new List<PhoneDisplaySession>();
            lock (_syncRoot)
            {
                foreach (var pair in _processes)
                {
                    string serial; int fps; bool hidden;
                    if (!_windowHandles.ContainsKey(pair.Key) || _stoppingSlots.Contains(pair.Key) ||
                        !IsProcessRunning(pair.Value) || !_targetSerials.TryGetValue(pair.Key, out serial)) continue;
                    _runningMaxFps.TryGetValue(pair.Key, out fps);
                    _screenOffRequests.TryGetValue(pair.Key, out hidden);
                    sessions.Add(new PhoneDisplaySession { Key = "single:" + pair.Key + ":" + pair.Value.Id,
                        Serial = serial, HighRefresh = FrameRateRules.RequiresScreenOn(fps), HideRequested = hidden });
                }
            }
            return sessions;
        }
        public bool RequiresPhoneScreenOn
        {
            get
            {
                lock (_syncRoot)
                {
                    foreach (var entry in _processes)
                    {
                        int fps;
                        if (_runningMaxFps.TryGetValue(entry.Key, out fps) &&
                            FrameRateRules.RequiresScreenOn(fps) && IsProcessRunning(entry.Value)) return true;
                    }
                    return false;
                }
            }
        }

        public bool IsScreenOffRequested
        {
            get
            {
                lock (_syncRoot)
                {
                    foreach (var item in _processes)
                    {
                        bool requested;
                        if (IsProcessRunning(item.Value) &&
                            _screenOffRequests.TryGetValue(
                                item.Key,
                                out requested) &&
                            requested)
                        {
                            return true;
                        }
                    }
                    return false;
                }
            }
        }

        public IList<string> GetRunningSerials()
        {
            var serials = new List<string>();
            lock (_syncRoot)
            {
                foreach (var item in _processes)
                {
                    string serial;
                    if (!IsProcessRunning(item.Value) ||
                        !_targetSerials.TryGetValue(item.Key, out serial) ||
                        string.IsNullOrWhiteSpace(serial) ||
                        serials.Contains(serial))
                    {
                        continue;
                    }
                    serials.Add(serial);
                }
            }
            return serials;
        }

        public IList<string> GetStayAwakeSerials()
        {
            return GetRequestedSerials(_stayAwakeRequests);
        }

        public IList<string> GetScreenOffSerials()
        {
            return GetRequestedSerials(_screenOffRequests);
        }

        private IList<string> GetRequestedSerials(
            IDictionary<int, bool> requests)
        {
            var serials = new List<string>();
            lock (_syncRoot)
            {
                foreach (var item in _processes)
                {
                    bool requested;
                    string serial;
                    if (!IsProcessRunning(item.Value) ||
                        !requests.TryGetValue(item.Key, out requested) ||
                        !requested ||
                        !_targetSerials.TryGetValue(item.Key, out serial) ||
                        string.IsNullOrWhiteSpace(serial) ||
                        serials.Contains(serial))
                    {
                        continue;
                    }
                    serials.Add(serial);
                }
            }
            return serials;
        }

        public IntPtr MainWindowHandle(int slot)
        {
            lock (_syncRoot)
            {
                IntPtr handle;
                return _windowHandles.TryGetValue(slot, out handle)
                    ? handle
                    : IntPtr.Zero;
            }
        }

        // The phone viewer shares input/capture routing, never virtual-display ownership.
        private sealed class MirrorTarget
        {
            internal Process Viewer;
            internal int Pid;
            internal IntPtr Handle;
            internal string Serial;
            internal string Transfer;
            internal int[] Modifiers;
        }
        private volatile MirrorTarget _mirror;

        internal static string MirrorExtraArguments(string additional)
        {
            ScrcpyService.ValidateAdditionalArguments(additional, false);
            var result = new StringBuilder();
            var tokens = Regex.Matches(additional ?? "", @"(?:[^\s""]|""[^""]*"")+");
            for (var i = 0; i < tokens.Count; ++i)
            {
                var arg = tokens[i].Value.Trim('"');
                var key = arg.Split('=')[0];
                if (key == "--start-app" || key == "--window-title")
                {
                    if (key == arg) ++i;
                    continue;
                }
                if (key == "--no-vd-system-decorations" || key == "--no-vd-destroy-content") continue;
                result.Append(' ').Append(tokens[i].Value);
            }
            return result.ToString();
        }

        internal Process StartMirrorViewer(ProcessStartInfo start, string serial, string additional)
        {
            var target = _fileTransferCoordinator.GetScrcpyPushTarget();
            var modifiers = ScrcpyScreenShortcut.Parse(additional);
            start.Arguments += MirrorExtraArguments(additional);
            if (WindowPositions != null)
                foreach (var arg in WindowPositions.BuildArguments(serial, 4, additional)) start.Arguments += " " + arg;
            start.Arguments += " --push-target " + Quote(target);
            var transfer = _fileTransferCoordinator.BeginSession(serial, "Mirror", target);
            Process process = null;
            try
            {
                _fileTransferCoordinator.ConfigureScrcpyProcess(start, transfer);
                lock (_processStartSync)
                {
                    if (Volatile.Read(ref _shutdownRequested) != 0 || _adbService.IsProcessShutdownRequested)
                        throw new OperationCanceledException();
                    process = Process.Start(start);
                }
                _fileTransferCoordinator.BindProcess(transfer, process.Id);
                _mirror = new MirrorTarget { Viewer = process, Serial = serial, Transfer = transfer,
                    Pid = process.Id, Modifiers = modifiers };
                return process;
            }
            catch
            {
                if (process != null)
                {
                    try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
                    process.Dispose();
                }
                _fileTransferCoordinator.EndSession(transfer);
                throw;
            }
        }

        internal void ObserveMirror(Process viewer)
        {
            var current = _mirror;
            if (current == null || current.Viewer != viewer || viewer.HasExited) return;
            viewer.Refresh();
            var hwnd = viewer.MainWindowHandle;
            uint pid;
            if (hwnd == IntPtr.Zero || NativeMethods.GetWindowThreadProcessId(hwnd, out pid) == 0 || pid != current.Pid) return;
            if (current.Handle != hwnd)
            {
                current.Handle = hwnd;
                _fileTransferCoordinator.BindWindow(current.Transfer, hwnd);
                if (WindowPositions != null) WindowPositions.Track(viewer, hwnd, current.Serial, 4);
            }
            else if (WindowPositions != null) WindowPositions.Observe(viewer);
        }

        internal void DetachMirror(Process viewer)
        {
            var current = _mirror;
            if (current == null || current.Viewer != viewer) return;
            _mirror = null;
            if (PhoneDisplayPolicy != null) PhoneDisplayPolicy.SetMirrorHide(false);
            _fileTransferCoordinator.EndSession(current.Transfer);
            if (WindowPositions != null) WindowPositions.Save(viewer);
        }

        private MirrorTarget MatchMirror(IntPtr hwnd)
        {
            var current = _mirror;
            uint pid;
            return current != null && hwnd != IntPtr.Zero && hwnd == current.Handle &&
                NativeMethods.GetWindowThreadProcessId(hwnd, out pid) != 0 && pid == current.Pid ? current : null;
        }

        internal IntPtr MirrorHandle
        {
            get
            {
                var current = _mirror;
                return current != null && MatchMirror(current.Handle) == current ? current.Handle : IntPtr.Zero;
            }
        }

        public IList<IntPtr> GetWindowHandles()
        {
            var handles = new List<IntPtr>();
            lock (_syncRoot)
            {
                foreach (var handle in _windowHandles.Values)
                {
                    if (handle != IntPtr.Zero) handles.Add(handle);
                }
            }
            var mirror = MirrorHandle;
            if (mirror != IntPtr.Zero) handles.Add(mirror);
            return handles;
        }

        public bool ContainsWindowHandle(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return false;
            foreach (var candidate in GetWindowHandles())
            {
                if (candidate == handle) return true;
            }
            return false;
        }

        public bool TryGetCachedDisplayForWindow(IntPtr window, out int displayId)
        {
            if (MatchMirror(window) != null) { displayId = 0; return true; }
            lock (_syncRoot)
            {
                displayId = 0;
                foreach (var item in _windowHandles)
                {
                    if (item.Value == window && window != IntPtr.Zero &&
                        _processes.ContainsKey(item.Key) &&
                        _displayIds.TryGetValue(item.Key, out displayId) && displayId > 0)
                        return true;
                }
                return false;
            }
        }

        public bool TryGetAdbTargetForWindow(
            IntPtr windowHandle,
            out string serial,
            out int displayId)
        {
            var mirror = MatchMirror(windowHandle);
            if (mirror != null) { serial = mirror.Serial; displayId = 0; return true; }
            serial = null;
            displayId = 0;
            if (windowHandle == IntPtr.Zero) return false;

            lock (_syncRoot)
            {
                foreach (var item in _processes)
                {
                    IntPtr handle;
                    if (!_windowHandles.TryGetValue(item.Key, out handle) ||
                        handle != windowHandle)
                    {
                        continue;
                    }

                    string targetSerial;
                    int targetDisplayId;
                    if (!_targetSerials.TryGetValue(
                            item.Key,
                            out targetSerial) ||
                        string.IsNullOrWhiteSpace(targetSerial) ||
                        !_displayIds.TryGetValue(
                            item.Key,
                            out targetDisplayId) ||
                        targetDisplayId <= 0)
                    {
                        return false;
                    }

                    serial = targetSerial;
                    displayId = targetDisplayId;
                    return true;
                }
            }
            return false;
        }

        public bool TryGetSerialForWindow(
            IntPtr windowHandle,
            out string serial)
        {
            var mirror = MatchMirror(windowHandle);
            if (mirror != null) { serial = mirror.Serial; return true; }
            serial = null;
            if (windowHandle == IntPtr.Zero) return false;
            lock (_syncRoot)
            {
                foreach (var item in _processes)
                {
                    string targetSerial;
                    IntPtr handle;
                    if (_windowHandles.TryGetValue(item.Key, out handle) &&
                        handle == windowHandle &&
                        _targetSerials.TryGetValue(
                            item.Key,
                            out targetSerial) &&
                        !string.IsNullOrWhiteSpace(targetSerial))
                    {
                        serial = targetSerial;
                        return true;
                    }
                }
            }
            return false;
        }

        public bool TryGetWindowTarget(
            IntPtr windowHandle,
            out string serial,
            out int processId)
        {
            var mirror = MatchMirror(windowHandle);
            if (mirror != null) { serial = mirror.Serial; processId = mirror.Pid; return true; }
            serial = string.Empty;
            processId = 0;
            if (windowHandle == IntPtr.Zero) return false;
            lock (_syncRoot)
            {
                foreach (var item in _processes)
                {
                    IntPtr handle;
                    string targetSerial;
                    if (!_windowHandles.TryGetValue(item.Key, out handle) ||
                        handle != windowHandle ||
                        !IsProcessRunning(item.Value) ||
                        !_targetSerials.TryGetValue(item.Key, out targetSerial) ||
                        string.IsNullOrWhiteSpace(targetSerial))
                    {
                        continue;
                    }

                    try
                    {
                        processId = item.Value.Id;
                        serial = targetSerial;
                        return processId > 0;
                    }
                    catch (InvalidOperationException)
                    {
                        serial = string.Empty;
                        processId = 0;
                        return false;
                    }
                }
            }
            return false;
        }

        public void Start(
            int slot,
            SingleWindowSlotSettings settings,
            string requestedSerial, bool experimentalFpsConfirmed = false)
        {
            FrameRateRules.RequireConsent(settings.MaxFps, experimentalFpsConfirmed);
            if (slot < 1 || slot > 3)
                throw new ArgumentOutOfRangeException("slot");
            if (settings == null)
                throw new ArgumentNullException("settings");
            if (!File.Exists(_scrcpyPath))
                throw new FileNotFoundException(
                    LocalizationService.Get(
                        "Error.Scrcpy.FileNotFound"),
                    _scrcpyPath);
            if (string.IsNullOrWhiteSpace(settings.StartAppPackage))
                throw new InvalidOperationException(
                    LocalizationService.Get(
                        "Error.SingleWindow.AppRequired"));

            var started = false;
            _launchCoordinator.RunExclusive(delegate
            {
                if (Interlocked.CompareExchange(
                    ref _shutdownRequested,
                    0,
                    0) != 0 ||
                    Interlocked.CompareExchange(ref _disposed, 0, 0) != 0)
                {
                    throw new InvalidOperationException(
                        LocalizationService.Get(
                            "Error.Scrcpy.ShutdownRequested"));
                }

                CleanupStaleSlot(slot);
                if (PhoneDisplayPolicy != null) PhoneDisplayPolicy.PrepareForStart(settings.MaxFps);
                Process process = null;
                string transferSessionId = null;
                try
                {
                    lock (_syncRoot)
                    {
                        Process existing;
                        if (_processes.TryGetValue(slot, out existing) &&
                            IsProcessRunning(existing))
                        {
                            _logService.Warning(LocalizationService.Format(
                                "Log.SingleWindow.AlreadyRunning",
                                slot));
                            return;
                        }

                    }
                    var serial = requestedSerial;
                    if (string.IsNullOrWhiteSpace(serial) || !_adbService.IsAuthorizedDeviceConnected(serial))
                        throw new InvalidOperationException(LocalizationService.Get("Error.Dex.NoAuthorizedDevice"));
                    if (PhoneDisplayPolicy != null)
                        PhoneDisplayPolicy.ConfirmSingleRefresh(settings.MaxFps, () => Volatile.Read(ref _shutdownRequested) != 0);
                    var pushTarget = _fileTransferCoordinator.PrepareScrcpyPushTarget(serial);
                    lock (_syncRoot)
                    {
                        var arguments = BuildArguments(
                            slot,
                            settings,
                            serial,
                            pushTarget);
                        transferSessionId =
                            _fileTransferCoordinator.BeginSession(
                                serial,
                                "Single Window " + slot.ToString(
                                    CultureInfo.InvariantCulture),
                                pushTarget);
                        process = CreateProcess(
                            arguments,
                            transferSessionId);
                        process.EnableRaisingEvents = true;
                        process.Exited += Process_Exited;
                        process.OutputDataReceived +=
                            Process_OutputDataReceived;
                        process.ErrorDataReceived +=
                            Process_ErrorDataReceived;
                        _processes[slot] = process;
                        _startedPackages[slot] = settings.StartAppPackage.Trim().TrimStart('+');
                        _stayAwakeRequests[slot] = settings.StayAwake;
                        _screenOffRequests[slot] = settings.TurnScreenOff && FrameRateRules.AllowsScreenOffOption(settings.MaxFps,
                            PhoneDisplayPolicy != null && PhoneDisplayPolicy.ShouldUseCurtain(settings.MaxFps));
                        _screenShortcutModifiers[slot] = ScrcpyScreenShortcut.Parse(settings.AdditionalArguments);
                        _targetSerials[slot] = serial;
                        _displayIds.Remove(slot);
                        _windowHandles.Remove(slot);
                        _fileTransferSessionIds[slot] = transferSessionId;
                        _stoppingSlots.Remove(slot);

                        _logService.Progress(LocalizationService.Format(
                            "Log.SingleWindow.Start",
                            slot,
                            arguments));
                    }

                    lock (_processStartSync)
                    {
                        if (Interlocked.CompareExchange(
                                ref _shutdownRequested, 0, 0) != 0 ||
                            Interlocked.CompareExchange(
                                ref _disposed, 0, 0) != 0)
                        {
                            throw new InvalidOperationException(
                                LocalizationService.Get(
                                    "Error.Scrcpy.ShutdownRequested"));
                        }
                        lock (_syncRoot) _runningMaxFps[slot] = settings.MaxFps;
                        process.Start();
                    }
                    _fileTransferCoordinator.BindProcess(
                        transferSessionId,
                        process.Id);
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    WaitForMainWindow(process, slot);
                    PublishSlotRuntime(slot);
                    started = true;
                }
                catch
                {
                    if (process != null)
                    {
                        try { AbortStart(process, slot); }
                        finally { RaiseRunningChanged(); }
                    }
                    else
                    {
                        _fileTransferCoordinator.EndSession(transferSessionId);
                        RaiseRunningChanged();
                    }
                    throw;
                }
            });

            if (started) RaiseRunningChanged();
        }

        public void Restart(int slot, SingleWindowSlotSettings settings, bool experimentalFpsConfirmed = false)
        {
            FrameRateRules.RequireConsent(settings.MaxFps, experimentalFpsConfirmed);
            _launchCoordinator.RunExclusive(delegate
            {
                string serial;
                lock (_syncRoot)
                {
                    if (!_targetSerials.TryGetValue(slot, out serial))
                        throw new InvalidOperationException(
                            LocalizationService.Get(
                                "Error.Dex.NoAuthorizedDevice"));
                }
                Stop(slot);
                Start(slot, settings, serial, experimentalFpsConfirmed);
            });
        }

        public void Stop(int slot)
        {
            StopOwned(slot, null);
        }

        private void StopOwned(int slot, Process expected)
        {
            var stopped = false;
            _launchCoordinator.RunExclusive(delegate
            {
                stopped = StopSlotCore(slot, expected);
            });

            if (stopped) RaiseRunningChanged();
        }

        public void StopForSerial(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return;
            var stopped = false;
            _launchCoordinator.RunExclusive(delegate
            {
                var slots = new List<int>();
                lock (_syncRoot)
                {
                    foreach (var target in _targetSerials)
                        if (string.Equals(target.Value, serial, StringComparison.OrdinalIgnoreCase))
                            slots.Add(target.Key);
                }
                foreach (var slot in slots) stopped = StopSlotCore(slot) || stopped;
            });
            if (stopped) RaiseRunningChanged();
        }

        public void StopAll()
        {
            var stoppedCount = 0;
            var errors = new List<Exception>();
            _launchCoordinator.RunExclusive(delegate
            {
                List<int> slots;
                lock (_syncRoot)
                {
                    slots = new List<int>(_processes.Keys);
                }

                foreach (var slot in slots)
                {
                    try
                    {
                        if (StopSlotCore(slot)) stoppedCount++;
                    }
                    catch (Exception ex)
                    {
                        errors.Add(ex);
                        _logService.Error(
                            LocalizationService.Format(
                                "Log.SingleWindow.StopFailed",
                                slot),
                            ex);
                    }
                }
            });

            if (stoppedCount > 0) RaiseRunningChanged();
            if (errors.Count > 0) throw new AggregateException(errors);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            RequestShutdown();
            StopAll();
        }

        private bool StopSlotCore(int slot, Process expected = null)
        {
            Process process;
            string serial;
            lock (_syncRoot)
            {
                if (!_processes.TryGetValue(slot, out process) ||
                    (expected != null && !ReferenceEquals(process, expected)) ||
                    _stoppingSlots.Contains(slot))
                {
                    return false;
                }
                _stoppingSlots.Add(slot);
                _windowHandles.Remove(slot);
                _targetSerials.TryGetValue(slot, out serial);
            }

            try
            {
                EnsureProcessStopped(process);
                CompleteExplicitStop(slot, process);
                _logService.Info(DeviceLogFormatter.ForSerial(
                    serial,
                    LocalizationService.Format(
                        "Log.SingleWindow.Stopped",
                        slot)));
                return true;
            }
            catch
            {
                if (!IsProcessRunning(process))
                {
                    CompleteExplicitStop(slot, process);
                    return true;
                }

                lock (_syncRoot)
                {
                    Process current;
                    if (_processes.TryGetValue(slot, out current) &&
                        ReferenceEquals(current, process))
                    {
                        _stoppingSlots.Remove(slot);
                    }
                }
                throw;
            }
        }

        private string BuildArguments(
            int slot,
            SingleWindowSlotSettings settings,
            string serial)
        {
            return BuildArguments(
                slot,
                settings,
                serial,
                _fileTransferCoordinator.GetScrcpyPushTarget());
        }

        private string BuildArguments(
            int slot,
            SingleWindowSlotSettings settings,
            string serial,
            string pushTarget)
        {
            if (string.IsNullOrWhiteSpace(serial))
                throw new ArgumentException(
                    LocalizationService.Get("Error.Adb.SerialEmpty"),
                    "serial");
            ScrcpyService.ValidateAdditionalArguments(
                settings.AdditionalArguments);
            var arguments = new List<string>();
            arguments.Add("--serial");
            arguments.Add(Quote(serial.Trim()));
            arguments.Add(
                "--new-display=" +
                settings.Width.ToString(CultureInfo.InvariantCulture) +
                "x" +
                settings.Height.ToString(CultureInfo.InvariantCulture) +
                "/" +
                settings.Dpi.ToString(CultureInfo.InvariantCulture));
            arguments.Add("--start-app=" + GetStartAppArgument(settings));
            arguments.Add("--window-title");
            arguments.Add(Quote(ScrcpyService.BuildWindowTitle(
                GetWindowTitle(slot, settings),
                DeviceDisplayName)));

            if (!string.IsNullOrWhiteSpace(settings.BitRate))
            {
                arguments.Add("-b");
                arguments.Add(settings.BitRate.Trim());
            }
            if (settings.MaxFps > 0)
            {
                arguments.Add("--max-fps");
                arguments.Add(
                    settings.MaxFps.ToString(CultureInfo.InvariantCulture));
            }
            if (_runtimeInfo.MajorVersion >= 5) ScrcpyService.AddHardwareDecodingArgument(arguments, settings.AdditionalArguments);
            if (settings.UseHidKeyboard) arguments.Add("-K");
            if (settings.UseHidMouse) arguments.Add("-M");
            if (settings.StayAwake)
                arguments.Add(_runtimeInfo.StayAwakeArgument);
            if (settings.FlexDisplay)
            {
                if (_runtimeInfo.SupportsFlexDisplay)
                {
                    arguments.Add("--flex-display");
                }
                else if (!_unsupportedFlexDisplayLogged)
                {
                    _unsupportedFlexDisplayLogged = true;
                    _logService.Warning(LocalizationService.Get(
                        "Log.Scrcpy.FlexDisplayUnsupported"));
                }
            }
            if (settings.TurnScreenOff && !FrameRateRules.RequiresScreenOn(settings.MaxFps) &&
                (CanTurnPhoneScreenOff == null || CanTurnPhoneScreenOff()))
            {
                arguments.Add("-S");
                arguments.Add("--no-power-on");
            }
            arguments.Add("--push-target");
            arguments.Add(Quote(pushTarget));
            if (WindowPositions != null)
                arguments.AddRange(WindowPositions.BuildArguments(serial, slot, settings.AdditionalArguments));
            if (!string.IsNullOrWhiteSpace(settings.AdditionalArguments))
                arguments.Add(settings.AdditionalArguments.Trim());

            return string.Join(" ", arguments);
        }

        private Process CreateProcess(
            string arguments,
            string transferSessionId)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _scrcpyPath,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(_scrcpyPath),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Minimized,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = _runtimeInfo.OutputEncoding,
                StandardErrorEncoding = _runtimeInfo.OutputEncoding
            };
            _fileTransferCoordinator.ConfigureScrcpyProcess(
                startInfo,
                transferSessionId);
            return new Process { StartInfo = startInfo };
        }

        private void Process_Exited(object sender, EventArgs e)
        {
            var process = sender as Process;
            var slot = 0;
            var ownedProcess = false;
            string transferSessionId = null;
            string serial = null;
            lock (_syncRoot)
            {
                foreach (var item in _processes)
                {
                    if (!ReferenceEquals(item.Value, process)) continue;
                    slot = item.Key;
                    break;
                }
                if (slot > 0 && !_stoppingSlots.Contains(slot))
                {
                    _targetSerials.TryGetValue(slot, out serial);
                    _processes.Remove(slot);
                    _stayAwakeRequests.Remove(slot);
                    _screenOffRequests.Remove(slot);
                    _targetSerials.Remove(slot);
                    _displayIds.Remove(slot);
                    _windowHandles.Remove(slot);
                    _fileTransferSessionIds.TryGetValue(
                        slot,
                        out transferSessionId);
                    _fileTransferSessionIds.Remove(slot);
                    ownedProcess = true;
                }
            }

            if (ownedProcess)
            {
                if (WindowPositions != null) WindowPositions.Save(process);
                if (!string.IsNullOrWhiteSpace(serial))
                    _runtimeSessions.ClearSingleWindow(serial, slot);
                _fileTransferCoordinator.EndSession(transferSessionId);
                _logService.Info(DeviceLogFormatter.ForSerial(
                    serial,
                    LocalizationService.Format(
                        "Log.SingleWindow.ProcessExited",
                        slot)));
                RaiseRunningChanged();
                QueueDrainAndDispose(process);
            }
        }

        private void Process_OutputDataReceived(
            object sender,
            DataReceivedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            CaptureDisplayId(sender as Process, e.Data);
            _logService.ToolOutput("INFO",DeviceLogFormatter.ForSerial(
                GetSerialForProcess(sender as Process),
                "[single scrcpy] " + e.Data));
        }

        private void Process_ErrorDataReceived(
            object sender,
            DataReceivedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            CaptureDisplayId(sender as Process, e.Data);
            var message = DeviceLogFormatter.ForSerial(
                GetSerialForProcess(sender as Process),
                "[single scrcpy] " + e.Data);
            _logService.ToolOutput(DeviceLogFormatter.IsInformationalScrcpyErrorLine(e.Data)?"INFO":"WARN",message);
        }

        private string GetSerialForProcess(Process process)
        {
            if (process == null) return string.Empty;
            lock (_syncRoot)
            {
                foreach (var item in _processes)
                {
                    if (!ReferenceEquals(item.Value, process)) continue;
                    string serial;
                    return _targetSerials.TryGetValue(item.Key, out serial)
                        ? serial
                        : string.Empty;
                }
            }
            return string.Empty;
        }

        private void CaptureDisplayId(Process process, string line)
        {
            if (process == null || string.IsNullOrWhiteSpace(line)) return;

            var match = NewDisplayIdRegex.Match(line);
            int displayId;
            if (!match.Success ||
                !int.TryParse(
                    match.Groups[1].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out displayId) ||
                displayId <= 0)
            {
                return;
            }

            var slot = 0;
            lock (_syncRoot)
            {
                foreach (var item in _processes)
                {
                    if (!ReferenceEquals(item.Value, process) ||
                        _stoppingSlots.Contains(item.Key))
                    {
                        continue;
                    }

                    _displayIds[item.Key] = displayId;
                    slot = item.Key;
                    break;
                }
            }
            if (slot > 0) PublishSlotRuntime(slot);
        }

        private void RaiseRunningChanged()
        {
            var handler = RunningChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private static string GetStartAppArgument(
            SingleWindowSlotSettings settings)
        {
            var packageName = settings.StartAppPackage.Trim();
            return settings.ForceStopStartApp &&
                !packageName.StartsWith("+", StringComparison.Ordinal)
                ? "+" + packageName
                : packageName;
        }

        private static string GetWindowTitle(
            int slot,
            SingleWindowSlotSettings settings)
        {
            var appName = string.IsNullOrWhiteSpace(settings.StartAppName)
                ? settings.StartAppPackage.Trim()
                : settings.StartAppName.Trim();
            if (string.IsNullOrWhiteSpace(appName))
                appName = "Single Window " + slot;
            return "DX Manager - " + appName;
        }

        private void EnsureProcessStopped(Process process)
        {
            if (WindowPositions != null) WindowPositions.Save(process);
            if (!IsProcessRunning(process)) return;
            var closeRequested = process.CloseMainWindow();
            if (closeRequested &&
                process.WaitForExit(GracefulStopWaitMs))
            {
                return;
            }
            if (!IsProcessRunning(process)) return;

            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
                return;
            }
            if (!process.WaitForExit(ForcedStopWaitMs))
            {
                _logService.Warning(LocalizationService.Get(
                    "Log.Process.TerminationDeferred"));
            }
        }

        private static bool IsProcessRunning(Process process)
        {
            if (process == null) return false;
            try
            {
                return !process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private void WaitForMainWindow(Process process, int slot)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < _processTimeoutMs)
            {
                if (Interlocked.CompareExchange(
                        ref _shutdownRequested,
                        0,
                        0) != 0)
                {
                    throw new OperationCanceledException();
                }
                if (!IsProcessRunning(process))
                    throw new InvalidOperationException(
                        LocalizationService.Format(
                            "Error.SingleWindow.ExitedBeforeWindow",
                            slot));

                process.Refresh();
                var handle = process.MainWindowHandle;
                if (handle != IntPtr.Zero)
                {
                    string transferSessionId = null;
                    string serial = null;
                    lock (_syncRoot)
                    {
                        Process current;
                        if (_processes.TryGetValue(slot, out current) &&
                            ReferenceEquals(current, process) &&
                            !_stoppingSlots.Contains(slot))
                        {
                            _windowHandles[slot] = handle;
                            _targetSerials.TryGetValue(slot, out serial);
                            _fileTransferSessionIds.TryGetValue(
                                slot,
                                out transferSessionId);
                        }
                    }
                    _fileTransferCoordinator.BindWindow(
                        transferSessionId,
                        handle);
                    _logService.Info(LocalizationService.Format(
                        "Log.SingleWindow.WindowReady",
                        slot,
                        process.Id));
                    if (WindowPositions != null) WindowPositions.Track(process, handle, serial, slot);
                    QueueWindowMonitor(process, slot, handle);
                    return;
                }
                Thread.Sleep(50);
            }

            throw new TimeoutException(
                LocalizationService.Format(
                    "Error.SingleWindow.WindowTimeout",
                    slot));
        }

        private void AbortStart(Process process, int slot)
        {
            var ownsProcess = false;
            lock (_syncRoot)
            {
                Process current;
                if (_processes.TryGetValue(slot, out current) &&
                    ReferenceEquals(current, process))
                {
                    _stoppingSlots.Add(slot);
                    ownsProcess = true;
                }
            }

            if (!ownsProcess) return;
            try
            {
                EnsureProcessStopped(process);
                CompleteExplicitStop(slot, process);
            }
            catch
            {
                if (!IsProcessRunning(process))
                    CompleteExplicitStop(slot, process);
                else
                {
                    lock (_syncRoot)
                    {
                        Process current;
                        if (_processes.TryGetValue(slot, out current) &&
                            ReferenceEquals(current, process))
                        {
                            _stoppingSlots.Remove(slot);
                        }
                    }
                }
                throw;
            }
        }

        private void CompleteExplicitStop(int slot, Process process)
        {
            string transferSessionId = null;
            string serial = null;
            lock (_syncRoot)
            {
                Process current;
                if (_processes.TryGetValue(slot, out current) &&
                    ReferenceEquals(current, process))
                {
                    _processes.Remove(slot);
                    _stayAwakeRequests.Remove(slot);
                    _screenOffRequests.Remove(slot);
                    _targetSerials.TryGetValue(slot, out serial);
                    _targetSerials.Remove(slot);
                    _displayIds.Remove(slot);
                    _windowHandles.Remove(slot);
                    _fileTransferSessionIds.TryGetValue(
                        slot,
                        out transferSessionId);
                    _fileTransferSessionIds.Remove(slot);
                }
                _stoppingSlots.Remove(slot);
            }
            if (!string.IsNullOrWhiteSpace(serial))
                _runtimeSessions.ClearSingleWindow(serial, slot);
            _fileTransferCoordinator.EndSession(transferSessionId);
            QueueDrainAndDispose(process);
        }

        private void CleanupStaleSlot(int slot)
        {
            Process stale = null;
            string transferSessionId = null;
            string serial = null;
            lock (_syncRoot)
            {
                Process current;
                if (_processes.TryGetValue(slot, out current) &&
                    !IsProcessRunning(current) &&
                    !_stoppingSlots.Contains(slot))
                {
                    stale = current;
                    _processes.Remove(slot);
                    _stayAwakeRequests.Remove(slot);
                    _screenOffRequests.Remove(slot);
                    _targetSerials.TryGetValue(slot, out serial);
                    _targetSerials.Remove(slot);
                    _displayIds.Remove(slot);
                    _windowHandles.Remove(slot);
                    _fileTransferSessionIds.TryGetValue(
                        slot,
                        out transferSessionId);
                    _fileTransferSessionIds.Remove(slot);
                }
            }
            if (stale != null)
            {
                if (!string.IsNullOrWhiteSpace(serial))
                    _runtimeSessions.ClearSingleWindow(serial, slot);
                _fileTransferCoordinator.EndSession(transferSessionId);
                QueueDrainAndDispose(stale);
            }
        }

        private void PublishSlotRuntime(int slot)
        {
            string serial;
            Process process;
            int displayId;
            IntPtr handle;
            bool stayAwake;
            bool screenOff;
            lock (_syncRoot)
            {
                if (!_processes.TryGetValue(slot, out process) ||
                    !IsProcessRunning(process) ||
                    !_targetSerials.TryGetValue(slot, out serial) ||
                    string.IsNullOrWhiteSpace(serial)) return;
                _displayIds.TryGetValue(slot, out displayId);
                _windowHandles.TryGetValue(slot, out handle);
                _stayAwakeRequests.TryGetValue(slot, out stayAwake);
                _screenOffRequests.TryGetValue(slot, out screenOff);
            }
            var processId = 0;
            try { processId = process.Id; }
            catch (InvalidOperationException) { }
            _runtimeSessions.SetSingleWindow(
                serial,
                slot,
                displayId,
                processId,
                handle,
                stayAwake,
                screenOff);
        }

        private void QueueDrainAndDispose(Process process)
        {
            if (process == null) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    RetryTerminateProcess(process);
                }
                catch (Exception ex)
                {
                    _logService.Warning(
                        "[single scrcpy] Process termination retry failed: " +
                        ex.Message);
                }
                try
                {
                    DrainAndDispose(process);
                }
                catch (Exception ex)
                {
                    _logService.Warning(
                        "[single scrcpy] Process cleanup failed: " +
                        ex.Message);
                }
            });
        }

        private void QueueWindowMonitor(
            Process process,
            int slot,
            IntPtr handle)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                var missingChecks = 0;
                while (true)
                {
                    bool owned;
                    lock (_syncRoot)
                    {
                        Process current;
                        IntPtr currentHandle;
                        owned = _processes.TryGetValue(slot, out current) &&
                            ReferenceEquals(current, process) && !_stoppingSlots.Contains(slot) &&
                            _windowHandles.TryGetValue(slot, out currentHandle) && currentHandle == handle;
                    }
                    if (!owned)
                    {
                        if (WindowPositions != null) WindowPositions.Save(process);
                        return;
                    }

                    if (NativeMethods.IsWindow(handle))
                    {
                        if (WindowPositions != null) WindowPositions.Observe(process);
                        missingChecks = 0;
                    }
                    else if (++missingChecks >= 2)
                    {
                        try
                        {
                            StopOwned(slot, process);
                        }
                        catch (Exception ex)
                        {
                            _logService.Warning(
                                "[single scrcpy] Window-close cleanup failed: " +
                                ex.Message);
                        }
                        return;
                    }
                    Thread.Sleep(WindowMonitorIntervalMs);
                }
            });
        }

        private void RetryTerminateProcess(Process process)
        {
            for (var attempt = 0;
                attempt < 5 && IsProcessRunning(process);
                attempt++)
            {
                try
                {
                    process.Kill();
                }
                catch (InvalidOperationException)
                {
                    return;
                }

                if (process.WaitForExit(ForcedStopWaitMs)) return;
                Thread.Sleep(WindowMonitorIntervalMs);
            }
        }

        private void DrainAndDispose(Process process)
        {
            if (process == null) return;
            try
            {
                if (!IsProcessRunning(process)) process.WaitForExit();
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                process.Exited -= Process_Exited;
                process.OutputDataReceived -= Process_OutputDataReceived;
                process.ErrorDataReceived -= Process_ErrorDataReceived;
            }
            process.Dispose();
        }

        private static string Quote(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";
        }
    }
}
