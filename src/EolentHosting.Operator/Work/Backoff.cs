using System;

namespace EolentHosting.Operator.Work;

/// <summary>The waits when the Console cannot be reached: 1, 2, 4 ... at most 30 seconds (PRD, T13).</summary>
public sealed class Backoff
{
    private readonly TimeSpan _first;
    private readonly TimeSpan _longest;
    private TimeSpan _next;

    /// <summary>Creates the waits of the PRD, or shorter ones for a test.</summary>
    public Backoff(TimeSpan? first = null, TimeSpan? longest = null)
    {
        _first = first ?? TimeSpan.FromSeconds(1);
        _longest = longest ?? TimeSpan.FromSeconds(30);
        _next = _first;
    }

    /// <summary>The wait now, and doubles the next one.</summary>
    public TimeSpan Next()
    {
        var now = _next;
        _next = TimeSpan.FromTicks(Math.Min(_next.Ticks * 2, _longest.Ticks));
        return now;
    }

    /// <summary>The Console answered: start again from the first.</summary>
    public void Reset() => _next = _first;
}
