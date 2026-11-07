using AcademicPerformance.Application.Services;
using FluentAssertions;

namespace AcademicPerformance.Tests;

public class AiRateLimiterTests
{
    private readonly TestClock _clock = new();
    private readonly AiRateLimiter _limiter;

    public AiRateLimiterTests() => _limiter = new AiRateLimiter(3, TimeSpan.FromMinutes(10), _clock);

    private void Use(string user, int times)
    {
        for (int i = 0; i < times; i++) _limiter.TryAcquire(user, out _).Should().BeTrue($"request {i + 1} is within the limit");
    }

    [Fact]
    public void TryAcquire_UpToTheLimit_Succeeds()
    {
        Use("7", 3);
    }

    [Fact]
    public void TryAcquire_OverTheLimit_IsBlockedWithTimeUntilTheOldestRequestExpires()
    {
        Use("7", 1);
        _clock.Advance(TimeSpan.FromMinutes(4));
        Use("7", 2);

        _limiter.TryAcquire("7", out var wait).Should().BeFalse();
        wait.Should().Be(TimeSpan.FromMinutes(6));
    }

    [Fact]
    public void TryAcquire_AfterTheWindowPasses_IsAllowedAgain()
    {
        Use("7", 3);
        _clock.Advance(TimeSpan.FromMinutes(10));

        _limiter.TryAcquire("7", out _).Should().BeTrue();
    }

    [Fact]
    public void TryAcquire_BlockedRequests_DoNotExtendTheWait()
    {
        Use("7", 3);
        _limiter.TryAcquire("7", out _).Should().BeFalse();
        _clock.Advance(TimeSpan.FromMinutes(10));

        Use("7", 3);
    }

    [Fact]
    public void TryAcquire_LimitIsPerUser()
    {
        Use("7", 3);
        _limiter.TryAcquire("7", out _).Should().BeFalse();

        Use("8", 3);
    }
}
