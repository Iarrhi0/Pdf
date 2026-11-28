using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace EpisodeSearchVideo.Services;

/// <summary>Limiteur global (seau à jetons) partagé par tous les téléchargements.</summary>
public sealed class BandwidthLimiter
{
    private readonly object _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _tokens;
    private double _lastSeconds;
    private long _bytesPerSecond;

    public long BytesPerSecond
    {
        get => Interlocked.Read(ref _bytesPerSecond);
        set { Interlocked.Exchange(ref _bytesPerSecond, Math.Max(0, value)); lock (_lock) _tokens = 0; }
    }

    public async Task ConsumeAsync(int bytes, CancellationToken token)
    {
        while (true)
        {
            long rate = BytesPerSecond;
            if (rate <= 0 || bytes <= 0) return;
            double wait;
            lock (_lock)
            {
                double now = _clock.Elapsed.TotalSeconds;
                _tokens = Math.Min(rate, _tokens + (now - _lastSeconds) * rate);
                _lastSeconds = now;
                if (_tokens >= bytes || _tokens >= rate) { _tokens -= bytes; return; }
                wait = (bytes - _tokens) / rate;
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 0.01, 1.0)), token);
        }
    }
}
