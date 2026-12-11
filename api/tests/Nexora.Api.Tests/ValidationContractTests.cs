using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nexora.Api.Attachments;
using Nexora.Api.Messages;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;
using TUnit.Assertions.Enums;

namespace Nexora.Api.Tests;

/// <summary>
/// Contrato exacto de los errores de validación (claves, mensajes, orden, status, title y type) y del orden de
/// comprobaciones de cada endpoint (acceso antes que forma, o al revés). Las pruebas existentes solo miran códigos
/// de estado; estas fijan el cuerpo para que reorganizar la API no cambie lo que ve el cliente. Datos ficticios.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(ValidationContractTests))]
[ParallelGroup(Tandas.T1)]
public class ValidationContractTests(ApiFactory factory)
{
    private const string ValidationType = "https://tools.ietf.org/html/rfc9110#section-15.5.1";
    private const string ValidationTitle = "One or more validation errors occurred.";

    private static readonly HttpClient S3 = new();

    private static readonly string WrongPass = "incorrecta-" + Guid.NewGuid().ToString("N")[..8];
    private static string Long(int length) => new('a', length);
    private static string Mentions(int count) => string.Join(" ", Enumerable.Range(0, count).Select(_ => $"<@{Guid.NewGuid()}>"));

    // Mensajes literales de hoy (los que la web muestra).
    private const string Name32 = "Debe tener entre 1 y 32 caracteres.";
    private const string Name100 = "Debe tener entre 1 y 100 caracteres.";
    private const string NameControl = "No puede contener caracteres de control.";
    private const string EmailInvalid = "El correo no es válido.";
    private const string PasswordRequired128 = "La contraseña es obligatoria y debe tener como máximo 128 caracteres.";
    private const string PasswordPolicy = "La contraseña no cumple los requisitos (mínimo 10 caracteres).";
    private const string PasswordWrong = "La contraseña no es correcta.";
    private const string ContentLength = "Debe tener entre 1 y 2000 caracteres.";
    private const string PositionRange = "La posición debe estar entre 0 y 10000.";
    private const string E2eeVoiceOnly = "El cifrado de extremo a extremo solo se aplica a canales de voz.";
    private const string LimitRange = "El límite debe estar entre 1 y 100.";

    // ---------- Helpers ----------

    /// <summary>400 con ProblemDetails de validación: status, title, type y errors exactos, en orden y con un solo mensaje por clave.</summary>
    private static async Task AssertValidationAsync(HttpResponseMessage response, params (string Key, string Message)[] expected)
    {
        var raw = await response.Content.ReadAsStringAsync();
        await Assert.That(response.StatusCode == HttpStatusCode.BadRequest).IsTrue().Because($"Se esperaba 400 y fue {(int)response.StatusCode}: {raw}");
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/problem+json");
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        await Assert.That(root.GetProperty("status").GetInt32()).IsEqualTo(400);
        await Assert.That(root.GetProperty("title").GetString()).IsEqualTo(ValidationTitle);
        await Assert.That(root.GetProperty("type").GetString()).IsEqualTo(ValidationType);
        // Sin detail, ni códigos ni valores intentados; traceId se ignora.
        await Assert.That(root.EnumerateObject().Select(p => p.Name).Where(n => n != "traceId").Order(StringComparer.Ordinal).ToArray()).IsEquivalentTo(["errors", "status", "title", "type"], CollectionOrdering.Matching);
        var actual = root.GetProperty("errors").EnumerateObject()
            .Select(p => (p.Name, Messages: p.Value.EnumerateArray().Select(m => m.GetString()!).ToArray())).ToList();
        foreach (var a in actual) await Assert.That(a.Messages).HasSingleItem();
        await Assert.That(actual.Select(a => (a.Name, a.Messages[0])).ToArray()).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    /// <summary>Error con ProblemDetails de ApiResults (status, title y detail), que no es un ProblemDetails de validación.</summary>
    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string detail, string? title = null)
    {
        var raw = await response.Content.ReadAsStringAsync();
        await Assert.That(response.StatusCode == status).IsTrue().Because($"Se esperaba {(int)status} y fue {(int)response.StatusCode}: {raw}");
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        await Assert.That(root.TryGetProperty("errors", out _)).IsFalse().Because("No debe ser un ProblemDetails de validación: " + raw);
        await Assert.That(root.GetProperty("status").GetInt32()).IsEqualTo((int)status);
        // Títulos de ApiResults; el 401 lleva uno propio en cada sitio y se pasa explícito.
        await Assert.That(root.GetProperty("title").GetString()).IsEqualTo(title ?? status switch
        {
            HttpStatusCode.NotFound => "No encontrado",
            HttpStatusCode.Forbidden => "Prohibido",
            HttpStatusCode.Conflict => "Conflicto",
            HttpStatusCode.BadRequest => "Petición no válida",
            _ => throw new ArgumentException($"Indica el título esperado para {(int)status}.", nameof(title)),
        });
        await Assert.That(root.GetProperty("detail").GetString()).IsEqualTo(detail);
    }

    private Task<HttpResponseMessage> Anonymous(string url, object body) => factory.CreateAnonymous().PostAsJsonAsync(url, body);

    /// <summary>Correo de exactamente 256 caracteres, único por llamada.</summary>
    private static string Email256() => Guid.NewGuid().ToString("N") + Long(256 - 32 - "@example.com".Length) + "@example.com";

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.com";

    // ---------- Register (P y E) ----------

