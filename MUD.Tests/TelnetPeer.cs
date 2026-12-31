using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace MUD.Tests
{
    /// <summary>
    /// One raw TCP connection to a telnet port, as a player's client sees it: the text, and the telnet negotiation (IAC ...) kept apart from the text.
    /// Used by the telnet front end integration tests (docs/integration-tests/telnet-front-end.md).
    /// </summary>
    internal sealed class TelnetPeer : IDisposable
    {
        public const byte Iac = 255, Dont = 254, Do = 253, Wont = 252, Will = 251, Sb = 250, Se = 240;
        private readonly TcpClient _tcp = new TcpClient();
        private readonly List<byte> _raw = new List<byte>();
        private readonly StringBuilder _text = new StringBuilder();
        private readonly List<byte[]> _negotiation = new List<byte[]>();
        private readonly object _lock = new object();
        private readonly Thread _reader;
        private int _state; // 0 text, 1 after IAC, 2 after IAC verb (needs option), 3 inside SB
        private byte _verb;
        private readonly List<byte> _sb = new List<byte>();
        private bool _sbIac;
        public volatile bool Closed;

        public TelnetPeer(int port)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                try { _tcp.Connect(IPAddress.Loopback, port); break; }
                catch (SocketException) when (DateTime.UtcNow < end) { Thread.Sleep(30); }
            }
            _reader = new Thread(Read) { IsBackground = true };
            _reader.Start();
        }

        private void Read()
        {
            var buffer = new byte[4096];
            try
            {
                while (true)
                {
                    int n = _tcp.GetStream().Read(buffer, 0, buffer.Length);
                    if (n <= 0) { break; }
                    lock (_lock) { for (int i = 0; i < n; i++) { Feed(buffer[i]); } }
                }
            }
            catch (Exception) { }
            Closed = true;
        }

        private void Feed(byte b)
        {
            _raw.Add(b);
            switch (_state)
            {
                case 0:
                    if (b == Iac) { _state = 1; } else { _text.Append((char)b); }
                    break;
                case 1:
                    if (b == Iac) { _text.Append((char)255); _state = 0; }
                    else if (b == Sb) { _sb.Clear(); _sbIac = false; _state = 3; }
                    else { _verb = b; _state = 2; }
                    break;
                case 2:
                    _negotiation.Add(new[] { Iac, _verb, b });
                    _state = 0;
                    break;
                case 3:
                    if (_sbIac && b == Se) { _sb.RemoveAt(_sb.Count - 1); _negotiation.Add(new[] { Iac, Sb }.Concat(_sb).Concat(new[] { Iac, Se }).ToArray()); _state = 0; }
                    else { _sbIac = b == Iac; _sb.Add(b); }
                    break;
            }
        }

        public string Text { get { lock (_lock) { return _text.ToString(); } } }
        public byte[][] Negotiation { get { lock (_lock) { return _negotiation.ToArray(); } } }
        public int Mark { get { lock (_lock) { return _text.Length; } } }
        public string TextSince(int mark) { lock (_lock) { return _text.ToString(mark, _text.Length - mark); } }

        public bool WaitFor(string expected, int mark = 0, int milliseconds = 6000)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (DateTime.UtcNow < end)
            {
                if (TextSince(mark).Contains(expected)) { return true; }
                Thread.Sleep(15);
            }
            return TextSince(mark).Contains(expected);
        }

        public bool WaitClosed(int milliseconds = 6000)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (DateTime.UtcNow < end) { if (Closed) { return true; } Thread.Sleep(15); }
            return Closed;
        }

        public void SendRaw(params byte[] bytes) { _tcp.GetStream().Write(bytes, 0, bytes.Length); }
        public void SendText(string text) { SendRaw(Encoding.ASCII.GetBytes(text)); }
        public void Line(string line) { SendText(line + "\r\n"); }
        public void Dispose() { try { _tcp.Close(); } catch (Exception) { } }
    }
}
