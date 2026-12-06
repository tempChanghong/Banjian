namespace Banjian.Core;

/// <summary>
/// Tracks notice refresh deadlines on the monotonic clock. Wall-clock changes must never move a
/// scheduled read or shorten a 429 cooldown.
/// </summary>
public sealed class NoticeRefreshSchedule(TimeProvider clock)
{
    private long _nextReadAt;
    private bool _rateLimited;

    public bool RateLimited => _rateLimited;

    public void Reset()
    {
        _nextReadAt = clock.GetTimestamp();
    }

    public void Schedule(TimeSpan delay)
    {
        long frequency = clock.TimestampFrequency > 0 ? clock.TimestampFrequency : TimeSpan.TicksPerSecond;
        double ticks = Math.Max(0, delay.TotalSeconds) * frequency;
        long offset = ticks >= long.MaxValue ? long.MaxValue : (long)Math.Ceiling(ticks);
        long now = clock.GetTimestamp();
        _nextReadAt = now > long.MaxValue - offset ? long.MaxValue : now + offset;
    }

    public bool IsDue() => clock.GetElapsedTime(_nextReadAt) >= TimeSpan.Zero;

    public bool CanRefresh => !_rateLimited || IsDue();

    public void Succeeded(TimeSpan delay)
    {
        _rateLimited = false;
        Schedule(delay);
    }

    public void Failed(TimeSpan backoff, TimeSpan? retryAfter, bool rateLimited)
    {
        _rateLimited = rateLimited;
        Schedule(retryAfter is { } retry && retry > backoff ? retry : backoff);
    }

    public void ClearRateLimit()
    {
        _rateLimited = false;
    }

    public bool HasElapsed(long since, TimeSpan duration) => clock.GetElapsedTime(since) >= duration;
}
