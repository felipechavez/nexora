using Microsoft.EntityFrameworkCore;
using Nexora.Api.Channels;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Servers;

namespace Nexora.Api.Messages;

public sealed record MarkReadRequest(Guid? MessageId);
public sealed record UnreadResponse(Guid ChannelId, int UnreadCount, int MentionCount);

public sealed class UnreadRow
{
    public Guid ChannelId { get; set; }
    public int UnreadCount { get; set; }
    public int MentionCount { get; set; }
}

public static class ReadStateEndpoints
{
    /// <summary>Tope del conteo por canal: «100» significa «100 o más». Las menciones se cuentan en esa misma ventana.</summary>
    public const int CountLimit = 100;

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/servers/{serverId:guid}/channels/{channelId:guid}/read", MarkRead).RequireAuthorization();
        app.MapGet("/api/servers/{serverId:guid}/unread", Unread).RequireAuthorization();
    }

    private static async Task<IResult> MarkRead(
        Guid serverId, Guid channelId, MarkReadRequest request, NexoraDbContext db,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (member, error) = await MessageSupport.RequireTextChannelAsync(db, serverId, channelId, principal, ct);
        if (error is not null) return error;

        var errors = new ValidationErrors();
        if (request.MessageId is null || request.MessageId == Guid.Empty) errors.Add("messageId", "El mensaje es obligatorio.");
        if (errors.Any) return errors.ToResult();

        var messageId = request.MessageId!.Value;
        if (!await db.Messages.AnyAsync(m => m.Id == messageId && m.ChannelId == channelId, ct))
            return ApiResults.NotFound("El mensaje no existe.");

        // Solo avanza: el UPDATE ignora un mensaje anterior o igual al ya leído.
        var userId = member!.UserId;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "ChannelReadStates" ("UserId", "ChannelId", "LastReadMessageId")
            VALUES ({userId}, {channelId}, {messageId})
            ON CONFLICT ("UserId", "ChannelId") DO UPDATE
            SET "LastReadMessageId" = EXCLUDED."LastReadMessageId"
            WHERE "ChannelReadStates"."LastReadMessageId" < EXCLUDED."LastReadMessageId"
            """, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> Unread(
        Guid serverId, NexoraDbContext db, System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var (member, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return error;
        var userId = member!.UserId;
        var joinedAt = member.JoinedAt;

        // Una sola consulta por servidor. Por canal: los primeros CountLimit mensajes no leídos (orden por Id) y,
        // dentro de esa misma ventana, cuántos mencionan al usuario. Cota inferior por Id: el mayor entre el último
        // leído y el Guid v7 mínimo de la fecha de entrada (así un usuario nuevo no recorre el historial anterior).
        // Además, CreatedAt >= entrada mantiene la semántica exacta.
        var minId = MessageSupport.MinIdAt(joinedAt);
        var rows = await db.Database.SqlQuery<UnreadRow>($"""
            SELECT c."Id" AS "ChannelId", u."Unread" AS "UnreadCount", u."Mentions" AS "MentionCount"
            FROM "Channels" c
            LEFT JOIN "ChannelReadStates" rs ON rs."ChannelId" = c."Id" AND rs."UserId" = {userId}
            CROSS JOIN LATERAL (
                SELECT count(*)::int AS "Unread",
                       (count(*) FILTER (WHERE EXISTS (
                           SELECT 1 FROM "MessageMentions" mm WHERE mm."MessageId" = w."Id" AND mm."UserId" = {userId})))::int AS "Mentions"
                FROM (
                    SELECT m."Id" FROM "Messages" m
                    WHERE m."ChannelId" = c."Id" AND m."DeletedAt" IS NULL AND m."AuthorId" <> {userId}
                      AND m."CreatedAt" >= {joinedAt}
                      AND m."Id" > GREATEST(COALESCE(rs."LastReadMessageId", {minId}), {minId})
                    ORDER BY m."Id" LIMIT {CountLimit}
                ) w
            ) u
            WHERE c."ServerId" = {serverId} AND c."Type" = 'Text'
            ORDER BY c."Position", c."Name", c."Id"
            """).ToListAsync(ct);

        var result = rows.Select(r => new UnreadResponse(r.ChannelId, r.UnreadCount, r.MentionCount)).ToList();
        return Results.Ok(result);
    }
}
