using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Settings;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Application.Uploads;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EolentHosting.Applications.Tests;

/// <summary>Uploads over HTTP on PostgreSQL and a real folder (U1, U2, U4, U5, U8).</summary>
[Collection("postgresql")]
public sealed class UploadsApiTests(PostgreSql database) : IAsyncLifetime
{
    private ApplicationsApiHost _host = null!;
    private HttpClient _admin = null!;
    private string _path = string.Empty;

    public async Task InitializeAsync()
    {
        _host = database.Host(network: true);
        _admin = _host.Client(ApplicationsApiHost.AdminA, ApplicationsApiHost.TenantA);
        _path = await ApplicationAsync("tickets");
    }

    public async Task DisposeAsync()
    {
        _admin.Dispose();
        await _host.DisposeAsync();
        Directory.Delete(_host.Uploads, recursive: true);
    }

    private async Task<string> ApplicationAsync(string slug)
    {
        using var response = await _admin.PostAsync(new Uri("/api/v1/applications", UriKind.Relative), ApplicationsApiHost.Json(new { name = "Tickets", slug }));
        return "/api/v1/applications/" + (await ApplicationsApiHost.ReadAsync(response)).GetProperty("id").GetString() + "/uploads";
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> UploadAsync(HttpContent content, string? path = null)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        using (content)
        {
            using var response = await _admin.PostAsync(new Uri(path ?? _path, UriKind.Relative), content);
            return (response.StatusCode, await ApplicationsApiHost.ReadAsync(response));
        }
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> UploadAsync(byte[] archive, string? path = null) => UploadAsync(new ByteArrayContent(archive), path);

    private Task<int> SetAsync(string setting, int value) => _host.InTenantAsync(ApplicationsApiHost.TenantA, async services =>
    {
        await services.GetRequiredService<ISettings>().SetAsync(setting, SettingLevel.Tenant, value, new SettingContext(ApplicationsApiHost.TenantA, null));
        return 0;
    });

    private string[] Files() => Directory.GetFiles(_host.Uploads, "*", SearchOption.AllDirectories);

    private async Task<long> RowsAsync()
    {
        await using var connection = new NpgsqlConnection(_host.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select count(*) from applications_uploads", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task RefusedAsync(HttpStatusCode status, string code, (HttpStatusCode Status, JsonElement Body) answer)
    {
        Assert.Equal((status, code), (answer.Status, answer.Body.GetProperty("code").GetString()));
        Assert.Empty(Files());
        Assert.Equal(0, await RowsAsync());
    }

    [Fact]
    public async Task U1_an_upload_is_kept_as_it_came()
    {
        var archive = Archives.With(("Dockerfile", "FROM x"));
        var (status, body) = await UploadAsync(archive);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal((Convert.ToHexStringLower(SHA256.HashData(archive)), archive.Length), (body.GetProperty("sha256").GetString(), body.GetProperty("bytes").GetInt32()));
        Assert.Equal("Dockerfile", Assert.Single(body.GetProperty("unusedFiles").EnumerateArray()).GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("deletedAt").ValueKind);
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal([Path.Combine(_host.Uploads, id.ToString("N") + ".tar.gz")], Files());
        Assert.Equal(archive, await File.ReadAllBytesAsync(Files()[0]));

        using var read = await _admin.GetAsync(new Uri($"{_path}/{id}", UriKind.Relative));
        Assert.Equal(body.ToString(), (await ApplicationsApiHost.ReadAsync(read)).ToString());
        using var elsewhere = await _admin.GetAsync(new Uri($"{await ApplicationAsync("other")}/{id}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
    }

    [Fact]
    public async Task U2_the_answer_to_an_unsupported_version_or_kind_says_which_values_it_is_about()
    {
        var (status, body) = await UploadAsync(Archives.With(("eolent.json", Archives.Manifest(version: "0.1.0"))));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        var detail = body.GetProperty("detail").GetString()!;
        Assert.Contains("\"0.1.0\"", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("{", detail, StringComparison.Ordinal);

        (status, body) = await UploadAsync(Archives.With(("eolent.json", Archives.Manifest(stack: "kotlin"))));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        detail = body.GetProperty("detail").GetString()!;
        Assert.Contains("\"kotlin\"", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("{", detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task U1_an_archive_above_the_web_servers_usual_limit_is_accepted()
    {
        var archive = Archives.With(("noise.bin", Convert.ToHexString(RandomNumberGenerator.GetBytes(35_000_000))));
        Assert.True(archive.Length > 31_000_000);
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(archive)).Status);
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(new Unsized(archive))).Status);
    }

    [Fact]
    public async Task U1_only_who_may_deploy_may_upload()
    {
        using var reader = _host.Client(ApplicationsApiHost.ReaderA, ApplicationsApiHost.TenantA);
        using var content = new ByteArrayContent(Archives.With());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        using var response = await reader.PostAsync(new Uri(_path, UriKind.Relative), content);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(Files());
    }

    [Fact]
    public async Task U1_a_larger_archive_is_refused_whether_it_says_its_size_or_not()
    {
        await SetAsync(InstallationSettings.MaxUploadMegabytes, 1);
        var large = Archives.With(("noise.bin", Convert.ToHexString(RandomNumberGenerator.GetBytes(1_500_000))));
        Assert.True(large.Length > 1024 * 1024);
        await RefusedAsync(HttpStatusCode.RequestEntityTooLarge, UploadErrors.TooLarge, await UploadAsync(large));
        await RefusedAsync(HttpStatusCode.RequestEntityTooLarge, UploadErrors.TooLarge, await UploadAsync(new Unsized(large)));
    }

    [Fact]
    public async Task U2_U4_a_refused_archive_leaves_no_file_and_no_row_and_the_answer_says_what_to_do()
    {
        await SetAsync(InstallationSettings.MaxUnpackedMegabytes, 1);
        await RefusedAsync(HttpStatusCode.RequestEntityTooLarge, UploadErrors.UnpackedTooLarge, await UploadAsync(Archives.Then(Archives.Entry("zeros", new byte[3_000_000]))));
        await RefusedAsync(HttpStatusCode.BadRequest, UploadErrors.UnsafePath, await UploadAsync(Archives.Then(Archives.Entry("../../outside", "x"))));
        await RefusedAsync(HttpStatusCode.BadRequest, UploadErrors.NotAFile, await UploadAsync(Archives.Then(Archives.Entry("link", type: '2'))));
        await RefusedAsync(HttpStatusCode.BadRequest, UploadErrors.NotAnArchive, await UploadAsync([]));
        var secret = await UploadAsync(Archives.With((".env", "PASSWORD=plain-value-91")));
        await RefusedAsync(HttpStatusCode.BadRequest, UploadErrors.SecretFiles, secret);
        Assert.Contains(".env", secret.Body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("plain-value-91", secret.Body.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task U5_the_same_content_is_kept_once_per_application_also_when_it_comes_many_times_at_once()
    {
        var archive = Archives.With();
        var answers = await Task.WhenAll(Enumerable.Range(0, UploadSlots.Count).Select(_ => UploadAsync(archive)));
        Assert.Single(answers, static a => a.Status == HttpStatusCode.Created);
        Assert.Equal(UploadSlots.Count - 1, answers.Count(static a => a.Status == HttpStatusCode.OK));
        Assert.Single(answers.Select(static a => a.Body.GetProperty("id").GetGuid()).Distinct());
        Assert.Single(Files());

        // A storage that lost the file gets it back.
        File.Delete(Files()[0]);
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(archive)).Status);
        Assert.Equal(archive, await File.ReadAllBytesAsync(Assert.Single(Files())));

        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(archive, await ApplicationAsync("other"))).Status);
        Assert.Equal(2, Files().Length);
    }

    [Fact]
    public async Task U8_only_so_many_uploads_are_received_at_once_and_an_abandoned_one_leaves_nothing()
    {
        using var stop = new CancellationTokenSource();
        var slow = Enumerable.Range(0, UploadSlots.Count).Select(_ => new Endless()).ToList();
        var running = slow.Select(content => _admin.PostAsync(new Uri(_path, UriKind.Relative), content, stop.Token)).ToList();
        await Task.WhenAll(slow.Select(static s => s.Started)).WaitAsync(TimeSpan.FromSeconds(20));
        await UntilAsync(() => Files().Length == UploadSlots.Count);

        var refused = await UploadAsync(Archives.With());
        Assert.Equal((HttpStatusCode.TooManyRequests, UploadErrors.Busy), (refused.Status, refused.Body.GetProperty("code").GetString()));

        await stop.CancelAsync();
        foreach (var request in running)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => request);
        }

        await UntilAsync(() => Files().Length == 0);
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(Archives.With())).Status);
        slow.ForEach(static s => s.Dispose());
    }

    [Fact]
    public async Task U8_what_a_crash_left_is_deleted_with_a_later_upload()
    {
        var incoming = Directory.CreateDirectory(Path.Combine(_host.Uploads, "incoming")).FullName;
        var (old, young) = (Path.Combine(incoming, "old"), Path.Combine(incoming, "young"));
        await File.WriteAllTextAsync(old, "x");
        await File.WriteAllTextAsync(young, "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-2));
        await UploadAsync(Archives.With());
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
    }

    [Fact]
    public async Task U2_an_upload_the_database_does_not_take_leaves_no_file()
    {
        await using (var connection = new NpgsqlConnection(_host.Connection))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("alter table applications_uploads add constraint refuse_all check (false)", connection);
            await command.ExecuteNonQueryAsync();
        }

        Assert.Equal(HttpStatusCode.InternalServerError, (await UploadAsync(Archives.With())).Status);
        Assert.Empty(Files());
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }

    // A body of unknown length.
    private sealed class Unsized(byte[] content) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(content).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    // A client that sends a little and then nothing.
    private sealed class Endless : HttpContent
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, default);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(new byte[100], cancellationToken);
            await stream.FlushAsync(cancellationToken);
            _started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
