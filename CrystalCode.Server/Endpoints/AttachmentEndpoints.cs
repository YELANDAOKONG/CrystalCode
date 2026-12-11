using System.Globalization;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Server.Hosting;
using CrystalCode.Server.Security;

namespace CrystalCode.Server.Endpoints;

/// <summary>Uploads draft attachments and retrieves held attachments by kind and number.</summary>
internal static class AttachmentEndpoints
{
    public static void Map(IEndpointRouteBuilder app, ServerContext server)
    {
        app.MapPost("/resources/{kind}", async (HttpContext context, string kind, CancellationToken token) =>
        {
            if (AccessGuard.Scope(context) < ServerScope.Operate)
            {
                return Json.Problem(403, "This request needs the operate scope.");
            }

            if (!ResourceKinds.TryParse(kind, out var resourceKind))
            {
                return Json.Problem(400, "The resource kind must be image, audio, video, or document.");
            }

            if (server.Session.Runner is not { } runner)
            {
                return Json.Problem(503, "The session is not ready.");
            }

            var data = await ReadBytesAsync(context.Request, token);
            if (data is null)
            {
                return Json.Problem(413, "The resource exceeds the 20 MiB host limit.");
            }

            var client = AccessGuard.Client(context);
            var requestId = context.Request.Query["clientRequestId"].ToString();
            var fileName = context.Request.Query["name"].ToString();
            var outcome = await server.Requests.RunOnceAsync(client, requestId, async () =>
            {
                var result = await runner.InvokeAsync(session =>
                {
                    var ok = session.TryAttachResource(resourceKind, data, fileName, out var attachment, out var error);
                    return (ok, attachment, error);
                }, client);
                return result.ok
                    ? RequestOutcome.Ok(Json.Write(writer =>
                    {
                        writer.WriteString("kind", ResourceKinds.Word(resourceKind));
                        writer.WriteNumber("number", result.attachment.Number);
                        writer.WriteString("mimeType", result.attachment.MimeType);
                    }))
                    : RequestOutcome.Error(400, result.error);
            });
            return outcome.Problem is not null
                ? Json.Problem(outcome.Status, outcome.Problem)
                : Results.Text(outcome.Json!, "application/json");
        });

        app.MapGet("/resources/{kind}/{number}", async (HttpContext context, string kind, string number) =>
        {
            var scope = AccessGuard.Scope(context);
            if (scope < ServerScope.Observe)
            {
                return Json.Problem(403, "This request needs the observe scope.");
            }

            if (server.Session.Runner is not { } runner)
            {
                return Json.Problem(503, "The session is not ready.");
            }

            if (!ResourceKinds.TryParse(kind, out var resourceKind)
                || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
            {
                return Json.Problem(404, "The session does not hold that attachment.");
            }

            var attachment = await runner.InvokeAsync(
                session => session.GetAttachmentForCurrentOrigin(resourceKind, value, includeDraft: scope >= ServerScope.Operate),
                AccessGuard.Client(context));
            return attachment is { } media
                ? ReadAttachment(resourceKind, media)
                : Json.Problem(404, "The session does not hold that attachment.");
        });
    }

    private static IResult ReadAttachment(ResourceKind kind,
        (string MimeType, string? FileName, ReadOnlyMemory<byte>? Data, Uri? Uri) attachment)
    {
        if (attachment.Data is { } bytes)
        {
            return Results.Bytes(bytes, attachment.MimeType, attachment.FileName,
                enableRangeProcessing: kind is ResourceKind.Audio or ResourceKind.Video);
        }

        return Json.Ok(writer =>
        {
            writer.WriteString("mimeType", attachment.MimeType);
            writer.WriteString("uri", attachment.Uri!.AbsoluteUri);
        });
    }

    /// <summary>Returns null when the body exceeds the host attachment limit.</summary>
    private static async Task<byte[]?> ReadBytesAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > ResourceKinds.MaximumAttachmentBytes)
        {
            return null;
        }

        using var stream = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (stream.Length + read > ResourceKinds.MaximumAttachmentBytes)
            {
                return null;
            }

            stream.Write(buffer, 0, read);
        }

        return stream.ToArray();
    }
}
