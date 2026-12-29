using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using DexManager.Models;
using DexManager.Utils;

namespace DexManager.Services
{
    internal sealed class ScrcpyWindowPositionService
    {
        private sealed class TrackedWindow
        {
            internal IntPtr Handle;
            internal int ProcessId;
            internal string Identity;
            internal int Mode;
            internal long ResetGeneration;
            internal ScrcpyWindowPosition LastPosition;
        }

        private readonly AppSettings _settings;
        private readonly SettingsService _settingsService;
        private readonly DeviceRuntimeSessionRegistry _sessions;
        private readonly LogService _log;
        private readonly object _sync = new object();
        private readonly Dictionary<Process, TrackedWindow> _windows =
            new Dictionary<Process, TrackedWindow>();

        internal ScrcpyWindowPositionService(AppSettings settings,
            SettingsService settingsService, DeviceRuntimeSessionRegistry sessions,
            LogService log)
        {
            _settings = settings;
            _settingsService = settingsService;
            _sessions = sessions;
            _log = log;
        }

        internal IEnumerable<string> BuildArguments(string serial, int mode, string additional)
        {
            if (!_settings.Features.RememberScrcpyWindowPosition ||
                ScrcpyService.TokenizeArguments(additional ?? string.Empty).Any(token =>
                    token == "--window-x" || token == "--window-y" ||
                    token.StartsWith("--window-x=", StringComparison.Ordinal) ||
                    token.StartsWith("--window-y=", StringComparison.Ordinal)))
                return new string[0];

            var position = FindPosition(_sessions.ResolveIdentity(serial), mode);
            if (position == null) return new string[0];
            var monitor = Screen.AllScreens.FirstOrDefault(screen => string.Equals(
                screen.DeviceName, position.MonitorName, StringComparison.OrdinalIgnoreCase)) ??
                Screen.FromPoint(new Point(position.X, position.Y));
            var point = RestorePosition(position, monitor.DeviceName, monitor.WorkingArea);
            return new[]
            {
                "--window-x=" + point.X.ToString(CultureInfo.InvariantCulture),
                "--window-y=" + point.Y.ToString(CultureInfo.InvariantCulture)
            };
        }

        internal static Point RestorePosition(ScrcpyWindowPosition position,
            string monitorName, Rectangle workArea)
        {
            long x = position.X;
            long y = position.Y;
            var sameMonitor = string.Equals(position.MonitorName, monitorName,
                StringComparison.OrdinalIgnoreCase);
            if (sameMonitor)
            {
                x += (long)workArea.Left - position.WorkAreaLeft;
                y += (long)workArea.Top - position.WorkAreaTop;
            }
            var visibleWidth = Math.Min(Math.Max(position.ClientWidth, 120), workArea.Width);
            var visibleHeight = Math.Min(Math.Max(position.ClientHeight, 80), workArea.Height);
            var minimumY = workArea.Top + Math.Max(32, SystemInformation.CaptionHeight + SystemInformation.FrameBorderSize.Height);
            return new Point(
                (int)Math.Max(workArea.Left, Math.Min(workArea.Right - visibleWidth, x)),
                (int)Math.Max(minimumY, Math.Min(
                    Math.Max(minimumY, workArea.Bottom - visibleHeight), y)));
        }

        internal void Track(Process process, IntPtr handle, string serial, int mode)
        {
            var identity = _sessions.ResolveIdentity(serial);
            if (string.IsNullOrWhiteSpace(identity)) return;
            lock (_sync)
            {
                _windows[process] = new TrackedWindow
                {
                    Handle = handle,
                    ProcessId = process.Id,
                    Identity = identity,
                    Mode = mode,
                    ResetGeneration = _settings.WindowPositionResetGeneration,
                    LastPosition = FindPosition(identity, mode)
                };
            }
            Observe(process);
        }

