using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Auth;
using Nexora.Api.Invites;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;
using TUnit.Assertions.Enums;

namespace Nexora.Api.Tests;

[ClassDataSource<ApiFactory>(Shared = SharedType.PerClass)]
[NotInParallel(nameof(AuthTests))]
[ParallelGroup(Tandas.T2)]
public class AuthTests(ApiFactory factory)
{
    private const string WrongPass = "not-the-right-one";

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.com";

    [Test]
    public async Task Health_responde_sin_autenticacion()
    {
        var response = await factory.CreateAnonymous().GetAsync("/health");
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Rutas_de_negocio_exigen_autenticacion()
    {
        var http = factory.CreateAnonymous();
        await Assert.That((await http.GetAsync("/api/me")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await http.GetAsync("/api/servers")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Registro_con_invitacion_une_al_servidor_y_consume_un_uso()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 5 });

        var http = factory.CreateAnonymous();
        var response = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Nueva", password = ApiFactory.TestPass, inviteCode = invite.Code });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        var session = await Session.FromAuthAsync(http, response);

        var servers = await (await session.Get("/api/servers")).ReadAsync<List<ServerResponse>>();
        var joined = await Assert.That(servers).HasSingleItem();
        await Assert.That(joined.Id).IsEqualTo(world.ServerId);
        await Assert.That(joined.Role).IsEqualTo(ServerRole.Member);

        var invites = await (await world.Owner.Get($"{world.Base}/invites")).ReadAsync<List<InviteResponse>>();
        await Assert.That(invites.Single().Uses).IsEqualTo(1);
    }

    [Test]
    public async Task Registro_sin_invitacion_o_con_invitacion_falsa_se_rechaza()
    {
        await factory.CreateUserAsync(); // Garantiza que ya existe algún usuario.
        var http = factory.CreateAnonymous();

        var without = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Intruso", password = ApiFactory.TestPass });
        await Assert.That(without.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);

        var fake = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Intruso", password = ApiFactory.TestPass, inviteCode = "inventado" });
        await Assert.That(fake.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task Registro_fallido_no_consume_la_invitacion()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 1 });
        var http = factory.CreateAnonymous();

        // Correo ya registrado: falla tras consumir la invitación y la transacción debe revertirla.
        var duplicate = await http.PostAsJsonAsync("/api/auth/register",
            new { email = world.Member.Email, displayName = "Duplicado", password = ApiFactory.TestPass, inviteCode = invite.Code });
        await Assert.That(duplicate.StatusCode).IsEqualTo(HttpStatusCode.Conflict);

        var weak = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Débil", password = "corta", inviteCode = invite.Code });
        await Assert.That(weak.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        var ok = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Válida", password = ApiFactory.TestPass, inviteCode = invite.Code });
        await Assert.That(ok.StatusCode).IsEqualTo(HttpStatusCode.Created);
    }

    [Test]
    public async Task Registro_valida_los_campos()
    {
        var http = factory.CreateAnonymous();
        var response = await http.PostAsJsonAsync("/api/auth/register",
            new { email = "no-es-correo", displayName = new string('x', 33), password = ApiFactory.TestPass });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Login_usa_cookie_de_refresh_segura_y_no_expone_el_token_en_el_cuerpo()
    {
        var session = await factory.CreateUserAsync();
        var response = await factory.CreateAnonymous()
            .PostAsJsonAsync("/api/auth/login", new { email = session.Email, password = ApiFactory.TestPass });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

        var cookie = Session.SetCookieOf(response)!.ToLowerInvariant();
        await Assert.That(cookie).Contains("httponly");
        await Assert.That(cookie).Contains("secure");
        await Assert.That(cookie).Contains("samesite=strict");
        await Assert.That(cookie).Contains("path=/api/auth");

        var raw = await response.Content.ReadAsStringAsync();
        await Assert.That(raw).DoesNotContain(Session.RefreshCookieOf(response)!);
        var body = await response.ReadAsync<AuthBody>();
        await Assert.That(body.ExpiresIn).IsEqualTo(900);
    }

    [Test]
    public async Task Refresh_token_se_guarda_solo_como_hash()
    {
        var session = await factory.CreateUserAsync();
        var stored = await factory.WithDbAsync(db => db.RefreshTokens.Select(t => t.TokenHash).ToListAsync());
        await Assert.That(stored).Contains(TokenService.Hash(session.RefreshCookie));
        await Assert.That(stored).DoesNotContain(session.RefreshCookie);
    }

    [Test]
    public async Task Me_devuelve_solo_los_datos_propios()
    {
        var session = await factory.CreateUserAsync("Ana");
        var response = await session.Get("/api/me");
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var me = await response.ReadAsync<AuthUser>();
        await Assert.That(me.Id).IsEqualTo(session.UserId);
        await Assert.That(me.DisplayName).IsEqualTo("Ana");
        await Assert.That((await response.Content.ReadAsStringAsync()).ToLowerInvariant()).DoesNotContain("password");
    }

    [Test]
    public async Task Login_con_correo_inexistente_y_con_contrasena_erronea_dan_el_mismo_error()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        var unknown = await http.PostAsJsonAsync("/api/auth/login", new { email = NewEmail(), password = WrongPass });
        var wrong = await http.PostAsJsonAsync("/api/auth/login", new { email = session.Email, password = WrongPass });

        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(wrong.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        // El traceId difiere por petición; el resto del error debe ser idéntico.
        static async Task<(string?, string?, int?)> Shape(HttpResponseMessage r)
        {
            var p = await r.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>();
            return (p!.Title, p.Detail, p.Status);
        }
        await Assert.That(await Shape(wrong)).IsEqualTo(await Shape(unknown));
    }

    [Test]
    public async Task Login_se_bloquea_tras_cinco_fallos_incluso_con_la_contrasena_correcta()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        for (var i = 0; i < 5; i++)
        {
            var failed = await http.PostAsJsonAsync("/api/auth/login", new { email = session.Email, password = WrongPass });
            await Assert.That(failed.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        }

        var locked = await http.PostAsJsonAsync("/api/auth/login", new { email = session.Email, password = ApiFactory.TestPass });
        await Assert.That(locked.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Refresh_rota_el_token_y_reutilizar_el_antiguo_revoca_la_familia()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        var first = await Session.RefreshWith(http, session.RefreshCookie);
        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var rotated = Session.RefreshCookieOf(first)!;
        await Assert.That(rotated).IsNotEqualTo(session.RefreshCookie);
        await Assert.That(string.IsNullOrEmpty((await first.ReadAsync<AuthBody>()).AccessToken)).IsFalse();

        // Reutilizar el token ya rotado: rechazado y se revoca toda la familia.
        var reuse = await Session.RefreshWith(http, session.RefreshCookie);
        await Assert.That(reuse.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);

        var child = await Session.RefreshWith(http, rotated);
        await Assert.That(child.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Refresh_sin_cookie_o_con_cookie_invalida_es_401()
    {
        var http = factory.CreateAnonymous();
        await Assert.That((await Session.RefreshWith(http, null)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((await Session.RefreshWith(http, "inventado")).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Refresh_concurrente_con_el_mismo_token_solo_tiene_exito_una_vez()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Session.RefreshWith(http, session.RefreshCookie)));

        await Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.OK)).IsEqualTo(1);
        await Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized)).IsEqualTo(7);
    }

    [Test]
    public async Task Logout_revoca_la_sesion()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("Cookie", $"nexora_refresh={session.RefreshCookie}");
        await Assert.That((await http.SendAsync(request)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        await Assert.That((await Session.RefreshWith(http, session.RefreshCookie)).StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Registros_simultaneos_sin_usuarios_solo_permiten_uno_sin_invitacion()
    {
        await using var fresh = new ApiFactory();
        await fresh.InitializeAsync();
        var http = fresh.CreateAnonymous();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            http.PostAsJsonAsync("/api/auth/register",
                new { email = NewEmail(), displayName = "Fundadora", password = ApiFactory.TestPass })));

        await Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.Created)).IsEqualTo(1);
        await Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.Forbidden)).IsEqualTo(5);
        await Assert.That(await fresh.WithDbAsync(db => db.Users.CountAsync())).IsEqualTo(1);
    }

    [Test]
    public async Task Primer_registro_sin_codigo_arranca_la_comunidad_y_el_segundo_lo_necesita()
    {
        await using var fresh = new ApiFactory();
        await fresh.InitializeAsync();
        var http = fresh.CreateAnonymous();

        var first = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Fundadora", password = ApiFactory.TestPass });
        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.Created);

        var second = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Otra", password = ApiFactory.TestPass });
        await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task Rate_limiting_devuelve_429_al_superar_el_limite()
    {
        await using var limited = new ApiFactory();
        limited.Settings["RateLimiting:Enabled"] = "true";
        limited.Settings["RateLimiting:AuthPermitLimit"] = "3";
        await limited.InitializeAsync();
        var http = limited.CreateAnonymous();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            var response = await http.PostAsJsonAsync("/api/auth/login", new { email = NewEmail(), password = WrongPass });
            statuses.Add(response.StatusCode);
        }

        await Assert.That(statuses).IsEquivalentTo([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("")]
    [Arguments("demasiado-corta")]
    public async Task La_api_no_arranca_sin_clave_de_firma_valida(string key)
    {
        await using var broken = new ApiFactory();
        broken.Settings["Jwt:SigningKey"] = key;
        await broken.InitializeAsync();

        await Assert.That(() => Task.Run(() => broken.CreateAnonymous())).Throws<Exception>();
    }
}
