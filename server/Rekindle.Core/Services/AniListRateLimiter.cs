namespace Rekindle.Core.Services;

/// <summary>
/// The server's one budget of AniList requests, shared by metadata scraping
/// and account sync: AniList limits by the caller's address, so both count
/// against the same limit. 30 a minute is AniList's lowered limit; it allows
/// 90 normally.
/// </summary>
public sealed class AniListRateLimiter(int maxRequests = 30, TimeSpan? window = null, TimeProvider? time = null)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromMinutes(1);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Queue<DateTimeOffset> _timestamps = new();
    private readonly object _lock = new();
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    /// Takes a request from the budget if one is free now.
    public bool TryAcquire() => TryAcquire(out _);

    /// Waits until a request is free, then takes it. For background work,
    /// which can wait its turn; a person waiting on a reply should use
    /// <see cref="TryAcquire()"/> instead.
    public async Task WaitAsync(CancellationToken ct = default)
    {
        while (!TryAcquire(out var wait))
            await Task.Delay(wait, _time, ct);
    }

    /// Stops all requests until <paramref name="until"/>, as when AniList
    /// answers 429 with a Retry-After.
    public void PauseUntil(DateTimeOffset until)
    {
        lock (_lock)
        {
            if (until > _pausedUntil)
                _pausedUntil = until;
        }
    }

    private bool TryAcquire(out TimeSpan wait)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            if (now < _pausedUntil)
            {
                wait = _pausedUntil - now;
                return false;
            }

            while (_timestamps.Count > 0 && now - _timestamps.Peek() >= _window)
                _timestamps.Dequeue();

            if (_timestamps.Count >= maxRequests)
            {
                wait = _timestamps.Peek() + _window - now;
                if (wait < TimeSpan.FromMilliseconds(50))
                    wait = TimeSpan.FromMilliseconds(50);
                return false;
            }

            _timestamps.Enqueue(now);
            wait = TimeSpan.Zero;
            return true;
        }
    }
}