        internal void Observe(Process process)
        {
            if (!_settings.Features.RememberScrcpyWindowPosition) return;
            lock (_sync)
            {
                TrackedWindow window;
                if (!_windows.TryGetValue(process, out window)) return;
                var generation = _settings.WindowPositionResetGeneration;
                if (window.ResetGeneration != generation)
                {
                    window.LastPosition = null;
                    return; // Ignore this pre-reset window until a new launch.
                }
                var position = ReadPosition(window);
                if (position != null) window.LastPosition = position;
            }
        }

        internal void Save(Process process)
        {
            if (process == null) return;
            Observe(process);
            ScrcpyWindowPosition position;
            long generation;
            lock (_sync)
            {
                TrackedWindow window;
                if (!_windows.TryGetValue(process, out window)) return;
                position = window.LastPosition;
                generation = window.ResetGeneration;
                _windows.Remove(process);
            }
            if (!_settings.Features.RememberScrcpyWindowPosition || position == null) return;
            try
            {
                _settingsService.UpdateAndSave(_settings, settings =>
                {
                    if (settings.WindowPositionResetGeneration != generation) return;
                    settings.ScrcpyWindowPositions.RemoveAll(saved => saved.Mode == position.Mode &&
                        string.Equals(saved.DeviceIdentity, position.DeviceIdentity,
                            StringComparison.OrdinalIgnoreCase));
                    settings.ScrcpyWindowPositions.Add(position);
                });
            }
            catch (Exception error)
            {
                _log.Warning(LocalizationService.Format("Log.WindowPosition.SaveFailed", error.Message));
            }
        }

        private ScrcpyWindowPosition FindPosition(string identity, int mode)
        {
            ScrcpyWindowPosition position = null;
            _settingsService.UpdateInMemory(_settings, settings =>
            {
                position = settings.ScrcpyWindowPositions.LastOrDefault(saved => saved.Mode == mode &&
                    string.Equals(saved.DeviceIdentity, identity, StringComparison.OrdinalIgnoreCase));
            });
            return position;
        }

        private static ScrcpyWindowPosition ReadPosition(TrackedWindow window)
        {
            uint actualProcess;
            NativeMethods.GetWindowThreadProcessId(window.Handle, out actualProcess);
            if (actualProcess != window.ProcessId || NativeMethods.IsIconic(window.Handle)) return null;
            NativeRect bounds;
            NativeRect client;
            var origin = new NativePoint();
            if (!NativeMethods.GetWindowRect(window.Handle, out bounds) ||
                !NativeMethods.GetClientRect(window.Handle, out client) ||
                !NativeMethods.ClientToScreen(window.Handle, ref origin) ||
                client.Right <= 0 || client.Bottom <= 0) return null;

            var monitor = Screen.FromHandle(window.Handle);
            var area = monitor.WorkingArea;
            var fullscreen = bounds.Left <= monitor.Bounds.Left && bounds.Top <= monitor.Bounds.Top &&
                bounds.Right >= monitor.Bounds.Right && bounds.Bottom >= monitor.Bounds.Bottom;
            var width = client.Right;
            var height = client.Bottom;
            if (NativeMethods.IsZoomed(window.Handle) || fullscreen)
            {
                // Retain the normal-window offset while following monitor changes.
                var previous = window.LastPosition;
                origin.X = area.Left + (previous == null ? 32 : previous.X - previous.WorkAreaLeft);
                origin.Y = area.Top + (previous == null ? 32 : previous.Y - previous.WorkAreaTop);
                if (previous != null)
                {
                    width = previous.ClientWidth;
                    height = previous.ClientHeight;
                }
            }
            return new ScrcpyWindowPosition
            {
                DeviceIdentity = window.Identity,
                Mode = window.Mode,
                X = origin.X,
                Y = origin.Y,
                MonitorName = monitor.DeviceName,
                WorkAreaLeft = area.Left,
                WorkAreaTop = area.Top,
                ClientWidth = width,
                ClientHeight = height
            };
        }
    }
}
