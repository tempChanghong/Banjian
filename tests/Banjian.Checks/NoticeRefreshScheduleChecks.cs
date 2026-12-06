using Banjian.Core;

internal static class NoticeRefreshScheduleChecks
{
    private static readonly DateTimeOffset Start = new(2030, 11, 30, 8, 0, 0, TimeSpan.Zero);

    internal static void Run()
    {
        AutoRefreshAndSnapshotFollowMonotonicTime();
        ManualRefreshIgnoresBackwardWallClockJump();
        BackwardWallClockDoesNotExtendRateLimit();
        ForwardWallClockDoesNotShortenRateLimit();
    }

    private static void AutoRefreshAndSnapshotFollowMonotonicTime()
    {
        var clock = new JumpableTimeProvider(Start);
        var schedule = new NoticeRefreshSchedule(clock);
        long receivedAt = clock.GetTimestamp();
        schedule.Succeeded(TimeSpan.FromSeconds(15));
        clock.JumpWall(TimeSpan.FromMinutes(-10));

        Require(clock.GetUtcNow() == Start.AddMinutes(-10) && schedule.CanRefresh && !schedule.IsDue(),
            "a backward wall-clock jump leaves the non-rate-limited auto-refresh schedule on monotonic time");

        clock.Advance(TimeSpan.FromSeconds(15));
        Require(schedule.IsDue(),
            "auto-refresh becomes due after 15 seconds of monotonic time even when the wall clock moved back 10 minutes");

        clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(16));
        Require(!schedule.HasElapsed(receivedAt, TimeSpan.FromMinutes(5)),
            "the five-minute snapshot lifetime is not shortened or lengthened by the wall-clock jump");
        clock.Advance(TimeSpan.FromSeconds(1));
        Require(schedule.HasElapsed(receivedAt, TimeSpan.FromMinutes(5)),
            "the five-minute snapshot lifetime expires exactly on monotonic time");
    }

    private static void ManualRefreshIgnoresBackwardWallClockJump()
    {
        var clock = new JumpableTimeProvider(Start);
        var schedule = new NoticeRefreshSchedule(clock);
        schedule.Succeeded(TimeSpan.FromSeconds(15));
        clock.JumpWall(TimeSpan.FromMinutes(-10));

        Require(schedule.CanRefresh && !schedule.RateLimited,
            "a non-rate-limited manual refresh stays enabled across a backward wall-clock jump");
    }

    private static void BackwardWallClockDoesNotExtendRateLimit()
    {
        var clock = new JumpableTimeProvider(Start);
        var schedule = new NoticeRefreshSchedule(clock);
        schedule.Failed(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60), rateLimited: true);
        clock.JumpWall(TimeSpan.FromMinutes(-10));

        clock.Advance(TimeSpan.FromSeconds(59));
        Require(schedule.RateLimited && !schedule.IsDue() && !schedule.CanRefresh,
            "a 429 Retry-After of 60 seconds keeps auto and manual refresh blocked after 59 real seconds despite a backward wall-clock jump");

        clock.Advance(TimeSpan.FromSeconds(1));
        Require(schedule.IsDue() && schedule.CanRefresh,
            "the 429 cooldown ends after 60 monotonic seconds even when the wall clock jumped backward 10 minutes");
    }

    private static void ForwardWallClockDoesNotShortenRateLimit()
    {
        var clock = new JumpableTimeProvider(Start);
        var schedule = new NoticeRefreshSchedule(clock);
        schedule.Failed(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60), rateLimited: true);
        clock.JumpWall(TimeSpan.FromMinutes(10));

        Require(schedule.RateLimited && !schedule.IsDue() && !schedule.CanRefresh,
            "a forward wall-clock jump of 10 minutes does not let auto or manual refresh skip a 60-second 429 cooldown");

        clock.Advance(TimeSpan.FromSeconds(60));
        Require(schedule.IsDue() && schedule.CanRefresh,
            "after 60 real monotonic seconds both auto and manual refresh unblock cleanly");
        schedule.Succeeded(TimeSpan.FromSeconds(15));
        Require(!schedule.RateLimited && !schedule.IsDue(),
            "a successful read clears the rate limit and schedules the next monotonic refresh");
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }

    private sealed class JumpableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override long GetTimestamp() => _timestamp;

        public void JumpWall(TimeSpan offset) => utcNow += offset;

        public void Advance(TimeSpan elapsed)
        {
            utcNow += elapsed;
            _timestamp += elapsed.Ticks;
        }
    }
}
