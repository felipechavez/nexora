using System.Net;
using Nexora.Api.Messages;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(UnreadTests))]
[ParallelGroup(Tandas.T3)]
public class UnreadTests(ApiFactory factory)
{
    private static string Url(World w, Guid? channel = null) =>
        $"{w.Base}/channels/{channel ?? w.GeneralChannelId}/messages";

    private static async Task<MessageDto> SendAsync(World w, Session who, string content, Guid? channel = null)
    {
        var response = await who.Post(Url(w, channel), new { content });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        return await response.ReadAsync<MessageDto>();
    }

    private static async Task<UnreadResponse> UnreadOf(World w, Session who, Guid? channel = null)
    {
        var all = await (await who.Get($"{w.Base}/unread")).ReadAsync<List<UnreadResponse>>();
        return all.Single(u => u.ChannelId == (channel ?? w.GeneralChannelId));
    }

    private static Task<HttpResponseMessage> MarkRead(World w, Session who, Guid messageId, Guid? channel = null) =>
        who.SendAsync(HttpMethod.Put, $"{w.Base}/channels/{channel ?? w.GeneralChannelId}/read", new { messageId });

    [Test]
    public async Task Cuenta_mensajes_de_otros_y_menciones_y_solo_avanza()
    {
        var w = await World.CreateAsync(factory);
        // El miembro entró al crearse el mundo; los mensajes posteriores cuentan.
        var m1 = await SendAsync(w, w.Owner, "uno");
        var m2 = await SendAsync(w, w.Owner, $"dos <@{w.Member.UserId}>");
        var m3 = await SendAsync(w, w.Admin, "tres");
        await SendAsync(w, w.Member, "mío: no cuenta");
        var deleted = await SendAsync(w, w.Owner, "borrado");
        await w.Owner.Delete($"{Url(w)}/{deleted.Id}");

        var unread = await UnreadOf(w, w.Member);
        await Assert.That(unread.UnreadCount).IsEqualTo(3);
        await Assert.That(unread.MentionCount).IsEqualTo(1);

        await Assert.That((await MarkRead(w, w.Member, m2.Id)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        unread = await UnreadOf(w, w.Member);
        await Assert.That(unread.UnreadCount).IsEqualTo(1);
        await Assert.That(unread.MentionCount).IsEqualTo(0);

        // Marcar uno anterior no retrocede.
        await Assert.That((await MarkRead(w, w.Member, m1.Id)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await UnreadOf(w, w.Member)).UnreadCount).IsEqualTo(1);

        await Assert.That((await MarkRead(w, w.Member, m3.Id)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await UnreadOf(w, w.Member)).UnreadCount).IsEqualTo(0);
        // Cada usuario tiene su estado.
        await Assert.That((await UnreadOf(w, w.Admin)).UnreadCount).IsEqualTo(3);
    }

    [Test]
    public async Task Id_minimo_por_fecha_ordena_como_postgres_y_acota_los_mensajes_posteriores()
    {
        var at = DateTimeOffset.UtcNow;
        var min = MessageSupport.MinIdAt(at);
        await Assert.That(min.ToString()[14] - '0').IsEqualTo(7);
        await Assert.That(MessageSupport.Compare(min, MessageSupport.NextId(TimeProvider.System)) < 0).IsTrue();
        await Assert.That(MessageSupport.Compare(min, Guid.CreateVersion7(at.AddMilliseconds(-5))) > 0).IsTrue();
        await Assert.That(MessageSupport.Compare(min, Guid.CreateVersion7(at)) <= 0).IsTrue();
        await Assert.That(MessageSupport.Compare(MessageSupport.MinIdAt(at.AddSeconds(1)), min) > 0).IsTrue();
    }

    [Test]
    public async Task Marcar_leido_valida_mensaje_canal_y_membresia()
    {
        var w = await World.CreateAsync(factory);
        var message = await SendAsync(w, w.Owner, "hola");
        var other = await World.CreateAsync(factory);
        var foreign = await SendAsync(other, other.Owner, "ajeno");

        await Assert.That((await MarkRead(w, w.Member, foreign.Id)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await MarkRead(w, w.Outsider, message.Id)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await w.Member.SendAsync(HttpMethod.Put, $"{w.Base}/channels/{w.GeneralChannelId}/read", new { })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        var voice = await w.CreateChannelAsync();
        await Assert.That((await MarkRead(w, w.Member, message.Id, voice.Id)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Outsider.Get($"{w.Base}/unread")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Usuario_recien_unido_solo_cuenta_desde_que_entro()
    {
        var w = await World.CreateAsync(factory);
        for (var i = 0; i < 5; i++) await SendAsync(w, w.Owner, $"antiguo {i}");

        await Task.Delay(20);
        var invite = await w.CreateInviteAsync();
        await Assert.That((await w.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);

        var channelUnread = await UnreadOf(w, w.Outsider);
        await Assert.That(channelUnread.UnreadCount).IsEqualTo(0);
        await Assert.That(channelUnread.MentionCount).IsEqualTo(0);

        await SendAsync(w, w.Owner, $"nuevo <@{w.Outsider.UserId}>");
        channelUnread = await UnreadOf(w, w.Outsider);
        await Assert.That(channelUnread.UnreadCount).IsEqualTo(1);
        await Assert.That(channelUnread.MentionCount).IsEqualTo(1);
    }

    [Test]
    public async Task El_conteo_se_corta_en_100_y_los_canales_de_voz_no_cuentan()
    {
        var w = await World.CreateAsync(factory);
        await factory.WithDbAsync(async db =>
        {
            for (var i = 0; i < 130; i++)
                db.Messages.Add(new Message
                {
                    Id = MessageSupport.NextId(TimeProvider.System), ChannelId = w.GeneralChannelId,
                    AuthorId = w.Owner.UserId, Content = "x", CreatedAt = DateTimeOffset.UtcNow.AddSeconds(1),
                });
            await db.SaveChangesAsync();
        });
        var voice = await w.CreateChannelAsync();

        var all = await (await w.Member.Get($"{w.Base}/unread")).ReadAsync<List<UnreadResponse>>();
        await Assert.That(all.Single().UnreadCount).IsEqualTo(100);
        await Assert.That(all).DoesNotContain(u => u.ChannelId == voice.Id);
    }
}
