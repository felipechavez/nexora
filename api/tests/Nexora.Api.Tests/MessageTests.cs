using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Messages;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

public class MessageTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string Url(World w, Guid? channel = null) =>
        $"{w.Base}/channels/{channel ?? w.GeneralChannelId}/messages";

    private static async Task<MessageDto> SendAsync(World w, Session who, string content, Guid? channel = null)
    {
        var response = await who.Post(Url(w, channel), new { content });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<MessageDto>();
    }

    [Fact]
    public async Task Crear_devuelve_el_mensaje_con_autor_y_id_v7()
    {
        var w = await World.CreateAsync(factory);
        var message = await SendAsync(w, w.Member, "  hola  ");

        Assert.Equal("hola", message.Content);
        Assert.Equal(w.Member.UserId, message.Author.Id);
        Assert.Equal("Miembro", message.Author.DisplayName);
        Assert.False(message.Deleted);
        Assert.Null(message.EditedAt);
        Assert.Equal(7, message.Id.ToString()[14] - '0');
    }

    [Fact]
    public async Task Contenido_invalido_da_400()
    {
        var w = await World.CreateAsync(factory);
        foreach (var content in new[] { "", "   ", new string('a', 2001), "mal\u0000texto" })
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Post(Url(w), new { content })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await w.Owner.Post(Url(w), new { content = new string('a', 2000) })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await w.Owner.Post(Url(w), new { content = "línea 1\nlínea 2" })).StatusCode);
    }

    [Fact]
    public async Task Paginacion_por_cursor_del_mas_nuevo_al_mas_antiguo()
    {
        var w = await World.CreateAsync(factory);
        var sent = new List<MessageDto>();
        for (var i = 0; i < 7; i++) sent.Add(await SendAsync(w, w.Owner, $"m{i}"));

        var first = await (await w.Member.Get($"{Url(w)}?limit=3")).ReadAsync<MessagePage>();
        Assert.Equal(["m6", "m5", "m4"], first.Items.Select(m => m.Content));
        Assert.True(first.HasMore);

        var second = await (await w.Member.Get($"{Url(w)}?limit=3&before={first.Items[^1].Id}")).ReadAsync<MessagePage>();
        Assert.Equal(["m3", "m2", "m1"], second.Items.Select(m => m.Content));
        Assert.True(second.HasMore);

        var third = await (await w.Member.Get($"{Url(w)}?limit=3&before={second.Items[^1].Id}")).ReadAsync<MessagePage>();
        Assert.Equal(["m0"], third.Items.Select(m => m.Content));
        Assert.False(third.HasMore);

        var exact = await (await w.Member.Get($"{Url(w)}?limit=7")).ReadAsync<MessagePage>();
        Assert.Equal(7, exact.Items.Count);
        Assert.False(exact.HasMore);
    }

    [Fact]
    public async Task Limite_por_defecto_50_y_maximo_100()
    {
        var w = await World.CreateAsync(factory);
        await factory.WithDbAsync(async db =>
        {
            for (var i = 0; i < 60; i++)
                db.Messages.Add(new Message
                {
                    Id = MessageSupport.NextId(TimeProvider.System), ChannelId = w.GeneralChannelId,
                    AuthorId = w.Owner.UserId, Content = $"x{i}", CreatedAt = DateTimeOffset.UtcNow,
                });
            await db.SaveChangesAsync();
        });

        var page = await (await w.Owner.Get(Url(w))).ReadAsync<MessagePage>();
        Assert.Equal(50, page.Items.Count);
        Assert.True(page.HasMore);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Get($"{Url(w)}?limit=101")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Get($"{Url(w)}?limit=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Get($"{Url(w)}?before=no-es-un-guid")).StatusCode);
    }

    [Fact]
    public async Task Canal_de_voz_da_400_y_canal_ajeno_o_no_miembro_da_404()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Post(Url(w, voice.Id), new { content = "hola" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Get(Url(w, voice.Id))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await w.Outsider.Get(Url(w))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Outsider.Post(Url(w), new { content = "hola" })).StatusCode);

        // El canal de otro servidor no se alcanza usando el servidor propio.
        var other = await World.CreateAsync(factory);
        var url = $"/api/servers/{w.ServerId}/channels/{other.GeneralChannelId}/messages";
        Assert.Equal(HttpStatusCode.NotFound, (await w.Owner.Get(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Owner.Post(url, new { content = "hola" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateAnonymous().GetAsync(Url(w))).StatusCode);
    }

    [Fact]
    public async Task Solo_el_autor_edita()
    {
        var w = await World.CreateAsync(factory);
        var message = await SendAsync(w, w.Member, "original");
        var url = $"{Url(w)}/{message.Id}";

        Assert.Equal(HttpStatusCode.Forbidden, (await w.Admin.Patch(url, new { content = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Owner.Patch(url, new { content = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Outsider.Patch(url, new { content = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Member.Patch(url, new { content = " " })).StatusCode);

        var edited = await (await w.Member.Patch(url, new { content = "editado" })).ReadAsync<MessageDto>();
        Assert.Equal("editado", edited.Content);
        Assert.NotNull(edited.EditedAt);
        var page = await (await w.Member.Get(Url(w))).ReadAsync<MessagePage>();
        Assert.Equal("editado", page.Items.Single().Content);
    }

    [Fact]
    public async Task Borrar_lo_hace_el_autor_o_un_admin_y_deja_un_marcador()
    {
        var w = await World.CreateAsync(factory);
        var byMember = await SendAsync(w, w.Member, "mío");
        var byOwner = await SendAsync(w, w.Owner, "de la propietaria");
        var third = await SendAsync(w, w.Member, "otro mío");

        Assert.Equal(HttpStatusCode.Forbidden, (await w.Member.Delete($"{Url(w)}/{byOwner.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Outsider.Delete($"{Url(w)}/{byMember.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Member.Delete($"{Url(w)}/{byMember.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Admin.Delete($"{Url(w)}/{third.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Member.Delete($"{Url(w)}/{byMember.Id}")).StatusCode); // idempotente
        Assert.Equal(HttpStatusCode.NotFound, (await w.Member.Patch($"{Url(w)}/{byMember.Id}", new { content = "x" })).StatusCode);

        var page = await (await w.Owner.Get(Url(w))).ReadAsync<MessagePage>();
        Assert.Equal(3, page.Items.Count);
        var marker = page.Items.Single(m => m.Id == byMember.Id);
        Assert.True(marker.Deleted);
        Assert.Equal("", marker.Content);
        Assert.Empty(marker.Mentions);
        Assert.Empty(marker.Attachments);
        Assert.Equal(w.Member.UserId, marker.Author.Id);
        Assert.False(page.Items.Single(m => m.Id == byOwner.Id).Deleted);
    }

    [Fact]
    public async Task Menciones_solo_de_miembros_y_maximo_20()
    {
        var w = await World.CreateAsync(factory);
        var ghost = Guid.NewGuid();
        var text = $"hola <@{w.Member.UserId}> y <@{w.Outsider.UserId}> y <@{ghost}> y <@{w.Member.UserId}> y <@no-es-id>";
        var message = await SendAsync(w, w.Owner, text);
        Assert.Equal([w.Member.UserId], message.Mentions);
        Assert.Equal(text, message.Content);

        var edited = await (await w.Owner.Patch($"{Url(w)}/{message.Id}", new { content = $"<@{w.Admin.UserId}> <@{w.Member.UserId}>" }))
            .ReadAsync<MessageDto>();
        Assert.Equal(new[] { w.Admin.UserId, w.Member.UserId }.Order(), edited.Mentions.Order());
        var listed = await (await w.Owner.Get(Url(w))).ReadAsync<MessagePage>();
        Assert.Equal(2, listed.Items.Single().Mentions.Count);

        var twenty = string.Concat(Enumerable.Range(0, 20).Select(_ => $"<@{Guid.NewGuid()}>"));
        Assert.Equal(HttpStatusCode.Created, (await w.Owner.Post(Url(w), new { content = twenty })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Owner.Post(Url(w), new { content = twenty + $"<@{Guid.NewGuid()}>" })).StatusCode);

        await SendAsync(w, w.Owner, "sin menciones");
        Assert.Equal(2, await factory.WithDbAsync(db => db.MessageMentions.CountAsync(m => m.MessageId == message.Id)));
    }

    [Fact]
    public async Task Quien_deja_de_ser_miembro_ya_no_lee_ni_escribe()
    {
        var w = await World.CreateAsync(factory);
        await SendAsync(w, w.Owner, "hola");
        Assert.Equal(HttpStatusCode.OK, (await w.Member.Get(Url(w))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Member.Get(Url(w))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Member.Post(Url(w), new { content = "hola" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Member.Get($"{w.Base}/unread")).StatusCode);
    }

    [Fact]
    public async Task Limite_por_usuario_al_editar_borrar_y_pedir_subidas()
    {
        await using var limited = new ApiFactory();
        await limited.InitializeAsync();
        limited.Settings["RateLimiting:Enabled"] = "true";
        limited.Settings["RateLimiting:AuthPermitLimit"] = "1000";
        limited.Settings["RateLimiting:EditsPermitLimit"] = "2";
        limited.Settings["RateLimiting:EditsWindowSeconds"] = "60";
        limited.Settings["RateLimiting:UploadsPermitLimit"] = "2";
        limited.Settings["RateLimiting:UploadsWindowSeconds"] = "60";
        var w = await World.CreateAsync(limited);
        var m1 = await SendAsync(w, w.Member, "uno");
        var m2 = await SendAsync(w, w.Member, "dos");
        var other = await SendAsync(w, w.Owner, "otro");

        Assert.Equal(HttpStatusCode.OK, (await w.Member.Patch($"{Url(w)}/{m1.Id}", new { content = "a" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await w.Member.Delete($"{Url(w)}/{m2.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.Member.Patch($"{Url(w)}/{m1.Id}", new { content = "b" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.Member.Delete($"{Url(w)}/{m1.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Owner.Patch($"{Url(w)}/{other.Id}", new { content = "c" })).StatusCode); // otro usuario

        var upload = new { fileName = "a.bin", contentType = "application/octet-stream", size = 1 };
        var uploads = $"{w.Base}/channels/{w.GeneralChannelId}/attachments";
        Assert.Equal(HttpStatusCode.Created, (await w.Member.Post(uploads, upload)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await w.Member.Post(uploads, upload)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.Member.Post(uploads, upload)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await w.Owner.Post(uploads, upload)).StatusCode);
    }

    [Fact]
    public async Task Editar_mientras_se_borra_no_deja_contenido_en_el_mensaje_borrado()
    {
        var pause = new PauseInterceptor(sql => sql.StartsWith("SELECT", StringComparison.Ordinal) && sql.Contains("FROM \"Messages\""));
        await using var f = new ApiFactory();
        await f.InitializeAsync();
        f.ConfigureTestServices = s => s.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>(pause);
        var w = await World.CreateAsync(f);
        await using var watcher = await HubProbe.ConnectAsync(f, w.Owner);
        var message = await SendAsync(w, w.Member, "original");

        // La edición ya leyó el mensaje (vivo) y se queda parada; entonces se borra.
        pause.Arm();
        var edit = w.Member.Patch($"{Url(w)}/{message.Id}", new { content = "contenido nuevo" });
        Assert.True(await pause.Entered.WaitAsync(10_000));
        Assert.Equal(HttpStatusCode.NoContent, (await w.Member.Delete($"{Url(w)}/{message.Id}")).StatusCode);
        pause.Release.Release();

        Assert.Equal(HttpStatusCode.NotFound, (await edit).StatusCode);
        var stored = await f.WithDbAsync(db => db.Messages.AsNoTracking().SingleAsync(m => m.Id == message.Id));
        Assert.Equal("", stored.Content);
        Assert.NotNull(stored.DeletedAt);
        await watcher.WaitForAsync(Nexora.Api.Realtime.ChatEvents.MessageDeleted);
        await watcher.AssertNoneAsync(Nexora.Api.Realtime.ChatEvents.MessageUpdated);
    }

    [Fact]
    public async Task Borrados_simultaneos_del_mismo_mensaje_con_adjuntos_no_dan_error()
    {
        var w = await World.CreateAsync(factory);
        var up = await (await w.Member.Post($"{w.Base}/channels/{w.GeneralChannelId}/attachments",
            new { fileName = "a.bin", contentType = "application/octet-stream", size = 3 })).ReadAsync<Nexora.Api.Attachments.UploadResponse>();
        using (var s3 = new HttpClient())
        {
            var put = new HttpRequestMessage(HttpMethod.Put, up.UploadUrl) { Content = new ByteArrayContent(new byte[3]) };
            put.Content.Headers.ContentType = new("application/octet-stream");
            Assert.Equal(HttpStatusCode.OK, (await s3.SendAsync(put)).StatusCode);
        }
        var created = await w.Member.Post(Url(w), new { content = "con adjunto", attachmentIds = new[] { up.AttachmentId } });
        var message = await created.ReadAsync<MessageDto>();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => w.Member.Delete($"{Url(w)}/{message.Id}")));
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        Assert.Equal(1, await factory.WithDbAsync(db => db.ObjectDeletions.CountAsync(d => d.ObjectKey.EndsWith(up.AttachmentId.ToString("N")))));
    }

    [Fact]
    public async Task Limite_de_mensajes_por_usuario()
    {
        await using var limited = new ApiFactory();
        await limited.InitializeAsync();
        limited.Settings["RateLimiting:Enabled"] = "true";
        limited.Settings["RateLimiting:AuthPermitLimit"] = "1000";
        limited.Settings["RateLimiting:MessagesPermitLimit"] = "3";
        limited.Settings["RateLimiting:MessagesWindowSeconds"] = "60";
        var w = await World.CreateAsync(limited);

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Created, (await w.Owner.Post(Url(w), new { content = "a" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await w.Owner.Post(Url(w), new { content = "a" })).StatusCode);
        // Otro usuario tiene su propio límite; leer no cuenta.
        Assert.Equal(HttpStatusCode.Created, (await w.Member.Post(Url(w), new { content = "b" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Owner.Get(Url(w))).StatusCode);
    }
}
