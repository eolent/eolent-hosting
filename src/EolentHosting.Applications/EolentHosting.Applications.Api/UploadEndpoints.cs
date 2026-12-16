using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Manifests;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Application.Uploads;
using EolentHosting.Applications.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace EolentHosting.Applications.Api;

/// <summary>An upload. <c>unusedFiles</c>: files of the archive that the system replaces by its own (U7), a folder as one entry. <c>deletedAt</c>: its file is gone and it can no longer be built.</summary>
public sealed record SourceUploadResponse(
    Guid Id,
    string Sha256,
    long Bytes,
    string EolentVersion,
    bool HasWeb,
    IReadOnlyList<string> UnusedFiles,
    DateTimeOffset CreatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? DeletedAt);

/// <summary>Receiving the source of an application.</summary>
public static class UploadEndpoints
{
    private const string Module = ApplicationsEndpoints.Module;

    /// <summary>Maps the operations.</summary>
    public static IEndpointRouteBuilder MapUploadOperations(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Not Idempotent(): the platform would read the whole body into memory for its fingerprint. The same content gives the same upload anyway (U5).
        endpoints.MapPost("/api/v1/applications/{applicationId}/uploads", async (string applicationId, HttpContext context, HostedApplicationService applications, UploadService uploads, InstallationSettings settings) =>
            {
                var application = await applications.GetRequiredAsync(Requests.ParseId(applicationId), context.RequestAborted).ConfigureAwait(false);
                var max = await settings.MaxUploadBytesAsync(context.RequestAborted).ConfigureAwait(false);
                if (context.Request.ContentLength > max)
                {
                    // Before a byte is read.
                    throw UploadErrors.Refused(UploadErrors.TooLarge, ("maxMegabytes", max / (1024 * 1024)));
                }

                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                {
                    // The server's own limit (30 MB) is for requests that are read into memory. A little more than allowed, so that the refusal is ours, with its reason.
                    size.MaxRequestBodySize = max + (1024 * 1024);
                }

                var (upload, created) = await uploads.ReceiveAsync(application, context.Request.Body, context.RequestAborted).ConfigureAwait(false);
                return Results.Json(Show(upload), statusCode: created ? StatusCodes.Status201Created : StatusCodes.Status200OK);
            })
            .RequirePermission("Applications.Deployments.Create")
            .EolentOperation(Module, "applicationsUploadsCreate", Tenancy.TenantScoped, nameof(SourceUpload), "Upload the source of an application as a .tar.gz, the body being the archive itself. It is checked, not built. The same content again answers 200 with the upload there is.")
            .Accepts<byte[]>("application/gzip")
            .Produces<SourceUploadResponse>(StatusCodes.Status201Created)
            .Produces<SourceUploadResponse>(StatusCodes.Status200OK);
        endpoints.MapGet("/api/v1/applications/{applicationId}/uploads/{uploadId}", async (string applicationId, string uploadId, HttpContext context, HostedApplicationService applications, ISourceUploadStore uploads) =>
            {
                var application = await applications.GetRequiredAsync(Requests.ParseId(applicationId), context.RequestAborted).ConfigureAwait(false);
                var upload = await uploads.GetAsync(application.Id, Requests.ParseId(uploadId), context.RequestAborted).ConfigureAwait(false) ?? throw EolentException.NotFound();
                return Results.Json(Show(upload));
            })
            .RequirePermission("Applications.Applications.Read")
            .EolentOperation(Module, "applicationsUploadsGet", Tenancy.TenantScoped, nameof(SourceUpload), "One upload.")
            .Produces<SourceUploadResponse>(StatusCodes.Status200OK);
        return endpoints;
    }

    private static SourceUploadResponse Show(SourceUpload u) => new(u.Id, u.Sha256, u.Bytes, u.EolentVersion, u.HasWeb, u.UnusedFiles, u.CreatedAt, u.DeletedAt);
}
