using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Tests.Support;
using TUnit.Assertions.Enums;

namespace Nexora.Api.Tests;

/// <summary>
/// Inventario literal de los endpoints (método, patrón, autorización y política de límite). Fija el contrato de rutas
/// antes y después de reorganizar la API: si una ruta se pierde, cambia de límite o deja de exigir autorización, falla.
/// El patrón es <c>RoutePattern.RawText</c> sin la barra final (salvo la raíz «/»): <c>/api/servers</c> y <c>/api/servers/</c>
/// se enrutan igual, y según cómo se construya el grupo (sufijo vacío o ausente) el texto crudo cambia sin que cambie la ruta
/// pública. Así reorganizar los grupos no obliga a tocar la lista esperada.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(EndpointMapTests))]
[ParallelGroup(Tandas.T3)]
public class EndpointMapTests(ApiFactory factory)
{
    private const string S = "/api/servers/{serverId:guid}";
    private const string Ch = S + "/channels/{channelId:guid}";

    private const string Auth = "authorize";
    private const string Anon = "anonymous";

    // Las 49 filas de RF-05 (en su orden) más /health, el webhook de LiveKit y el hub con su negotiate.
    private static readonly string[] Expected =
    [
        Row("POST", "/api/auth/register", Anon, "auth"),
        Row("POST", "/api/auth/login", Anon, "auth"),
        Row("POST", "/api/auth/refresh", Anon, "auth"),
        Row("POST", "/api/auth/logout", Anon, "auth"),
        Row("GET", "/api/me", Auth, "-"),
        Row("PATCH", "/api/me/", Auth, "account"),
        Row("PUT", "/api/me/email", Auth, "account"),
        Row("POST", "/api/auth/password", Auth, "account"),
        Row("POST", "/api/auth/logout-all", Auth, "account"),
        Row("POST", "/api/auth/delete-account", Auth, "account"),
        Row("PUT", "/api/me/avatar/", Auth, "account"),
        Row("DELETE", "/api/me/avatar/", Auth, "account"),
        Row("GET", "/api/users/{id:guid}/avatar", Auth, "-"),
        Row("POST", "/api/servers/", Auth, "-"),
        Row("GET", "/api/servers/", Auth, "-"),
        Row("GET", S, Auth, "-"),
        Row("PATCH", S, Auth, "-"),
        Row("DELETE", S, Auth, "-"),
        Row("GET", S + "/members/", Auth, "-"),
        Row("DELETE", S + "/members/me", Auth, "-"),
        Row("PATCH", S + "/members/{userId:guid}", Auth, "-"),
        Row("DELETE", S + "/members/{userId:guid}", Auth, "-"),
        Row("GET", S + "/channels/", Auth, "-"),
        Row("POST", S + "/channels/", Auth, "-"),
        Row("PATCH", Ch, Auth, "-"),
        Row("DELETE", Ch, Auth, "-"),
        Row("POST", S + "/invites/", Auth, "-"),
        Row("GET", S + "/invites/", Auth, "-"),
        Row("DELETE", S + "/invites/{inviteId:guid}", Auth, "-"),
        Row("POST", "/api/invites/{code}/accept", Auth, "-"),
        Row("GET", Ch + "/messages/", Auth, "-"),
        Row("POST", Ch + "/messages/", Auth, "messages"),
        Row("PATCH", Ch + "/messages/{messageId:guid}", Auth, "message-edits"),
        Row("DELETE", Ch + "/messages/{messageId:guid}", Auth, "message-edits"),
        Row("PUT", Ch + "/read", Auth, "-"),
        Row("GET", S + "/unread", Auth, "-"),
        Row("POST", Ch + "/attachments/", Auth, "uploads"),
        Row("GET", Ch + "/attachments/{attachmentId:guid}", Auth, "-"),
        Row("POST", Ch + "/voice/token", Auth, "voice"),
        Row("GET", S + "/voice", Auth, "-"),
        Row("PUT", S + "/voice/me", Auth, "voice-state"),
        Row("GET", S + "/bans", Auth, "-"),
        Row("PUT", S + "/bans/{userId:guid}", Auth, "message-edits"),
        Row("DELETE", S + "/bans/{userId:guid}", Auth, "message-edits"),
        Row("PUT", S + "/voice/mutes/{userId:guid}", Auth, "voice-state"),
        Row("DELETE", S + "/voice/mutes/{userId:guid}", Auth, "voice-state"),
        Row("POST", S + "/voice/{userId:guid}/disconnect", Auth, "voice-state"),
        Row("POST", S + "/voice/{userId:guid}/stop-screen", Auth, "voice-state"),
        Row("GET", S + "/moderation-log", Auth, "-"),
        // Fuera de las 49: salud, webhook de LiveKit (anónimo, firmado) y el hub de SignalR (sin método HTTP en los metadatos).
        Row("GET", "/health", Anon, "-"),
        Row("POST", "/api/livekit/webhook", Anon, "-"),
        Row("ANY", "/hubs/chat", Auth, "-"),
        Row("ANY", "/hubs/chat/negotiate", Auth, "-"),
    ];

    private static string Row(string method, string pattern, string access, string limit) =>
        $"{method} {(pattern.Length > 1 ? pattern.TrimEnd('/') : pattern)} | {access} | {limit}";

    private IEnumerable<string> Actual() =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(e =>
        {
            var methods = e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            var method = methods is { Count: > 0 } ? string.Join(",", methods) : "ANY";
            // AllowAnonymous manda sobre RequireAuthorization, igual que en el middleware de autorización.
            var access = e.Metadata.GetMetadata<IAllowAnonymous>() is not null ? Anon
                : e.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0 ? Auth
                : "none";
            var limit = e.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().LastOrDefault()?.PolicyName ?? "-";
            return Row(method, e.RoutePattern.RawText!, access, limit);
        });

    [Test]
    public async Task El_inventario_de_endpoints_es_el_esperado()
    {
        // 49 filas de RF-05 + health + webhook + hub + negotiate, sin repetidos.
        await Assert.That(Expected.Length).IsEqualTo(53);
        await Assert.That(Expected.Distinct().Count()).IsEqualTo(Expected.Length);
        await Assert.That(Actual().Order(StringComparer.Ordinal).ToList()).IsEquivalentTo(Expected.Order(StringComparer.Ordinal).ToList(), CollectionOrdering.Matching);
    }
}
