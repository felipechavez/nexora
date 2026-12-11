using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Auth;
using Nexora.Api.Messages;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

/// <summary>Perfil, correo, contraseña, sesiones y borrado de cuenta (incremento 1 de «perfil y cuenta»).</summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(AccountTests))]
[ParallelGroup(Tandas.T1)]
public class AccountTests(ApiFactory factory)
{
    private const string WrongPass = "not-the-right-one";
    private const string NewPass = "otra-clave-de-prueba-77";

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.com";

    private Task<T> InDbAsync<T>(Func<Nexora.Api.Data.NexoraDbContext, Task<T>> action) => factory.WithDbAsync(action);

    private Task<int> FailedCountAsync(Guid userId) =>
        InDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.AccessFailedCount).SingleAsync());

    private static Task<HttpResponseMessage> PostWithCookie(Session session, string url, object body, string? cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: Json.Options) };
        if (cookie is not null) request.Headers.Add("Cookie", $"nexora_refresh={cookie}");
        return session.Http.SendAsync(request);
    }

    private static async Task<bool> EventuallyAsync(Func<bool> condition, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return false;
    }

    private static Func<JsonElement, bool> ForUser(Guid userId) =>
        p => p.GetProperty("userId").GetGuid() == userId;

    private async Task<HttpStatusCode> LoginStatusAsync(string email, string password) =>
        (await factory.CreateAnonymous().PostAsJsonAsync("/api/auth/login", new { email, password })).StatusCode;

    private async Task<HttpStatusCode> RefreshStatusAsync(string cookie) =>
        (await Session.RefreshWith(factory.CreateAnonymous(), cookie)).StatusCode;

    // ---- RF-01: avatarId y campos que no se exponen ----

    [Test]
    public async Task Me_y_members_traen_avatarId_y_no_exponen_campos_internos()
    {
        var w = await World.CreateAsync(factory);
        var me = await w.Member.Get("/api/me");
        var meJson = await me.Content.ReadAsStringAsync();
        await Assert.That(JsonDocument.Parse(meJson).RootElement.GetProperty("avatarId").ValueKind).IsEqualTo(JsonValueKind.Null);

        var avatarId = Guid.NewGuid();
        await InDbAsync(db => db.Users.Where(u => u.Id == w.Member.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.AvatarId, (Guid?)avatarId).SetProperty(u => u.AvatarContentType, "image/png")));

        var meNow = await (await w.Member.Get("/api/me")).Content.ReadAsStringAsync();
        await Assert.That(JsonDocument.Parse(meNow).RootElement.GetProperty("avatarId").GetGuid()).IsEqualTo(avatarId);
        var membersJson = await (await w.Owner.Get($"{w.Base}/members")).Content.ReadAsStringAsync();
        var members = await (await w.Owner.Get($"{w.Base}/members")).ReadAsync<List<MemberResponse>>();
        await Assert.That(members.Single(m => m.UserId == w.Member.UserId).AvatarId).IsEqualTo(avatarId);

        foreach (var json in new[] { meNow, membersJson })
        {
            var lower = json.ToLowerInvariant();
            await Assert.That(lower).DoesNotContain("avatarcontenttype");
            await Assert.That(lower).DoesNotContain("deletedat");
            await Assert.That(lower).DoesNotContain("securitystamp");
        }
    }

    [Test]
    public async Task MemberJoined_trae_avatarId()
    {
        var w = await World.CreateAsync(factory);
        var invite = await w.CreateInviteAsync(new { maxUses = 2 });
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);

        var http = factory.CreateAnonymous();
        var response = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Recién llegada", password = ApiFactory.TestPass, inviteCode = invite.Code });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);

        var joined = await owner.WaitForAsync(ChatEvents.MemberJoined, p => p.GetProperty("member").GetProperty("displayName").GetString() == "Recién llegada");
        await Assert.That(joined.GetProperty("member").TryGetProperty("avatarId", out _)).IsTrue();
    }

    // ---- RF-02 / RF-03: nombre visible y UserUpdated ----

    [Test]
    public async Task Renombrar_actualiza_me_y_members_y_el_evento_llega_a_companeros_y_no_a_extranos()
    {
        var w = await World.CreateAsync(factory);
        await using var mate = await HubProbe.ConnectAsync(factory, w.Owner);
        await using var stranger = await HubProbe.ConnectAsync(factory, w.Outsider);

        var response = await w.Member.Patch("/api/me", new { displayName = "  Nombre nuevo  " });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await response.ReadAsync<AuthUser>()).DisplayName).IsEqualTo("Nombre nuevo");
        await Assert.That((await (await w.Member.Get("/api/me")).ReadAsync<AuthUser>()).DisplayName).IsEqualTo("Nombre nuevo");
        var members = await (await w.Owner.Get($"{w.Base}/members")).ReadAsync<List<MemberResponse>>();
        await Assert.That(members.Single(m => m.UserId == w.Member.UserId).DisplayName).IsEqualTo("Nombre nuevo");

        var evt = await mate.WaitForAsync(ChatEvents.UserUpdated, ForUser(w.Member.UserId));
        await Assert.That(evt.GetProperty("displayName").GetString()).IsEqualTo("Nombre nuevo");
        await Assert.That(evt.GetProperty("avatarId").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(evt.GetRawText().ToLowerInvariant()).DoesNotContain("email");
        await stranger.AssertNoneAsync(ChatEvents.UserUpdated, ForUser(w.Member.UserId));
    }

    [Test]
    public async Task Renombrar_valida_el_nombre_y_exige_autenticacion()
    {
        var session = await factory.CreateUserAsync("Original");
        await Assert.That((await session.Patch("/api/me", new { displayName = new string('x', 33) })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await session.Patch("/api/me", new { displayName = "   " })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await (await session.Get("/api/me")).ReadAsync<AuthUser>()).DisplayName).IsEqualTo("Original");

        var anonymous = factory.CreateAnonymous();
        var request = new HttpRequestMessage(HttpMethod.Patch, "/api/me") { Content = JsonContent.Create(new { displayName = "x" }) };
        await Assert.That((await anonymous.SendAsync(request)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Un_usuario_sin_servidores_recibe_UserUpdated_en_sus_propias_conexiones()
    {
        var session = await factory.CreateUserAsync("Solitario");
        await using var probe = await HubProbe.ConnectAsync(factory, session);

        await Assert.That((await session.Patch("/api/me", new { displayName = "Solitario 2" })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        var evt = await probe.WaitForAsync(ChatEvents.UserUpdated, ForUser(session.UserId));
        await Assert.That(evt.GetProperty("displayName").GetString()).IsEqualTo("Solitario 2");
    }

    // ---- RF-04: correo ----

    [Test]
    public async Task Cambiar_el_correo_permite_entrar_con_el_nuevo_y_no_con_el_antiguo()
    {
        var session = await factory.CreateUserAsync();
        var email = NewEmail();
        var response = await session.Put("/api/me/email", new { email, currentPassword = ApiFactory.TestPass });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await response.ReadAsync<AuthUser>()).Email).IsEqualTo(email);

        await Assert.That(await LoginStatusAsync(email, ApiFactory.TestPass)).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await LoginStatusAsync(session.Email, ApiFactory.TestPass)).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Correo_duplicado_da_409_generico_y_no_cambia_el_correo()
    {
        var a = await factory.CreateUserAsync();
        var b = await factory.CreateUserAsync();

        var response = await a.Put("/api/me/email", new { email = b.Email, currentPassword = ApiFactory.TestPass });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(await response.Content.ReadAsStringAsync()).DoesNotContain(b.Email);
        await Assert.That((await (await a.Get("/api/me")).ReadAsync<AuthUser>()).Email).IsEqualTo(a.Email);
    }

    [Test]
    public async Task Correo_invalido_no_suma_fallos_y_un_acierto_pone_el_contador_a_cero()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 2; i++)
            await Assert.That((await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = WrongPass })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await FailedCountAsync(session.UserId)).IsEqualTo(2);

        // Correo inválido con la contraseña correcta: 400 y el contador no se toca.
        await Assert.That((await session.Put("/api/me/email", new { email = "no-es-correo", currentPassword = ApiFactory.TestPass })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await FailedCountAsync(session.UserId)).IsEqualTo(2);

        await Assert.That((await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = ApiFactory.TestPass })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await FailedCountAsync(session.UserId)).IsEqualTo(0);
    }

    [Test]
    public async Task Cinco_contrasenas_actuales_erroneas_bloquean_la_cuenta_en_el_correo()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 5; i++)
            await Assert.That((await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = WrongPass })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        // Bloqueada: aun con la correcta, el mismo 400; y el login también falla.
        await Assert.That((await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = ApiFactory.TestPass })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await LoginStatusAsync(session.Email, ApiFactory.TestPass)).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    // ---- RF-05: contraseña ----

    [Test]
    public async Task Cambiar_la_contrasena_invalida_la_antigua_y_las_demas_sesiones_pero_no_la_actual()
    {
        var current = await factory.CreateUserAsync();
        var other = await factory.LoginAsync(current.Email, ApiFactory.TestPass);
        await using var otherHub = await HubProbe.ConnectAsync(factory, other);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        otherHub.Connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        var response = await PostWithCookie(current, "/api/auth/password",
            new { currentPassword = ApiFactory.TestPass, newPassword = NewPass }, current.RefreshCookie);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(Session.SetCookieOf(response)).IsNull(); // conserva su cookie
        var body = await response.ReadAsync<AuthBody>();

        await Assert.That(await LoginStatusAsync(current.Email, ApiFactory.TestPass)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await LoginStatusAsync(current.Email, NewPass)).IsEqualTo(HttpStatusCode.OK);

        // La otra sesión cae: refresh, JWT y hub.
        await Assert.That(await RefreshStatusAsync(other.RefreshCookie)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await other.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // La actual: su JWT anterior da 401, el nuevo vale y su cookie sigue sirviendo.
        await Assert.That((await current.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        current.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.AccessToken);
        await Assert.That((await current.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await RefreshStatusAsync(current.RefreshCookie)).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Cambiar_la_contrasena_sin_cookie_revoca_todas_las_familias_y_crea_una_nueva()
    {
        var current = await factory.CreateUserAsync();
        var other = await factory.LoginAsync(current.Email, ApiFactory.TestPass);

        var response = await PostWithCookie(current, "/api/auth/password",
            new { currentPassword = ApiFactory.TestPass, newPassword = NewPass }, cookie: null);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var fresh = Session.RefreshCookieOf(response);
        await Assert.That(string.IsNullOrEmpty(fresh)).IsFalse();

        await Assert.That(await RefreshStatusAsync(current.RefreshCookie)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await RefreshStatusAsync(other.RefreshCookie)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await RefreshStatusAsync(fresh!)).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Contrasena_nueva_fuera_de_politica_da_400_y_no_suma_fallos()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 6; i++)
        {
            var response = await session.Post("/api/auth/password", new { currentPassword = ApiFactory.TestPass, newPassword = "corta" });
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }
        await Assert.That(await FailedCountAsync(session.UserId)).IsEqualTo(0);
        await Assert.That(await LoginStatusAsync(session.Email, ApiFactory.TestPass)).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Cinco_contrasenas_actuales_erroneas_bloquean_la_cuenta_en_la_contrasena()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 5; i++)
            await Assert.That((await session.Post("/api/auth/password", new { currentPassword = WrongPass, newPassword = NewPass })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        await Assert.That((await session.Post("/api/auth/password", new { currentPassword = ApiFactory.TestPass, newPassword = NewPass })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await LoginStatusAsync(session.Email, ApiFactory.TestPass)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await LoginStatusAsync(session.Email, NewPass)).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    // ---- RF-06: cerrar todas las sesiones ----

    [Test]
    public async Task Cerrar_todas_las_sesiones_revoca_refresh_y_jwt_y_cierra_el_hub()
    {
        var first = await factory.CreateUserAsync();
        var second = await factory.LoginAsync(first.Email, ApiFactory.TestPass);
        await using var hub = await HubProbe.ConnectAsync(factory, first);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        var response = await first.Post("/api/auth/logout-all");
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(await RefreshStatusAsync(first.RefreshCookie)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await RefreshStatusAsync(second.RefreshCookie)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await first.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await second.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        // La cuenta sigue viva: se puede volver a entrar.
        await Assert.That(await LoginStatusAsync(first.Email, ApiFactory.TestPass)).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Los_endpoints_de_cuenta_exigen_autenticacion()
    {
        var http = factory.CreateAnonymous();
        foreach (var url in new[] { "/api/auth/password", "/api/auth/logout-all", "/api/auth/delete-account" })
            await Assert.That((await http.PostAsJsonAsync(url, new { })).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await http.PutAsJsonAsync("/api/me/email", new { email = NewEmail(), currentPassword = "x" })).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    // ---- RF-07: borrado ----

    [Test]
    public async Task Un_propietario_no_puede_borrar_la_cuenta_y_no_se_modifica_nada()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "ELIMINAR" });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);

        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var server = await Assert.That(problem.GetProperty("servers").EnumerateArray()).HasSingleItem();
        await Assert.That(server.GetProperty("id").GetGuid()).IsEqualTo(w.ServerId);
        await Assert.That(server.GetProperty("name").GetString()).IsEqualTo("Comunidad");

        await Assert.That((await w.Owner.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await LoginStatusAsync(w.Owner.Email, ApiFactory.TestPass)).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Borrar_la_cuenta_anonimiza_la_fila_y_avisa_a_los_companeros()
    {
        var w = await World.CreateAsync(factory);
        var channel = $"{w.Base}/channels/{w.GeneralChannelId}/messages";
        await Assert.That((await w.Member.Post(channel, new { content = "mensaje que se conserva" })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);
        await using var memberHub = await HubProbe.ConnectAsync(factory, w.Member);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        memberHub.Connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        var invite = await w.CreateInviteAsync(new { maxUses = 3 });

        var wrongConfirmation = await w.Member.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "eliminar" });
        await Assert.That(wrongConfirmation.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        var response = await w.Member.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "ELIMINAR" });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        // La sesión y el acceso desaparecen.
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(await LoginStatusAsync(w.Member.Email, ApiFactory.TestPass)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await RefreshStatusAsync(w.Member.RefreshCookie)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await w.Member.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

        // La fila queda anonimizada (los campos de identidad, no solo el correo).
        var row = await InDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == w.Member.UserId));
        await Assert.That(row.Email).IsNull();
        await Assert.That(row.NormalizedEmail).IsNull();
        await Assert.That(row.UserName).IsNull();
        await Assert.That(row.NormalizedUserName).IsNull();
        await Assert.That(row.PasswordHash).IsNull();
        await Assert.That(row.PhoneNumber).IsNull();
        await Assert.That(row.DisplayName).IsEqualTo("Usuario eliminado");
        await Assert.That(row.DeletedAt).IsNotNull();
        await Assert.That(row.LockoutEnd).IsEqualTo(DateTimeOffset.MaxValue);
        await Assert.That(await InDbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == w.Member.UserId))).IsEqualTo(0);
        await Assert.That(await InDbAsync(db => db.Members.CountAsync(m => m.UserId == w.Member.UserId))).IsEqualTo(0);

        // El mensaje se conserva con el autor anonimizado.
        var page = await (await w.Owner.Get(channel)).ReadAsync<MessagePage>();
        var kept = await Assert.That(page.Items).HasSingleItem(m => m.Content == "mensaje que se conserva");
        await Assert.That(kept.Author.DisplayName).IsEqualTo("Usuario eliminado");

        // El otro miembro recibe UserUpdated (por los servidores capturados antes de borrar) y MemberLeft.
        var updated = await owner.WaitForAsync(ChatEvents.UserUpdated, ForUser(w.Member.UserId));
        await Assert.That(updated.GetProperty("displayName").GetString()).IsEqualTo("Usuario eliminado");
        await owner.WaitForAsync(ChatEvents.MemberLeft, ForUser(w.Member.UserId));

        // El correo se puede volver a registrar (con invitación: el registro la exige).
        var again = await factory.CreateAnonymous().PostAsJsonAsync("/api/auth/register",
            new { email = w.Member.Email, displayName = "Vuelve", password = ApiFactory.TestPass, inviteCode = invite.Code });
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
    public async Task Borrar_la_cuenta_con_contrasena_erronea_da_400_y_cinco_fallos_bloquean()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 5; i++)
            await Assert.That((await session.Post("/api/auth/delete-account", new { password = WrongPass, confirmation = "ELIMINAR" })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        await Assert.That((await session.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "ELIMINAR" })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await InDbAsync(db => db.Users.Where(u => u.Id == session.UserId).Select(u => u.DeletedAt).SingleAsync())).IsNull();
    }

    [Test]
    public async Task Una_confirmacion_distinta_de_ELIMINAR_no_suma_fallos()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 6; i++)
            await Assert.That((await session.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = " ELIMINAR" })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await FailedCountAsync(session.UserId)).IsEqualTo(0);
    }

    [Test]
    public async Task Un_refresh_token_de_una_cuenta_borrada_no_rota()
    {
        var session = await factory.CreateUserAsync();
        await InDbAsync(db => db.Users.Where(u => u.Id == session.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, (DateTimeOffset?)DateTimeOffset.UtcNow)));

        await Assert.That(await RefreshStatusAsync(session.RefreshCookie)).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await session.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    // ---- RNF-01: tokens sin sst ----

    [Test]
    public async Task Un_jwt_anterior_al_cierre_de_todas_las_sesiones_da_401()
    {
        // El caso sin «sst» y con stamp antiguo está en JwtValidationTests; aquí, el de una sesión real tras cerrar todas.
        var session = await factory.CreateUserAsync();
        await Assert.That((await session.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await session.Post("/api/auth/logout-all")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await session.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    // ---- RNF-02: privacidad en logs ----

    [Test]
    public async Task Los_logs_no_contienen_correos_ni_contrasenas()
    {
        var session = await factory.CreateUserAsync();
        var oldEmail = session.Email;
        var newEmail = NewEmail();

        await Assert.That((await session.Put("/api/me/email", new { email = newEmail, currentPassword = ApiFactory.TestPass })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = WrongPass })).StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        var changed = await PostWithCookie(session, "/api/auth/password",
            new { currentPassword = ApiFactory.TestPass, newPassword = NewPass }, session.RefreshCookie);
        await Assert.That(changed.StatusCode).IsEqualTo(HttpStatusCode.OK);
        session.Http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", (await changed.ReadAsync<AuthBody>()).AccessToken);
        await Assert.That((await session.Post("/api/auth/delete-account", new { password = NewPass, confirmation = "ELIMINAR" })).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        var logs = string.Join('\n', factory.Logs).ToLowerInvariant();
        await Assert.That(logs).DoesNotContain(oldEmail.ToLowerInvariant());
        await Assert.That(logs).DoesNotContain(newEmail.ToLowerInvariant());
        await Assert.That(logs).DoesNotContain(ApiFactory.TestPass);
        await Assert.That(logs).DoesNotContain(NewPass);
        await Assert.That(logs).DoesNotContain(WrongPass);
        await Assert.That(logs).Contains(session.UserId.ToString()); // se identifica por ID
    }

    // ---- RNF-03: límite «account» ----

    [Test]
    public async Task La_peticion_once_de_cuenta_en_la_ventana_da_429()
    {
        await using var limited = new ApiFactory();
        limited.Settings["RateLimiting:Enabled"] = "true";
        await limited.InitializeAsync();
        var session = await limited.CreateUserAsync();

        for (var i = 0; i < 10; i++)
            await Assert.That((await session.Patch("/api/me", new { displayName = $"Nombre {i}" })).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await session.Patch("/api/me", new { displayName = "Otro" })).StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        // GET /api/me no usa la política.
        await Assert.That((await session.Get("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    // ---- RNF-01: reconciliación entre instancias ----

    [Test]
    public async Task La_reconciliacion_no_aborta_conexiones_de_usuarios_que_no_estaban_en_la_lectura()
    {
        // Equivale a una conexión abierta entre la copia de las conexiones y el aborto: su usuario no está en «stamps».
        var session = await factory.CreateUserAsync();
        await using var hub = await HubProbe.ConnectAsync(factory, session);
        var state = factory.Services.GetRequiredService<RealtimeState>();
        var aborted = false;
        await state.RegisterAsync("conexion-ajena-" + Guid.NewGuid().ToString("N"), Guid.NewGuid(),
            abort: () => aborted = true, stamp: "huella-cualquiera");

        await factory.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(CancellationToken.None);

        await Assert.That(aborted).IsFalse();
        await Assert.That(hub.Connection.State).IsEqualTo(HubConnectionState.Connected);
    }

    [Test]
    public async Task La_reconciliacion_cierra_las_conexiones_con_stamp_obsoleto()
    {
        var session = await factory.CreateUserAsync();
        await using var hub = await HubProbe.ConnectAsync(factory, session);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        // El stamp cambia sin pasar por la API (equivale a hacerlo en otra instancia: aquí nadie llama a DisconnectUserAsync).
        await InDbAsync(db => db.Users.Where(u => u.Id == session.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, Guid.NewGuid().ToString("N"))));
        var fixes = await factory.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(CancellationToken.None);

        await Assert.That(fixes >= 1).IsTrue();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
