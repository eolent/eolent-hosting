using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using EolentHosting.Applications.Api;
using EolentHosting.Applications.Contracts;

namespace EolentHosting.Applications.Tests;

/// <summary>The Console's half of the operator's work: the source of a build and the report, the tests being the operator (T9 to T12, A3, A6, A8).</summary>
[Collection("postgresql")]
public sealed class OperatorReportTests(PostgreSql database) : IAsyncLifetime
{
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private ApplicationsApiHost _host = null!;
    private HttpClient _admin = null!;
    private HttpClient _operator = null!;

    public Task InitializeAsync()
    {
        _host = database.Host();
        _admin = _host.Client(ApplicationsApiHost.AdminA, ApplicationsApiHost.TenantA);
        _operator = _host.Operator();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _admin.Dispose();
        _operator.Dispose();
        await _host.DisposeAsync();
        Directory.Delete(_host.Uploads, recursive: true);
        Assert.True(_host.Faults.Entries.Count == 0, string.Join(Environment.NewLine, _host.Faults.Entries));
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : ApplicationsApiHost.Json(body) };
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : await ApplicationsApiHost.ReadAsync(response));
    }

    private async Task<string> ApplicationAsync(string slug, HttpClient? client = null)
    {
        client ??= _admin;
        var (status, body) = await SendAsync(client, HttpMethod.Post, "/api/v1/applications", new { name = slug, slug });
        Assert.Equal(HttpStatusCode.Created, status);
        var path = "/api/v1/applications/" + body.GetProperty("id").GetString();
        foreach (var name in (await SendAsync(client, HttpMethod.Get, path + "/configuration")).Body.GetProperty("missing").EnumerateArray())
        {
            Assert.Equal(HttpStatusCode.Created, (await SendAsync(client, HttpMethod.Post, path + "/settings", new { name = name.GetString(), value = "https://idp.example.com" })).Status);
        }

        return path;
    }

    // Asks for a deployment of a new upload and claims the build of it; returns the archive as it was sent and the claim.
    private async Task<(byte[] Archive, JsonElement Claim)> BuildAsync(string path, string content = "one")
    {
        var archive = Archives.With(("note.txt", content));
        using var body = new ByteArrayContent(archive);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        using var response = await _admin.PostAsync(new Uri(path + "/uploads", UriKind.Relative), body);
        var upload = await ApplicationsApiHost.ReadAsync(response);
        Assert.True(response.IsSuccessStatusCode, upload.ToString());
        var (status, deployment) = await SendAsync(_admin, HttpMethod.Post, path + "/deployments", new { uploadId = upload.GetProperty("id").GetString() });
        Assert.True(status == HttpStatusCode.Created, deployment.ToString());
        var (claimed, claim) = await SendAsync(_operator, HttpMethod.Post, OperatorEndpoints.Root + "/tasks/claim", new { server = "main" });
        Assert.Equal(HttpStatusCode.OK, claimed);
        Assert.Equal(TaskKinds.Build, claim.GetProperty("kind").GetString());
        return (archive, claim);
    }

    private static string Id(JsonElement claim) => claim.GetProperty("taskId").GetString()!;

    private static string Token(JsonElement claim) => claim.GetProperty("claimToken").GetString()!;

    private Task<HttpResponseMessage> SourceAsync(string taskId, string? token, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{OperatorEndpoints.Root}/tasks/{taskId}/source", UriKind.Relative));
        if (token is not null)
        {
            request.Headers.Add(OperatorEndpoints.ClaimTokenHeader, token);
        }

        return (client ?? _operator).SendAsync(request);
    }

    private static object Report(object[] applications, DateTimeOffset? at = null, long total = 8_000_000_000, long free = 3_000_000_000, int limits = 1024)
        => new { server = "main", reportedAt = at ?? DateTimeOffset.Parse("2026-12-15T11:00:00Z", System.Globalization.CultureInfo.InvariantCulture), memoryTotalBytes = total, memoryFreeBytes = free, limitsMegabytes = limits, applications };

    private static object One(string slug, string state = "Running", long? database = 1000, long? keys = 10) => new { application = slug, state, databaseBytes = database, keyRingBytes = keys };

    private Task<(HttpStatusCode Status, JsonElement Body)> ReportAsync(object report, HttpClient? client = null)
        => SendAsync(client ?? _operator, HttpMethod.Post, OperatorEndpoints.Root + "/report", report);

    private async Task<JsonElement> GetAsync(string path, HttpClient? client = null)
    {
        var (status, body) = await SendAsync(client ?? _admin, HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    [Fact]
    public async Task T9_T11_the_source_of_a_running_build_comes_to_the_operator_that_claimed_it_with_its_checksum()
    {
        var path = await ApplicationAsync("tickets");
        var (archive, claim) = await BuildAsync(path);
        using var response = await SourceAsync(Id(claim), Token(claim));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(archive, body);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(body)), response.Headers.GetValues(OperatorEndpoints.ChecksumHeader).Single());
    }

    [Fact]
    public async Task T11_everything_else_is_not_found_and_does_not_say_why()
    {
        var path = await ApplicationAsync("tickets");
        var (_, claim) = await BuildAsync(path);
        var other = await ApplicationAsync("orders");
        var (_, otherClaim) = await BuildAsync(other, "two");
        foreach (var (task, token) in new (string, string?)[]
        {
            (Id(claim), Token(otherClaim)),
            (Id(claim), Guid.NewGuid().ToString()),
            (Id(claim), null),
            (Id(claim), "not-a-token"),
            (Guid.NewGuid().ToString(), Token(claim)),
            ("not-an-id", Token(claim)),
        })
        {
            using var response = await SourceAsync(task, token);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        // The right claim, but not the operator's credential.
        using var stranger = _host.Operator("another-credential-of-the-same-length-0123");
        using var refused = await SourceAsync(Id(claim), Token(claim), stranger);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        using var none = _host.Operator(null);
        using var nobody = await SourceAsync(Id(claim), Token(claim), none);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
    }

    [Fact]
    public async Task T9_the_source_is_given_only_while_the_build_runs_and_never_for_another_kind_of_task()
    {
        var path = await ApplicationAsync("tickets");
        var (_, claim) = await BuildAsync(path);
        var (reported, _) = await SendAsync(_operator, HttpMethod.Post, $"{OperatorEndpoints.Root}/tasks/{Id(claim)}/result", new { claimToken = Token(claim), outcome = "Succeeded", result = new { hostImageDigest = Digest, webImageDigest = (string?)null } });
        Assert.Equal(HttpStatusCode.NoContent, reported);
        using var after = await SourceAsync(Id(claim), Token(claim));
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);

        // The deployment that follows is a task of another kind, whatever its token.
        var (_, deploy) = await SendAsync(_operator, HttpMethod.Post, OperatorEndpoints.Root + "/tasks/claim", new { server = "main" });
        Assert.Equal(TaskKinds.Deploy, deploy.GetProperty("kind").GetString());
        using var wrongKind = await SourceAsync(Id(deploy), Token(deploy));
        Assert.Equal(HttpStatusCode.NotFound, wrongKind.StatusCode);
    }

    [Fact]
    public async Task T10_T12_A3_A8_a_report_sets_the_observed_state_and_the_sizes_of_an_application()
    {
        var path = await ApplicationAsync("tickets");
        Assert.Equal("None", (await GetAsync(path)).GetProperty("observedState").GetString());
        var (status, answer) = await ReportAsync(Report([One("tickets", "Running", 123_456, 789)]));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(answer.GetProperty("unknown").EnumerateArray());
        var application = await GetAsync(path);
        Assert.Equal(("Running", 123_456, 789), (application.GetProperty("observedState").GetString(), application.GetProperty("databaseBytes").GetInt64(), application.GetProperty("keyRingBytes").GetInt64()));
        Assert.Equal(DateTimeOffset.Parse("2026-12-15T11:00:00Z", System.Globalization.CultureInfo.InvariantCulture), application.GetProperty("observedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task A6_the_server_is_shown_with_its_memory_next_to_the_sum_of_the_limits_and_a_warning_when_they_are_more()
    {
        _ = await ApplicationAsync("tickets");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(_admin, HttpMethod.Get, "/api/v1/server")).Status);
        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(Report([One("tickets")], total: 2_000_000_000, free: 500_000_000, limits: 1024))).Status);
        var server = await GetAsync("/api/v1/server");
        Assert.Equal(("main", 2_000_000_000, 500_000_000, 1024, false), (server.GetProperty("server").GetString(), server.GetProperty("memoryTotalBytes").GetInt64(), server.GetProperty("memoryFreeBytes").GetInt64(), server.GetProperty("limitsMegabytes").GetInt32(), server.GetProperty("limitsExceedMemory").GetBoolean()));

        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(Report([One("tickets")], at: DateTimeOffset.Parse("2026-12-15T11:00:15Z", System.Globalization.CultureInfo.InvariantCulture), total: 2_000_000_000, free: 500_000_000, limits: 4096))).Status);
        Assert.True((await GetAsync("/api/v1/server")).GetProperty("limitsExceedMemory").GetBoolean());
    }

    [Fact]
    public async Task T15_A8_the_answer_names_the_databases_over_their_limit_and_those_at_eighty_percent()
    {
        foreach (var slug in new[] { "small", "near", "over", "fine" })
        {
            var (created, _) = await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = slug, slug, databaseMegabytes = 100 });
            Assert.Equal(HttpStatusCode.Created, created);
        }

        const long Mb = 1024 * 1024;
        var (status, answer) = await ReportAsync(Report([One("small", database: 10 * Mb), One("near", database: 80 * Mb), One("over", database: 101 * Mb), One("fine", database: 79 * Mb)]));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["over"], answer.GetProperty("readOnly").EnumerateArray().Select(static e => e.GetString()!).ToArray());
        Assert.Equal(["near"], answer.GetProperty("warning").EnumerateArray().Select(static e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task T15_a_raised_limit_takes_the_application_out_of_the_read_only_list_at_the_next_report()
    {
        const long Mb = 1024 * 1024;
        var (_, created) = await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "big", slug = "big", databaseMegabytes = 100 });
        var path = "/api/v1/applications/" + created.GetProperty("id").GetString();
        var (_, first) = await ReportAsync(Report([One("big", database: 150 * Mb)]));
        Assert.Single(first.GetProperty("readOnly").EnumerateArray());

        using var read = await _admin.GetAsync(new Uri(path, UriKind.Relative));
        using var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri(path, UriKind.Relative)) { Content = ApplicationsApiHost.Json(new { databaseMegabytes = 1000 }) };
        patch.Headers.TryAddWithoutValidation("If-Match", read.Headers.ETag!.ToString());
        using var changed = await _admin.SendAsync(patch);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        var (_, second) = await ReportAsync(Report([One("big", database: 150 * Mb)], _host.Clock.GetUtcNow().AddSeconds(15)));
        Assert.Empty(second.GetProperty("readOnly").EnumerateArray());
    }

    [Theory]
    [InlineData(99)]
    [InlineData(1_048_577)]
    public async Task A8_a_limit_outside_its_bounds_is_refused(int megabytes)
    {
        var (status, _) = await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "x", slug = "x", databaseMegabytes = megabytes });
        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task T12_an_unknown_application_is_named_and_ignored_and_the_rest_is_kept()
    {
        var path = await ApplicationAsync("tickets");
        var (status, answer) = await ReportAsync(Report([One("tickets", "Starting"), One("ghost"), One("another")]));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["ghost", "another"], answer.GetProperty("unknown").EnumerateArray().Select(static e => e.GetString()!).ToArray());
        Assert.Equal("Starting", (await GetAsync(path)).GetProperty("observedState").GetString());
        Assert.Equal(1, (await GetAsync("/api/v1/applications")).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task T12_a_report_that_is_not_newer_than_the_last_one_changes_nothing()
    {
        var path = await ApplicationAsync("tickets");
        var later = DateTimeOffset.Parse("2026-12-15T11:00:30Z", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(Report([One("tickets", "Running")], later))).Status);
        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(Report([One("tickets", "Stopped")], later.AddSeconds(-15)))).Status);
        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(Report([One("tickets", "Stopped")], later))).Status);
        Assert.Equal("Running", (await GetAsync(path)).GetProperty("observedState").GetString());
    }

    [Fact]
    public async Task T12_each_tenant_gets_the_state_of_its_own_application()
    {
        var a = await ApplicationAsync("tickets");
        using var adminB = _host.Client(ApplicationsApiHost.AdminB, ApplicationsApiHost.TenantB);
        var b = await ApplicationAsync("orders", adminB);
        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(Report([One("tickets", "Running"), One("orders", "Unhealthy")]))).Status);
        Assert.Equal("Running", (await GetAsync(a)).GetProperty("observedState").GetString());
        Assert.Equal("Unhealthy", (await GetAsync(b, adminB)).GetProperty("observedState").GetString());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(adminB, HttpMethod.Get, "/api/v1/server")).Status);
    }

    public static TheoryData<object> BadReports() => new()
    {
        new { server = "", reportedAt = "2026-12-15T11:00:00Z", memoryTotalBytes = 1, memoryFreeBytes = 1, limitsMegabytes = 1, applications = Array.Empty<object>() },
        new { server = "main", memoryTotalBytes = 1, memoryFreeBytes = 1, limitsMegabytes = 1, applications = Array.Empty<object>() },
        new { server = "main", reportedAt = "2026-12-15T11:00:00Z", memoryTotalBytes = -1, memoryFreeBytes = 0, limitsMegabytes = 1, applications = Array.Empty<object>() },
        new { server = "main", reportedAt = "2026-12-15T11:00:00Z", memoryTotalBytes = 100, memoryFreeBytes = 101, limitsMegabytes = 1, applications = Array.Empty<object>() },
        new { server = "main", reportedAt = "2026-12-15T11:00:00Z", memoryTotalBytes = 100, memoryFreeBytes = 1, limitsMegabytes = -5, applications = Array.Empty<object>() },
        Report([One("tickets", "Exploded")]),
        Report([One("tickets", "none-of-the-set")]),
        Report([One("Tickets")]),
        Report([One("tickets"), One("tickets")]),
        Report([One("tickets", database: -1)]),
        Report([One("tickets", keys: -1)]),
        Report([One("tickets")], at: DateTimeOffset.UtcNow.AddHours(1)),
        Report([new { application = "tickets" }]),
    };

    [Theory]
    [MemberData(nameof(BadReports))]
    public async Task T12_a_report_that_is_not_well_formed_is_refused_and_changes_nothing(object report)
    {
        var path = await ApplicationAsync("tickets");
        var (status, body) = await ReportAsync(report);
        Assert.Equal((HttpStatusCode.BadRequest, "Eolent.Validation"), (status, body.GetProperty("code").GetString()));
        Assert.Equal("None", (await GetAsync(path)).GetProperty("observedState").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(_admin, HttpMethod.Get, "/api/v1/server")).Status);
    }

    [Fact]
    public async Task T12_each_size_is_refused_at_its_own_field()
    {
        _ = await ApplicationAsync("tickets");
        var (_, database) = await ReportAsync(Report([One("tickets", database: -1)]));
        var (_, keys) = await ReportAsync(Report([One("tickets", keys: -1)]));
        Assert.Contains("/applications/0/databaseBytes", database.ToString(), StringComparison.Ordinal);
        Assert.Contains("/applications/0/keyRingBytes", keys.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T12_a_report_from_a_clock_that_is_a_little_ahead_is_taken_and_one_far_ahead_does_not_freeze_the_state()
    {
        var path = await ApplicationAsync("tickets");
        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(Report([One("tickets", "Running")], _host.Clock.GetUtcNow().AddMinutes(2)))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReportAsync(Report([One("tickets", "Stopped")], _host.Clock.GetUtcNow().AddDays(30)))).Status);
        Assert.Equal("Running", (await GetAsync(path)).GetProperty("observedState").GetString());
    }

    [Fact]
    public async Task T12_a_report_over_one_megabyte_is_refused()
    {
        // The test server does not enforce a limit of the request body; Kestrel does.
        await using var network = database.Host(network: true);
        using var client = network.Operator();
        using var content = new StringContent(JsonSerializer.Serialize(Report([One("tickets")])) + new string(' ', 1024 * 1024), System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri(OperatorEndpoints.Root + "/report", UriKind.Relative), content);
        Assert.True(response.StatusCode is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.BadRequest, response.StatusCode.ToString());
    }

    [Fact]
    public async Task T7_T12_the_report_needs_the_operators_credential()
    {
        using var stranger = _host.Operator("another-credential-of-the-same-length-0123");
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReportAsync(Report([One("tickets")]), stranger)).Status);
        using var none = _host.Operator(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReportAsync(Report([One("tickets")]), none)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(_admin, HttpMethod.Post, OperatorEndpoints.Root + "/report", Report([One("tickets")]))).Status);
    }
}
