using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Messages;
using Nexora.Api.Tests.Support;
using TUnit.Assertions.Enums;

namespace Nexora.Api.Tests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(MessageTests))]
[ParallelGroup(Tandas.T1)]
public class MessageTests(ApiFactory factory)
{
    private static string Url(World w, Guid? channel = null) =>
        $"{w.Base}/channels/{channel ?? w.GeneralChannelId}/messages";

    private static async Task<MessageDto> SendAsync(World w, Session who, string content, Guid? channel = null)
    {
        var response = await who.Post(Url(w, channel), new { content });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        return await response.ReadAsync<MessageDto>();
    }

    [Test]
    public async Task Crear_devuelve_el_mensaje_con_autor_y_id_v7()
    {
        var w = await World.CreateAsync(factory);
        var message = await SendAsync(w, w.Member, "  hola  ");

        await Assert.That(message.Content).IsEqualTo("hola");
        await Assert.That(message.Author.Id).IsEqualTo(w.Member.UserId);
        await Assert.That(message.Author.DisplayName).IsEqualTo("Miembro");
        await Assert.That(message.Deleted).IsFalse();
        await Assert.That(message.EditedAt).IsNull();
        await Assert.That(message.Id.ToString()[14] - '0').IsEqualTo(7);
    }

    [Test]
    public async Task Contenido_invalido_da_400()
    {
        var w = await World.CreateAsync(factory);
        foreach (var content in new[] { "", "   ", new string('a', 2001), "mal\u0000texto" })
            await Assert.That((await w.Owner.Post(Url(w), new { content })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Owner.Post(Url(w), new { content = new string('a', 2000) })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await w.Owner.Post(Url(w), new { content = "línea 1\nlínea 2" })).StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
    public async Task Paginacion_por_cursor_del_mas_nuevo_al_mas_antiguo()
    {
        var w = await World.CreateAsync(factory);
        var sent = new List<MessageDto>();
        for (var i = 0; i < 7; i++) sent.Add(await SendAsync(w, w.Owner, $"m{i}"));

        var first = await (await w.Member.Get($"{Url(w)}?limit=3")).ReadAsync<MessagePage>();
        await Assert.That(first.Items.Select(m => m.Content)).IsEquivalentTo(["m6", "m5", "m4"], CollectionOrdering.Matching);
        await Assert.That(first.HasMore).IsTrue();

        var second = await (await w.Member.Get($"{Url(w)}?limit=3&before={first.Items[^1].Id}")).ReadAsync<MessagePage>();
        await Assert.That(second.Items.Select(m => m.Content)).IsEquivalentTo(["m3", "m2", "m1"], CollectionOrdering.Matching);
        await Assert.That(second.HasMore).IsTrue();

        var third = await (await w.Member.Get($"{Url(w)}?limit=3&before={second.Items[^1].Id}")).ReadAsync<MessagePage>();
        await Assert.That(third.Items.Select(m => m.Content)).IsEquivalentTo(["m0"], CollectionOrdering.Matching);
        await Assert.That(third.HasMore).IsFalse();

        var exact = await (await w.Member.Get($"{Url(w)}?limit=7")).ReadAsync<MessagePage>();
        await Assert.That(exact.Items.Count).IsEqualTo(7);
        await Assert.That(exact.HasMore).IsFalse();
    }

    [Test]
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
        await Assert.That(page.Items.Count).IsEqualTo(50);
        await Assert.That(page.HasMore).IsTrue();
        await Assert.That((await w.Owner.Get($"{Url(w)}?limit=101")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Owner.Get($"{Url(w)}?limit=0")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Owner.Get($"{Url(w)}?before=no-es-un-guid")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Canal_de_voz_da_400_y_canal_ajeno_o_no_miembro_da_404()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync();
        await Assert.That((await w.Owner.Post(Url(w, voice.Id), new { content = "hola" })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Owner.Get(Url(w, voice.Id))).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        await Assert.That((await w.Outsider.Get(Url(w))).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Outsider.Post(Url(w), new { content = "hola" })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        // El canal de otro servidor no se alcanza usando el servidor propio.
        var other = await World.CreateAsync(factory);
        var url = $"/api/servers/{w.ServerId}/channels/{other.GeneralChannelId}/messages";
        await Assert.That((await w.Owner.Get(url)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Owner.Post(url, new { content = "hola" })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await factory.CreateAnonymous().GetAsync(Url(w))).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Solo_el_autor_edita()
    {
        var w = await World.CreateAsync(factory);
        var message = await SendAsync(w, w.Member, "original");
        var url = $"{Url(w)}/{message.Id}";

        await Assert.That((await w.Admin.Patch(url, new { content = "x" })).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await w.Owner.Patch(url, new { content = "x" })).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await w.Outsider.Patch(url, new { content = "x" })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Member.Patch(url, new { content = " " })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        var edited = await (await w.Member.Patch(url, new { content = "editado" })).ReadAsync<MessageDto>();
        await Assert.That(edited.Content).IsEqualTo("editado");
        await Assert.That(edited.EditedAt).IsNotNull();
        var page = await (await w.Member.Get(Url(w))).ReadAsync<MessagePage>();
        await Assert.That(page.Items.Single().Content).IsEqualTo("editado");
    }

    [Test]
    public async Task Borrar_lo_hace_el_autor_o_un_admin_y_deja_un_marcador()
    {
        var w = await World.CreateAsync(factory);
        var byMember = await SendAsync(w, w.Member, "mío");
        var byOwner = await SendAsync(w, w.Owner, "de la propietaria");
        var third = await SendAsync(w, w.Member, "otro mío");

        await Assert.That((await w.Member.Delete($"{Url(w)}/{byOwner.Id}")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await w.Outsider.Delete($"{Url(w)}/{byMember.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Member.Delete($"{Url(w)}/{byMember.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Delete($"{Url(w)}/{third.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Member.Delete($"{Url(w)}/{byMember.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent); // idempotente
        await Assert.That((await w.Member.Patch($"{Url(w)}/{byMember.Id}", new { content = "x" })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        var page = await (await w.Owner.Get(Url(w))).ReadAsync<MessagePage>();
        await Assert.That(page.Items.Count).IsEqualTo(3);
        var marker = page.Items.Single(m => m.Id == byMember.Id);
        await Assert.That(marker.Deleted).IsTrue();
        await Assert.That(marker.Content).IsEqualTo("");
        await Assert.That(marker.Mentions).IsEmpty();
        await Assert.That(marker.Attachments).IsEmpty();
        await Assert.That(marker.Author.Id).IsEqualTo(w.Member.UserId);
        await Assert.That(page.Items.Single(m => m.Id == byOwner.Id).Deleted).IsFalse();
    }

    [Test]
    public async Task Menciones_solo_de_miembros_y_maximo_20()
    {
        var w = await World.CreateAsync(factory);
        var ghost = Guid.NewGuid();
        var text = $"hola <@{w.Member.UserId}> y <@{w.Outsider.UserId}> y <@{ghost}> y <@{w.Member.UserId}> y <@no-es-id>";
        var message = await SendAsync(w, w.Owner, text);
        await Assert.That(message.Mentions).IsEquivalentTo([w.Member.UserId], CollectionOrdering.Matching);
        await Assert.That(message.Content).IsEqualTo(text);

        var edited = await (await w.Owner.Patch($"{Url(w)}/{message.Id}", new { content = $"<@{w.Admin.UserId}> <@{w.Member.UserId}>" }))
            .ReadAsync<MessageDto>();
        await Assert.That(edited.Mentions.Order()).IsEquivalentTo(new[] { w.Admin.UserId, w.Member.UserId }.Order(), CollectionOrdering.Matching);
        var listed = await (await w.Owner.Get(Url(w))).ReadAsync<MessagePage>();
        await Assert.That(listed.Items.Single().Mentions.Count).IsEqualTo(2);

        var twenty = string.Concat(Enumerable.Range(0, 20).Select(_ => $"<@{Guid.NewGuid()}>"));
        await Assert.That((await w.Owner.Post(Url(w), new { content = twenty })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await w.Owner.Post(Url(w), new { content = twenty + $"<@{Guid.NewGuid()}>" })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        await SendAsync(w, w.Owner, "sin menciones");
        await Assert.That(await factory.WithDbAsync(db => db.MessageMentions.CountAsync(m => m.MessageId == message.Id))).IsEqualTo(2);
    }

    [Test]
    public async Task Quien_deja_de_ser_miembro_ya_no_lee_ni_escribe()
    {
        var w = await World.CreateAsync(factory);
        await SendAsync(w, w.Owner, "hola");
        await Assert.That((await w.Member.Get(Url(w))).StatusCode).IsEqualTo(HttpStatusCode.OK);

        await Assert.That((await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Member.Get(Url(w))).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Member.Post(Url(w), new { content = "hola" })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Member.Get($"{w.Base}/unread")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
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

        await Assert.That((await w.Member.Patch($"{Url(w)}/{m1.Id}", new { content = "a" })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await w.Member.Delete($"{Url(w)}/{m2.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Member.Patch($"{Url(w)}/{m1.Id}", new { content = "b" })).StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That((await w.Member.Delete($"{Url(w)}/{m1.Id}")).StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That((await w.Owner.Patch($"{Url(w)}/{other.Id}", new { content = "c" })).StatusCode).IsEqualTo(HttpStatusCode.OK); // otro usuario

        var upload = new { fileName = "a.bin", contentType = "application/octet-stream", size = 1 };
        var uploads = $"{w.Base}/channels/{w.GeneralChannelId}/attachments";
        await Assert.That((await w.Member.Post(uploads, upload)).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await w.Member.Post(uploads, upload)).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await w.Member.Post(uploads, upload)).StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That((await w.Owner.Post(uploads, upload)).StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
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
        await Assert.That(await pause.Entered.WaitAsync(10_000)).IsTrue();
        await Assert.That((await w.Member.Delete($"{Url(w)}/{message.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        pause.Release.Release();

        await Assert.That((await edit).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        var stored = await f.WithDbAsync(db => db.Messages.AsNoTracking().SingleAsync(m => m.Id == message.Id));
        await Assert.That(stored.Content).IsEqualTo("");
        await Assert.That(stored.DeletedAt).IsNotNull();
        await watcher.WaitForAsync(Nexora.Api.Realtime.ChatEvents.MessageDeleted);
        await watcher.AssertNoneAsync(Nexora.Api.Realtime.ChatEvents.MessageUpdated);
    }

    [Test]
    public async Task Borrados_simultaneos_del_mismo_mensaje_con_adjuntos_no_dan_error()
    {
        var w = await World.CreateAsync(factory);
        var up = await (await w.Member.Post($"{w.Base}/channels/{w.GeneralChannelId}/attachments",
            new { fileName = "a.bin", contentType = "application/octet-stream", size = 3 })).ReadAsync<Nexora.Api.Attachments.UploadResponse>();
        using (var s3 = new HttpClient())
        {
            var put = new HttpRequestMessage(HttpMethod.Put, up.UploadUrl) { Content = new ByteArrayContent(new byte[3]) };
            put.Content.Headers.ContentType = new("application/octet-stream");
            await Assert.That((await s3.SendAsync(put)).StatusCode).IsEqualTo(HttpStatusCode.OK);
        }
        var created = await w.Member.Post(Url(w), new { content = "con adjunto", attachmentIds = new[] { up.AttachmentId } });
        var message = await created.ReadAsync<MessageDto>();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => w.Member.Delete($"{Url(w)}/{message.Id}")));
        foreach (var r in responses)
            await Assert.That(r.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await factory.WithDbAsync(db => db.ObjectDeletions.CountAsync(d => d.ObjectKey.EndsWith(up.AttachmentId.ToString("N"))))).IsEqualTo(1);
    }

    [Test]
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
            await Assert.That((await w.Owner.Post(Url(w), new { content = "a" })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await w.Owner.Post(Url(w), new { content = "a" })).StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        // Otro usuario tiene su propio límite; leer no cuenta.
        await Assert.That((await w.Member.Post(Url(w), new { content = "b" })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await w.Owner.Get(Url(w))).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }
}
