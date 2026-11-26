using System.Collections.Concurrent;

namespace AcademicPerformance.Application.Services;

/// <summary>
/// Counts failed logins per username across all circuits. Registered as Singleton: AppState is per tab,
/// so a per-circuit counter could be reset just by opening a new tab. After <see cref="MaxFailures"/>
/// failures the username is locked for <see cref="LockoutDuration"/>. Unknown usernames are tracked the
/// same way, so a lockout never reveals whether an account exists.
/// </summary>
public class LoginThrottle
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);

    // Bounds memory when someone sprays many different usernames.
    private const int PruneThreshold = 10_000;

    private sealed record Entry(int Failures, DateTimeOffset LastFailure, DateTimeOffset? LockedUntil);

    private readonly int _maxFailures;
    // Also the window: failures further apart than this don't add up to a lockout.
    private readonly TimeSpan _lockout;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public LoginThrottle(TimeProvider? clock = null) : this(MaxFailures, LockoutDuration, clock) { }

    public LoginThrottle(int maxFailures, TimeSpan lockout, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFailures, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lockout, TimeSpan.Zero);
        _maxFailures = maxFailures;
        _lockout = lockout;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Time left on the username's lockout, or null when it may try to log in.</summary>
    public TimeSpan? LockoutRemaining(string username)
    {
        if (_entries.TryGetValue(Key(username), out var e) && e.LockedUntil is { } until)
        {
            var left = until - _clock.GetUtcNow();
            if (left > TimeSpan.Zero) return left;
        }
        return null;
    }

    public void RegisterFailure(string username)
    {
        var now = _clock.GetUtcNow();
        if (_entries.Count > PruneThreshold) Prune(now);
        _entries.AddOrUpdate(Key(username),
            _ => new Entry(1, now, null),
            (_, e) =>
            {
                // An expired lockout or an old streak starts counting from zero again.
                bool stale = e.LockedUntil <= now || now - e.LastFailure > _lockout;
                int failures = stale ? 1 : e.Failures + 1;
                return new Entry(failures, now, failures >= _maxFailures ? now + _lockout : null);
            });
    }

    public void Reset(string username) => _entries.TryRemove(Key(username), out _);

    private void Prune(DateTimeOffset now)
    {
        foreach (var (key, e) in _entries)
            if ((e.LockedUntil ?? e.LastFailure + _lockout) < now) _entries.TryRemove(key, out _);
    }

    private static string Key(string username) => username.Trim();
}

/// <summary>
/// Failed logins per client (IP address), whatever usernames it tries, so one password can't be sprayed across many
/// accounts. Same rules as <see cref="LoginThrottle"/> with its own limits; a separate type so DI can hold both.
/// </summary>
public sealed class ClientLoginThrottle(int maxFailures, TimeSpan lockout, TimeProvider? clock = null)
    : LoginThrottle(maxFailures, lockout, clock);
