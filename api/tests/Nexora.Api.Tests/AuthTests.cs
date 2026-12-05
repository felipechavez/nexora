using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Nexora.Api.Auth;
using Nexora.Api.Invites;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

public class AuthTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string WrongPass = "not-the-right-one";

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.com";

    [Fact]
    public async Task Health_responde_sin_autenticacion()
    {
        var response = await factory.CreateAnonymous().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Rutas_de_negocio_exigen_autenticacion()
    {
        var http = factory.CreateAnonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/servers")).StatusCode);
    }

    [Fact]
    public async Task Registro_con_invitacion_une_al_servidor_y_consume_un_uso()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 5 });

        var http = factory.CreateAnonymous();
        var response = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Nueva", password = ApiFactory.TestPass, inviteCode = invite.Code });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var session = await Session.FromAuthAsync(http, response);

        var servers = await (await session.Get("/api/servers")).ReadAsync<List<ServerResponse>>();
        var joined = Assert.Single(servers);
        Assert.Equal(world.ServerId, joined.Id);
        Assert.Equal(ServerRole.Member, joined.Role);

        var invites = await (await world.Owner.Get($"{world.Base}/invites")).ReadAsync<List<InviteResponse>>();
        Assert.Equal(1, invites.Single().Uses);
    }

    [Fact]
    public async Task Registro_sin_invitacion_o_con_invitacion_falsa_se_rechaza()
    {
        await factory.CreateUserAsync(); // Garantiza que ya existe algún usuario.
        var http = factory.CreateAnonymous();

        var without = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Intruso", password = ApiFactory.TestPass });
        Assert.Equal(HttpStatusCode.Forbidden, without.StatusCode);

        var fake = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Intruso", password = ApiFactory.TestPass, inviteCode = "inventado" });
        Assert.Equal(HttpStatusCode.Forbidden, fake.StatusCode);
    }

    [Fact]
    public async Task Registro_fallido_no_consume_la_invitacion()
    {
        var world = await World.CreateAsync(factory);
        var invite = await world.CreateInviteAsync(new { maxUses = 1 });
        var http = factory.CreateAnonymous();

        // Correo ya registrado: falla tras consumir la invitación y la transacción debe revertirla.
        var duplicate = await http.PostAsJsonAsync("/api/auth/register",
            new { email = world.Member.Email, displayName = "Duplicado", password = ApiFactory.TestPass, inviteCode = invite.Code });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var weak = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Débil", password = "corta", inviteCode = invite.Code });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var ok = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Válida", password = ApiFactory.TestPass, inviteCode = invite.Code });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Fact]
    public async Task Registro_valida_los_campos()
    {
        var http = factory.CreateAnonymous();
        var response = await http.PostAsJsonAsync("/api/auth/register",
            new { email = "no-es-correo", displayName = new string('x', 33), password = ApiFactory.TestPass });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Login_usa_cookie_de_refresh_segura_y_no_expone_el_token_en_el_cuerpo()
    {
        var session = await factory.CreateUserAsync();
        var response = await factory.CreateAnonymous()
            .PostAsJsonAsync("/api/auth/login", new { email = session.Email, password = ApiFactory.TestPass });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var cookie = Session.SetCookieOf(response)!.ToLowerInvariant();
        Assert.Contains("httponly", cookie);
        Assert.Contains("secure", cookie);
        Assert.Contains("samesite=strict", cookie);
        Assert.Contains("path=/api/auth", cookie);

        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Session.RefreshCookieOf(response)!, raw);
        var body = await response.ReadAsync<AuthBody>();
        Assert.Equal(900, body.ExpiresIn);
    }

    [Fact]
    public async Task Refresh_token_se_guarda_solo_como_hash()
    {
        var session = await factory.CreateUserAsync();
        var stored = await factory.WithDbAsync(db => db.RefreshTokens.Select(t => t.TokenHash).ToListAsync());
        Assert.Contains(TokenService.Hash(session.RefreshCookie), stored);
        Assert.DoesNotContain(session.RefreshCookie, stored);
    }

    [Fact]
    public async Task Me_devuelve_solo_los_datos_propios()
    {
        var session = await factory.CreateUserAsync("Ana");
        var response = await session.Get("/api/me");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await response.ReadAsync<AuthUser>();
        Assert.Equal(session.UserId, me.Id);
        Assert.Equal("Ana", me.DisplayName);
        Assert.DoesNotContain("password", (await response.Content.ReadAsStringAsync()).ToLowerInvariant());
    }

    [Fact]
    public async Task Login_con_correo_inexistente_y_con_contrasena_erronea_dan_el_mismo_error()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        var unknown = await http.PostAsJsonAsync("/api/auth/login", new { email = NewEmail(), password = WrongPass });
        var wrong = await http.PostAsJsonAsync("/api/auth/login", new { email = session.Email, password = WrongPass });

        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        // El traceId difiere por petición; el resto del error debe ser idéntico.
        static async Task<(string?, string?, int?)> Shape(HttpResponseMessage r)
        {
            var p = await r.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>();
            return (p!.Title, p.Detail, p.Status);
        }
        Assert.Equal(await Shape(unknown), await Shape(wrong));
    }

    [Fact]
    public async Task Login_se_bloquea_tras_cinco_fallos_incluso_con_la_contrasena_correcta()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        for (var i = 0; i < 5; i++)
        {
            var failed = await http.PostAsJsonAsync("/api/auth/login", new { email = session.Email, password = WrongPass });
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        var locked = await http.PostAsJsonAsync("/api/auth/login", new { email = session.Email, password = ApiFactory.TestPass });
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
    }

    [Fact]
    public async Task Refresh_rota_el_token_y_reutilizar_el_antiguo_revoca_la_familia()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        var first = await Session.RefreshWith(http, session.RefreshCookie);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var rotated = Session.RefreshCookieOf(first)!;
        Assert.NotEqual(session.RefreshCookie, rotated);
        Assert.False(string.IsNullOrEmpty((await first.ReadAsync<AuthBody>()).AccessToken));

        // Reutilizar el token ya rotado: rechazado y se revoca toda la familia.
        var reuse = await Session.RefreshWith(http, session.RefreshCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);

        var child = await Session.RefreshWith(http, rotated);
        Assert.Equal(HttpStatusCode.Unauthorized, child.StatusCode);
    }

    [Fact]
    public async Task Refresh_sin_cookie_o_con_cookie_invalida_es_401()
    {
        var http = factory.CreateAnonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Session.RefreshWith(http, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Session.RefreshWith(http, "inventado")).StatusCode);
    }

    [Fact]
    public async Task Refresh_concurrente_con_el_mismo_token_solo_tiene_exito_una_vez()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Session.RefreshWith(http, session.RefreshCookie)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task Logout_revoca_la_sesion()
    {
        var session = await factory.CreateUserAsync();
        var http = factory.CreateAnonymous();

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("Cookie", $"nexora_refresh={session.RefreshCookie}");
        Assert.Equal(HttpStatusCode.NoContent, (await http.SendAsync(request)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Session.RefreshWith(http, session.RefreshCookie)).StatusCode);
    }

    [Fact]
    public async Task Registros_simultaneos_sin_usuarios_solo_permiten_uno_sin_invitacion()
    {
        await using var fresh = new ApiFactory();
        await fresh.InitializeAsync();
        var http = fresh.CreateAnonymous();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            http.PostAsJsonAsync("/api/auth/register",
                new { email = NewEmail(), displayName = "Fundadora", password = ApiFactory.TestPass })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Forbidden));
        Assert.Equal(1, await fresh.WithDbAsync(db => db.Users.CountAsync()));
    }

    [Fact]
    public async Task Primer_registro_sin_codigo_arranca_la_comunidad_y_el_segundo_lo_necesita()
    {
        await using var fresh = new ApiFactory();
        await fresh.InitializeAsync();
        var http = fresh.CreateAnonymous();

        var first = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Fundadora", password = ApiFactory.TestPass });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await http.PostAsJsonAsync("/api/auth/register",
            new { email = NewEmail(), displayName = "Otra", password = ApiFactory.TestPass });
        Assert.Equal(HttpStatusCode.Forbidden, second.StatusCode);
    }

    [Fact]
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

        Assert.Equal(
            [HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests],
            statuses);
    }

    [Theory]
    [InlineData("")]
    [InlineData("demasiado-corta")]
    public async Task La_api_no_arranca_sin_clave_de_firma_valida(string key)
    {
        await using var broken = new ApiFactory();
        broken.Settings["Jwt:SigningKey"] = key;
        await broken.InitializeAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => broken.CreateAnonymous()));
    }
}
