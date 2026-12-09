using System.Net.Http.Headers;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Attachments;
using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Realtime;

namespace Nexora.Api.Account;

/// <summary>
/// Avatar del usuario. El cuerpo del PUT es la imagen sin envolver. Cada subida usa un avatarId nuevo (clave nueva) y la
/// anterior pasa a la cola de borrado. La lectura devuelve una URL S3 prefirmada, solo para uno mismo y compañeros de servidor.
/// </summary>
public static class AvatarEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/me/avatar").RequireAuthorization().RequireRateLimiting("account");
        me.MapPut("", Upload);
        me.MapDelete("", Remove);

        app.MapGet("/api/users/{id:guid}/avatar", Read).RequireAuthorization();
    }

    private static IResult TooLarge(long max) =>
        Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Imagen demasiado grande",
            detail: $"El avatar no puede superar {max} bytes.");

    /// <summary>Lee el cuerpo con tope. Devuelve null si lo supera.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, long max, CancellationToken ct)
    {
        if (request.ContentLength > max) return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > max) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>Bloquea la fila del usuario (serializa subidas y borrado de cuenta) y la lee ya bloqueada.</summary>
    private static async Task<User?> LockUserAsync(NexoraDbContext db, Guid userId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"AspNetUsers\" WHERE \"Id\" = {userId} FOR UPDATE", ct);
        return await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
    }

    private static async Task<IResult> Upload(
        HttpRequest request, ClaimsPrincipal principal, NexoraDbContext db, IObjectStorage storage,
        IOptions<AvatarOptions> options, RealtimeNotifier notifier, TimeProvider time, ILoggerFactory loggers, CancellationToken ct)
    {
        var logger = loggers.CreateLogger("Nexora.Api.Account.AvatarEndpoints");
        var max = options.Value.MaxSizeBytes;
        var body = await ReadBodyAsync(request, max, ct);
        if (body is null) return TooLarge(max);
        if (body.Length == 0) return ApiResults.BadRequest("El cuerpo está vacío.");

        var detected = AvatarImages.Detect(body);
        if (detected is null) return ApiResults.BadRequest("Solo se admiten imágenes PNG, JPEG o WebP.");
        var declared = MediaTypeHeaderValue.TryParse(request.ContentType, out var header) ? header.MediaType : null;
        if (!string.Equals(declared, detected, StringComparison.OrdinalIgnoreCase))
            return ApiResults.BadRequest("El tipo de contenido no coincide con la imagen.");

        var userId = principal.GetUserId();
        var avatarId = Guid.CreateVersion7();
        var key = AvatarImages.Key(userId, avatarId);
        await storage.PutAsync(key, detected, body, ct);

        User user;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var locked = await LockUserAsync(db, userId, ct);
            if (locked is null || locked.DeletedAt is not null)
            {
                await DeleteQuietlyAsync(storage, key, userId, logger);
                return ApiResults.Unauthorized("Sesión no válida", "El usuario ya no existe.");
            }
            user = locked;

            if (user.AvatarId is { } previous)
                await ObjectDeletionQueue.EnqueueAsync(db, [AvatarImages.Key(userId, previous)], time.GetUtcNow(), ct);
            user.AvatarId = avatarId;
            user.AvatarContentType = detected;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (Exception)
        {
            // La BD no quedó con el avatar nuevo: el objeto subido sería huérfano. Si el borrado falla, se acepta (best-effort).
            await DeleteQuietlyAsync(storage, key, userId, logger);
            throw;
        }

        await notifier.PublishUserUpdatedAsync(userId);
        return Results.Ok(AuthEndpoints.ToResponse(user));
    }

    private static async Task<IResult> Remove(
        ClaimsPrincipal principal, NexoraDbContext db, RealtimeNotifier notifier, TimeProvider time, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        User user;
        bool changed;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var locked = await LockUserAsync(db, userId, ct);
            if (locked is null || locked.DeletedAt is not null)
                return ApiResults.Unauthorized("Sesión no válida", "El usuario ya no existe.");
            user = locked;

            changed = user.AvatarId is not null;
            if (user.AvatarId is { } previous)
            {
                await ObjectDeletionQueue.EnqueueAsync(db, [AvatarImages.Key(userId, previous)], time.GetUtcNow(), ct);
                user.AvatarId = null;
                user.AvatarContentType = null;
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
        }

        if (changed) await notifier.PublishUserUpdatedAsync(userId);
        return Results.Ok(AuthEndpoints.ToResponse(user));
    }

    /// <summary>
    /// URL prefirmada del avatar. Los extraños, los usuarios sin avatar y las cuentas borradas dan el mismo 404, para no
    /// revelar quién existe.
    /// </summary>
    private static async Task<IResult> Read(
        Guid id, ClaimsPrincipal principal, NexoraDbContext db, IObjectStorage storage, IOptions<AvatarOptions> options,
        TimeProvider time, CancellationToken ct)
    {
        var me = principal.GetUserId();
        var notFound = ApiResults.NotFound("El avatar no existe.");

        var target = await db.Users.AsNoTracking().Where(u => u.Id == id && u.DeletedAt == null)
            .Select(u => new { u.AvatarId, u.AvatarContentType }).FirstOrDefaultAsync(ct);
        if (target?.AvatarId is not { } avatarId || target.AvatarContentType is null) return notFound;

        if (id != me)
        {
            var shares = await db.Members.AsNoTracking().AnyAsync(
                a => a.UserId == me && db.Members.Any(b => b.UserId == id && b.ServerId == a.ServerId), ct);
            if (!shares) return notFound;
        }

        var lifetime = TimeSpan.FromMinutes(options.Value.DownloadUrlMinutes);
        var url = storage.CreateDownloadUrl(AvatarImages.Key(id, avatarId), target.AvatarContentType, "avatar", inline: true, lifetime);
        return Results.Ok(new DownloadResponse(url, time.GetUtcNow().Add(lifetime)));
    }

    private static async Task DeleteQuietlyAsync(IObjectStorage storage, string key, Guid userId, ILogger logger)
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo retirar el avatar subido de la cuenta {UserId}; queda un objeto huérfano.", userId);
        }
    }
}
