using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using SmartX.Api.Services;
using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Endpoints;

// Upload and download of device config files, photos and logs.
// Uses MultipartReader against the request body rather than binding an IFormFile, which would
// read the whole part into memory before the handler runs. Each section's stream is passed
// straight to the encrypting writer.
public static class AttachmentEndpoints
{
    public static IEndpointRouteBuilder MapAttachmentEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/sensors/{mac}/attachments").WithTags("Attachments");

        group.MapGet("/", (string mac, DeviceRegistry registry) =>
        {
            if (!MacAddress.TryParse(mac, out MacAddress address))
            {
                return Results.BadRequest(ApiError.ForField("macAddress", $"'{mac}' is not a valid MAC address."));
            }

            return registry.Contains(address)
                ? Results.Ok(registry.Attachments(address))
                : Results.NotFound();
        })
            .WithName("ListAttachments")
            .WithSummary("Attachments on a sensor profile.");

        // No antiforgery token: the upload needs the operator's session cookie, and that
        // cookie is SameSite=Strict, so a page on another site cannot make the browser
        // send it with a forged upload.
        group.MapPost("/", UploadAsync)
            .WithName("UploadAttachment")
            .WithSummary("Streams a multipart upload into encrypted storage.")
            .DisableAntiforgery();

        app.MapGet("/api/attachments/{id:guid}", DownloadAsync)
            .WithTags("Attachments")
            .WithName("DownloadAttachment")
            .WithSummary("Checks integrity, decrypts and returns an attachment.");

        return app;
    }

    private static async Task<IResult> UploadAsync(
        string mac,
        HttpRequest request,
        DeviceRegistry registry,
        AttachmentStore store,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        if (!MacAddress.TryParse(mac, out MacAddress address))
        {
            return Results.BadRequest(ApiError.ForField("macAddress", $"'{mac}' is not a valid MAC address."));
        }

        if (!registry.Contains(address))
        {
            return Results.NotFound(ApiError.ForField("macAddress", $"Device {address} is not registered."));
        }

        if (!IsMultipart(request.ContentType, out string boundary))
        {
            return Results.BadRequest(ApiError.ForField("file", "The request must be a multipart/form-data upload."));
        }

        // Kestrel's default 30 MB cap is raised for this endpoint only, so everything
        // else keeps the tighter limit.
        IHttpMaxRequestBodySizeFeature? sizeLimit = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();

        if (sizeLimit is { IsReadOnly: false })
        {
            sizeLimit.MaxRequestBodySize = AttachmentStore.MaxAttachmentBytes;
        }

        var reader = new MultipartReader(boundary, request.Body);
        var stored = new List<AttachmentDescriptor>();

        MultipartSection? section = await reader.ReadNextSectionAsync(cancellationToken).ConfigureAwait(false);

        while (section is not null)
        {
            if (ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out ContentDispositionHeaderValue? disposition)
                && disposition.IsFileDisposition())
            {
                string fileName = disposition.FileNameStar.HasValue
                    ? disposition.FileNameStar.Value!
                    : disposition.FileName.Value ?? "attachment";

                AttachmentDescriptor descriptor = await store
                    .SaveAsync(address, fileName, section.ContentType ?? "application/octet-stream",
                        section.Body, cancellationToken)
                    .ConfigureAwait(false);

                if (registry.AddAttachment(address, descriptor))
                {
                    stored.Add(descriptor);
                }
                else
                {
                    // The node was removed mid-upload, so do not leave the file behind.
                    store.Delete(descriptor.Id);
                }
            }

            section = await reader.ReadNextSectionAsync(cancellationToken).ConfigureAwait(false);
        }

        if (stored.Count == 0)
        {
            return Results.BadRequest(ApiError.ForField("file", "The upload contained no files."));
        }

        logger.LogInformation("Stored {Count} attachment(s) for {Address}.", stored.Count, address);
        return Results.Ok(stored);
    }

    // Decrypts straight into the response instead of buffering the file. The cipher checks the
    // tag before writing any plaintext, and the response has not started, so a bad file can
    // still become an error status.
    private static async Task<IResult> DownloadAsync(
        Guid id,
        HttpContext context,
        DeviceRegistry registry,
        AttachmentStore store,
        CancellationToken cancellationToken)
    {
        AttachmentDescriptor? descriptor = registry.FindAttachment(id);

        if (descriptor is null)
        {
            return Results.NotFound();
        }

        context.Response.ContentType = descriptor.ContentType;
        context.Response.Headers.ContentDisposition =
            new ContentDispositionHeaderValue("attachment") { FileNameStar = descriptor.FileName }.ToString();
        context.Response.ContentLength = descriptor.SizeBytes;

        try
        {
            await store.OpenAsync(id, context.Response.Body, cancellationToken).ConfigureAwait(false);
            return Results.Empty;
        }
        catch (FileNotFoundException) when (!context.Response.HasStarted)
        {
            return Results.NotFound();
        }
        catch (System.Security.Cryptography.CryptographicException ex) when (!context.Response.HasStarted)
        {
            context.Response.Headers.ContentDisposition = default;
            context.Response.ContentLength = null;

            return Results.Problem(
                title: "The attachment failed its integrity check.",
                detail: ex.Message,
                statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static bool IsMultipart(string? contentType, out string boundary)
    {
        boundary = string.Empty;

        if (string.IsNullOrWhiteSpace(contentType)
            || !contentType.Contains("multipart/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? value = HeaderUtilities.RemoveQuotes(MediaTypeHeaderValue.Parse(contentType).Boundary).Value;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        boundary = value;
        return true;
    }
}
