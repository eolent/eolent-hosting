using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Link;

namespace EolentHosting.Operator.Tests;

/// <summary>The operator's calls to a Console that does not answer (T5, T13).</summary>
public sealed class ConsoleClientTests
{
    [Fact]
    public async Task T5_a_heartbeat_that_gets_no_answer_ends_at_its_own_deadline_and_is_a_wait_not_a_stop()
    {
        using var http = new HttpClient(new Hanging()) { BaseAddress = new Uri("http://console.test/"), Timeout = TimeSpan.FromMinutes(30) };
        var client = new ConsoleClient(http) { CallTimeout = TimeSpan.FromMilliseconds(100) };
        _ = await Assert.ThrowsAsync<ConsoleUnavailableException>(() => client.HeartbeatAsync(Guid.NewGuid(), new TaskHeartbeat(Guid.NewGuid()), default));
    }

    [Fact]
    public async Task T13_a_stop_of_the_process_is_still_a_cancellation_and_not_a_wait()
    {
        using var http = new HttpClient(new Hanging()) { BaseAddress = new Uri("http://console.test/"), Timeout = TimeSpan.FromMinutes(30) };
        var client = new ConsoleClient(http) { CallTimeout = TimeSpan.FromMinutes(5) };
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.HeartbeatAsync(Guid.NewGuid(), new TaskHeartbeat(Guid.NewGuid()), stop.Token));
    }

    private sealed class Hanging : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
