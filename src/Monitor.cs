using System;
using System.IO;
using System.Threading;

namespace AiUsageTaskbar
{
    /// <summary>Keeps the latest usage of one source and decides when to ask again. Used from the UI thread; only Fetch runs elsewhere.</summary>
    public sealed class Monitor
    {
        readonly SynchronizationContext _ui;
        readonly Action _changed;
        DateTime _next = DateTime.MinValue, _lastTry = DateTime.MinValue, _credentialStamp;
        bool _busy;

        public IUsageSource Source { get; private set; }
        public Usage Usage { get; private set; }
        public string Error { get; private set; }

        public Monitor(IUsageSource source, Usage cached, SynchronizationContext ui, Action changed)
        {
            Source = source; Usage = cached; _ui = ui; _changed = changed;
            _credentialStamp = Stamp();
        }

        /// <summary>True when the numbers are too old to be trusted as current.</summary>
        public bool IsStale(DateTime nowUtc) { return Usage == null || nowUtc - Usage.FetchedAtUtc > Source.Interval + Source.Interval + TimeSpan.FromMinutes(1); }

        DateTime Stamp() { try { return File.GetLastWriteTimeUtc(Source.CredentialPath); } catch (Exception) { return DateTime.MinValue; } }

        public void Tick(DateTime nowUtc)
        {
            var stamp = Stamp();
            if (stamp != _credentialStamp) { _credentialStamp = stamp; if (Error != null) RefreshSoon(nowUtc); }
            if (!_busy && nowUtc >= _next) Start(nowUtc);
        }

        /// <summary>Asks early, but never within 15 seconds of the last request.</summary>
        public void RefreshSoon(DateTime nowUtc)
        {
            var at = _lastTry == DateTime.MinValue ? nowUtc : _lastTry.AddSeconds(15);
            if (at < _next) _next = at;
        }

        void Start(DateTime nowUtc)
        {
            _busy = true; _lastTry = nowUtc; _next = nowUtc + Source.Interval;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Usage u = null; string error = null; TimeSpan? wait = null;
                try { u = Source.Fetch(); }
                catch (UsageException e) { error = e.Message; wait = e.RetryAfter; }
                catch (Exception e) { error = "讀取失敗：" + e.GetType().Name; }
                _ui.Post(__ =>
                {
                    _busy = false;
                    Error = error;
                    if (u != null && (Usage == null || u.FetchedAtUtc >= Usage.FetchedAtUtc)) Usage = u;
                    if (wait.HasValue) _next = DateTime.UtcNow + wait.Value;
                    _changed();
                }, null);
            });
        }
    }
}