    [Test]
    public async Task Register_con_todos_los_campos_invalidos()
    {
        var response = await Anonymous("/api/auth/register",
            new { email = "no-es-correo", displayName = "   ", password = "", inviteCode = Long(65) });
        await AssertValidationAsync(response,
            ("email", EmailInvalid), ("displayName", Name32), ("password", PasswordRequired128),
            ("inviteCode", "El código de invitación no es válido."));
    }

    [Test]
    [Arguments("")]
    [Arguments("   ")]
    [Arguments("no-es-correo")]
    [Arguments("Ana <ana@example.com>")]
    public async Task Register_correo_invalido(string email)
    {
        var response = await Anonymous("/api/auth/register", new { email, displayName = "Ana", password = ApiFactory.TestPass });
        await AssertValidationAsync(response, ("email", EmailInvalid));
    }

    [Test]
    public async Task Register_correo_de_mas_de_256_caracteres()
    {
        var response = await Anonymous("/api/auth/register",
            new { email = Long(250) + "@example.com", displayName = "Ana", password = ApiFactory.TestPass });
        await AssertValidationAsync(response, ("email", EmailInvalid));
    }

    [Test]
    [Arguments("", Name32)]
    [Arguments("   ", Name32)]
    [Arguments("a\u0001b", NameControl)]
    public async Task Register_nombre_invalido(string displayName, string message)
    {
        var response = await Anonymous("/api/auth/register", new { email = NewEmail(), displayName, password = ApiFactory.TestPass });
        await AssertValidationAsync(response, ("displayName", message));
    }

    [Test]
    public async Task Register_nombre_de_mas_de_32_caracteres()
    {
        var response = await Anonymous("/api/auth/register", new { email = NewEmail(), displayName = Long(33), password = ApiFactory.TestPass });
        await AssertValidationAsync(response, ("displayName", Name32));
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    public async Task Register_contrasena_ausente(string? password)
    {
        var response = await Anonymous("/api/auth/register", new { email = NewEmail(), displayName = "Ana", password });
        await AssertValidationAsync(response, ("password", PasswordRequired128));
    }

    [Test]
    public async Task Register_contrasena_de_mas_de_128_caracteres()
    {
        var response = await Anonymous("/api/auth/register", new { email = NewEmail(), displayName = "Ana", password = Long(129) });
        await AssertValidationAsync(response, ("password", PasswordRequired128));
    }

    [Test]
    public async Task Register_codigo_de_invitacion_de_mas_de_64_caracteres()
    {
        var response = await Anonymous("/api/auth/register",
            new { email = NewEmail(), displayName = "Ana", password = ApiFactory.TestPass, inviteCode = Long(65) });
        await AssertValidationAsync(response, ("inviteCode", "El código de invitación no es válido."));
    }

    [Test]
    public async Task Register_contrasena_que_no_cumple_la_politica_con_invitacion_valida_es_400_de_password()
    {
        var w = await World.CreateAsync(factory);
        var invite = await w.CreateInviteAsync();
        var response = await Anonymous("/api/auth/register",
            new { email = NewEmail(), displayName = "Ana", password = "corta", inviteCode = invite.Code });
        await AssertValidationAsync(response, ("password", PasswordPolicy));
    }

    [Test]
    public async Task Register_sin_invitacion_es_403_aunque_la_contrasena_sea_debil()
    {
        await World.CreateAsync(factory); // ya hay usuarios: el registro está cerrado
        var response = await Anonymous("/api/auth/register",
            new { email = NewEmail(), displayName = "Ana", password = "corta" });
        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "El registro está cerrado: se necesita una invitación válida.");
    }

    [Test]
    public async Task Register_forma_invalida_gana_al_registro_cerrado()
    {
        await World.CreateAsync(factory);
        var response = await Anonymous("/api/auth/register", new { email = "x", displayName = "Ana", password = ApiFactory.TestPass });
        await AssertValidationAsync(response, ("email", EmailInvalid));
    }

    // ---------- Login (P) ----------

    [Test]
    public async Task Login_con_todos_los_campos_invalidos()
    {
        var response = await Anonymous("/api/auth/login", new { email = "  ", password = "" });
        await AssertValidationAsync(response, ("email", "El correo es obligatorio."), ("password", "La contraseña es obligatoria."));
    }

    [Test]
    public async Task Login_correo_de_mas_de_256_caracteres_y_contrasena_de_mas_de_128()
    {
        var response = await Anonymous("/api/auth/login", new { email = Long(257), password = Long(129) });
        await AssertValidationAsync(response, ("email", "El correo es obligatorio."), ("password", "La contraseña es obligatoria."));
    }

