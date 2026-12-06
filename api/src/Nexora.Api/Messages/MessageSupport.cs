using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Attachments;
using Nexora.Api.Channels;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Servers;

namespace Nexora.Api.Messages;

public sealed record AuthorDto(Guid Id, string DisplayName);
public sealed record AttachmentDto(Guid Id, string FileName, string ContentType, long Size);

/// <summary>
/// Mensaje tal como lo ve el cliente. Un mensaje borrado se devuelve como marcador:
/// <c>deleted: true</c>, <c>content: ""</c> y sin menciones ni adjuntos (conserva id, autor y fecha).
/// </summary>
public sealed record MessageDto(
    Guid Id, Guid ChannelId, AuthorDto Author, string Content, DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt, bool Deleted, IReadOnlyList<Guid> Mentions, IReadOnlyList<AttachmentDto> Attachments);

public static partial class MessageSupport
{
    public const int MaxContentLength = 2000;
    public const int MaxMentions = 20;
    public const int MaxAttachments = 10;

    private static readonly object IdLock = new();
    private static DateTimeOffset _lastIdTime = DateTimeOffset.MinValue;

    /// <summary>
    /// Guid v7 estrictamente creciente dentro del proceso: si dos mensajes caen en el mismo milisegundo, el segundo
    /// usa el siguiente. Así el orden por Id coincide con el orden de creación (el cursor y «no leídos» dependen de él).
    /// </summary>
    public static Guid NextId(TimeProvider time)
    {
        lock (IdLock)
        {
            var stamp = time.GetUtcNow();
            if (stamp.ToUnixTimeMilliseconds() <= _lastIdTime.ToUnixTimeMilliseconds())
                stamp = _lastIdTime.AddMilliseconds(1);
            _lastIdTime = stamp;
            return Guid.CreateVersion7(stamp);
        }
    }

    /// <summary>
    /// Guid v7 mínimo posible para un instante: todo mensaje creado a partir de él tiene un Id mayor o igual.
    /// Permite acotar por Id (índice ChannelId, Id) en lugar de recorrer por fecha.
    /// </summary>
    public static Guid MinIdAt(DateTimeOffset instant)
    {
        Span<byte> bytes = stackalloc byte[16];
        var ms = instant.ToUnixTimeMilliseconds();
        for (var i = 5; i >= 0; i--) { bytes[i] = (byte)(ms & 0xFF); ms >>= 8; }
        bytes[6] = 0x70; // versión 7
        bytes[8] = 0x80; // variante RFC 4122
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>Orden de los uuid tal como lo hace PostgreSQL (byte a byte, big-endian), distinto del de <see cref="Guid.CompareTo(Guid)"/>.</summary>
    public static int Compare(Guid a, Guid b) =>
        a.ToByteArray(bigEndian: true).AsSpan().SequenceCompareTo(b.ToByteArray(bigEndian: true));

    [GeneratedRegex(@"<@([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})>")]
    private static partial Regex MentionPattern();

    /// <summary>IDs distintos con el formato <c>&lt;@{userId}&gt;</c>, en orden de aparición.</summary>
    public static List<Guid> ExtractMentions(string content) =>
        MentionPattern().Matches(content)
            .Select(m => Guid.Parse(m.Groups[1].Value)).Distinct().ToList();

    /// <summary>
    /// Valida el texto: se recorta; 1-2000 caracteres (vacío solo con adjuntos); sin caracteres de control
    /// salvo salto de línea y tabulación; como máximo 20 menciones distintas.
    /// </summary>
    public static string ValidateContent(ValidationErrors errors, string? raw, bool hasAttachments)
    {
        var content = raw?.Trim() ?? string.Empty;
        if (content.Length > MaxContentLength || (content.Length == 0 && !hasAttachments))
            errors.Add("content", $"Debe tener entre 1 y {MaxContentLength} caracteres.");
        else if (content.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            errors.Add("content", "No puede contener caracteres de control.");
        else if (ExtractMentions(content).Count > MaxMentions)
            errors.Add("content", $"Máximo {MaxMentions} menciones por mensaje.");
        return content;
    }

    /// <summary>De las menciones del texto, solo las de miembros del servidor.</summary>
    public static async Task<List<Guid>> ResolveMentionsAsync(
        NexoraDbContext db, Guid serverId, string content, CancellationToken ct)
    {
        var candidates = ExtractMentions(content);
        if (candidates.Count == 0) return candidates;
        var members = await db.Members.AsNoTracking()
            .Where(m => m.ServerId == serverId && candidates.Contains(m.UserId))
            .Select(m => m.UserId).ToListAsync(ct);
        return candidates.Where(members.Contains).ToList();
    }

    /// <summary>
    /// Comprueba la membresía y que el canal es de texto del servidor. No miembro o canal ajeno: 404.
    /// Canal de voz: 400.
    /// </summary>
    public static async Task<(Member? Member, IResult? Error)> RequireTextChannelAsync(
        NexoraDbContext db, Guid serverId, Guid channelId, ClaimsPrincipal principal, CancellationToken ct)
    {
        var (member, error) = await ServerAccess.RequireAsync(db, serverId, principal, ServerRole.Member, ct);
        if (error is not null) return (null, error);

        // Siempre se filtra también por servidor: un canal de otro servidor es inaccesible.
        var type = await db.Channels.AsNoTracking().Where(c => c.Id == channelId && c.ServerId == serverId)
            .Select(c => (ChannelType?)c.Type).FirstOrDefaultAsync(ct);
        if (type is null) return (null, ApiResults.NotFound("El canal no existe."));
        if (type != ChannelType.Text) return (null, ApiResults.BadRequest("Este canal no admite mensajes: no es de texto."));
        return (member, null);
    }

    public static MessageDto ToDto(
        Message m, string authorName, IEnumerable<Guid> mentions, IEnumerable<AttachmentDto> attachments) =>
        m.DeletedAt is not null
            ? new MessageDto(m.Id, m.ChannelId, new AuthorDto(m.AuthorId, authorName), string.Empty,
                m.CreatedAt, m.EditedAt, true, [], [])
            : new MessageDto(m.Id, m.ChannelId, new AuthorDto(m.AuthorId, authorName), m.Content,
                m.CreatedAt, m.EditedAt, false, [.. mentions], [.. attachments]);

    public static AttachmentDto ToDto(Attachment a) => new(a.Id, a.FileName, a.ContentType, a.Size);
}
