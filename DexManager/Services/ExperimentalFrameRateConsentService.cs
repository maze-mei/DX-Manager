using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace DexManager.Services
{
    // Independent from first-use replay and ordinary settings resets.
    public sealed class ExperimentalFrameRateConsentService
    {
        public const int CurrentWarningVersion = 1;
        private static readonly object Sync = new object();
        private readonly string _path;
        [DataContract] private sealed class State
        {
            [DataMember] public int SchemaVersion { get; set; }
            [DataMember] public List<Acceptance> Acceptances { get; set; }
        }
        [DataContract] private sealed class Acceptance
        {
            [DataMember] public string DeviceIdentity { get; set; }
            [DataMember] public int Mode { get; set; }
            [DataMember] public bool NativeCurtain { get; set; }
            [DataMember] public int WarningVersion { get; set; }
        }
        public ExperimentalFrameRateConsentService(string directory)
        { _path = Path.Combine(Path.GetFullPath(directory), "experimental-fps-consent.json"); }
        public string StatePath { get { return _path; } }
        private static bool Valid(string identity, int mode)
        { return !string.IsNullOrWhiteSpace(identity) && !PhysicalDeviceRegistry.IsTemporaryIdentity(identity)
            && identity.Length <= 512 && mode >= 0 && mode <= 3; }
        private static bool Matches(Acceptance entry, string identity, int mode, bool native)
        { return entry != null && entry.Mode == mode && entry.NativeCurtain == native && string.Equals(entry.DeviceIdentity, identity.Trim(), StringComparison.OrdinalIgnoreCase); }
        private State Read()
        {
            if (!File.Exists(_path)) return new State { SchemaVersion = 1, Acceptances = new List<Acceptance>() };
            using (var input = File.OpenRead(_path))
            {
                if (input.Length > 1024 * 1024) throw new InvalidDataException("The frame-rate acknowledgement file is too large.");
                var state = (State)new DataContractJsonSerializer(typeof(State)).ReadObject(input);
                if (state == null || state.SchemaVersion != 1) throw new InvalidDataException("Unsupported frame-rate acknowledgement format.");
                if (state.Acceptances == null) state.Acceptances = new List<Acceptance>();
                if (state.Acceptances.Count > 4096) throw new InvalidDataException("Too many frame-rate acknowledgements.");
                return state;
            }
        }
        public bool IsAccepted(string identity, int mode, bool nativeCurtain)
        {
            if (!Valid(identity, mode)) return false;
            lock (Sync)
            {
                try { return Read().Acceptances.Any(a => Matches(a, identity, mode, nativeCurtain) && a.WarningVersion >= CurrentWarningVersion); }
                catch (InvalidDataException) { return false; }
                catch (IOException) { return false; }
                catch (SerializationException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }
        public bool TryAccept(string identity, int mode, bool nativeCurtain, out string error)
        {
            error = null;
            if (!Valid(identity, mode)) { error = "The phone identity or launch mode is unavailable."; return false; }
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            lock (Sync)
            {
                try
                {
                    var state = Read();
                    var existing = state.Acceptances.FirstOrDefault(a => Matches(a, identity, mode, nativeCurtain));
                    if (existing != null && existing.WarningVersion >= CurrentWarningVersion) return true;
                    if (existing == null)
                        state.Acceptances.Add(new Acceptance { DeviceIdentity = identity.Trim(), Mode = mode,
                            NativeCurtain = nativeCurtain, WarningVersion = CurrentWarningVersion });
                    else existing.WarningVersion = CurrentWarningVersion;
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    using (var output = File.Create(temporary))
                        new DataContractJsonSerializer(typeof(State)).WriteObject(output, state);
                    if (File.Exists(_path)) File.Replace(temporary, _path, null);
                    else File.Move(temporary, _path);
                    return true;
                }
                catch (InvalidDataException exception) { error = exception.Message; return false; }
                catch (IOException exception) { error = exception.Message; return false; }
                catch (SerializationException exception) { error = exception.Message; return false; }
                catch (UnauthorizedAccessException exception) { error = exception.Message; return false; }
                finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
        }
    }
}
