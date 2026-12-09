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
public class AccountTests(ApiFactory factory) : IClassFixture<ApiFactory>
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

    [Fact]
    public async Task Me_y_members_traen_avatarId_y_no_exponen_campos_internos()
    {
        var w = await World.CreateAsync(factory);
        var me = await w.Member.Get("/api/me");
        var meJson = await me.Content.ReadAsStringAsync();
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(meJson).RootElement.GetProperty("avatarId").ValueKind);

        var avatarId = Guid.NewGuid();
        await InDbAsync(db => db.Users.Where(u => u.Id == w.Member.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.AvatarId, (Guid?)avatarId).SetProperty(u => u.AvatarContentType, "image/png")));

        var meNow = await (await w.Member.Get("/api/me")).Content.ReadAsStringAsync();
        Assert.Equal(avatarId, JsonDocument.Parse(meNow).RootElement.GetProperty("avatarId").GetGuid());
        var membersJson = await (await w.Owner.Get($"{w.Base}/members")).Content.ReadAsStringAsync();
        var members = await (await w.Owner.Get($"{w.Base}/members")).ReadAsync<List<MemberResponse>>();
        Assert.Equal(avatarId, members.Single(m => m.UserId == w.Member.UserId).AvatarId);

        foreach (var json in new[] { meNow, membersJson })
        {
            var lower = json.ToLowerInvariant();
            Assert.DoesNotContain("avatarcontenttype", lower);
            Assert.DoesNotContain("deletedat", lower);
            Assert.DoesNotContain("securitystamp", lower);
        }
    }

    [Fact]
    public async Task MemberJoined_trae_avatarId()
    {
        var w = await World.CreateAsync(factory);
        var invite = await w.CreateInviteAsync(new { maxUses = 2 });
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);

        var http = factory.CreateAnonymous();
        var response = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Recién llegada", password = ApiFactory.TestPass, inviteCode = invite.Code });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var joined = await owner.WaitForAsync(ChatEvents.MemberJoined, p => p.GetProperty("member").GetProperty("displayName").GetString() == "Recién llegada");
        Assert.True(joined.GetProperty("member").TryGetProperty("avatarId", out _));
    }

    // ---- RF-02 / RF-03: nombre visible y UserUpdated ----

    [Fact]
    public async Task Renombrar_actualiza_me_y_members_y_el_evento_llega_a_companeros_y_no_a_extranos()
    {
        var w = await World.CreateAsync(factory);
        await using var mate = await HubProbe.ConnectAsync(factory, w.Owner);
        await using var stranger = await HubProbe.ConnectAsync(factory, w.Outsider);

        var response = await w.Member.Patch("/api/me", new { displayName = "  Nombre nuevo  " });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Nombre nuevo", (await response.ReadAsync<AuthUser>()).DisplayName);
        Assert.Equal("Nombre nuevo", (await (await w.Member.Get("/api/me")).ReadAsync<AuthUser>()).DisplayName);
        var members = await (await w.Owner.Get($"{w.Base}/members")).ReadAsync<List<MemberResponse>>();
        Assert.Equal("Nombre nuevo", members.Single(m => m.UserId == w.Member.UserId).DisplayName);

        var evt = await mate.WaitForAsync(ChatEvents.UserUpdated, ForUser(w.Member.UserId));
        Assert.Equal("Nombre nuevo", evt.GetProperty("displayName").GetString());
        Assert.Equal(JsonValueKind.Null, evt.GetProperty("avatarId").ValueKind);
        Assert.DoesNotContain("email", evt.GetRawText().ToLowerInvariant());
        await stranger.AssertNoneAsync(ChatEvents.UserUpdated, ForUser(w.Member.UserId));
    }

    [Fact]
    public async Task Renombrar_valida_el_nombre_y_exige_autenticacion()
    {
        var session = await factory.CreateUserAsync("Original");
        Assert.Equal(HttpStatusCode.BadRequest, (await session.Patch("/api/me", new { displayName = new string('x', 33) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await session.Patch("/api/me", new { displayName = "   " })).StatusCode);
        Assert.Equal("Original", (await (await session.Get("/api/me")).ReadAsync<AuthUser>()).DisplayName);

        var anonymous = factory.CreateAnonymous();
        var request = new HttpRequestMessage(HttpMethod.Patch, "/api/me") { Content = JsonContent.Create(new { displayName = "x" }) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Un_usuario_sin_servidores_recibe_UserUpdated_en_sus_propias_conexiones()
    {
        var session = await factory.CreateUserAsync("Solitario");
        await using var probe = await HubProbe.ConnectAsync(factory, session);

        Assert.Equal(HttpStatusCode.OK, (await session.Patch("/api/me", new { displayName = "Solitario 2" })).StatusCode);
        var evt = await probe.WaitForAsync(ChatEvents.UserUpdated, ForUser(session.UserId));
        Assert.Equal("Solitario 2", evt.GetProperty("displayName").GetString());
    }

    // ---- RF-04: correo ----

    [Fact]
    public async Task Cambiar_el_correo_permite_entrar_con_el_nuevo_y_no_con_el_antiguo()
    {
        var session = await factory.CreateUserAsync();
        var email = NewEmail();
        var response = await session.Put("/api/me/email", new { email, currentPassword = ApiFactory.TestPass });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(email, (await response.ReadAsync<AuthUser>()).Email);

        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(email, ApiFactory.TestPass));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(session.Email, ApiFactory.TestPass));
    }

    [Fact]
    public async Task Correo_duplicado_da_409_generico_y_no_cambia_el_correo()
    {
        var a = await factory.CreateUserAsync();
        var b = await factory.CreateUserAsync();

        var response = await a.Put("/api/me/email", new { email = b.Email, currentPassword = ApiFactory.TestPass });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.DoesNotContain(b.Email, await response.Content.ReadAsStringAsync());
        Assert.Equal(a.Email, (await (await a.Get("/api/me")).ReadAsync<AuthUser>()).Email);
    }

    [Fact]
    public async Task Correo_invalido_no_suma_fallos_y_un_acierto_pone_el_contador_a_cero()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.BadRequest,
                (await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = WrongPass })).StatusCode);
        Assert.Equal(2, await FailedCountAsync(session.UserId));

        // Correo inválido con la contraseña correcta: 400 y el contador no se toca.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await session.Put("/api/me/email", new { email = "no-es-correo", currentPassword = ApiFactory.TestPass })).StatusCode);
        Assert.Equal(2, await FailedCountAsync(session.UserId));

        Assert.Equal(HttpStatusCode.OK,
            (await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = ApiFactory.TestPass })).StatusCode);
        Assert.Equal(0, await FailedCountAsync(session.UserId));
    }

    [Fact]
    public async Task Cinco_contrasenas_actuales_erroneas_bloquean_la_cuenta_en_el_correo()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.BadRequest,
                (await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = WrongPass })).StatusCode);

        // Bloqueada: aun con la correcta, el mismo 400; y el login también falla.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = ApiFactory.TestPass })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(session.Email, ApiFactory.TestPass));
    }

    // ---- RF-05: contraseña ----

    [Fact]
    public async Task Cambiar_la_contrasena_invalida_la_antigua_y_las_demas_sesiones_pero_no_la_actual()
    {
        var current = await factory.CreateUserAsync();
        var other = await factory.LoginAsync(current.Email, ApiFactory.TestPass);
        await using var otherHub = await HubProbe.ConnectAsync(factory, other);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        otherHub.Connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        var response = await PostWithCookie(current, "/api/auth/password",
            new { currentPassword = ApiFactory.TestPass, newPassword = NewPass }, current.RefreshCookie);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Session.SetCookieOf(response)); // conserva su cookie
        var body = await response.ReadAsync<AuthBody>();

        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(current.Email, ApiFactory.TestPass));
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(current.Email, NewPass));

        // La otra sesión cae: refresh, JWT y hub.
        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshStatusAsync(other.RefreshCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.Get("/api/me")).StatusCode);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // La actual: su JWT anterior da 401, el nuevo vale y su cookie sigue sirviendo.
        Assert.Equal(HttpStatusCode.Unauthorized, (await current.Get("/api/me")).StatusCode);
        current.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await current.Get("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await RefreshStatusAsync(current.RefreshCookie));
    }

    [Fact]
    public async Task Cambiar_la_contrasena_sin_cookie_revoca_todas_las_familias_y_crea_una_nueva()
    {
        var current = await factory.CreateUserAsync();
        var other = await factory.LoginAsync(current.Email, ApiFactory.TestPass);

        var response = await PostWithCookie(current, "/api/auth/password",
            new { currentPassword = ApiFactory.TestPass, newPassword = NewPass }, cookie: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fresh = Session.RefreshCookieOf(response);
        Assert.False(string.IsNullOrEmpty(fresh));

        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshStatusAsync(current.RefreshCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshStatusAsync(other.RefreshCookie));
        Assert.Equal(HttpStatusCode.OK, await RefreshStatusAsync(fresh!));
    }

    [Fact]
    public async Task Contrasena_nueva_fuera_de_politica_da_400_y_no_suma_fallos()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 6; i++)
        {
            var response = await session.Post("/api/auth/password", new { currentPassword = ApiFactory.TestPass, newPassword = "corta" });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        Assert.Equal(0, await FailedCountAsync(session.UserId));
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(session.Email, ApiFactory.TestPass));
    }

    [Fact]
    public async Task Cinco_contrasenas_actuales_erroneas_bloquean_la_cuenta_en_la_contrasena()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.BadRequest,
                (await session.Post("/api/auth/password", new { currentPassword = WrongPass, newPassword = NewPass })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await session.Post("/api/auth/password", new { currentPassword = ApiFactory.TestPass, newPassword = NewPass })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(session.Email, ApiFactory.TestPass));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(session.Email, NewPass));
    }

    // ---- RF-06: cerrar todas las sesiones ----

    [Fact]
    public async Task Cerrar_todas_las_sesiones_revoca_refresh_y_jwt_y_cierra_el_hub()
    {
        var first = await factory.CreateUserAsync();
        var second = await factory.LoginAsync(first.Email, ApiFactory.TestPass);
        await using var hub = await HubProbe.ConnectAsync(factory, first);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        var response = await first.Post("/api/auth/logout-all");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshStatusAsync(first.RefreshCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshStatusAsync(second.RefreshCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.Get("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.Get("/api/me")).StatusCode);
        // La cuenta sigue viva: se puede volver a entrar.
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(first.Email, ApiFactory.TestPass));
    }

    [Fact]
    public async Task Los_endpoints_de_cuenta_exigen_autenticacion()
    {
        var http = factory.CreateAnonymous();
        foreach (var url in new[] { "/api/auth/password", "/api/auth/logout-all", "/api/auth/delete-account" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync(url, new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await http.PutAsJsonAsync("/api/me/email", new { email = NewEmail(), currentPassword = "x" })).StatusCode);
    }

    // ---- RF-07: borrado ----

    [Fact]
    public async Task Un_propietario_no_puede_borrar_la_cuenta_y_no_se_modifica_nada()
    {
        var w = await World.CreateAsync(factory);
        var response = await w.Owner.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "ELIMINAR" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var server = Assert.Single(problem.GetProperty("servers").EnumerateArray());
        Assert.Equal(w.ServerId, server.GetProperty("id").GetGuid());
        Assert.Equal("Comunidad", server.GetProperty("name").GetString());

        Assert.Equal(HttpStatusCode.OK, (await w.Owner.Get("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(w.Owner.Email, ApiFactory.TestPass));
    }

    [Fact]
    public async Task Borrar_la_cuenta_anonimiza_la_fila_y_avisa_a_los_companeros()
    {
        var w = await World.CreateAsync(factory);
        var channel = $"{w.Base}/channels/{w.GeneralChannelId}/messages";
        Assert.Equal(HttpStatusCode.Created, (await w.Member.Post(channel, new { content = "mensaje que se conserva" })).StatusCode);
        await using var owner = await HubProbe.ConnectAsync(factory, w.Owner);
        await using var memberHub = await HubProbe.ConnectAsync(factory, w.Member);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        memberHub.Connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        var invite = await w.CreateInviteAsync(new { maxUses = 3 });

        var wrongConfirmation = await w.Member.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "eliminar" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongConfirmation.StatusCode);
        var response = await w.Member.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "ELIMINAR" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        // La sesión y el acceso desaparecen.
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(w.Member.Email, ApiFactory.TestPass));
        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshStatusAsync(w.Member.RefreshCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.Member.Get("/api/me")).StatusCode);

        // La fila queda anonimizada (los campos de identidad, no solo el correo).
        var row = await InDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == w.Member.UserId));
        Assert.Null(row.Email);
        Assert.Null(row.NormalizedEmail);
        Assert.Null(row.UserName);
        Assert.Null(row.NormalizedUserName);
        Assert.Null(row.PasswordHash);
        Assert.Null(row.PhoneNumber);
        Assert.Equal("Usuario eliminado", row.DisplayName);
        Assert.NotNull(row.DeletedAt);
        Assert.Equal(DateTimeOffset.MaxValue, row.LockoutEnd);
        Assert.Equal(0, await InDbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == w.Member.UserId)));
        Assert.Equal(0, await InDbAsync(db => db.Members.CountAsync(m => m.UserId == w.Member.UserId)));

        // El mensaje se conserva con el autor anonimizado.
        var page = await (await w.Owner.Get(channel)).ReadAsync<MessagePage>();
        var kept = Assert.Single(page.Items, m => m.Content == "mensaje que se conserva");
        Assert.Equal("Usuario eliminado", kept.Author.DisplayName);

        // El otro miembro recibe UserUpdated (por los servidores capturados antes de borrar) y MemberLeft.
        var updated = await owner.WaitForAsync(ChatEvents.UserUpdated, ForUser(w.Member.UserId));
        Assert.Equal("Usuario eliminado", updated.GetProperty("displayName").GetString());
        await owner.WaitForAsync(ChatEvents.MemberLeft, ForUser(w.Member.UserId));

        // El correo se puede volver a registrar (con invitación: el registro la exige).
        var again = await factory.CreateAnonymous().PostAsJsonAsync("/api/auth/register",
            new { email = w.Member.Email, displayName = "Vuelve", password = ApiFactory.TestPass, inviteCode = invite.Code });
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [Fact]
    public async Task Borrar_la_cuenta_con_contrasena_erronea_da_400_y_cinco_fallos_bloquean()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.BadRequest,
                (await session.Post("/api/auth/delete-account", new { password = WrongPass, confirmation = "ELIMINAR" })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await session.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = "ELIMINAR" })).StatusCode);
        Assert.Null(await InDbAsync(db => db.Users.Where(u => u.Id == session.UserId).Select(u => u.DeletedAt).SingleAsync()));
    }

    [Fact]
    public async Task Una_confirmacion_distinta_de_ELIMINAR_no_suma_fallos()
    {
        var session = await factory.CreateUserAsync();
        for (var i = 0; i < 6; i++)
            Assert.Equal(HttpStatusCode.BadRequest,
                (await session.Post("/api/auth/delete-account", new { password = ApiFactory.TestPass, confirmation = " ELIMINAR" })).StatusCode);
        Assert.Equal(0, await FailedCountAsync(session.UserId));
    }

    [Fact]
    public async Task Un_refresh_token_de_una_cuenta_borrada_no_rota()
    {
        var session = await factory.CreateUserAsync();
        await InDbAsync(db => db.Users.Where(u => u.Id == session.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, (DateTimeOffset?)DateTimeOffset.UtcNow)));

        Assert.Equal(HttpStatusCode.Unauthorized, await RefreshStatusAsync(session.RefreshCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.Get("/api/me")).StatusCode);
    }

    // ---- RNF-01: tokens sin sst ----

    [Fact]
    public async Task Un_jwt_anterior_al_cierre_de_todas_las_sesiones_da_401()
    {
        // El caso sin «sst» y con stamp antiguo está en JwtValidationTests; aquí, el de una sesión real tras cerrar todas.
        var session = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await session.Get("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await session.Post("/api/auth/logout-all")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await session.Get("/api/me")).StatusCode);
    }

    // ---- RNF-02: privacidad en logs ----

    [Fact]
    public async Task Los_logs_no_contienen_correos_ni_contrasenas()
    {
        var session = await factory.CreateUserAsync();
        var oldEmail = session.Email;
        var newEmail = NewEmail();

        Assert.Equal(HttpStatusCode.OK, (await session.Put("/api/me/email", new { email = newEmail, currentPassword = ApiFactory.TestPass })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await session.Put("/api/me/email", new { email = NewEmail(), currentPassword = WrongPass })).StatusCode);
        var changed = await PostWithCookie(session, "/api/auth/password",
            new { currentPassword = ApiFactory.TestPass, newPassword = NewPass }, session.RefreshCookie);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        session.Http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", (await changed.ReadAsync<AuthBody>()).AccessToken);
        Assert.Equal(HttpStatusCode.NoContent,
            (await session.Post("/api/auth/delete-account", new { password = NewPass, confirmation = "ELIMINAR" })).StatusCode);

        var logs = string.Join('\n', factory.Logs).ToLowerInvariant();
        Assert.DoesNotContain(oldEmail.ToLowerInvariant(), logs);
        Assert.DoesNotContain(newEmail.ToLowerInvariant(), logs);
        Assert.DoesNotContain(ApiFactory.TestPass, logs);
        Assert.DoesNotContain(NewPass, logs);
        Assert.DoesNotContain(WrongPass, logs);
        Assert.Contains(session.UserId.ToString(), logs); // se identifica por ID
    }

    // ---- RNF-03: límite «account» ----

    [Fact]
    public async Task La_peticion_once_de_cuenta_en_la_ventana_da_429()
    {
        await using var limited = new ApiFactory();
        limited.Settings["RateLimiting:Enabled"] = "true";
        await limited.InitializeAsync();
        var session = await limited.CreateUserAsync();

        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.OK, (await session.Patch("/api/me", new { displayName = $"Nombre {i}" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await session.Patch("/api/me", new { displayName = "Otro" })).StatusCode);
        // GET /api/me no usa la política.
        Assert.Equal(HttpStatusCode.OK, (await session.Get("/api/me")).StatusCode);
    }

    // ---- RNF-01: reconciliación entre instancias ----

    [Fact]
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

        Assert.False(aborted);
        Assert.Equal(HubConnectionState.Connected, hub.Connection.State);
    }

    [Fact]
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

        Assert.True(fixes >= 1);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
