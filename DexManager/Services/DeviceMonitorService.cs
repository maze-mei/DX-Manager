using System;
using System.Collections.Generic;
using System.Threading;
using DexManager.Models;

namespace DexManager.Services
{
    public sealed class DeviceMonitorService : IDisposable
    {
        private readonly AdbService _adbService;
        private readonly WirelessAdbService _wirelessAdbService;
        private readonly PhysicalDeviceRegistry _physicalDeviceRegistry;
        private readonly LogService _logService;
        private readonly int _intervalMs;
        private readonly int _disconnectConfirmationMs;
        private readonly object _stateLock = new object();
        private readonly object _lifecycleLock = new object();
        private readonly Dictionary<string, string> _deviceNameCache =
            new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _deviceIdentityCache =
            new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ignoredDeviceLog =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _visibleDeviceSerials =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Timer _timer;
        private int _polling;
        private int _refreshPending;
        private int _reconnecting;

        private void ScheduleReconnect(DeviceRegistrySnapshot snapshot)
        {
            if (Interlocked.CompareExchange(ref _reconnecting, 1, 0) != 0) return;
            System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    if (!IsStopping && _wirelessAdbService.TryReconnect(false, snapshot) && !IsStopping)
                        RequestRefresh();
                }
                catch (Exception error)
                {
                    if (!IsStopping) _logService.Warning("Wi-Fi reconnect: " + error.GetType().Name);
                }
                finally { Interlocked.Exchange(ref _reconnecting, 0); }
            });
        }
        private int _stopping = 1;
        private int _disposed;
        private DateTime _missingSinceUtc = DateTime.MinValue;
        private DeviceState _currentState = DeviceState.Disconnected();
        private string _pinnedDeviceIdentity = string.Empty;
        private string _pinnedTransportSerial = string.Empty;

        public DeviceMonitorService(
            AdbService adbService,
            WirelessAdbService wirelessAdbService,
            PhysicalDeviceRegistry physicalDeviceRegistry,
            LogService logService,
            int intervalMs,
            int disconnectConfirmationMs)
        {
            _adbService = adbService;
            _wirelessAdbService = wirelessAdbService;
            _physicalDeviceRegistry = physicalDeviceRegistry ??
                throw new ArgumentNullException("physicalDeviceRegistry");
            _logService = logService;
            _intervalMs = Math.Max(intervalMs, 500);
            _disconnectConfirmationMs = Math.Max(
                disconnectConfirmationMs,
                _intervalMs);
        }

        public event EventHandler<DeviceStateChangedEventArgs> StateChanged;
        public event EventHandler<DeviceStateChangedEventArgs> DeviceConnected;
        public event EventHandler<DeviceStateChangedEventArgs> DeviceDisconnected;

        public DeviceState CurrentState
        {
            get
            {
                lock (_stateLock)
                {
                    return CopyState(_currentState);
                }
            }
        }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (Interlocked.CompareExchange(ref _disposed, 0, 0) != 0)
                    throw new ObjectDisposedException(
                        "DeviceMonitorService");
                if (_timer != null) return;
                Interlocked.Exchange(ref _stopping, 0);
                _missingSinceUtc = DateTime.MinValue;
                _timer = new Timer(Poll, null, 0, _intervalMs);
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ADB_SERVER_SOCKET")) &&
                    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANDROID_ADB_SERVER_ADDRESS")) &&
                    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANDROID_ADB_SERVER_PORT")) &&
                    System.IO.Path.GetFullPath(_adbService.AdbPath).Equals(Environment.GetEnvironmentVariable("ADB"),StringComparison.OrdinalIgnoreCase))
                {
                    _tracker = new CancellationTokenSource();
                    var token = _tracker.Token;
                    System.Threading.Tasks.Task.Run(()=>WatchDevices(token));
                }
                _logService.Progress(LocalizationService.Get(
                    "Log.DeviceMonitor.Started"));
            }
        }

        private CancellationTokenSource _tracker;
        private static void ReadBytes(System.IO.Stream input,byte[] buffer)
        {
            int offset=0;
            while(offset<buffer.Length){
                int n=input.Read(buffer,offset,buffer.Length-offset);
                if(n==0)throw new System.IO.EndOfStreamException();
                offset+=n;
            }
        }
        private void WatchDevices(CancellationToken token)
        {
            while(!token.IsCancellationRequested) {
                try {
                    using(var socket=new System.Net.Sockets.TcpClient())
                    using(token.Register(socket.Close)){
                        socket.Connect(System.Net.IPAddress.Loopback,5037);
                        var stream=socket.GetStream();
                        var command=System.Text.Encoding.ASCII.GetBytes("0012host:track-devices");
                        stream.Write(command,0,command.Length);
                        var header=new byte[4];
                        ReadBytes(stream,header);
                        if(System.Text.Encoding.ASCII.GetString(header)!="OKAY")return;
                        while(!token.IsCancellationRequested){
                            ReadBytes(stream,header);
                            int count;
                            if(!int.TryParse(System.Text.Encoding.ASCII.GetString(header),System.Globalization.NumberStyles.HexNumber,System.Globalization.CultureInfo.InvariantCulture,out count))return;
                            ReadBytes(stream,new byte[count]);
                            if(!token.IsCancellationRequested)RequestRefresh();
                        }
                    }
                } catch(System.IO.IOException){} catch(System.Net.Sockets.SocketException){} catch(ObjectDisposedException){return;}
                if(token.WaitHandle.WaitOne(5000))return;
            }
        }

        public void RequestRefresh()
        {
            lock (_lifecycleLock)
            {
                if (_timer == null || IsStopping) return;
                Interlocked.Exchange(ref _refreshPending, 1);
                _timer.Change(0, _intervalMs);
            }
        }
        public void Stop()
        {
            lock (_lifecycleLock)
            {
                StopTimer();
            }
        }

        public void RequestShutdown()
        {
            lock (_lifecycleLock)
            {
                Interlocked.Exchange(ref _stopping, 1);
                if (_tracker != null) _tracker.Cancel();
                if (_timer != null)
                    _timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }

        public void Dispose()
        {
            lock (_lifecycleLock)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                StopTimer();
            }
        }

        private void StopTimer()
        {
            Interlocked.Exchange(ref _stopping, 1);
            if(_tracker!=null)_tracker.Cancel();
            var timer = Interlocked.Exchange(ref _timer, null);
            if (timer == null) return;

            using (var completed = new ManualResetEvent(false))
            {
                if (timer.Dispose(completed)) completed.WaitOne();
            }
            _logService.Progress(LocalizationService.Get(
                "Log.DeviceMonitor.Stopped"));
        }

        private void Poll(object state)
        {
            if (IsStopping ||
                Interlocked.Exchange(ref _polling, 1) == 1) return;

            try
            {
                Interlocked.Exchange(ref _refreshPending, 0);
                IList<AdbDeviceInfo> devices;
                if (!_adbService.TryGetDevices(false, out devices) ||
                    IsStopping)
                {
                    return;
                }

                RefreshVisibleDevices(devices);
                devices = FilterConfiguredTransports(devices);
                ReconcilePhysicalDevices(devices);
                var eligibleDevices = GetEligibleDevices(devices);
                if (IsStopping) return;
                var selection = _wirelessAdbService
                    .SelectPreferredDeviceWithGeneration(
                        eligibleDevices,
                        _pinnedTransportSerial);
                var preferred = selection.Device;
                var snapshot = _physicalDeviceRegistry.Current;
                if (_wirelessAdbService.IsWirelessMode &&
                    (preferred == null || _wirelessAdbService.HasMissingReconnectTarget(snapshot)))
                    ScheduleReconnect(snapshot);
                if (preferred != null)
                    PinSelectedDevice(preferred);

                if (preferred == null)
                {
                    if (_missingSinceUtc == DateTime.MinValue)
                        _missingSinceUtc = DateTime.UtcNow;
                    if ((DateTime.UtcNow - _missingSinceUtc).TotalMilliseconds <
                        _disconnectConfirmationMs)
                    {
                        return;
                    }
                }
                else
                {
                    _missingSinceUtc = DateTime.MinValue;
                }

                var next = preferred == null
                    ? DeviceState.Disconnected()
                    : new DeviceState
                    {
                        IsConnected =
                            preferred.Status == AdbDeviceStatus.Device,
                        Serial = preferred.Serial,
                        DisplayName =
                            preferred.Status == AdbDeviceStatus.Device
                                ? GetDeviceDisplayName(preferred.Serial)
                                : string.Empty,
                        Status = preferred.Status
                    };

                if (!IsStopping &&
                    _wirelessAdbService.IsTransitionGenerationCurrent(
                        selection.TransitionGeneration))
                {
                    PublishIfChanged(next);
                }
            }
            catch (Exception ex)
            {
                if (!IsStopping)
                {
                    _logService.Error(
                        LocalizationService.Get(
                            "Log.DeviceMonitor.Failed"),
                        ex);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _polling, 0);
                if (Interlocked.Exchange(ref _refreshPending, 0) != 0 && !IsStopping)
                    ThreadPool.QueueUserWorkItem(delegate { RequestRefresh(); });
            }
        }

        private bool IsStopping
        {
            get
            {
                return Interlocked.CompareExchange(
                    ref _stopping,
                    0,
                    0) != 0;
            }
        }

        private void PublishIfChanged(DeviceState next)
        {
            if (IsStopping) return;
            DeviceState previous;
            lock (_stateLock)
            {
                if (IsStopping) return;
                previous = _currentState;
                if (StatesEqual(previous, next)) return;
                _currentState = next;
            }

            _logService.Progress(LocalizationService.Format(
                "Log.DeviceMonitor.StateChanged",
                previous.Status,
                next.Status,
                string.IsNullOrWhiteSpace(next.Serial)
                    ? string.Empty
                    : " (" + next.Serial + ")"));

            var args = new DeviceStateChangedEventArgs(
                CopyState(previous),
                CopyState(next));
            Raise(StateChanged, args);

            var serialChanged = previous.IsConnected &&
                next.IsConnected &&
                !string.Equals(
                    previous.Serial,
                    next.Serial,
                    StringComparison.OrdinalIgnoreCase);
            if (serialChanged)
            {
                Raise(DeviceDisconnected, args);
                Raise(DeviceConnected, args);
            }
            else if (!previous.IsConnected && next.IsConnected)
                Raise(DeviceConnected, args);
            else if (previous.IsConnected && !next.IsConnected)
                Raise(DeviceDisconnected, args);
        }

        private void Raise(
            EventHandler<DeviceStateChangedEventArgs> handler,
            DeviceStateChangedEventArgs args)
        {
            if (!IsStopping && handler != null) handler(this, args);
        }

        private static bool StatesEqual(DeviceState left, DeviceState right)
        {
            return left.IsConnected == right.IsConnected &&
                left.Status == right.Status &&
                string.Equals(
                    left.DisplayName,
                    right.DisplayName,
                    StringComparison.CurrentCulture) &&
                string.Equals(
                    left.Serial,
                    right.Serial,
                    StringComparison.OrdinalIgnoreCase);
        }

        private string GetDeviceDisplayName(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return string.Empty;

            string cached;
            if (_deviceNameCache.TryGetValue(serial, out cached))
                return cached;

            var displayName = _adbService.GetDeviceDisplayName(serial);
            _deviceNameCache[serial] = displayName ?? string.Empty;
            return displayName ?? string.Empty;
        }

        private IList<AdbDeviceInfo> GetEligibleDevices(
            IList<AdbDeviceInfo> devices)
        {
            if (string.IsNullOrWhiteSpace(_pinnedTransportSerial))
                return devices ?? new List<AdbDeviceInfo>();

            var eligible = new List<AdbDeviceInfo>();
            foreach (var device in devices ?? new List<AdbDeviceInfo>())
            {
                if (IsPinnedDevice(device))
                {
                    eligible.Add(device);
                    continue;
                }

                if (_ignoredDeviceLog.Add(device.Serial ?? string.Empty))
                {
                    _logService.Info(LocalizationService.Format(
                        "Log.DeviceMonitor.IgnoredOtherDevice",
                        device.Serial ?? string.Empty));
                }
            }
            return eligible;
        }

        private bool IsPinnedDevice(AdbDeviceInfo device)
        {
            if (device == null || string.IsNullOrWhiteSpace(device.Serial))
                return false;
            var sameTransport = string.Equals(
                device.Serial,
                _pinnedTransportSerial,
                StringComparison.OrdinalIgnoreCase);
            if (!device.IsAuthorized ||
                string.IsNullOrWhiteSpace(_pinnedDeviceIdentity))
            {
                return sameTransport;
            }

            var identity = GetDeviceIdentity(device.Serial);
            if (string.IsNullOrWhiteSpace(identity))
            {
                // Preserve an established transport through a transient
                // property-read failure, but never accept a new transport
                // without proving that it belongs to the pinned phone.
                return sameTransport;
            }
            return string.Equals(
                identity,
                _pinnedDeviceIdentity,
                StringComparison.OrdinalIgnoreCase);
        }

        private void PinSelectedDevice(AdbDeviceInfo device)
        {
            if (device == null || string.IsNullOrWhiteSpace(device.Serial))
                return;

            var identity = device.IsAuthorized
                ? GetDeviceIdentity(device.Serial)
                : string.Empty;
            if (string.IsNullOrWhiteSpace(_pinnedTransportSerial))
            {
                _pinnedTransportSerial = device.Serial;
                _pinnedDeviceIdentity = identity;
                var displayName = device.IsAuthorized
                    ? GetDeviceDisplayName(device.Serial)
                    : string.Empty;
                _logService.Progress(LocalizationService.Format(
                    "Log.DeviceMonitor.DevicePinned",
                    string.IsNullOrWhiteSpace(displayName)
                        ? device.Serial
                        : displayName,
                    device.Serial));
                return;
            }

            if (string.IsNullOrWhiteSpace(_pinnedDeviceIdentity) &&
                !string.IsNullOrWhiteSpace(identity))
            {
                _pinnedDeviceIdentity = identity;
            }

            if (string.Equals(
                _pinnedTransportSerial,
                device.Serial,
                StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var previousSerial = _pinnedTransportSerial;
            _pinnedTransportSerial = device.Serial;
            _logService.Progress(LocalizationService.Format(
                "Log.DeviceMonitor.PinnedTransportChanged",
                previousSerial,
                device.Serial));
        }

        private string GetDeviceIdentity(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return string.Empty;

            string cached;
            if (_deviceIdentityCache.TryGetValue(serial, out cached))
                return cached;

            var identity = _adbService.GetDeviceIdentity(serial);
            if (!string.IsNullOrWhiteSpace(identity))
                _deviceIdentityCache[serial] = identity;
            return identity ?? string.Empty;
        }

        private void RefreshVisibleDevices(IList<AdbDeviceInfo> devices)
        {
            var current = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var device in devices ?? new List<AdbDeviceInfo>())
            {
                if (device != null &&
                    !string.IsNullOrWhiteSpace(device.Serial))
                {
                    current.Add(device.Serial);
                }
            }

            foreach (var serial in _visibleDeviceSerials)
            {
                if (!current.Contains(serial))
                    _deviceIdentityCache.Remove(serial);
            }
            _visibleDeviceSerials.Clear();
            foreach (var serial in current)
                _visibleDeviceSerials.Add(serial);
        }

        private IList<AdbDeviceInfo> FilterConfiguredTransports(IList<AdbDeviceInfo> devices)
        {
            var result = new List<AdbDeviceInfo>();
            foreach (var device in devices)
            {
                if (device == null || string.IsNullOrWhiteSpace(device.Serial)) continue;
                if (AdbService.IsWirelessSerial(device.Serial))
                {
                    if (!device.IsAuthorized || !_wirelessAdbService.HasWirelessProfile) { _deviceIdentityCache.Remove(device.Serial); continue; }
                    var identity = GetDeviceIdentity(device.Serial);
                    if (!_wirelessAdbService.AcceptWirelessTransport(identity, device.Serial))
                    {
                        if (_ignoredDeviceLog.Add("wireless:" + device.Serial))
                            _logService.Diagnostic("Connection", "Ignored wireless transport outside device policy: " +
                                device.Serial + ", identity=" + identity);
                        continue;
                    }
                }
                result.Add(device);
            }
            return result;
        }

        private void ReconcilePhysicalDevices(IList<AdbDeviceInfo> devices)
        {
            var observations = new List<DiscoveredDeviceTransport>();
            foreach (var device in devices ?? new List<AdbDeviceInfo>())
            {
                if (device == null ||
                    string.IsNullOrWhiteSpace(device.Serial)) continue;
                var authorized = device.Status == AdbDeviceStatus.Device;
                if (!authorized) _deviceIdentityCache.Remove(device.Serial);
                observations.Add(new DiscoveredDeviceTransport
                {
                    DeviceIdentity = authorized
                        ? GetDeviceIdentity(device.Serial)
                        : string.Empty,
                    DisplayName = authorized
                        ? GetDeviceDisplayName(device.Serial)
                        : string.Empty,
                    Serial = device.Serial,
                    Kind = GetTransportKind(device.Serial),
                    Status = device.Status,
                    RawStatus = device.RawStatus
                });
            }
            _physicalDeviceRegistry.Reconcile(observations);
        }

        private static DeviceTransportKind GetTransportKind(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial))
                return DeviceTransportKind.Unknown;
            if (AdbService.IsWirelessSerial(serial))
                return DeviceTransportKind.Wireless;
            if (serial.StartsWith(
                    "emulator-",
                    StringComparison.OrdinalIgnoreCase))
            {
                return DeviceTransportKind.Emulator;
            }
            return DeviceTransportKind.Usb;
        }

        private static DeviceState CopyState(DeviceState state)
        {
            return new DeviceState
            {
                IsConnected = state.IsConnected,
                Serial = state.Serial,
                DisplayName = state.DisplayName,
                Status = state.Status
            };
        }
    }

    public sealed class DeviceStateChangedEventArgs : EventArgs
    {
        public DeviceStateChangedEventArgs(
            DeviceState previous,
            DeviceState current)
        {
            Previous = previous;
            Current = current;
        }

        public DeviceState Previous { get; private set; }
        public DeviceState Current { get; private set; }
    }
}
