using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Globalization;

namespace DexManager.Services
{
    // A single explicitly addressed adb shell carries both heartbeat and changed samples.
    internal sealed class SensorStream : IDisposable
    {
        private readonly AdbService adb;
        private readonly string serial;
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly Action<string> log;
        internal readonly Task Completion;
        internal volatile string Latest;
        internal SensorStream(AdbService adb, string serial, Action<string> log)
        {
            if (string.IsNullOrWhiteSpace(serial) || serial.IndexOfAny(new[] {'"', '\r', '\n', ' '}) >= 0)
                throw new ArgumentException("Invalid transport");
            this.adb=adb; this.serial=serial; this.log=log;
            Completion=Task.Run((Func<Task>)Run);
        }
        public void Dispose() { stop.Cancel(); }

        private string Install()
        {
            var jar=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tools","native-dex","dxm-native-dex.jar");
            string hash;
            using (var input=File.OpenRead(jar))
            using (var sha=SHA256.Create()) hash=BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
            if (hash!=NativeDexHelperRelease.Sha256) throw new InvalidDataException("Sensor JAR hash");
            var path="/data/local/tmp/dxm-github-sensors-"+hash.Substring(0,16).ToLowerInvariant()+".jar";
            var test="sha256sum "+path;
            if (!Verified(test,hash)) {
                stop.Token.ThrowIfCancellationRequested();
                var tmp=path+"."+Guid.NewGuid().ToString("N");
                try {
                    if (!adb.PushForSerial(serial,jar,tmp).IsSuccess ||
                        !Verified("chmod 444 "+tmp+" && sha256sum "+tmp,hash) ||
                        !adb.ShellForSerial(serial,"mv -f "+tmp+" "+path,false,5000).IsSuccess)
                        throw new IOException("Sensor upload");
                } catch {
                    if (!adb.IsProcessShutdownRequested) adb.ShellForSerial(serial,"rm -f "+tmp,false,2000);
                    throw;
                }
            }
            return path;
        }
        private bool Verified(string command,string hash)
        {
            var r=adb.ShellForSerial(serial,command,false,5000);
            return r.IsSuccess && r.StandardOutput.Trim().StartsWith(hash+" ",StringComparison.OrdinalIgnoreCase);
        }
        private async Task Run()
        {
            var token=stop.Token;
            while (!token.IsCancellationRequested && !adb.IsProcessShutdownRequested) {
                try {
                    var jar=Install();
                    token.ThrowIfCancellationRequested();
                    using (var p=new Process()) {
                        p.StartInfo=new ProcessStartInfo(adb.AdbPath,"-s \""+serial+"\" shell -T CLASSPATH="+jar+
                            " app_process / io.github.mazemei.dxmnativedex.PhoneTelemetry") {
                            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true,
                            RedirectStandardError=true, RedirectStandardInput=true
                        };
                        if (token.IsCancellationRequested || !adb.StartSensorProcess(p)) return;
                        try {
                            p.BeginErrorReadLine();
                            log("SENSORS_STARTED");
                            while (!token.IsCancellationRequested) {
                                var read=p.StandardOutput.ReadLineAsync();
                                if (await Task.WhenAny(read,Task.Delay(8500,token)).ConfigureAwait(false)!=read)
                                    throw new TimeoutException();
                                var line=await read.ConfigureAwait(false);
                                if (line==null) throw new EndOfStreamException();
                                token.ThrowIfCancellationRequested();
                                if (line=="DXT1=" && Latest!=null) { }
                                else if (line.StartsWith("DXT1|",StringComparison.Ordinal) && line.Length<170 && line.Split('|').Length==9)
                                    Latest=line;
                                else continue;
                                p.StandardInput.WriteLine("P");
                                p.StandardInput.Flush();
                            }
                        } finally {
                            Latest=null;
                            try { p.StandardInput.Close(); if (!p.WaitForExit(600)) p.Kill(); } catch (InvalidOperationException) { }
                            log("SENSORS_STOPPED");
                        }
                    }
                } catch(Exception e) {
                    if(token.IsCancellationRequested || adb.IsProcessShutdownRequested) return;
                    log("SENSORS_RETRY "+e.GetType().Name);
                    try { await Task.Delay(15000,token).ConfigureAwait(false); } catch(OperationCanceledException) { return; }
                }
            }
        }

        internal static string Decode(string line)
        {
            var fields=line.Split('|');
            if(fields.Length!=9 || fields[0]!="DXT1") return "";
            var names=new[]{"level: ","scale: ","status: ","temperature: ","Thermal Status: ","DXTEMP cpu ","DXTEMP gpu ","DXTEMP ddr "};
            var result=new StringBuilder();
            for(int i=0;i<names.Length;i++) {
                int n;
                if(int.TryParse(fields[i+1],NumberStyles.Integer,CultureInfo.InvariantCulture,out n))
                    result.Append(names[i]).Append(n).Append('\n');
            }
            return result.ToString();
        }
    }
}
