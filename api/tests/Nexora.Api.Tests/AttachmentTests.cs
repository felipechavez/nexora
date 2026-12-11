using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Nexora.Api.Attachments;
using Nexora.Api.Messages;
using Nexora.Api.Tests.Support;
using TUnit.Assertions.Enums;

namespace Nexora.Api.Tests;

/// <summary>Contra un MinIO real: las URL prefirmadas se usan tal cual, como lo haría el navegador.</summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(AttachmentTests))]
[ParallelGroup(Tandas.T2)]
public class AttachmentTests(ApiFactory factory)
{
    private static readonly HttpClient S3 = new();

    private static string Channel(World w, Guid? channel = null) => $"{w.Base}/channels/{channel ?? w.GeneralChannelId}";

    private static async Task<UploadResponse> RequestUploadAsync(
        World w, Session who, string fileName, string contentType, long size, Guid? channel = null)
    {
        var response = await who.Post($"{Channel(w, channel)}/attachments", new { fileName, contentType, size });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        return await response.ReadAsync<UploadResponse>();
    }

    private static Task<HttpResponseMessage> PutAsync(UploadResponse upload, byte[] body, string? contentType = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, upload.UploadUrl) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType ?? upload.Headers["Content-Type"]);
        return S3.SendAsync(request);
    }

    private static async Task<UploadResponse> UploadAsync(
        World w, Session who, string fileName, string contentType, byte[] body, Guid? channel = null)
    {
        var upload = await RequestUploadAsync(w, who, fileName, contentType, body.Length, channel);
        var put = await PutAsync(upload, body);
        await Assert.That(put.StatusCode).IsEqualTo(HttpStatusCode.OK);
        return upload;
    }

    private static Task<HttpResponseMessage> PostMessage(World w, Session who, string content, params Guid[] attachments) =>
        who.Post($"{Channel(w)}/messages", new { content, attachmentIds = attachments });

    private AttachmentCleanupService Cleanup => factory.Services.GetServices<IHostedService>().OfType<AttachmentCleanupService>().Single();

    [Test]
    public async Task Flujo_completo_subida_mensaje_y_descarga_forzada()
    {
        var w = await World.CreateAsync(factory);
        var body = Encoding.UTF8.GetBytes("contenido de prueba");
        var upload = await UploadAsync(w, w.Member, "notas.txt", "text/plain", body);

        await Assert.That(upload.UploadUrl).StartsWith(new Uri(factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Nexora.Api.Common.S3Options>>().Value.PublicEndpoint).GetLeftPart(UriPartial.Authority));
        await Assert.That(upload.ExpiresAt > DateTimeOffset.UtcNow && upload.ExpiresAt < DateTimeOffset.UtcNow.AddMinutes(15)).IsTrue();

        // Sin mensaje todavía no se puede descargar.
        await Assert.That((await w.Member.Get($"{Channel(w)}/attachments/{upload.AttachmentId}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        var created = await PostMessage(w, w.Member, "", upload.AttachmentId);
        await Assert.That(created.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var message = await created.ReadAsync<MessageDto>();
        var attachment = await Assert.That(message.Attachments).HasSingleItem();
        await Assert.That(attachment.Id).IsEqualTo(upload.AttachmentId);
        await Assert.That(attachment.FileName).IsEqualTo("notas.txt");
        await Assert.That(attachment.Size).IsEqualTo(body.Length);

        var download = await (await w.Owner.Get($"{Channel(w)}/attachments/{attachment.Id}")).ReadAsync<DownloadResponse>();
        var file = await S3.GetAsync(download.Url);
        await Assert.That(file.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await file.Content.ReadAsByteArrayAsync()).IsEquivalentTo(body, CollectionOrdering.Matching);
        await Assert.That(file.Content.Headers.ContentDisposition!.ToString()).StartsWith("attachment;");
        await Assert.That(file.Content.Headers.ContentDisposition!.ToString()).Contains("notas.txt");
        await Assert.That(file.Content.Headers.ContentType!.MediaType).IsEqualTo("application/octet-stream");

        // También aparece en el historial.
        var page = await (await w.Owner.Get($"{Channel(w)}/messages")).ReadAsync<MessagePage>();
        await Assert.That(page.Items.Single().Attachments).HasSingleItem();
    }

    [Test]
    public async Task Imagenes_seguras_van_inline_y_el_resto_incluido_svg_se_descarga()
    {
        var w = await World.CreateAsync(factory);
        var png = await UploadAsync(w, w.Owner, "foto.png", "image/png", [1, 2, 3, 4]);
        var svg = await UploadAsync(w, w.Owner, "dibujo.svg", "image/svg+xml", Encoding.UTF8.GetBytes("<svg onload=alert(1)/>"));
        var html = await UploadAsync(w, w.Owner, "pagina.html", "text/html", Encoding.UTF8.GetBytes("<script>1</script>"));
        await Assert.That((await PostMessage(w, w.Owner, "x", png.AttachmentId, svg.AttachmentId, html.AttachmentId)).StatusCode).IsEqualTo(HttpStatusCode.Created);

        async Task<HttpResponseMessage> Fetch(Guid id)
        {
            var d = await (await w.Member.Get($"{Channel(w)}/attachments/{id}")).ReadAsync<DownloadResponse>();
            return await S3.GetAsync(d.Url);
        }

        var pngResponse = await Fetch(png.AttachmentId);
        await Assert.That(pngResponse.Content.Headers.ContentDisposition!.ToString()).StartsWith("inline;");
        await Assert.That(pngResponse.Content.Headers.ContentType!.MediaType).IsEqualTo("image/png");

        foreach (var id in new[] { svg.AttachmentId, html.AttachmentId })
        {
            var response = await Fetch(id);
            await Assert.That(response.Content.Headers.ContentDisposition!.ToString()).StartsWith("attachment;");
            await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("application/octet-stream");
        }
    }

    [Test]
    public async Task S3_rechaza_otro_tamano_u_otro_content_type()
    {
        var w = await World.CreateAsync(factory);
        var upload = await RequestUploadAsync(w, w.Member, "a.bin", "application/octet-stream", 10);

        await Assert.That((await PutAsync(upload, new byte[11])).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await PutAsync(upload, new byte[9])).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await PutAsync(upload, new byte[10], "text/html")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await PutAsync(upload, new byte[10])).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Mensaje_con_adjunto_no_subido_o_de_otro_usuario_o_canal_se_rechaza()
    {
        var w = await World.CreateAsync(factory);

        var notUploaded = await RequestUploadAsync(w, w.Member, "a.bin", "application/octet-stream", 5);
        await Assert.That((await PostMessage(w, w.Member, "x", notUploaded.AttachmentId)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        var mine = await UploadAsync(w, w.Member, "mio.bin", "application/octet-stream", new byte[5]);
        await Assert.That((await PostMessage(w, w.Owner, "x", mine.AttachmentId)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest); // de otro autor

        var second = await w.CreateChannelAsync("otro", "Text");
        var elsewhere = await UploadAsync(w, w.Member, "canal.bin", "application/octet-stream", new byte[5], second.Id);
        await Assert.That((await PostMessage(w, w.Member, "x", elsewhere.AttachmentId)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest); // de otro canal

        await Assert.That((await PostMessage(w, w.Member, "x", Guid.NewGuid())).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await PostMessage(w, w.Member, "")).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        await Assert.That((await PostMessage(w, w.Member, "x", mine.AttachmentId)).StatusCode).IsEqualTo(HttpStatusCode.Created);
        // Un adjunto ya usado no se reutiliza.
        await Assert.That((await PostMessage(w, w.Member, "y", mine.AttachmentId)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Tamano_declarado_distinto_del_subido_se_detecta_con_head()
    {
        var w = await World.CreateAsync(factory);
        var upload = await RequestUploadAsync(w, w.Member, "a.bin", "application/octet-stream", 5);
        // Se sube con una URL válida otro objeto pequeño y luego se manipula lo declarado en la base.
        await Assert.That((await PutAsync(upload, new byte[5])).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await factory.WithDbAsync(db => db.Attachments.Where(a => a.Id == upload.AttachmentId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Size, 6L)));
        await Assert.That((await PostMessage(w, w.Member, "x", upload.AttachmentId)).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Validacion_de_la_solicitud_de_subida()
    {
        var w = await World.CreateAsync(factory);
        var url = $"{Channel(w)}/attachments";
        await Assert.That((await w.Member.Post(url, new { fileName = "a", contentType = "text/plain", size = 0 })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Member.Post(url, new { fileName = "a", contentType = "text/plain", size = 25L * 1024 * 1024 + 1 })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Member.Post(url, new { fileName = "", contentType = "text/plain", size = 1 })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Member.Post(url, new { fileName = "a", contentType = "no es mime", size = 1 })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Member.Post(url, new { fileName = "a", contentType = "text/plain", size = 25L * 1024 * 1024 })).StatusCode).IsEqualTo(HttpStatusCode.Created);

        var voice = await w.CreateChannelAsync();
        await Assert.That((await w.Member.Post($"{Channel(w, voice.Id)}/attachments", new { fileName = "a", contentType = "text/plain", size = 1 })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await w.Outsider.Post(url, new { fileName = "a", contentType = "text/plain", size = 1 })).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task La_clave_no_deriva_del_nombre_y_el_nombre_se_sanea()
    {
        var w = await World.CreateAsync(factory);
        var upload = await RequestUploadAsync(w, w.Member, "..\\..\\etc/pass\u202Ewd.txt", "text/plain", 3);
        var stored = await factory.WithDbAsync(db => db.Attachments.SingleAsync(a => a.Id == upload.AttachmentId));
        await Assert.That(stored.FileName).IsEqualTo("pass" + "wd.txt");
        await Assert.That(stored.ObjectKey).DoesNotContain("pass");
        await Assert.That(stored.ObjectKey).DoesNotContain("..");
        await Assert.That(stored.ObjectKey).IsEqualTo($"{w.ServerId:N}/{w.GeneralChannelId:N}/{upload.AttachmentId:N}");
    }

    [Test]
    public async Task Los_adjuntos_de_un_servidor_no_son_accesibles_desde_otro_ni_por_no_miembros()
    {
        var a = await World.CreateAsync(factory);
        var b = await World.CreateAsync(factory);
        var upload = await UploadAsync(a, a.Owner, "a.bin", "application/octet-stream", new byte[4]);
        await Assert.That((await PostMessage(a, a.Owner, "x", upload.AttachmentId)).StatusCode).IsEqualTo(HttpStatusCode.Created);

        var good = $"{Channel(a)}/attachments/{upload.AttachmentId}";
        await Assert.That((await a.Member.Get(good)).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await a.Outsider.Get(good)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await b.Owner.Get(good)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        // Con su propio servidor y canal, pero el id de un adjunto ajeno.
        await Assert.That((await b.Owner.Get($"{Channel(b)}/attachments/{upload.AttachmentId}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        // Quien es expulsado deja de poder descargar.
        await a.Owner.Delete($"{a.Base}/members/{a.Member.UserId}");
        await Assert.That((await a.Member.Get(good)).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Borrar_el_mensaje_quita_el_adjunto_y_la_limpieza_borra_el_objeto()
    {
        var w = await World.CreateAsync(factory);
        var upload = await UploadAsync(w, w.Member, "a.bin", "application/octet-stream", new byte[4]);
        var message = await (await PostMessage(w, w.Member, "x", upload.AttachmentId)).ReadAsync<MessageDto>();
        var key = $"{w.ServerId:N}/{w.GeneralChannelId:N}/{upload.AttachmentId:N}";
        var storage = factory.Services.GetRequiredService<IObjectStorage>();
        await Assert.That(await storage.GetSizeAsync(key, default)).IsEqualTo(4);

        await Assert.That((await w.Member.Delete($"{Channel(w)}/messages/{message.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Member.Get($"{Channel(w)}/attachments/{upload.AttachmentId}")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(await factory.WithDbAsync(db => db.Attachments.CountAsync(x => x.Id == upload.AttachmentId))).IsEqualTo(0);

        await Cleanup.RunOnceAsync(default);
        await Assert.That(await storage.GetSizeAsync(key, default)).IsNull();
        await Assert.That(await factory.WithDbAsync(db => db.ObjectDeletions.CountAsync(d => d.ObjectKey == key))).IsEqualTo(0);
    }

    [Test]
    public async Task La_limpieza_borra_pendientes_de_mas_de_24_horas_y_respeta_los_recientes()
    {
        var w = await World.CreateAsync(factory);
        var old = await UploadAsync(w, w.Member, "viejo.bin", "application/octet-stream", new byte[4]);
        var recent = await UploadAsync(w, w.Member, "nuevo.bin", "application/octet-stream", new byte[4]);
        await factory.WithDbAsync(db => db.Attachments.Where(a => a.Id == old.AttachmentId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, DateTimeOffset.UtcNow.AddHours(-25))));

        await Cleanup.RunOnceAsync(default);

        var storage = factory.Services.GetRequiredService<IObjectStorage>();
        await Assert.That(await storage.GetSizeAsync($"{w.ServerId:N}/{w.GeneralChannelId:N}/{old.AttachmentId:N}", default)).IsNull();
        await Assert.That(await storage.GetSizeAsync($"{w.ServerId:N}/{w.GeneralChannelId:N}/{recent.AttachmentId:N}", default)).IsEqualTo(4);
        await Assert.That(await factory.WithDbAsync(db => db.Attachments.CountAsync(a => a.Id == old.AttachmentId))).IsEqualTo(0);
        await Assert.That(await factory.WithDbAsync(db => db.Attachments.CountAsync(a => a.Id == recent.AttachmentId))).IsEqualTo(1);
    }

    [Test]
    public async Task La_limpieza_no_toca_un_adjunto_ya_reclamado_por_un_mensaje_aunque_sea_antiguo()
    {
        var w = await World.CreateAsync(factory);
        var upload = await UploadAsync(w, w.Member, "a.bin", "application/octet-stream", new byte[4]);
        await Assert.That((await PostMessage(w, w.Member, "x", upload.AttachmentId)).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await factory.WithDbAsync(db => db.Attachments.Where(a => a.Id == upload.AttachmentId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, DateTimeOffset.UtcNow.AddHours(-30))));

        await Cleanup.RunOnceAsync(default);

        await Assert.That(await factory.WithDbAsync(db => db.Attachments.CountAsync(a => a.Id == upload.AttachmentId))).IsEqualTo(1);
        await Assert.That(await factory.Services.GetRequiredService<IObjectStorage>()
            .GetSizeAsync($"{w.ServerId:N}/{w.GeneralChannelId:N}/{upload.AttachmentId:N}", default)).IsEqualTo(4);
    }

    [Test]
    public async Task Borrar_un_canal_o_un_servidor_encola_sus_objetos()
    {
        var w = await World.CreateAsync(factory);
        var channel = await w.CreateChannelAsync("temporal", "Text");
        var inChannel = await UploadAsync(w, w.Owner, "c.bin", "application/octet-stream", new byte[3], channel.Id);
        var inGeneral = await UploadAsync(w, w.Owner, "g.bin", "application/octet-stream", new byte[3]);
        var storage = factory.Services.GetRequiredService<IObjectStorage>();
        string Key(UploadResponse u, Guid c) => $"{w.ServerId:N}/{c:N}/{u.AttachmentId:N}";

        await Assert.That((await w.Owner.Delete($"{w.Base}/channels/{channel.Id}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Cleanup.RunOnceAsync(default);
        await Assert.That(await storage.GetSizeAsync(Key(inChannel, channel.Id), default)).IsNull();
        await Assert.That(await storage.GetSizeAsync(Key(inGeneral, w.GeneralChannelId), default)).IsEqualTo(3);

        await Assert.That((await w.Owner.Delete(w.Base)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Cleanup.RunOnceAsync(default);
        await Assert.That(await storage.GetSizeAsync(Key(inGeneral, w.GeneralChannelId), default)).IsNull();
    }

    [Test]
    [Arguments("../../x/foto.png", "foto.png")]
    [Arguments("C:\\Users\\a\\doc.pdf", "doc.pdf")]
    [Arguments("  ...  ", "archivo")]
    [Arguments("a\"b<c>:d.txt", "a_b_c__d.txt")]
    [Arguments("ok\u0001.txt", "ok.txt")]
    public async Task Sanear_nombres(string raw, string expected) => await Assert.That(FileNames.Sanitize(raw)).IsEqualTo(expected);

    [Test]
    public async Task Sanear_acota_la_longitud_conservando_la_extension()
    {
        var name = FileNames.Sanitize(new string('a', 300) + ".pdf");
        await Assert.That(name.Length).IsEqualTo(FileNames.MaxLength);
        await Assert.That(name).EndsWith(".pdf");
    }
}
