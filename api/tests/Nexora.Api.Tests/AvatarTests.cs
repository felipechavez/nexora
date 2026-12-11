using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Nexora.Api.Account;
using Nexora.Api.Attachments;
using Nexora.Api.Auth;
using Nexora.Api.Realtime;
using Nexora.Api.Tests.Support;
using TUnit.Assertions.Enums;

namespace Nexora.Api.Tests;

/// <summary>Avatar del usuario: subida, lectura, borrado y limpieza (incremento 2 de «perfil y cuenta»).</summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(AvatarTests))]
[ParallelGroup(Tandas.T2)]
public class AvatarTests(ApiFactory factory)
{
    private static readonly HttpClient S3 = new();

    private IObjectStorage Storage => factory.Services.GetRequiredService<IObjectStorage>();
    private AttachmentCleanupService Cleanup =>
        factory.Services.GetServices<IHostedService>().OfType<AttachmentCleanupService>().Single();

    private static Task<HttpResponseMessage> PutAvatar(Session session, byte[] body, string? contentType)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/me/avatar") { Content = new ByteArrayContent(body) };
        if (contentType is not null) request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        return session.Http.SendAsync(request);
    }

    private sealed record AvatarUser(Guid Id, string DisplayName, string Email, Guid? AvatarId);
    private sealed record UrlBody(string Url, DateTimeOffset ExpiresAt);

    private static string KeyOf(Guid userId, Guid avatarId) => $"avatars/{userId:N}/{avatarId:N}";

    private Task<int> QueuedAsync(string key) => factory.WithDbAsync(db => db.ObjectDeletions.CountAsync(d => d.ObjectKey == key));

    [Test]
    [Arguments("image/png")]
    [Arguments("image/jpeg")]
    [Arguments("image/webp")]
    public async Task Acepta_png_jpeg_y_webp_y_guarda_el_objeto(string type)
    {
        var session = await factory.CreateUserAsync();
        var body = type switch { "image/png" => TestImages.Png(), "image/jpeg" => TestImages.Jpeg(), _ => TestImages.WebP() };

        var response = await PutAvatar(session, body, type);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync();
        var user = JsonSerializer.Deserialize<AvatarUser>(json, Json.Options)!;
        await Assert.That(user.AvatarId).IsNotNull();
        await Assert.That(json.ToLowerInvariant()).DoesNotContain("avatarcontenttype");
        await Assert.That(await Storage.GetSizeAsync(KeyOf(session.UserId, user.AvatarId!.Value), default)).IsEqualTo(body.Length);
        await Assert.That((await (await session.Get("/api/me")).ReadAsync<AvatarUser>()).AvatarId).IsEqualTo(user.AvatarId);
    }

    [Test]
    public async Task Rechaza_con_400_bytes_falsos_gif_svg_vacio_y_tipo_que_no_coincide()
    {
        var session = await factory.CreateUserAsync();
        await Assert.That((await PutAvatar(session, new byte[200], "image/png")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await PutAvatar(session, TestImages.Gif(), "image/gif")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await PutAvatar(session, TestImages.Gif(), "image/png")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await PutAvatar(session, TestImages.Svg(), "image/svg+xml")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await PutAvatar(session, [], "image/png")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        // Imagen válida pero declarada con otro tipo, o sin Content-Type.
        await Assert.That((await PutAvatar(session, TestImages.Png(), "image/jpeg")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await PutAvatar(session, TestImages.Png(), null)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await (await session.Get("/api/me")).ReadAsync<AvatarUser>()).AvatarId).IsNull();
    }

    [Test]
    public async Task Un_cuerpo_de_mas_de_512_KB_da_413_y_uno_justo_en_el_limite_no()
    {
        var session = await factory.CreateUserAsync();
        const int max = 512 * 1024;
        await Assert.That((await PutAvatar(session, new byte[max + 1], "image/png")).StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);

        var png = TestImages.Png();
        var padded = new byte[max];
        // PNG válido de exactamente 512 KB: la firma y la cabecera al principio, IEND al final.
        png.AsSpan(0, png.Length - 12).CopyTo(padded);
        png.AsSpan(png.Length - 12).CopyTo(padded.AsSpan(max - 12));
        await Assert.That((await PutAvatar(session, padded, "image/png")).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Una_segunda_subida_cambia_el_avatarId_y_la_limpieza_borra_el_objeto_anterior()
    {
        var session = await factory.CreateUserAsync();
        var first = (await (await PutAvatar(session, TestImages.Png(), "image/png")).ReadAsync<AvatarUser>()).AvatarId!.Value;
        var second = (await (await PutAvatar(session, TestImages.Jpeg(), "image/jpeg")).ReadAsync<AvatarUser>()).AvatarId!.Value;

        await Assert.That(second).IsNotEqualTo(first);
        await Assert.That(await QueuedAsync(KeyOf(session.UserId, first))).IsEqualTo(1);
        await Assert.That(await QueuedAsync(KeyOf(session.UserId, second))).IsEqualTo(0);

        await Cleanup.RunOnceAsync(default);
        await Assert.That(await Storage.GetSizeAsync(KeyOf(session.UserId, first), default)).IsNull();
        await Assert.That(await Storage.GetSizeAsync(KeyOf(session.UserId, second), default)).IsNotNull();
        await Assert.That(await QueuedAsync(KeyOf(session.UserId, first))).IsEqualTo(0);
    }

    [Test]
    public async Task Subir_y_quitar_emiten_UserUpdated_a_companeros_y_no_a_extranos()
    {
        var w = await World.CreateAsync(factory);
        await using var mate = await HubProbe.ConnectAsync(factory, w.Owner);
        await using var stranger = await HubProbe.ConnectAsync(factory, w.Outsider);
        bool Mine(JsonElement p) => p.GetProperty("userId").GetGuid() == w.Member.UserId;

        var uploaded = await (await PutAvatar(w.Member, TestImages.Png(), "image/png")).ReadAsync<AvatarUser>();
        var evt = await mate.WaitForAsync(ChatEvents.UserUpdated, p => Mine(p) && p.GetProperty("avatarId").ValueKind == JsonValueKind.String);
        await Assert.That(evt.GetProperty("avatarId").GetGuid()).IsEqualTo(uploaded.AvatarId);
        await stranger.AssertNoneAsync(ChatEvents.UserUpdated, Mine);

        var members = await (await w.Owner.Get($"{w.Base}/members")).ReadAsync<List<Nexora.Api.Servers.MemberResponse>>();
        await Assert.That(members.Single(m => m.UserId == w.Member.UserId).AvatarId).IsEqualTo(uploaded.AvatarId);

        var removed = await w.Member.Delete("/api/me/avatar");
        await Assert.That(removed.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await mate.WaitForAsync(ChatEvents.UserUpdated, p => Mine(p) && p.GetProperty("avatarId").ValueKind == JsonValueKind.Null);
    }

    [Test]
    public async Task Delete_devuelve_200_con_avatarId_nulo_y_encola_la_clave()
    {
        var session = await factory.CreateUserAsync();
        var uploaded = (await (await PutAvatar(session, TestImages.Png(), "image/png")).ReadAsync<AvatarUser>()).AvatarId!.Value;

        var response = await session.Delete("/api/me/avatar");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var user = await response.ReadAsync<AvatarUser>();
        await Assert.That(user.AvatarId).IsNull();
        await Assert.That(user.Email).IsEqualTo(session.Email);
        await Assert.That(await QueuedAsync(KeyOf(session.UserId, uploaded))).IsEqualTo(1);
        await Assert.That((await session.Get($"/api/users/{session.UserId}/avatar")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        // Sin avatar, quitar es idempotente.
        await Assert.That((await session.Delete("/api/me/avatar")).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task La_url_es_para_el_dueno_y_los_companeros_y_los_extranos_reciben_404()
    {
        var w = await World.CreateAsync(factory);
        var body = TestImages.Png();
        await PutAvatar(w.Member, body, "image/png");
        var url = $"/api/users/{w.Member.UserId}/avatar";

        var before = DateTimeOffset.UtcNow;
        var own = await (await w.Member.Get(url)).ReadAsync<UrlBody>();
        var mate = await (await w.Owner.Get(url)).ReadAsync<UrlBody>();
        await Assert.That((own.ExpiresAt - before).TotalMinutes).IsBetween(59, 61);
        await Assert.That((mate.ExpiresAt - before).TotalMinutes).IsBetween(59, 61);

        var fetched = await S3.GetAsync(mate.Url);
        await Assert.That(fetched.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(fetched.Content.Headers.ContentType?.MediaType).IsEqualTo("image/png");
        await Assert.That(await fetched.Content.ReadAsByteArrayAsync()).IsEquivalentTo(body, CollectionOrdering.Matching);

        var stranger = await w.Outsider.Get(url);
        var noAvatar = await w.Outsider.Get($"/api/users/{w.Owner.UserId}/avatar");
        var unknown = await w.Outsider.Get($"/api/users/{Guid.NewGuid()}/avatar");
        await Assert.That(stranger.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(noAvatar.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        // Indistinguibles: mismo cuerpo salvo los identificadores de traza.
        await Assert.That(await Detail(noAvatar)).IsEqualTo(await Detail(stranger));
        await Assert.That((await factory.CreateAnonymous().GetAsync(url)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    private static async Task<string?> Detail(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString();

    [Test]
    public async Task Borrar_la_cuenta_con_avatar_encola_su_clave_y_la_limpieza_borra_el_objeto()
    {
        var w = await World.CreateAsync(factory);
        var avatarId = (await (await PutAvatar(w.Member, TestImages.Png(), "image/png")).ReadAsync<AvatarUser>()).AvatarId!.Value;
        var key = KeyOf(w.Member.UserId, avatarId);
        await Assert.That(await Storage.GetSizeAsync(key, default)).IsNotNull();

        var response = await w.Member.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "ELIMINAR" });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        await Assert.That(await QueuedAsync(key)).IsEqualTo(1);
        var row = await factory.WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == w.Member.UserId));
        await Assert.That(row.AvatarId).IsNull();
        await Assert.That(row.AvatarContentType).IsNull();

        await Cleanup.RunOnceAsync(default);
        await Assert.That(await Storage.GetSizeAsync(key, default)).IsNull();
        await Assert.That(await QueuedAsync(key)).IsEqualTo(0);
    }
}
