using System;
using System.IO;
using System.Reflection;
using System.Xml;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace DexManager.Services
{
    public sealed class PortableOnboardingService
    {
        public const int CurrentNoticeVersion = 2;
        // The pre-release packager sets these switches independently of the user's settings.
        public static bool RepeatNoticeForUiReview { get { return PreviewFlag("PreviewFirstRunNotice"); } }
        public static readonly bool PreviewAutomaticLogs = PreviewFlag("PreviewAutomaticLogs");
        private static bool PreviewFlag(string key)
        {
                try
                {
                    var entry = Assembly.GetEntryAssembly();
                    if (entry == null || string.IsNullOrEmpty(entry.Location)) return false;
                    var path = entry.Location + ".config";
                    if (!File.Exists(path)) return false;
                    var configuration = new XmlDocument { XmlResolver = null };
                    configuration.Load(path);
                    var replay = configuration.SelectSingleNode("/configuration/appSettings/add[@key='" + key + "']/@value");
                    bool enabled;
                    return replay != null && bool.TryParse(replay.Value, out enabled) && enabled;
                }
                catch (XmlException) { return false; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
        }
        private readonly string _path;
        [DataContract] private sealed class State
        {
            [DataMember] public int FirstRunNoticeVersion { get; set; }
        }
        public PortableOnboardingService(string directory) { _path = Path.Combine(directory, "onboarding.json"); }
        public bool HasAcceptedAnyFirstRunNotice
        {
            get
            {
                try
                {
                    using (var stream = File.OpenRead(_path))
                    {
                        var state = (State)new DataContractJsonSerializer(typeof(State)).ReadObject(stream);
                        return state != null && state.FirstRunNoticeVersion > 0;
                    }
                }
                catch (IOException) { return false; }
                catch (SerializationException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }
        public bool ShouldShowNoticeForLaunch() { return RepeatNoticeForUiReview || RequiresNotice(); }
        public bool RequiresNotice() { return !HasAcceptedAnyFirstRunNotice; }
        public bool TryAccept(out string error)
        {
            error = null;
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                using (var stream = File.Create(temporary))
                    new DataContractJsonSerializer(typeof(State)).WriteObject(stream, new State { FirstRunNoticeVersion = CurrentNoticeVersion });
                if (File.Exists(_path)) File.Replace(temporary, _path, null);
                else File.Move(temporary, _path);
                return true;
            }
            catch (Exception exception) { error = exception.Message; return false; }
            finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }
}