    [Test]
    public async Task Login_con_forma_valida_y_correo_inexistente_es_401()
    {
        var response = await Anonymous("/api/auth/login", new { email = NewEmail(), password = ApiFactory.TestPass });
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "Correo o contraseña incorrectos.", "Credenciales no válidas");
    }

    // ---------- Cuenta (P y E) ----------

    [Test]
    [Arguments("", Name32)]
    [Arguments("   ", Name32)]
    [Arguments("a\u0001b", NameControl)]
    public async Task UpdateProfile_nombre_invalido(string displayName, string message)
    {
        var user = await factory.CreateUserAsync();
        await AssertValidationAsync(await user.Patch("/api/me", new { displayName }), ("displayName", message));
    }

    [Test]
    public async Task UpdateProfile_nombre_de_mas_de_32_caracteres()
    {
        var user = await factory.CreateUserAsync();
        await AssertValidationAsync(await user.Patch("/api/me", new { displayName = Long(33) }), ("displayName", Name32));
    }

    [Test]
    public async Task ChangeEmail_con_todos_los_campos_invalidos()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Put("/api/me/email", new { email = "x", currentPassword = "" });
        await AssertValidationAsync(response, ("email", EmailInvalid), ("currentPassword", "La contraseña actual es obligatoria."));
    }

    [Test]
    public async Task ChangeEmail_contrasena_actual_erronea()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Put("/api/me/email", new { email = NewEmail(), currentPassword = WrongPass });
        await AssertValidationAsync(response, ("currentPassword", PasswordWrong));
    }

    [Test]
    public async Task ChangeEmail_correo_invalido_con_contrasena_erronea_solo_informa_del_correo()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Put("/api/me/email", new { email = "x", currentPassword = WrongPass });
        await AssertValidationAsync(response, ("email", EmailInvalid));
    }

    [Test]
    public async Task ChangePassword_con_todos_los_campos_invalidos()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/auth/password", new { currentPassword = "", newPassword = "" });
        await AssertValidationAsync(response,
            ("currentPassword", "La contraseña actual es obligatoria."),
            ("newPassword", "La contraseña nueva es obligatoria y debe tener como máximo 128 caracteres."));
    }

    [Test]
    public async Task ChangePassword_contrasenas_de_mas_de_128_caracteres()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/auth/password", new { currentPassword = Long(129), newPassword = Long(129) });
        await AssertValidationAsync(response,
            ("currentPassword", "La contraseña actual es obligatoria."),
            ("newPassword", "La contraseña nueva es obligatoria y debe tener como máximo 128 caracteres."));
    }

    [Test]
    public async Task ChangePassword_contrasena_actual_erronea()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/auth/password", new { currentPassword = WrongPass, newPassword = WrongPass + "-nueva" });
        await AssertValidationAsync(response, ("currentPassword", PasswordWrong));
    }

    [Test]
    public async Task ChangePassword_nueva_que_no_cumple_la_politica()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/auth/password", new { currentPassword = ApiFactory.TestPass, newPassword = "corta" });
        await AssertValidationAsync(response, ("newPassword", PasswordPolicy));
    }

    [Test]
    public async Task DeleteAccount_con_todos_los_campos_invalidos()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/auth/delete-account", new { password = "", confirmation = "eliminar" });
        await AssertValidationAsync(response,
            ("password", "La contraseña es obligatoria."), ("confirmation", "Escribe ELIMINAR para confirmar."));
    }

    [Test]
    public async Task DeleteAccount_contrasena_de_mas_de_128_caracteres_y_sin_confirmacion()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/auth/delete-account", new { password = Long(129) });
        await AssertValidationAsync(response,
            ("password", "La contraseña es obligatoria."), ("confirmation", "Escribe ELIMINAR para confirmar."));
    }

    [Test]
    public async Task DeleteAccount_contrasena_erronea_con_confirmacion_correcta()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/auth/delete-account", new { password = WrongPass, confirmation = "ELIMINAR" });
        await AssertValidationAsync(response, ("password", PasswordWrong));
        // La cuenta sigue ahí.
        await Assert.That((await user.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    // ---------- Servidores ----------

    [Test]
    [Arguments("", Name100)]
    [Arguments("   ", Name100)]
    [Arguments("a\u0001b", NameControl)]
    public async Task CreateServer_nombre_invalido(string name, string message)
    {
        var user = await factory.CreateUserAsync();
        await AssertValidationAsync(await user.Post("/api/servers", new { name }), ("name", message));
    }

    [Test]
    public async Task CreateServer_sin_nombre_y_con_mas_de_100_caracteres()
    {
        var user = await factory.CreateUserAsync();
        await AssertValidationAsync(await user.Post("/api/servers", new { }), ("name", Name100));
        await AssertValidationAsync(await user.Post("/api/servers", new { name = Long(101) }), ("name", Name100));
    }

    [Test]
    public async Task CreateServer_recorta_el_nombre_y_el_tabulador_sale_con_el_recorte()
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/servers", new { name = " a\t " });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await response.ReadAsync<ServerResponse>()).Name).IsEqualTo("a");
    }

    [Test]
    public async Task RenameServer_nombre_invalido()
    {
        var w = await World.CreateAsync(factory);
        await AssertValidationAsync(await w.Admin.Patch(w.Base, new { name = "  " }), ("name", Name100));
        await AssertValidationAsync(await w.Owner.Patch(w.Base, new { name = Long(101) }), ("name", Name100));
        await AssertValidationAsync(await w.Owner.Patch(w.Base, new { name = "a\u0001b" }), ("name", NameControl));
    }

    // ---------- Canales ----------

    [Test]
    public async Task CreateChannel_con_todos_los_campos_invalidos()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Post($"{w.Base}/channels", new { name = "", position = -1, e2ee = true });
        await AssertValidationAsync(response,
            ("name", Name100), ("type", "El tipo debe ser Text o Voice."), ("position", PositionRange), ("e2ee", E2eeVoiceOnly));
    }

    [Test]
    public async Task CreateChannel_un_error_por_clave()
    {
        var w = await World.CreateAsync(factory);
        var url = $"{w.Base}/channels";
        await AssertValidationAsync(await w.Owner.Post(url, new { name = Long(101), type = "Text" }), ("name", Name100));
        await AssertValidationAsync(await w.Owner.Post(url, new { name = "a\u0001b", type = "Text" }), ("name", NameControl));
        await AssertValidationAsync(await w.Owner.Post(url, new { name = "x" }), ("type", "El tipo debe ser Text o Voice."));
        await AssertValidationAsync(await w.Owner.Post(url, new { name = "x", type = "Text", position = 10001 }), ("position", PositionRange));
        await AssertValidationAsync(await w.Owner.Post(url, new { name = "x", type = "Text", e2ee = true }), ("e2ee", E2eeVoiceOnly));
    }

    [Test]
    public async Task UpdateChannel_con_todos_los_campos_invalidos()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Patch($"{w.Base}/channels/{w.GeneralChannelId}", new { name = "", position = 10001 });
        await AssertValidationAsync(response, ("name", Name100), ("position", PositionRange));
    }

    [Test]
    public async Task UpdateChannel_un_error_por_clave()
    {
        var w = await World.CreateAsync(factory);
        var url = $"{w.Base}/channels/{w.GeneralChannelId}";
        await AssertValidationAsync(await w.Owner.Patch(url, new { name = Long(101) }), ("name", Name100));
        await AssertValidationAsync(await w.Owner.Patch(url, new { name = "a\u0001b" }), ("name", NameControl));
        await AssertValidationAsync(await w.Owner.Patch(url, new { position = -1 }), ("position", PositionRange));
        // Sin nombre no hay error de nombre: el cuerpo es válido.
        await Assert.That((await w.Owner.Patch(url, new { position = 2 })).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task UpdateChannel_e2ee_en_un_canal_de_texto_es_400_de_e2ee()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Patch($"{w.Base}/channels/{w.GeneralChannelId}", new { e2ee = true });
        await AssertValidationAsync(response, ("e2ee", E2eeVoiceOnly));
    }

    [Test]
    public async Task UpdateChannel_e2ee_en_un_canal_inexistente_es_404_antes_que_el_400_de_e2ee()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Patch($"{w.Base}/channels/{Guid.NewGuid()}", new { e2ee = true });
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "El canal no existe.");
    }

    [Test]
    public async Task UpdateChannel_forma_invalida_gana_al_404_del_canal()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Patch($"{w.Base}/channels/{Guid.NewGuid()}", new { name = "" });
        await AssertValidationAsync(response, ("name", Name100));
    }

    // ---------- Miembros ----------

    [Test]
    [Arguments("Owner")]
    [Arguments(null)]
    public async Task ChangeMemberRole_rol_invalido(string? role)
    {
        var w = await World.CreateAsync(factory);
        var body = role is null ? (object)new { } : new { role };
        await AssertValidationAsync(await w.Owner.Patch($"{w.Base}/members/{w.Member.UserId}", body), ("role", "El rol debe ser Admin o Member."));
    }

    [Test]
    public async Task ChangeMemberRole_forma_invalida_gana_al_404_del_miembro()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Patch($"{w.Base}/members/{Guid.NewGuid()}", new { role = "Owner" });
        await AssertValidationAsync(response, ("role", "El rol debe ser Admin o Member."));
    }

    // ---------- Invitaciones ----------

    [Test]
    public async Task CreateInvite_con_todos_los_campos_invalidos()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Post($"{w.Base}/invites", new { expiresAt = DateTimeOffset.UtcNow.AddDays(-1), maxUses = 0 });
        await AssertValidationAsync(response,
            ("expiresAt", "La caducidad debe ser futura y de como máximo 365 días."),
            ("maxUses", "El máximo de usos debe estar entre 1 y 1000."));
    }

    [Test]
    public async Task CreateInvite_un_error_por_clave()
    {
        var w = await World.CreateAsync(factory);
        var url = $"{w.Base}/invites";
        await AssertValidationAsync(await w.Owner.Post(url, new { expiresAt = DateTimeOffset.UtcNow.AddDays(366) }),
            ("expiresAt", "La caducidad debe ser futura y de como máximo 365 días."));
        await AssertValidationAsync(await w.Owner.Post(url, new { maxUses = 1001 }),
            ("maxUses", "El máximo de usos debe estar entre 1 y 1000."));
    }

    // ---------- Mensajes ----------

    [Test]
    [Arguments(0)]
    [Arguments(101)]
    [Arguments(-5)]
    public async Task ListMessages_limite_fuera_de_rango(int limit)
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Member.Get($"{w.Base}/channels/{w.GeneralChannelId}/messages?limit={limit}");
        await AssertValidationAsync(response, ("limit", LimitRange));
    }

    [Test]
    [Arguments(0)]
    [Arguments(101)]
    public async Task GetModerationLog_limite_fuera_de_rango(int limit)
    {
        var w = await World.CreateAsync(factory);
        await AssertValidationAsync(await w.Admin.Get($"{w.Base}/moderation-log?limit={limit}"), ("limit", LimitRange));
    }

    [Test]
    public async Task CreateMessage_con_todos_los_campos_invalidos()
    {
        var w = await World.CreateAsync(factory);
        var repeated = Guid.NewGuid();
        var response = await w.Member.Post($"{w.Base}/channels/{w.GeneralChannelId}/messages",
            new { content = Long(2001), attachmentIds = new[] { repeated, repeated } });
        await AssertValidationAsync(response,
            ("attachmentIds", "Máximo 10 adjuntos distintos por mensaje."), ("content", ContentLength));
    }

    [Test]
    public async Task CreateMessage_mas_de_10_adjuntos_distintos()
    {
        var w = await World.CreateAsync(factory);
        var ids = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray();
        var response = await w.Member.Post($"{w.Base}/channels/{w.GeneralChannelId}/messages", new { content = "hola", attachmentIds = ids });
        await AssertValidationAsync(response, ("attachmentIds", "Máximo 10 adjuntos distintos por mensaje."));
    }

    [Test]
    public async Task CreateMessage_contenido_invalido()
    {
        var w = await World.CreateAsync(factory);
        var url = $"{w.Base}/channels/{w.GeneralChannelId}/messages";
        await AssertValidationAsync(await w.Member.Post(url, new { content = "" }), ("content", ContentLength));
        await AssertValidationAsync(await w.Member.Post(url, new { content = "   " }), ("content", ContentLength));
        await AssertValidationAsync(await w.Member.Post(url, new { }), ("content", ContentLength));
        await AssertValidationAsync(await w.Member.Post(url, new { content = Long(2001) }), ("content", ContentLength));
        await AssertValidationAsync(await w.Member.Post(url, new { content = "a\u0001b" }), ("content", NameControl));
        await AssertValidationAsync(await w.Member.Post(url, new { content = Mentions(21) }), ("content", "Máximo 20 menciones por mensaje."));
    }

    [Test]
    public async Task CreateMessage_adjunto_inexistente_es_400_de_attachmentIds()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Member.Post($"{w.Base}/channels/{w.GeneralChannelId}/messages",
            new { content = "hola", attachmentIds = new[] { Guid.NewGuid() } });
        await AssertValidationAsync(response, ("attachmentIds", "Algún adjunto no existe, no es tuyo, es de otro canal o ya se usó."));
    }

    [Test]
    public async Task CreateMessage_adjunto_pedido_pero_no_subido_es_400_de_attachmentIds()
    {
        var w = await World.CreateAsync(factory);
        var created = await w.Member.Post($"{w.Base}/channels/{w.GeneralChannelId}/attachments",
            new { fileName = "notas.txt", contentType = "text/plain", size = 5 });
        await Assert.That(created.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var upload = await created.ReadAsync<UploadResponse>();
        var response = await w.Member.Post($"{w.Base}/channels/{w.GeneralChannelId}/messages",
            new { content = "hola", attachmentIds = new[] { upload.AttachmentId } });
        await AssertValidationAsync(response,
            ("attachmentIds", "Algún adjunto no se ha subido o su tamaño no coincide con el declarado."));
    }

    [Test]
    public async Task CreateMessage_en_un_canal_de_voz_es_400_BadRequest_y_no_de_validacion()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync("voz", "Voice");
        var response = await w.Member.Post($"{w.Base}/channels/{voice.Id}/messages", new { content = "" });
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "Este canal no admite mensajes: no es de texto.");
    }

    [Test]
    public async Task ListMessages_canal_inexistente_es_404_antes_que_el_limite()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Member.Get($"{w.Base}/channels/{Guid.NewGuid()}/messages?limit=0");
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "El canal no existe.");
    }

    [Test]
    public async Task EditMessage_contenido_invalido_en_un_mensaje_sin_adjuntos()
    {
        var w = await World.CreateAsync(factory);
        var channel = $"{w.Base}/channels/{w.GeneralChannelId}";
        var posted = await w.Member.Post($"{channel}/messages", new { content = "hola" });
        await Assert.That(posted.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var url = $"{channel}/messages/{(await posted.ReadAsync<MessageDto>()).Id}";
        await AssertValidationAsync(await w.Member.Patch(url, new { content = "" }), ("content", ContentLength));
        await AssertValidationAsync(await w.Member.Patch(url, new { content = Long(2001) }), ("content", ContentLength));
        await AssertValidationAsync(await w.Member.Patch(url, new { content = "a\u0001b" }), ("content", NameControl));
        await AssertValidationAsync(await w.Member.Patch(url, new { content = Mentions(21) }), ("content", "Máximo 20 menciones por mensaje."));
    }

    [Test]
    public async Task EditMessage_con_adjuntos_permite_el_contenido_vacio()
    {
        var w = await World.CreateAsync(factory);
        var channel = $"{w.Base}/channels/{w.GeneralChannelId}";
        var created = await w.Member.Post($"{channel}/attachments", new { fileName = "notas.txt", contentType = "text/plain", size = 5 });
        await Assert.That(created.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var upload = await created.ReadAsync<UploadResponse>();
        var put = new HttpRequestMessage(HttpMethod.Put, upload.UploadUrl) { Content = new ByteArrayContent([1, 2, 3, 4, 5]) };
        put.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(upload.Headers["Content-Type"]);
        await Assert.That((await S3.SendAsync(put)).StatusCode).IsEqualTo(HttpStatusCode.OK);
        var posted = await w.Member.Post($"{channel}/messages", new { content = "con adjunto", attachmentIds = new[] { upload.AttachmentId } });
        await Assert.That(posted.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var url = $"{channel}/messages/{(await posted.ReadAsync<MessageDto>()).Id}";

        var edited = await w.Member.Patch(url, new { content = "" });
        await Assert.That(edited.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await edited.ReadAsync<MessageDto>()).Content).IsEqualTo("");
        await AssertValidationAsync(await w.Member.Patch(url, new { content = "a\u0001b" }), ("content", NameControl));
    }

    [Test]
    public async Task EditMessage_mensaje_inexistente_es_404_antes_que_el_contenido()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Member.Patch($"{w.Base}/channels/{w.GeneralChannelId}/messages/{Guid.NewGuid()}", new { content = "" });
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "El mensaje no existe.");
    }

    [Test]
    public async Task EditMessage_ajeno_es_403_antes_que_el_contenido()
    {
        var w = await World.CreateAsync(factory);
        var channel = $"{w.Base}/channels/{w.GeneralChannelId}";
        var posted = await w.Member.Post($"{channel}/messages", new { content = "hola" });
        var url = $"{channel}/messages/{(await posted.ReadAsync<MessageDto>()).Id}";
        var response = await w.Admin.Patch(url, new { content = "" });
        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "Solo el autor puede editar el mensaje.");
    }

    // ---------- Lectura, adjuntos y voz ----------

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task MarkChannelRead_mensaje_obligatorio(bool empty)
    {
        var w = await World.CreateAsync(factory);
        object body = empty ? new { messageId = Guid.Empty } : new { };
        var response = await w.Member.Put($"{w.Base}/channels/{w.GeneralChannelId}/read", body);
        await AssertValidationAsync(response, ("messageId", "El mensaje es obligatorio."));
    }

    [Test]
    public async Task MarkChannelRead_en_un_canal_de_voz_es_400_BadRequest_y_no_de_validacion()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync("voz", "Voice");
        var response = await w.Member.Put($"{w.Base}/channels/{voice.Id}/read", new { });
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "Este canal no admite mensajes: no es de texto.");
    }

    [Test]
    public async Task CreateAttachment_con_todos_los_campos_invalidos()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Member.Post($"{w.Base}/channels/{w.GeneralChannelId}/attachments", new { });
        await AssertValidationAsync(response,
            ("fileName", "El nombre del archivo es obligatorio (máximo 255 caracteres)."),
            ("contentType", "El tipo de contenido no es válido (tipo/subtipo)."),
            ("size", "El tamaño debe estar entre 1 y 26214400 bytes."));
    }

    [Test]
    public async Task CreateAttachment_un_error_por_clave()
    {
        var w = await World.CreateAsync(factory);
        var url = $"{w.Base}/channels/{w.GeneralChannelId}/attachments";
        var nameError = ("fileName", "El nombre del archivo es obligatorio (máximo 255 caracteres).");
        var typeError = ("contentType", "El tipo de contenido no es válido (tipo/subtipo).");
        var sizeError = ("size", "El tamaño debe estar entre 1 y 26214400 bytes.");
        await AssertValidationAsync(await w.Member.Post(url, new { fileName = "   ", contentType = "text/plain", size = 5 }), nameError);
        await AssertValidationAsync(await w.Member.Post(url, new { fileName = Long(256), contentType = "text/plain", size = 5 }), nameError);
        await AssertValidationAsync(await w.Member.Post(url, new { fileName = "a.txt", contentType = "sin-barra", size = 5 }), typeError);
        await AssertValidationAsync(await w.Member.Post(url, new { fileName = "a.txt", contentType = "text/plain", size = 0 }), sizeError);
        await AssertValidationAsync(await w.Member.Post(url, new { fileName = "a.txt", contentType = "text/plain", size = 26214401L }), sizeError);
    }

    [Test]
    public async Task SetSelfVoiceState_con_todos_los_campos_invalidos()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Member.Put($"{w.Base}/voice/me", new { });
        await AssertValidationAsync(response, ("selfMute", "Es obligatorio."), ("selfDeaf", "Es obligatorio."));
    }

    [Test]
    public async Task SetSelfVoiceState_un_error_por_clave_y_409_si_no_esta_en_voz()
    {
        var w = await World.CreateAsync(factory);
        await AssertValidationAsync(await w.Member.Put($"{w.Base}/voice/me", new { selfMute = true }), ("selfDeaf", "Es obligatorio."));
        await AssertValidationAsync(await w.Member.Put($"{w.Base}/voice/me", new { selfDeaf = true }), ("selfMute", "Es obligatorio."));
        var response = await w.Member.Put($"{w.Base}/voice/me", new { selfMute = false, selfDeaf = false });
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "No estás en un canal de voz de este servidor.");
    }

    // ---------- Orden: acceso antes que forma en los endpoints «H» ----------

    private enum Min { None, Admin, Owner }

    private static (HttpMethod Method, string Url, object? Body, Min Minimum) HEndpoint(World w, string name)
    {
        var channel = $"{w.Base}/channels/{w.GeneralChannelId}";
        return name switch
        {
            "RenameServer" => (HttpMethod.Patch, w.Base, new { name = "" }, Min.Admin),
            "ChangeMemberRole" => (HttpMethod.Patch, $"{w.Base}/members/{w.Member.UserId}", new { role = "Owner" }, Min.Owner),
            "CreateChannel" => (HttpMethod.Post, $"{w.Base}/channels", new { name = "" }, Min.Admin),
            "UpdateChannel" => (HttpMethod.Patch, channel, new { name = "" }, Min.Admin),
            "CreateInvite" => (HttpMethod.Post, $"{w.Base}/invites", new { maxUses = 0 }, Min.Admin),
            "GetModerationLog" => (HttpMethod.Get, $"{w.Base}/moderation-log?limit=0", null, Min.Admin),
            "ListMessages" => (HttpMethod.Get, $"{channel}/messages?limit=0", null, Min.None),
            "CreateMessage" => (HttpMethod.Post, $"{channel}/messages", new { content = "" }, Min.None),
            "MarkChannelRead" => (HttpMethod.Put, $"{channel}/read", new { }, Min.None),
            "CreateAttachment" => (HttpMethod.Post, $"{channel}/attachments", new { }, Min.None),
            "SetSelfVoiceState" => (HttpMethod.Put, $"{w.Base}/voice/me", new { }, Min.None),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
    }

    [Test]
    [Arguments("RenameServer")]
    [Arguments("ChangeMemberRole")]
    [Arguments("CreateChannel")]
    [Arguments("UpdateChannel")]
    [Arguments("CreateInvite")]
    [Arguments("GetModerationLog")]
    [Arguments("ListMessages")]
    [Arguments("CreateMessage")]
    [Arguments("MarkChannelRead")]
    [Arguments("CreateAttachment")]
    [Arguments("SetSelfVoiceState")]
    public async Task No_miembro_con_cuerpo_invalido_recibe_404_y_no_400(string endpoint)
    {
        var w = await World.CreateAsync(factory);
        var (method, url, body, _) = HEndpoint(w, endpoint);
        await AssertProblemAsync(await w.Outsider.SendAsync(method, url, body), HttpStatusCode.NotFound, "El servidor no existe.");
    }

    [Test]
    [Arguments("RenameServer")]
    [Arguments("ChangeMemberRole")]
    [Arguments("CreateChannel")]
    [Arguments("UpdateChannel")]
    [Arguments("CreateInvite")]
    [Arguments("GetModerationLog")]
    public async Task Member_con_cuerpo_invalido_recibe_403_y_no_400(string endpoint)
    {
        var w = await World.CreateAsync(factory);
        var (method, url, body, minimum) = HEndpoint(w, endpoint);
        await Assert.That(minimum).IsNotEqualTo(Min.None);
        await AssertProblemAsync(await w.Member.SendAsync(method, url, body), HttpStatusCode.Forbidden, "No tienes permiso para realizar esta acción.");
    }

    [Test]
    public async Task Admin_con_cuerpo_invalido_en_un_endpoint_de_owner_recibe_403()
    {
        var w = await World.CreateAsync(factory);
        var (method, url, body, minimum) = HEndpoint(w, "ChangeMemberRole");
        await Assert.That(minimum).IsEqualTo(Min.Owner);
        await AssertProblemAsync(await w.Admin.SendAsync(method, url, body), HttpStatusCode.Forbidden, "No tienes permiso para realizar esta acción.");
    }

    // ---------- Orden: canal antes que forma en CreateAttachment ----------

    [Test]
    public async Task CreateAttachment_canal_inexistente_es_404_antes_que_la_forma()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Member.Post($"{w.Base}/channels/{Guid.NewGuid()}/attachments", new { });
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "El canal no existe.");
    }

    [Test]
    public async Task CreateAttachment_en_un_canal_de_voz_es_400_BadRequest_antes_que_la_forma()
    {
        var w = await World.CreateAsync(factory);
        var voice = await w.CreateChannelAsync("voz", "Voice");
        var response = await w.Member.Post($"{w.Base}/channels/{voice.Id}/attachments", new { });
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "Este canal no admite mensajes: no es de texto.");
    }

    // ---------- Fronteras del lado válido: el valor límite exacto se acepta ----------
    // Los valores salen del código (ValidationErrors.Name, MaxPosition 10000, MaxLimit 100, MaxContentLength 2000,
    // MaxMentions 20, MaxAttachments 10, AttachmentOptions.MaxSizeBytes 25 MiB) y de RF-06.

    [Test]
    [Arguments(1)]
    [Arguments(100)]
    public async Task CreateServer_nombre_en_el_limite(int length)
    {
        var user = await factory.CreateUserAsync();
        var response = await user.Post("/api/servers", new { name = Long(length) });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await response.ReadAsync<ServerResponse>()).Name.Length).IsEqualTo(length);
    }

    [Test]
    public async Task RenameServer_nombre_de_100_caracteres()
    {
        var w = await World.CreateAsync(factory);
        await Assert.That((await w.Owner.Patch(w.Base, new { name = Long(100) })).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    [Arguments(1)]
    [Arguments(32)]
    public async Task UpdateProfile_nombre_en_el_limite(int length)
    {
        var user = await factory.CreateUserAsync();
        await Assert.That((await user.Patch("/api/me", new { displayName = Long(length) })).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    [Arguments(0)]
    [Arguments(10000)]
    public async Task CreateChannel_posicion_en_el_limite_y_nombre_de_100_caracteres(int position)
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Post($"{w.Base}/channels", new { name = Long(100), type = "Text", position });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await response.ReadAsync<Nexora.Api.Channels.ChannelResponse>()).Position).IsEqualTo(position);
    }

    [Test]
    [Arguments(0)]
    [Arguments(10000)]
    public async Task UpdateChannel_posicion_en_el_limite_y_nombre_de_100_caracteres(int position)
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Patch($"{w.Base}/channels/{w.GeneralChannelId}", new { name = Long(100), position });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await response.ReadAsync<Nexora.Api.Channels.ChannelResponse>()).Position).IsEqualTo(position);
    }

    [Test]
    [Arguments(1)]
    [Arguments(1000)]
    public async Task CreateInvite_maxUses_en_el_limite(int maxUses)
    {
        var w = await World.CreateAsync(factory);
        await Assert.That((await w.Owner.Post($"{w.Base}/invites", new { maxUses })).StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
    [Arguments(1)]
    [Arguments(100)]
    public async Task ListMessages_y_GetModerationLog_limite_en_el_limite(int limit)
    {
        var w = await World.CreateAsync(factory);
        await Assert.That((await w.Member.Get($"{w.Base}/channels/{w.GeneralChannelId}/messages?limit={limit}")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await w.Admin.Get($"{w.Base}/moderation-log?limit={limit}")).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task CreateInvite_caducidad_en_la_frontera_exacta_con_reloj_fijo()
    {
        var now = DateTimeOffset.UtcNow;
        now = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, TimeSpan.Zero);
        await using var fresh = new ApiFactory
        {
            ConfigureTestServices = services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FixedTime(now));
            },
        };
        await fresh.InitializeAsync();
        var w = await World.CreateAsync(fresh);
        var url = $"{w.Base}/invites";
        var message = ("expiresAt", "La caducidad debe ser futura y de como máximo 365 días.");

        // Futura: ahora es inválido (<=), un milisegundo después es válido.
        await AssertValidationAsync(await w.Owner.Post(url, new { expiresAt = now }), message);
        await Assert.That((await w.Owner.Post(url, new { expiresAt = now.AddMilliseconds(1) })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        // Como máximo 365 días: exactamente 365 es válido (>), un milisegundo más es inválido.
        await Assert.That((await w.Owner.Post(url, new { expiresAt = now.AddDays(365) })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await AssertValidationAsync(await w.Owner.Post(url, new { expiresAt = now.AddDays(365).AddMilliseconds(1) }), message);
    }

    [Test]
    public async Task CreateInvite_caducidad_cerca_de_365_dias_sin_reloj_fijo()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Post($"{w.Base}/invites", new { expiresAt = DateTimeOffset.UtcNow.AddDays(364).AddHours(12) });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var tomorrow = await w.Owner.Post($"{w.Base}/invites", new { expiresAt = DateTimeOffset.UtcNow.AddMinutes(5) });
        await Assert.That(tomorrow.StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
    public async Task Register_nombre_de_32_correo_de_256_y_contrasena_de_128_caracteres_son_validos()
    {
        var w = await World.CreateAsync(factory);
        var invite = await w.CreateInviteAsync();
        var email256 = Email256();
        await Assert.That(email256.Length).IsEqualTo(256);

        var byName = await Anonymous("/api/auth/register",
            new { email = NewEmail(), displayName = Long(32), password = ApiFactory.TestPass, inviteCode = invite.Code });
        await Assert.That(byName.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var byEmail = await Anonymous("/api/auth/register",
            new { email = email256, displayName = "Ana", password = ApiFactory.TestPass, inviteCode = invite.Code });
        await Assert.That(byEmail.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var byPassword = await Anonymous("/api/auth/register",
            new { email = NewEmail(), displayName = "Ana", password = Long(128), inviteCode = invite.Code });
        await Assert.That(byPassword.StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
    public async Task Register_codigo_de_invitacion_de_64_caracteres_pasa_la_forma_y_es_403_si_no_existe()
    {
        await World.CreateAsync(factory);
        var response = await Anonymous("/api/auth/register",
            new { email = NewEmail(), displayName = "Ana", password = ApiFactory.TestPass, inviteCode = Long(64) });
        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "El registro está cerrado: se necesita una invitación válida.");
    }

    [Test]
    public async Task Login_correo_de_256_y_contrasena_de_128_pasan_la_forma_y_son_401()
    {
        var response = await Anonymous("/api/auth/login",
            new { email = Email256(), password = Long(128) });
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "Correo o contraseña incorrectos.", "Credenciales no válidas");
    }

    [Test]
    public async Task ChangeEmail_correo_de_256_y_ChangePassword_de_128_caracteres_son_validos()
    {
        var user = await factory.CreateUserAsync();
        var email256 = Email256();
        await Assert.That((await user.Put("/api/me/email", new { email = email256, currentPassword = ApiFactory.TestPass })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        var changed = await user.Post("/api/auth/password", new { currentPassword = ApiFactory.TestPass, newPassword = Long(128) });
        await Assert.That(changed.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    [Arguments(255, 1)]
    [Arguments(1, 26214400L)]
    public async Task CreateAttachment_fileName_y_size_en_el_limite(int fileNameLength, long size)
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Member.Post($"{w.Base}/channels/{w.GeneralChannelId}/attachments",
            new { fileName = Long(fileNameLength), contentType = "text/plain", size });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
    public async Task CreateMessage_contenido_de_2000_caracteres_y_20_menciones_son_validos()
    {
        var w = await World.CreateAsync(factory);
        var url = $"{w.Base}/channels/{w.GeneralChannelId}/messages";
        await Assert.That((await w.Member.Post(url, new { content = Long(2000) })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await w.Member.Post(url, new { content = "a" })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await w.Member.Post(url, new { content = Mentions(20) })).StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
    public async Task CreateMessage_10_adjuntos_distintos_son_validos()
    {
        var w = await World.CreateAsync(factory);
        var channel = $"{w.Base}/channels/{w.GeneralChannelId}";
        var ids = new List<Guid>();
        for (var i = 0; i < 10; i++)
        {
            var created = await w.Member.Post($"{channel}/attachments", new { fileName = $"nota{i}.txt", contentType = "text/plain", size = 1 });
            await Assert.That(created.StatusCode).IsEqualTo(HttpStatusCode.Created);
            var upload = await created.ReadAsync<UploadResponse>();
            var put = new HttpRequestMessage(HttpMethod.Put, upload.UploadUrl) { Content = new ByteArrayContent([1]) };
            put.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(upload.Headers["Content-Type"]);
            await Assert.That((await S3.SendAsync(put)).StatusCode).IsEqualTo(HttpStatusCode.OK);
            ids.Add(upload.AttachmentId);
        }
        var response = await w.Member.Post($"{channel}/messages", new { content = "", attachmentIds = ids });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That((await response.ReadAsync<MessageDto>()).Attachments.Count).IsEqualTo(10);
    }
}
