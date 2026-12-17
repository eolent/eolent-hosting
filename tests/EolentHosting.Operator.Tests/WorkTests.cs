using System;
using System.Collections.Generic;
using System.Linq;
using EolentHosting.Operator.Work;

namespace EolentHosting.Operator.Tests;

/// <summary>The small parts of the process (T13, T14).</summary>
public sealed class WorkTests
{
    [Fact]
    public void T13_the_waits_double_up_to_thirty_seconds_and_start_again_when_the_console_answered()
    {
        var backoff = new Backoff();
        Assert.Equal([1, 2, 4, 8, 16, 30, 30], [.. Enumerable.Range(0, 7).Select(_ => (int)backoff.Next().TotalSeconds)]);
        backoff.Reset();
        Assert.Equal(1, (int)backoff.Next().TotalSeconds);
    }

    [Fact]
    public void T14_every_value_of_a_secret_is_replaced_by_its_name_the_longest_first()
    {
        var scrubber = new Scrubber(new Dictionary<string, string> { ["SHORT"] = "abc", ["LONG"] = "abcdef", ["EMPTY"] = string.Empty });
        Assert.Equal("x <LONG> y <SHORT> z <LONG>", scrubber.Clean("x abcdef y abc z abcdef"));
        Assert.Null(scrubber.Clean(null));
        Assert.Equal("nothing here", new Scrubber(null).Clean("nothing here"));
    }

    [Fact]
    public void T14_only_the_end_of_a_long_log_is_kept()
    {
        var text = new string('a', Scrubber.MaxLogLength) + "THE END";
        var cleaned = new Scrubber(null).Clean(text)!;
        Assert.Equal(Scrubber.MaxLogLength, cleaned.Length);
        Assert.EndsWith("THE END", cleaned, StringComparison.Ordinal);
    }
}
