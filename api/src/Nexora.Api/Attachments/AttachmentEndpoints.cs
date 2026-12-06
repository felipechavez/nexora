using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Messages;

namespace Nexora.Api.Attachments;

public sealed record CreateAttachmentRequest(string? FileName, string? ContentType, long? Size);
public sealed record UploadResponse(
    Guid AttachmentId, string UploadUrl, IReadOnlyDictionary<string, string> Headers, DateTimeOffset ExpiresAt);
public sealed record DownloadResponse(string Url, DateTimeOffset ExpiresAt);

public static class AttachmentEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers/{serverId:guid}/channels/{channelId:guid}/attachments").RequireAuthorization();
        group.MapPost("", Create).RequireRateLimiting("uploads");
        group.MapGet("/{attachmentId:guid}", Download);
    }

    private static async Task<IResult> Create(
        Guid serverId, Guid channelId, CreateAttachmentRequest request, NexoraDbContext db, IObjectStorage storage,
        IOptions<AttachmentOptions> options, System.Security.Claims.ClaimsPrincipal principal, TimeProvider time, CancellationToken ct)
    {
        var (member, error) = await MessageSupport.RequireTextChannelAsync(db, serverId, channelId, principal, ct);
        if (error is not null) return error;

        var settings = options.Value;
        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(request.FileName) || request.FileName.Length > 255)
            errors.Add("fileName", "El nombre del archivo es obligatorio (máximo 255 caracteres).");
        var contentType = request.ContentType?.Trim().ToLowerInvariant();
        if (!FileNames.IsValidContentType(contentType))
            errors.Add("contentType", "El tipo de contenido no es válido (tipo/subtipo).");
        if (request.Size is null or < 1 || request.Size > settings.MaxSizeBytes)
            errors.Add("size", $"El tamaño debe estar entre 1 y {settings.MaxSizeBytes} bytes.");
        if (errors.Any) return errors.ToResult();

        var id = Guid.CreateVersion7();
        var attachment = new Attachment
        {
            Id = id,
            ChannelId = channelId,
            UploaderId = member!.UserId,
            // La clave sale de IDs generados por el servidor, nunca del nombre del archivo.
            ObjectKey = $"{serverId:N}/{channelId:N}/{id:N}",
            FileName = FileNames.Sanitize(request.FileName),
            ContentType = contentType!,
            Size = request.Size!.Value,
            Status = AttachmentStatus.Pending,
            CreatedAt = time.GetUtcNow(),
        };
        db.Attachments.Add(attachment);
        await db.SaveChangesAsync(ct);

        var target = storage.CreateUploadUrl(
            attachment.ObjectKey, attachment.ContentType, attachment.Size, TimeSpan.FromMinutes(settings.UploadUrlMinutes));
        return Results.Created(
            $"/api/servers/{serverId}/channels/{channelId}/attachments/{id}",
            new UploadResponse(id, target.Url, target.Headers, target.ExpiresAt));
    }

    /// <summary>
    /// Devuelve una URL GET prefirmada de vida corta (JSON, no redirect: el cliente necesita enviar el Bearer
    /// y un redirect entre orígenes lo perdería). Solo imágenes png, jpeg, gif y webp se pueden mostrar inline;
    /// el resto fuerza «attachment» y tipo genérico, así nunca se sirve HTML ni SVG desde el origen de S3.
    /// </summary>
    private static async Task<IResult> Download(
        Guid serverId, Guid channelId, Guid attachmentId, NexoraDbContext db, IObjectStorage storage,
        IOptions<AttachmentOptions> options, System.Security.Claims.ClaimsPrincipal principal, TimeProvider time, CancellationToken ct)
    {
        var (_, error) = await MessageSupport.RequireTextChannelAsync(db, serverId, channelId, principal, ct);
        if (error is not null) return error;

        var attachment = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(
            a => a.Id == attachmentId && a.ChannelId == channelId && a.Status == AttachmentStatus.Attached, ct);
        if (attachment is null) return ApiResults.NotFound("El adjunto no existe.");

        var lifetime = TimeSpan.FromMinutes(options.Value.DownloadUrlMinutes);
        var url = storage.CreateDownloadUrl(
            attachment.ObjectKey, attachment.ContentType, attachment.FileName, FileNames.IsSafeImage(attachment.ContentType), lifetime);
        return Results.Ok(new DownloadResponse(url, time.GetUtcNow().Add(lifetime)));
    }
}
