using System;
using System.Collections.Generic;
using System.Threading;

namespace MUD.Core.Modules
{
    /// <summary>
    /// The one thread all process work runs on (describe, spawn, terminate): admin requests are queued and return at once, and the thread
    /// runs them, then looks at the watch (<c>tick</c>), then sleeps until the next tick or until it is woken. Never the game thread.
    /// Owned by <see cref="ModuleSupervisor"/>.
    /// </summary>
    internal sealed class SupervisorThread
    {
        private readonly TimeSpan _tickInterval;
        private readonly Action _tick;
        private readonly Action<string> _log;
        private readonly object _gate = new object();
        private readonly Queue<Action> _requests = new Queue<Action>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private Thread _thread;
        private volatile bool _stopRequested;

        public SupervisorThread(TimeSpan tickInterval, Action tick, Action<string> log)
        {
            _tickInterval = tickInterval;
            _tick = tick;
            _log = log;
        }

        public bool StopRequested { get { return _stopRequested; } }

        /// <summary>True from <see cref="Start"/> until <see cref="Stop"/>.</summary>
        public bool IsRunning { get { return _thread != null; } }

        public void Start()
        {
            if (_thread != null) { throw new InvalidOperationException("The module supervisor is already running."); }
            _thread = new Thread(run) { IsBackground = true, Name = "module-supervisor" };
            _thread.Start();
        }

        /// <summary>Stops the thread (waits up to 30 seconds for it). Safe to call twice.</summary>
        public void Stop()
        {
            _stopRequested = true;
            _wake.Set();
            Thread thread = _thread;
            if (thread != null && thread != Thread.CurrentThread) { thread.Join(TimeSpan.FromSeconds(30)); }
            _thread = null;
        }

        public void Enqueue(Action request)
        {
            lock (_gate) { _requests.Enqueue(request); }
            _wake.Set();
        }

        public void Wake()
        {
            _wake.Set();
        }

        private void run()
        {
            while (!_stopRequested)
            {
                try
                {
                    Action request;
                    while ((request = Dequeue()) != null && !_stopRequested) { request(); }
                    _tick();
                }
                catch (Exception ex)
                {
                    _log("Module supervisor error: " + ex);
                }
                _wake.WaitOne(_tickInterval);
            }
        }

        private Action Dequeue()
        {
            lock (_gate) { return _requests.Count == 0 ? null : _requests.Dequeue(); }
        }
    }
}
