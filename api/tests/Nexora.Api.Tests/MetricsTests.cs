using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

/// <summary>
/// /metrics (Prometheus). El servidor de pruebas no tiene puerto local: un filtro de arranque simula el de la
/// conexión (9464 = puerto interno; 8080 = el público que proxifica Caddy).
/// </summary>
[NotInParallel(nameof(MetricsTests))]
public class MetricsTests
{
    private const int InternalPort = 9464;

    private static async Task<ApiFactory> CreateAsync(int localPort, bool enabled)
    {
        var factory = new ApiFactory();
        if (enabled) factory.Settings["Metrics:Enabled"] = "true";
        factory.ConfigureTestServices = services => services.AddTransient<IStartupFilter>(_ => new LocalPortFilter(localPort));
        await factory.InitializeAsync();
        return factory;
    }

    [Test]
    public async Task Por_defecto_metrics_no_existe()
    {
        await using var factory = await CreateAsync(InternalPort, enabled: false);
        var http = factory.CreateAnonymous();

        await Assert.That((await http.GetAsync("/metrics")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Activado_por_el_puerto_interno_responde_en_formato_prometheus_con_metricas_http()
    {
        await using var factory = await CreateAsync(InternalPort, enabled: true);
        var http = factory.CreateAnonymous();
        await Assert.That((await http.GetAsync("/health")).StatusCode).IsEqualTo(HttpStatusCode.OK);

        var response = await http.GetAsync("/metrics");
        var body = await response.Content.ReadAsStringAsync();

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(body).Contains("# TYPE http_server_request_duration_seconds histogram");
        await Assert.That(body).Contains("http_route=\"/health\"");
    }

    [Test]
    public async Task Activado_por_el_puerto_publico_metrics_da_404()
    {
        await using var factory = await CreateAsync(8080, enabled: true);
        var http = factory.CreateAnonymous();

        await Assert.That((await http.GetAsync("/metrics")).StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    [Arguments("8080", null)]
    [Arguments("9000", "9000")]
    public async Task Metrics_Port_igual_a_un_puerto_publico_impide_arrancar(string port, string? publicPort)
    {
        var factory = new ApiFactory();
        factory.Settings["Metrics:Enabled"] = "true";
        factory.Settings["Metrics:Port"] = port;
        if (publicPort is not null) factory.Settings["Metrics:PublicPorts:0"] = publicPort;
        await factory.InitializeAsync();
        await using var _ = factory;

        var error = await Assert.That(() => factory.CreateAnonymous()).Throws<Exception>();
        await Assert.That(error!.ToString()).Contains("Metrics:Port no puede ser un puerto público");
    }

    private sealed class LocalPortFilter(int port) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.LocalPort = port;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
