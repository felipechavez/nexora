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

    [Fact]
    public async Task Por_defecto_metrics_no_existe()
    {
        await using var factory = await CreateAsync(InternalPort, enabled: false);
        var http = factory.CreateAnonymous();

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/metrics")).StatusCode);
    }

    [Fact]
    public async Task Activado_por_el_puerto_interno_responde_en_formato_prometheus_con_metricas_http()
    {
        await using var factory = await CreateAsync(InternalPort, enabled: true);
        var http = factory.CreateAnonymous();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health")).StatusCode);

        var response = await http.GetAsync("/metrics");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("# TYPE http_server_request_duration_seconds histogram", body);
        Assert.Contains("http_route=\"/health\"", body);
    }

    [Fact]
    public async Task Activado_por_el_puerto_publico_metrics_da_404()
    {
        await using var factory = await CreateAsync(8080, enabled: true);
        var http = factory.CreateAnonymous();

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/metrics")).StatusCode);
    }

    [Theory]
    [InlineData("8080", null)]
    [InlineData("9000", "9000")]
    public async Task Metrics_Port_igual_a_un_puerto_publico_impide_arrancar(string port, string? publicPort)
    {
        var factory = new ApiFactory();
        factory.Settings["Metrics:Enabled"] = "true";
        factory.Settings["Metrics:Port"] = port;
        if (publicPort is not null) factory.Settings["Metrics:PublicPorts:0"] = publicPort;
        await factory.InitializeAsync();
        await using var _ = factory;

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateAnonymous());
        Assert.Contains("Metrics:Port no puede ser un puerto público", error.ToString());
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
