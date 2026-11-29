using System;

namespace CryptPouch.App.Services
{
    /// <summary>
    /// UI progress that drops intermediate reports instead of posting one
    /// Blazor render for every 1 MiB chunk. A large file can otherwise post
    /// thousands of dispatches and make the whole window feel sticky.
    /// </summary>
    public sealed class UiProgress : IProgress<ProgressInfo>
    {
        private readonly IProgress<ProgressInfo> _inner;
        private readonly long _minIntervalMs;
        private readonly object _gate = new();
        private long _lastReport;
        private double _lastFraction = -1;
        private string _lastStage = "";

        public UiProgress(Action<ProgressInfo> handler, int minIntervalMs = 90)
        {
            _inner = new Progress<ProgressInfo>(handler);
            _minIntervalMs = minIntervalMs;
            _lastReport = Environment.TickCount64 - minIntervalMs;
        }

        public void Report(ProgressInfo value)
        {
            bool send;
            lock (_gate)
            {
                var now = Environment.TickCount64;
                var stageChanged = value.Stage != _lastStage;
                var finished = value.Fraction >= 1;
                var significant = _lastFraction < 0 || value.Fraction - _lastFraction >= 0.02;
                send = finished || stageChanged || significant || now - _lastReport >= _minIntervalMs;
                if (send)
                {
                    _lastReport = now;
                    _lastFraction = value.Fraction;
                    _lastStage = value.Stage;
                }
            }

            if (send)
                _inner.Report(value);
        }
    }
}
