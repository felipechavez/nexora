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

namespace Nexora.Api.Tests;

/// <summary>Avatar del usuario: subida, lectura, borrado y limpieza (incremento 2 de «perfil y cuenta»).</summary>
public class AvatarTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    [Theory]
    [InlineData("image/png")]
    [InlineData("image/jpeg")]
    [InlineData("image/webp")]
    public async Task Acepta_png_jpeg_y_webp_y_guarda_el_objeto(string type)
    {
        var session = await factory.CreateUserAsync();
        var body = type switch { "image/png" => TestImages.Png(), "image/jpeg" => TestImages.Jpeg(), _ => TestImages.WebP() };

        var response = await PutAvatar(session, body, type);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        var user = JsonSerializer.Deserialize<AvatarUser>(json, Json.Options)!;
        Assert.NotNull(user.AvatarId);
        Assert.DoesNotContain("avatarcontenttype", json.ToLowerInvariant());
        Assert.Equal(body.Length, await Storage.GetSizeAsync(KeyOf(session.UserId, user.AvatarId!.Value), default));
        Assert.Equal(user.AvatarId, (await (await session.Get("/api/me")).ReadAsync<AvatarUser>()).AvatarId);
    }

    [Fact]
    public async Task Rechaza_con_400_bytes_falsos_gif_svg_vacio_y_tipo_que_no_coincide()
    {
        var session = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAvatar(session, new byte[200], "image/png")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAvatar(session, TestImages.Gif(), "image/gif")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAvatar(session, TestImages.Gif(), "image/png")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAvatar(session, TestImages.Svg(), "image/svg+xml")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAvatar(session, [], "image/png")).StatusCode);
        // Imagen válida pero declarada con otro tipo, o sin Content-Type.
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAvatar(session, TestImages.Png(), "image/jpeg")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAvatar(session, TestImages.Png(), null)).StatusCode);
        Assert.Null((await (await session.Get("/api/me")).ReadAsync<AvatarUser>()).AvatarId);
    }

    [Fact]
    public async Task Un_cuerpo_de_mas_de_512_KB_da_413_y_uno_justo_en_el_limite_no()
    {
        var session = await factory.CreateUserAsync();
        const int max = 512 * 1024;
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await PutAvatar(session, new byte[max + 1], "image/png")).StatusCode);

        var png = TestImages.Png();
        var padded = new byte[max];
        // PNG válido de exactamente 512 KB: la firma y la cabecera al principio, IEND al final.
        png.AsSpan(0, png.Length - 12).CopyTo(padded);
        png.AsSpan(png.Length - 12).CopyTo(padded.AsSpan(max - 12));
        Assert.Equal(HttpStatusCode.OK, (await PutAvatar(session, padded, "image/png")).StatusCode);
    }

    [Fact]
    public async Task Una_segunda_subida_cambia_el_avatarId_y_la_limpieza_borra_el_objeto_anterior()
    {
        var session = await factory.CreateUserAsync();
        var first = (await (await PutAvatar(session, TestImages.Png(), "image/png")).ReadAsync<AvatarUser>()).AvatarId!.Value;
        var second = (await (await PutAvatar(session, TestImages.Jpeg(), "image/jpeg")).ReadAsync<AvatarUser>()).AvatarId!.Value;

        Assert.NotEqual(first, second);
        Assert.Equal(1, await QueuedAsync(KeyOf(session.UserId, first)));
        Assert.Equal(0, await QueuedAsync(KeyOf(session.UserId, second)));

        await Cleanup.RunOnceAsync(default);
        Assert.Null(await Storage.GetSizeAsync(KeyOf(session.UserId, first), default));
        Assert.NotNull(await Storage.GetSizeAsync(KeyOf(session.UserId, second), default));
        Assert.Equal(0, await QueuedAsync(KeyOf(session.UserId, first)));
    }

    [Fact]
    public async Task Subir_y_quitar_emiten_UserUpdated_a_companeros_y_no_a_extranos()
    {
        var w = await World.CreateAsync(factory);
        await using var mate = await HubProbe.ConnectAsync(factory, w.Owner);
        await using var stranger = await HubProbe.ConnectAsync(factory, w.Outsider);
        bool Mine(JsonElement p) => p.GetProperty("userId").GetGuid() == w.Member.UserId;

        var uploaded = await (await PutAvatar(w.Member, TestImages.Png(), "image/png")).ReadAsync<AvatarUser>();
        var evt = await mate.WaitForAsync(ChatEvents.UserUpdated, p => Mine(p) && p.GetProperty("avatarId").ValueKind == JsonValueKind.String);
        Assert.Equal(uploaded.AvatarId, evt.GetProperty("avatarId").GetGuid());
        await stranger.AssertNoneAsync(ChatEvents.UserUpdated, Mine);

        var members = await (await w.Owner.Get($"{w.Base}/members")).ReadAsync<List<Nexora.Api.Servers.MemberResponse>>();
        Assert.Equal(uploaded.AvatarId, members.Single(m => m.UserId == w.Member.UserId).AvatarId);

        var removed = await w.Member.Delete("/api/me/avatar");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        await mate.WaitForAsync(ChatEvents.UserUpdated, p => Mine(p) && p.GetProperty("avatarId").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Delete_devuelve_200_con_avatarId_nulo_y_encola_la_clave()
    {
        var session = await factory.CreateUserAsync();
        var uploaded = (await (await PutAvatar(session, TestImages.Png(), "image/png")).ReadAsync<AvatarUser>()).AvatarId!.Value;

        var response = await session.Delete("/api/me/avatar");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var user = await response.ReadAsync<AvatarUser>();
        Assert.Null(user.AvatarId);
        Assert.Equal(session.Email, user.Email);
        Assert.Equal(1, await QueuedAsync(KeyOf(session.UserId, uploaded)));
        Assert.Equal(HttpStatusCode.NotFound, (await session.Get($"/api/users/{session.UserId}/avatar")).StatusCode);

        // Sin avatar, quitar es idempotente.
        Assert.Equal(HttpStatusCode.OK, (await session.Delete("/api/me/avatar")).StatusCode);
    }

    [Fact]
    public async Task La_url_es_para_el_dueno_y_los_companeros_y_los_extranos_reciben_404()
    {
        var w = await World.CreateAsync(factory);
        var body = TestImages.Png();
        await PutAvatar(w.Member, body, "image/png");
        var url = $"/api/users/{w.Member.UserId}/avatar";

        var before = DateTimeOffset.UtcNow;
        var own = await (await w.Member.Get(url)).ReadAsync<UrlBody>();
        var mate = await (await w.Owner.Get(url)).ReadAsync<UrlBody>();
        Assert.InRange((own.ExpiresAt - before).TotalMinutes, 59, 61);
        Assert.InRange((mate.ExpiresAt - before).TotalMinutes, 59, 61);

        var fetched = await S3.GetAsync(mate.Url);
        Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
        Assert.Equal("image/png", fetched.Content.Headers.ContentType?.MediaType);
        Assert.Equal(body, await fetched.Content.ReadAsByteArrayAsync());

        var stranger = await w.Outsider.Get(url);
        var noAvatar = await w.Outsider.Get($"/api/users/{w.Owner.UserId}/avatar");
        var unknown = await w.Outsider.Get($"/api/users/{Guid.NewGuid()}/avatar");
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, noAvatar.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        // Indistinguibles: mismo cuerpo salvo los identificadores de traza.
        Assert.Equal(await Detail(stranger), await Detail(noAvatar));
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateAnonymous().GetAsync(url)).StatusCode);
    }

    private static async Task<string?> Detail(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString();

    [Fact]
    public async Task Borrar_la_cuenta_con_avatar_encola_su_clave_y_la_limpieza_borra_el_objeto()
    {
        var w = await World.CreateAsync(factory);
        var avatarId = (await (await PutAvatar(w.Member, TestImages.Png(), "image/png")).ReadAsync<AvatarUser>()).AvatarId!.Value;
        var key = KeyOf(w.Member.UserId, avatarId);
        Assert.NotNull(await Storage.GetSizeAsync(key, default));

        var response = await w.Member.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "ELIMINAR" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        Assert.Equal(1, await QueuedAsync(key));
        var row = await factory.WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == w.Member.UserId));
        Assert.Null(row.AvatarId);
        Assert.Null(row.AvatarContentType);

        await Cleanup.RunOnceAsync(default);
        Assert.Null(await Storage.GetSizeAsync(key, default));
        Assert.Equal(0, await QueuedAsync(key));
    }
}
