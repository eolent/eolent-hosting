using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Login.Zitadel;

namespace EolentHosting.Login.Tests;

/// <summary>The HTTP client of the identity provider: what is "refused" and what is "unavailable".</summary>
public sealed class ZitadelApiTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private static ZitadelApi Api(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        => new(new HttpClient(new Handler(send)) { BaseAddress = new Uri("http://zitadel.test") });

    [Fact]
    public async Task A_provider_that_hangs_is_unavailable_and_the_callers_cancellation_still_cancels()
    {
        var hung = Api((_, _) => throw new TaskCanceledException("the client's timeout"));
        await Assert.ThrowsAsync<ZitadelUnavailableException>(() => hung.CreateSessionAsync("a@example.test", default));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var api = Api((_, token) => Task.FromException<HttpResponseMessage>(new TaskCanceledException("x", null, token)));
        await Assert.ThrowsAsync<TaskCanceledException>(() => api.CreateSessionAsync("a@example.test", cancelled.Token));
    }

    [Fact]
    public async Task A_server_error_and_a_dropped_connection_are_unavailable_and_a_refusal_is_null()
    {
        await Assert.ThrowsAsync<ZitadelUnavailableException>(() => Api((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway))).CreateSessionAsync("a@example.test", default));
        await Assert.ThrowsAsync<ZitadelUnavailableException>(() => Api((_, _) => throw new HttpRequestException("down")).CreateSessionAsync("a@example.test", default));
        Assert.Null(await Api((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))).CreateSessionAsync("a@example.test", default));
    }
}
