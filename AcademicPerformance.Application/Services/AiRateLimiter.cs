using AcademicPerformance.Domain.Interfaces;

namespace AcademicPerformance.Application.Services;

/// <summary>
/// Sliding-window cap on AI requests per user (cost control). Registered as Singleton so the count is shared by
/// all of a user's tabs/circuits. Keys are user ids, so memory is bounded by the number of accounts.
/// </summary>
public class AiRateLimiter : IAiRateLimiter
{
    private readonly int _maxRequests;
    private readonly TimeSpan _window;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, Queue<DateTimeOffset>> _requests = new();

    public AiRateLimiter(int maxRequests, TimeSpan window, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRequests, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        _maxRequests = maxRequests;
        _window = window;
        _clock = clock ?? TimeProvider.System;
    }

    public bool TryAcquire(string userKey, out TimeSpan retryAfter)
    {
        var now = _clock.GetUtcNow();
        lock (_requests)
        {
            if (!_requests.TryGetValue(userKey, out var times)) _requests[userKey] = times = new();
            while (times.Count > 0 && now - times.Peek() >= _window) times.Dequeue();

            if (times.Count >= _maxRequests)
            {
                retryAfter = times.Peek() + _window - now;   // when the oldest request leaves the window
                return false;
            }
            times.Enqueue(now);
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }
}
