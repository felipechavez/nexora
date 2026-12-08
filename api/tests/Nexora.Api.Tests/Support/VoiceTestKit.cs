using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Livekit.Server.Sdk.Dotnet;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Nexora.Api.Voice;

namespace Nexora.Api.Tests.Support;

/// <summary>Utilidades para las pruebas de voz: firmar webhooks como LiveKit, decodificar tokens y construir eventos.</summary>
public static class VoiceTestKit
{
    /// <summary>JWT de la cabecera Authorization de un webhook: iss = clave, sha256 = base64 del cuerpo.</summary>
    public static string SignatureFor(string key, string secret, byte[] body, bool includeHash = true)
    {
        var claims = new Dictionary<string, object>();
        if (includeHash) claims["sha256"] = Convert.ToBase64String(SHA256.HashData(body));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = key,
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = claims,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256),
        });
    }

    public static HttpRequestMessage WebhookRequest(string body, string? authorization)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/livekit/webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/webhook+json")),
        };
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return request;
    }

    /// <summary>Envía el evento firmado como lo hace LiveKit.</summary>
    public static async Task<HttpStatusCode> PostWebhookAsync(ApiFactory f, WebhookEvent evt)
    {
        var body = JsonFormatter.Default.Format(evt);
        var auth = SignatureFor(f.LiveKitKey, f.LiveKitSecret, Encoding.UTF8.GetBytes(body));
        using var response = await f.CreateAnonymous().SendAsync(WebhookRequest(body, auth));
        return response.StatusCode;
    }

    public static WebhookEvent Event(string name, Guid channelId, string? identity = null, string sid = "PA_1", long joinedAtMs = 1_000) =>
        new()
        {
            Event = name,
            Id = "EV_" + Guid.NewGuid().ToString("N"),
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Room = new Room { Name = VoiceRooms.NameOf(channelId), Sid = "RM_1" },
            Participant = identity is null ? null : new ParticipantInfo { Identity = identity, Sid = sid, JoinedAtMs = joinedAtMs },
        };

    public static WebhookEvent Joined(Guid channelId, Guid userId, string sid = "PA_1", long joinedAtMs = 1_000) =>
        Event("participant_joined", channelId, userId.ToString(), sid, joinedAtMs);

    public static WebhookEvent Left(Guid channelId, Guid userId, string sid = "PA_1") =>
        Event("participant_left", channelId, userId.ToString(), sid);

    public static WebhookEvent TrackEvent(string name, Guid channelId, Guid userId, TrackSource source, string trackSid = "TR_screen", string sid = "PA_1")
    {
        var evt = Event(name, channelId, userId.ToString(), sid);
        evt.Track = new TrackInfo { Sid = trackSid, Source = source, Type = TrackType.Video };
        return evt;
    }

    public static WebhookEvent ScreenPublished(Guid channelId, Guid userId, string trackSid = "TR_screen", string sid = "PA_1") =>
        TrackEvent("track_published", channelId, userId, TrackSource.ScreenShare, trackSid, sid);

    public static WebhookEvent ScreenUnpublished(Guid channelId, Guid userId, string trackSid = "TR_screen", string sid = "PA_1") =>
        TrackEvent("track_unpublished", channelId, userId, TrackSource.ScreenShare, trackSid, sid);

    /// <summary>Carga útil (segunda parte) de un JWT, sin verificarla.</summary>
    public static JsonElement Payload(string jwt)
    {
        var part = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        part = part.PadRight(part.Length + (4 - part.Length % 4) % 4, '=');
        return JsonDocument.Parse(Convert.FromBase64String(part)).RootElement.Clone();
    }

    public static string TokenUrl(World w, Guid channelId) => $"{w.Base}/channels/{channelId}/voice/token";

    public static Func<JsonElement, bool> Channel(Guid channelId) => p => p.GetProperty("channelId").GetGuid() == channelId;

    public static Func<JsonElement, bool> Names(Guid channelId, params string[] names) => p =>
        p.GetProperty("channelId").GetGuid() == channelId
        && p.GetProperty("participants").EnumerateArray().Select(x => x.GetProperty("displayName").GetString()!).SequenceEqual(names);
}

public sealed record VoiceToken(string Url, string Token, string Room, bool E2ee = false);
