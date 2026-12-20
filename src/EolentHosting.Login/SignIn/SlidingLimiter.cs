using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace EolentHosting.Login.SignIn;

/// <summary>A count of events per key in a sliding window, kept in memory (one instance of the page). The keys are hashes made by the caller; nothing is written anywhere.</summary>
public sealed class SlidingLimiter(int limit, TimeSpan window, TimeProvider time)
{
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _events = new();
    private long _lastSweep;

    /// <summary>Counts one event for <paramref name="key"/>; false when the limit is already reached (the event is not counted then).</summary>
    public bool TryAcquire(string key)
    {
        var now = time.GetUtcNow();
        Sweep(now);
        var queue = _events.GetOrAdd(key, static _ => new Queue<DateTimeOffset>());
        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() >= window)
            {
                queue.Dequeue();
            }

            if (queue.Count >= limit)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }

    // Empty keys are dropped now and then so that the memory does not grow with the number of addresses seen.
    private void Sweep(DateTimeOffset now)
    {
        var ticks = now.UtcTicks;
        if (ticks - System.Threading.Interlocked.Read(ref _lastSweep) < window.Ticks)
        {
            return;
        }

        System.Threading.Interlocked.Exchange(ref _lastSweep, ticks);
        foreach (var key in _events.Keys.ToList())
        {
            if (_events.TryGetValue(key, out var queue))
            {
                lock (queue)
                {
                    if (queue.All(e => now - e >= window))
                    {
                        queue.Clear();
                        _events.TryRemove(key, out _);
                    }
                }
            }
        }
    }
}
