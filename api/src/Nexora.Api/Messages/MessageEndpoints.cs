using Microsoft.EntityFrameworkCore;
using Nexora.Api.Attachments;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Moderation;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;

namespace Nexora.Api.Messages;

public sealed record CreateMessageRequest(string? Content, List<Guid>? AttachmentIds);
public sealed record EditMessageRequest(string? Content);

/// <summary>Página de historial: del más nuevo al más antiguo. <c>hasMore</c> indica que hay mensajes anteriores.</summary>
public sealed record MessagePage(IReadOnlyList<MessageDto> Items, bool HasMore);

public static class MessageEndpoints
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/servers/{serverId:guid}/channels/{channelId:guid}/messages").RequireAuthorization();
        group.MapGet("", List);
        group.MapPost("", Create).RequireRateLimiting("messages");
        group.MapPatch("/{messageId:guid}", Edit).RequireRateLimiting("message-edits");
        group.MapDelete("/{messageId:guid}", Delete).RequireRateLimiting("message-edits");
    }

    private static async Task<IResult> List(
        Guid serverId, Guid channelId, Guid? before, int? limit, NexoraDbContext db,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (_, error) = await MessageSupport.RequireTextChannelAsync(db, serverId, channelId, principal, ct);
        if (error is not null) return error;

        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
        {
            var errors = new ValidationErrors();
            errors.Add("limit", $"El límite debe estar entre 1 y {MaxLimit}.");
            return errors.ToResult();
        }

        var query = db.Messages.AsNoTracking().Where(m => m.ChannelId == channelId);
        if (before is { } cursor) query = query.Where(m => m.Id.CompareTo(cursor) < 0);

        // Se pide uno más para saber si quedan mensajes anteriores.
        var rows = await query.OrderByDescending(m => m.Id).Take(take + 1)
            .Select(m => new
            {
                Message = m,
                AuthorName = m.Author.DisplayName,
                Mentions = m.Mentions.Select(x => x.UserId).ToList(),
                Attachments = m.Attachments.OrderBy(a => a.Id).ToList(),
            })
            .AsSplitQuery()
            .ToListAsync(ct);

        var items = rows.Take(take)
            .Select(r => MessageSupport.ToDto(r.Message, r.AuthorName, r.Mentions, r.Attachments.Select(MessageSupport.ToDto)))
            .ToList();
        return Results.Ok(new MessagePage(items, rows.Count > take));
    }

    private static async Task<IResult> Create(
        Guid serverId, Guid channelId, CreateMessageRequest request, NexoraDbContext db, IObjectStorage storage,
        RealtimeNotifier notifier, System.Security.Claims.ClaimsPrincipal principal, TimeProvider time, CancellationToken ct)
    {
        var (member, error) = await MessageSupport.RequireTextChannelAsync(db, serverId, channelId, principal, ct);
        if (error is not null) return error;
        var userId = member!.UserId;

        var errors = new ValidationErrors();
        var attachmentIds = request.AttachmentIds?.Distinct().ToList() ?? [];
        if (attachmentIds.Count > MessageSupport.MaxAttachments || (request.AttachmentIds?.Count ?? 0) != attachmentIds.Count)
            errors.Add("attachmentIds", $"Máximo {MessageSupport.MaxAttachments} adjuntos distintos por mensaje.");
        var content = MessageSupport.ValidateContent(errors, request.Content, attachmentIds.Count > 0);
        if (errors.Any) return errors.ToResult();

        // Los adjuntos deben ser del mismo autor y canal, seguir pendientes y estar realmente subidos con su tamaño.
        var attachments = await db.Attachments.AsNoTracking()
            .Where(a => attachmentIds.Contains(a.Id) && a.ChannelId == channelId
                && a.UploaderId == userId && a.Status == AttachmentStatus.Pending)
            .OrderBy(a => a.Id).ToListAsync(ct);
        if (attachments.Count != attachmentIds.Count)
        {
            errors.Add("attachmentIds", "Algún adjunto no existe, no es tuyo, es de otro canal o ya se usó.");
            return errors.ToResult();
        }
        foreach (var attachment in attachments)
        {
            if (await storage.GetSizeAsync(attachment.ObjectKey, ct) != attachment.Size)
            {
                errors.Add("attachmentIds", "Algún adjunto no se ha subido o su tamaño no coincide con el declarado.");
                return errors.ToResult();
            }
        }

        var mentions = await MessageSupport.ResolveMentionsAsync(db, serverId, content, ct);
        var message = new Message
        {
            Id = MessageSupport.NextId(time), ChannelId = channelId, AuthorId = userId,
            Content = content, CreatedAt = time.GetUtcNow(),
        };
        message.Mentions.AddRange(mentions.Select(id => new MessageMention { MessageId = message.Id, UserId = id }));

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            db.Messages.Add(message);
            await db.SaveChangesAsync(ct);
            if (attachmentIds.Count > 0)
            {
                // UPDATE condicional: dos mensajes simultáneos no pueden reclamar el mismo adjunto.
                var claimed = await db.Attachments
                    .Where(a => attachmentIds.Contains(a.Id) && a.Status == AttachmentStatus.Pending)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(a => a.MessageId, (Guid?)message.Id)
                        .SetProperty(a => a.Status, AttachmentStatus.Attached), ct);
                if (claimed != attachmentIds.Count)
                {
                    await tx.RollbackAsync(ct);
                    return ApiResults.Conflict("Algún adjunto ya se ha usado en otro mensaje.");
                }
            }
            await tx.CommitAsync(ct);
        }

        var authorName = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).FirstAsync(ct);
        var dto = MessageSupport.ToDto(message, authorName, mentions, attachments.Select(MessageSupport.ToDto));
        await notifier.PublishAsync(serverId, ChatEvents.MessageCreated, new MessageEvent(serverId, dto));
        return Results.Created($"/api/servers/{serverId}/channels/{channelId}/messages/{message.Id}", dto);
    }

    private static async Task<IResult> Edit(
        Guid serverId, Guid channelId, Guid messageId, EditMessageRequest request, NexoraDbContext db,
        RealtimeNotifier notifier, System.Security.Claims.ClaimsPrincipal principal, TimeProvider time, CancellationToken ct)
    {
        var (member, error) = await MessageSupport.RequireTextChannelAsync(db, serverId, channelId, principal, ct);
        if (error is not null) return error;

        var message = await db.Messages.AsNoTracking()
            .Where(m => m.Id == messageId && m.ChannelId == channelId && m.DeletedAt == null).FirstOrDefaultAsync(ct);
        if (message is null) return ApiResults.NotFound("El mensaje no existe.");
        if (message.AuthorId != member!.UserId) return ApiResults.Forbidden("Solo el autor puede editar el mensaje.");

        var attachments = await db.Attachments.AsNoTracking().Where(a => a.MessageId == messageId).OrderBy(a => a.Id).ToListAsync(ct);
        var errors = new ValidationErrors();
        var content = MessageSupport.ValidateContent(errors, request.Content, attachments.Count > 0);
        if (errors.Any) return errors.ToResult();

        var mentions = await MessageSupport.ResolveMentionsAsync(db, serverId, content, ct);
        var editedAt = time.GetUtcNow();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // UPDATE condicional: si un borrado ganó entretenido, no toca ninguna fila y el mensaje sigue vacío.
            var updated = await db.Messages
                .Where(m => m.Id == messageId && m.ChannelId == channelId && m.DeletedAt == null && m.AuthorId == member.UserId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Content, content).SetProperty(m => m.EditedAt, (DateTimeOffset?)editedAt), ct);
            if (updated == 0)
            {
                await tx.RollbackAsync(ct);
                return ApiResults.NotFound("El mensaje no existe.");
            }

            var keep = mentions.ToArray();
            await db.MessageMentions.Where(x => x.MessageId == messageId && !keep.Contains(x.UserId)).ExecuteDeleteAsync(ct);
            if (keep.Length > 0)
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "MessageMentions" ("MessageId", "UserId")
                    SELECT {messageId}, u FROM unnest({keep}) AS u ON CONFLICT DO NOTHING
                    """, ct);
            await tx.CommitAsync(ct);
        }

        message.Content = content;
        message.EditedAt = editedAt;
        var authorName = await db.Users.AsNoTracking().Where(u => u.Id == message.AuthorId).Select(u => u.DisplayName).FirstAsync(ct);
        var dto = MessageSupport.ToDto(message, authorName, mentions, attachments.Select(MessageSupport.ToDto));
        await notifier.PublishAsync(serverId, ChatEvents.MessageUpdated, new MessageEvent(serverId, dto));
        return Results.Ok(dto);
    }

    private static async Task<IResult> Delete(
        Guid serverId, Guid channelId, Guid messageId, NexoraDbContext db, RealtimeNotifier notifier,
        System.Security.Claims.ClaimsPrincipal principal, TimeProvider time, CancellationToken ct)
    {
        var (member, error) = await MessageSupport.RequireTextChannelAsync(db, serverId, channelId, principal, ct);
        if (error is not null) return error;

        var message = await db.Messages.AsNoTracking()
            .Where(m => m.Id == messageId && m.ChannelId == channelId)
            .Select(m => new { m.AuthorId, m.DeletedAt }).FirstOrDefaultAsync(ct);
        if (message is null) return ApiResults.NotFound("El mensaje no existe.");
        if (message.AuthorId != member!.UserId && member.Role < ServerRole.Admin) return ApiResults.Forbidden();
        if (message.DeletedAt is not null) return Results.NoContent();

        // Borrado lógico: se vacía el contenido, se quitan menciones y adjuntos y los objetos se borran después.
        // El UPDATE condicional decide quién gana si dos peticiones borran a la vez; solo el ganador limpia y avisa.
        var now = time.GetUtcNow();
        bool won;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            won = await db.Messages.Where(m => m.Id == messageId && m.DeletedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Content, string.Empty).SetProperty(m => m.DeletedAt, (DateTimeOffset?)now), ct) == 1;
            if (won)
            {
                await db.MessageMentions.Where(x => x.MessageId == messageId).ExecuteDeleteAsync(ct);
                await db.Database.ExecuteSqlAsync($"""
                    WITH gone AS (DELETE FROM "Attachments" WHERE "MessageId" = {messageId} RETURNING "ObjectKey")
                    INSERT INTO "ObjectDeletions" ("ObjectKey", "CreatedAt")
                    SELECT "ObjectKey", {now} FROM gone ON CONFLICT DO NOTHING
                    """, ct);
                // Borrar el mensaje de otra persona es moderación: queda registrado (solo IDs, nunca el contenido).
                if (message.AuthorId != member.UserId)
                {
                    ModerationSupport.Log(db, time, serverId, member.UserId, ModerationActionType.DeleteMessage,
                        message.AuthorId, messageId, channelId);
                    await db.SaveChangesAsync(ct);
                }
            }
            await tx.CommitAsync(ct);
        }
        if (!won) return Results.NoContent();

        await notifier.PublishAsync(serverId, ChatEvents.MessageDeleted, new MessageDeletedEvent(serverId, channelId, messageId));
        return Results.NoContent();
    }
}
