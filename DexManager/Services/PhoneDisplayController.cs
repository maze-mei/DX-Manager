using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DexManager.Services
{
    // One authenticated, serial-scoped channel per physical phone. No ADB work runs in a key hook.
    internal sealed class PhoneDisplayController : IDisposable
    {
        private readonly TcpClient _client;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private readonly string _token;
        private readonly object _sync = new object();
        private readonly AutoResetEvent _changed = new AutoResetEvent(false);
        private readonly Thread _thread;
        private bool _closed, _hidden;
        private long _version, _sentVersion;
        private TaskCompletionSource<bool> _pending;
        private string _lastState;
        internal event Action<PhoneDisplayController> Disconnected;
        internal event Action<PhoneDisplayController> ScreenShown;
        internal string LastState { get { lock (_sync) return _lastState ?? string.Empty; } }

        internal PhoneDisplayController(int port, string token, string nativeToken)
        {
            NativeDexProtocol.ValidateToken(nativeToken);
            _token = token;
            _client = new TcpClient { NoDelay = true, ReceiveTimeout = 2500, SendTimeout = 2500 };
            try
            {
                var connect = _client.ConnectAsync("127.0.0.1", port);
                if (!connect.Wait(3000)) throw new IOException("Phone curtain connection timed out.");
                connect.GetAwaiter().GetResult();
                _reader = new StreamReader(_client.GetStream(), Encoding.ASCII, false, 512, true);
                _writer = new StreamWriter(_client.GetStream(), Encoding.ASCII, 512, true) { AutoFlush = true, NewLine = "\n" };
                _writer.WriteLine(Prefix + "ATTACH|" + nativeToken);
                if (ReadLine() != Prefix + "READY|3") throw new IOException("Unexpected phone curtain owner or unsupported curtain protocol.");
                _thread = new Thread(Pump) { IsBackground = true, Name = "DXM phone curtain control" };
                _thread.Start();
            }
            catch { _client.Close(); throw; }
        }
        private string Prefix { get { return "DXSC1|" + _token + "|"; } }
        private string ReadLine()
        {
            var result = new StringBuilder(); int c;
            while ((c = _reader.Read()) != -1)
            {
                if (c == '\n') return result.ToString().TrimEnd('\r');
                if (result.Length >= 512) throw new IOException("Oversized phone curtain response.");
                result.Append((char)c);
            }
            throw new EndOfStreamException("Phone curtain controller disconnected.");
        }
        internal Task<bool> SetHidden(bool hidden)
        {
            lock (_sync)
            {
                if (_closed) return Task.FromResult(false);
                if (_pending != null) _pending.TrySetResult(false);
                _hidden = hidden; _version++;
                _pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _changed.Set(); return _pending.Task;
            }
        }
        private void Pump()
        {
            try
            {
                while (true)
                {
                    long version; bool hidden; TaskCompletionSource<bool> pending;
                    lock (_sync)
                    {
                        if (_closed) return;
                        version = _version; hidden = _hidden; pending = _pending;
                    }
                    if (version != _sentVersion)
                    {
                        _writer.WriteLine(Prefix + "SET|" + version + "|" + (hidden ? "HIDE" : "SHOW"));
                        var response = ReadLine();
                        var acknowledgement = Prefix + "ACK|" + version + "|";
                        if (!response.StartsWith(acknowledgement, StringComparison.Ordinal))
                            throw new IOException("Unexpected phone curtain acknowledgement.");
                        var fields = response.Substring(acknowledgement.Length).Split(new[] { '|' }, 2);
                        var state = fields.Length == 2 ? fields[1] : string.Empty;
                        var details = state.Split(';');
                        var success = fields[0] == (hidden ? "HIDDEN" : "SHOWN") &&
                            (!hidden || (Array.IndexOf(details, "overlay=true") >= 0 && Array.IndexOf(details, "touchSinkSubmitted=true") >= 0));
                        if (fields[0] != "HIDDEN" && fields[0] != "SHOWN" && fields[0] != "UNSUPPORTED")
                            throw new IOException("Invalid phone curtain state.");
                        lock (_sync) _lastState = state;
                        _sentVersion = version;
                        if (pending != null) pending.TrySetResult(success);
                    }
                    else
                    {
                        _writer.WriteLine(Prefix + "PING");
                        var response = ReadLine();
                        if (response != Prefix + "PONG|HIDDEN" && response != Prefix + "PONG|SHOWN")
                            throw new IOException("Phone curtain heartbeat failed.");
                        if (hidden && response == Prefix + "PONG|SHOWN")
                        {
                            bool current;
                            lock (_sync)
                            {
                                current = _version == version && !_closed;
                                if (current) { _hidden = false; _lastState = "overlay=false;releasedByPhone=true"; }
                            }
                            if (current) { var handler = ScreenShown; if (handler != null) handler(this); }
                        }
                    }
                    _changed.WaitOne(500);
                }
            }
            catch (Exception) { }
            finally
            {
                bool unexpected;
                lock (_sync)
                {
                    unexpected = !_closed; _closed = true;
                    if (_pending != null) _pending.TrySetResult(false);
                }
                _client.Close();
                if (unexpected) { var handler = Disconnected; if (handler != null) handler(this); }
                _changed.Dispose();
            }
        }
        public void Dispose()
        {
            lock (_sync)
            {
                if (_closed) return;
                _closed = true;
                if (_pending != null) _pending.TrySetResult(false);
                _changed.Set(); _client.Close();
            }
        }
    }
}
