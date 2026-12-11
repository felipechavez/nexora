using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

/// <summary>
/// X-Forwarded-For detrás de un proxy inverso. El servidor de pruebas no tiene IP remota: un filtro de arranque
/// simula la del proxy (198.51.100.10) antes de que corra el resto del pipeline.
/// </summary>
[NotInParallel(nameof(ForwardedHeadersTests))]
public class ForwardedHeadersTests
{
    private const string WrongPass = "not-the-right-one";
    private const string ProxyIp = "198.51.100.10";

    private static async Task<ApiFactory> CreateAsync(Action<Dictionary<string, string?>>? configure = null)
    {
        var factory = new ApiFactory();
        factory.Settings["RateLimiting:Enabled"] = "true";
        factory.Settings["RateLimiting:AuthPermitLimit"] = "2";
        factory.ConfigureTestServices = services => services.AddTransient<IStartupFilter>(_ => new RemoteIpFilter(IPAddress.Parse(ProxyIp)));
        configure?.Invoke(factory.Settings);
        await factory.InitializeAsync();
        return factory;
    }

    private static async Task<HttpStatusCode> LoginAsync(HttpClient http, string? forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = $"{Guid.NewGuid():N}@example.com", password = WrongPass }),
        };
        if (forwardedFor is not null) request.Headers.Add("X-Forwarded-For", forwardedFor);
        return (await http.SendAsync(request)).StatusCode;
    }

    [Test]
    public async Task Con_proxy_de_confianza_el_limite_se_reparte_por_ip_del_cliente()
    {
        await using var factory = await CreateAsync(s =>
        {
            s["ForwardedHeaders:Enabled"] = "true";
            s["ForwardedHeaders:KnownProxies:0"] = ProxyIp;
        });
        var http = factory.CreateAnonymous();

        await Assert.That(await LoginAsync(http, "203.0.113.1")).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await LoginAsync(http, "203.0.113.1")).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await LoginAsync(http, "203.0.113.1")).IsEqualTo(HttpStatusCode.TooManyRequests);
        // Otro cliente detrás del mismo proxy tiene su propio contador.
        await Assert.That(await LoginAsync(http, "203.0.113.2")).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Con_red_de_confianza_tambien_se_aplica_la_cabecera()
    {
        await using var factory = await CreateAsync(s =>
        {
            s["ForwardedHeaders:Enabled"] = "true";
            s["ForwardedHeaders:KnownNetworks:0"] = "198.51.100.0/24";
        });
        var http = factory.CreateAnonymous();

        await Assert.That(await LoginAsync(http, "203.0.113.1")).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await LoginAsync(http, "203.0.113.1")).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await LoginAsync(http, "203.0.113.1")).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That(await LoginAsync(http, "203.0.113.2")).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Sin_activar_la_opcion_se_ignora_la_cabecera()
    {
        await using var factory = await CreateAsync();
        var http = factory.CreateAnonymous();

        await Assert.That(await LoginAsync(http, "203.0.113.1")).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await LoginAsync(http, "203.0.113.2")).IsEqualTo(HttpStatusCode.Unauthorized);
        // Cambiar la cabecera no da un contador nuevo: todos comparten la IP del proxy.
        await Assert.That(await LoginAsync(http, "203.0.113.3")).IsEqualTo(HttpStatusCode.TooManyRequests);
    }

    [Test]
    public async Task Desde_un_proxy_que_no_es_de_confianza_se_ignora_la_cabecera()
    {
        await using var factory = await CreateAsync(s =>
        {
            s["ForwardedHeaders:Enabled"] = "true";
            s["ForwardedHeaders:KnownProxies:0"] = "198.51.100.99";
        });
        var http = factory.CreateAnonymous();

        await Assert.That(await LoginAsync(http, "203.0.113.1")).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await LoginAsync(http, "203.0.113.2")).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(await LoginAsync(http, "203.0.113.3")).IsEqualTo(HttpStatusCode.TooManyRequests);
    }

    [Test]
    [Arguments("")]
    [Arguments("no-es-una-red")]
    public async Task La_api_no_arranca_con_la_opcion_activa_sin_proxies_validos(string network)
    {
        await using var broken = await CreateAsync(s =>
        {
            s["ForwardedHeaders:Enabled"] = "true";
            if (network.Length > 0) s["ForwardedHeaders:KnownNetworks:0"] = network;
        });

        await Assert.That(() => Task.Run(() => broken.CreateAnonymous())).Throws<Exception>();
    }

    private sealed class RemoteIpFilter(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(
            Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = address;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
