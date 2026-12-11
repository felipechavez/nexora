using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Nexora.Api.Common;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;
using StackExchange.Redis;

namespace Nexora.Api.Tests;

[NotInParallel(nameof(RevocationTests))]
public class RevocationTests
{
    private static string Messages(World w) => $"{w.Base}/channels/{w.GeneralChannelId}/messages";

    private static Func<System.Text.Json.JsonElement, bool> Text(string content) =>
        p => p.GetProperty("message").GetProperty("content").GetString() == content;

    private static async Task<ApiFactory> FactoryAsync(Action<ApiFactory> configure)
    {
        var factory = new ApiFactory();
        await factory.InitializeAsync();
        configure(factory);
        return factory;
    }

    private static string ConnectionOf(ApiFactory f, Guid userId) =>
        f.Services.GetRequiredService<RealtimeState>().LocalConnections.Single(c => c.Value == userId).Key;

    private static Task WipeTrackingAsync(ApiFactory f, string connectionId) =>
        f.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase()
            .KeyDeleteAsync($"{f.Settings["Redis:Prefix"]}:conn-groups:{connectionId}");

    [Test]
    public async Task Baja_perdida_con_la_anotacion_borrada_se_revoca_por_la_outbox()
    {
        var faults = new HubFaults();
        await using var f = await FactoryAsync(x => x.ConfigureTestServices = s => FlakyHubContext.Install(s, faults));
        var w = await World.CreateAsync(f);
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        await using var member = await HubProbe.ConnectAsync(f, w.Member);

        // Redis pierde la anotación de grupos y además falla la baja del grupo al expulsar.
        await WipeTrackingAsync(f, ConnectionOf(f, w.Member.UserId));
        faults.FailRemovals = true;
        await Assert.That((await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        faults.FailRemovals = false;

        await w.Owner.Post(Messages(w), new { content = "fuga" });
        await member.WaitForAsync(ChatEvents.MessageCreated, Text("fuga")); // el defecto existe: el ex miembro sigue dentro

        await f.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(default);

        await w.Owner.Post(Messages(w), new { content = "ya fuera" });
        await owner.WaitForAsync(ChatEvents.MessageCreated, Text("ya fuera"));
        await member.AssertNoneAsync(ChatEvents.MessageCreated, Text("ya fuera"));
    }

    [Test]
    public async Task Abandonar_con_redis_fallando_tambien_se_revoca()
    {
        var faults = new HubFaults();
        await using var f = await FactoryAsync(x => x.ConfigureTestServices = s => FlakyHubContext.Install(s, faults));
        var w = await World.CreateAsync(f);
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        await using var member = await HubProbe.ConnectAsync(f, w.Member);

        faults.FailRemovals = true;
        await Assert.That((await w.Member.Delete($"{w.Base}/members/me")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        faults.FailRemovals = false;

        await f.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(default);
        await w.Owner.Post(Messages(w), new { content = "tras irse" });
        await owner.WaitForAsync(ChatEvents.MessageCreated, Text("tras irse"));
        await member.AssertNoneAsync(ChatEvents.MessageCreated, Text("tras irse"));
    }

    [Test]
    public async Task Quien_vuelve_a_unirse_dentro_de_la_ventana_no_es_revocado()
    {
        await using var f = await FactoryAsync(_ => { });
        var w = await World.CreateAsync(f);
        await using var member = await HubProbe.ConnectAsync(f, w.Member);
        await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}");
        var invite = await w.CreateInviteAsync();
        await Assert.That((await w.Member.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);

        await f.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(default);
        await w.Owner.Post(Messages(w), new { content = "de vuelta" });
        await member.WaitForAsync(ChatEvents.MessageCreated, Text("de vuelta"));
    }

    [Test]
    public async Task Expulsar_abandonar_y_borrar_el_servidor_escriben_la_revocacion_y_la_limpieza_borra_las_antiguas()
    {
        await using var f = await FactoryAsync(_ => { });
        var w = await World.CreateAsync(f);
        await Assert.That((await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await w.Admin.Delete($"{w.Base}/members/me")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await f.WithDbAsync(db => db.MembershipRevocations.CountAsync(r => r.ServerId == w.ServerId && r.UserId == w.Member.UserId))).IsEqualTo(1);
        await Assert.That(await f.WithDbAsync(db => db.MembershipRevocations.CountAsync(r => r.ServerId == w.ServerId && r.UserId == w.Admin.UserId))).IsEqualTo(1);

        await Assert.That((await w.Owner.Delete(w.Base)).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await f.WithDbAsync(db => db.MembershipRevocations.CountAsync(r => r.ServerId == w.ServerId && r.UserId == w.Owner.UserId))).IsEqualTo(1);

        await f.WithDbAsync(db => db.MembershipRevocations.Where(r => r.UserId == w.Member.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, DateTimeOffset.UtcNow.AddMinutes(-45))));
        await f.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(default);
        await Assert.That(await f.WithDbAsync(db => db.MembershipRevocations.CountAsync(r => r.UserId == w.Member.UserId))).IsEqualTo(0);
        await Assert.That(await f.WithDbAsync(db => db.MembershipRevocations.CountAsync(r => r.UserId == w.Admin.UserId))).IsEqualTo(1);
    }

    [Test]
    public async Task El_latido_recrea_la_anotacion_de_grupos_desde_el_estado_local()
    {
        await using var f = await FactoryAsync(_ => { });
        var w = await World.CreateAsync(f);
        await using var member = await HubProbe.ConnectAsync(f, w.Member);
        var state = f.Services.GetRequiredService<RealtimeState>();
        var connection = ConnectionOf(f, w.Member.UserId);
        await Assert.That(await state.GetTrackedGroupsAsync(connection)).Contains(w.ServerId);

        await WipeTrackingAsync(f, connection);
        await Assert.That(await state.GetTrackedGroupsAsync(connection)).IsEmpty();

        await f.Services.GetRequiredService<PresenceHeartbeatService>().RunOnceAsync();
        await Assert.That(await state.GetTrackedGroupsAsync(connection)).Contains(w.ServerId);
    }

    [Test]
    public async Task Un_alta_fallida_no_deja_rastro_y_la_reconciliacion_la_repara()
    {
        var faults = new HubFaults();
        await using var f = await FactoryAsync(x => x.ConfigureTestServices = s => FlakyHubContext.Install(s, faults));
        var w = await World.CreateAsync(f);
        await using var outsider = await HubProbe.ConnectAsync(f, w.Outsider);
        var state = f.Services.GetRequiredService<RealtimeState>();

        await f.AddMemberAsync(w.ServerId, w.Outsider, ServerRole.Member);
        faults.FailAdds = true;
        await f.Services.GetRequiredService<RealtimeNotifier>().UserJoinedServerAsync(w.Outsider.UserId, w.ServerId);
        faults.FailAdds = false;
        await Assert.That(await state.GetTrackedGroupsAsync(ConnectionOf(f, w.Outsider.UserId))).DoesNotContain(w.ServerId);

        await f.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(default);
        await w.Owner.Post(Messages(w), new { content = "reparado" });
        await outsider.WaitForAsync(ChatEvents.MessageCreated, Text("reparado"));
    }

    [Test]
    public async Task El_reconciliador_no_saca_a_quien_acaba_de_unirse_durante_la_pasada()
    {
        var pause = new PauseInterceptor(sql => sql.StartsWith("SELECT m.\"UserId\", m.\"ServerId\"", StringComparison.Ordinal));
        await using var f = await FactoryAsync(x => x.ConfigureTestServices = s => s.AddSingleton<IInterceptor>(pause));
        var w = await World.CreateAsync(f);
        await using var newcomer = await HubProbe.ConnectAsync(f, w.Outsider);
        var invite = await w.CreateInviteAsync();

        // El reconciliador lee las membresías (el recién llegado aún no es miembro) y se queda parado.
        pause.Arm();
        var pass = f.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(default);
        await Assert.That(await pause.Entered.WaitAsync(10_000)).IsTrue();
        await Assert.That((await w.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        pause.Release.Release();
        await pass;

        await w.Owner.Post(Messages(w), new { content = "recien llegado" });
        await newcomer.WaitForAsync(ChatEvents.MessageCreated, Text("recien llegado"));
    }

    [Test]
    public async Task El_tope_de_typing_recupera_la_caducidad_si_la_clave_la_perdio()
    {
        await using var f = await FactoryAsync(_ => { });
        var userId = Guid.NewGuid();
        var db = f.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var key = $"{f.Settings["Redis:Prefix"]}:typing-budget:{userId:N}";
        await db.StringSetAsync(key, "5"); // como si el EXPIRE hubiera fallado: sin caducidad

        await Assert.That(await f.Services.GetRequiredService<RealtimeState>().TryConsumeTypingBudgetAsync(userId)).IsTrue();
        await Assert.That(await db.KeyTimeToLiveAsync(key)).IsNotNull();
        await Assert.That((long)await db.StringGetAsync(key)).IsEqualTo(6);
    }

    [Test]
    public async Task La_ventana_de_revocaciones_debe_superar_la_vida_del_access_token()
    {
        await using var f = await FactoryAsync(x => x.Settings["Presence:RevocationWindowMinutes"] = "10");
        await Assert.That(() => f.Server).Throws<Exception>();
    }
}

[NotInParallel(nameof(GroupOperationTimeoutTests))]
public class GroupOperationTimeoutTests
{
    private static string Messages(World w) => $"{w.Base}/channels/{w.GeneralChannelId}/messages";

    private static Func<System.Text.Json.JsonElement, bool> Text(string content) =>
        p => p.GetProperty("message").GetProperty("content").GetString() == content;

    private static async Task<ApiFactory> FactoryAsync()
    {
        var factory = new ApiFactory();
        await factory.InitializeAsync();
        factory.Settings["Presence:GroupOperationTimeoutSeconds"] = "1";
        return factory;
    }

    /// <summary>Conexión registrada en Redis que ningún servidor tiene: una operación de grupo sobre ella esperaría un ack que no llega.</summary>
    private static Task<bool> RegisterGhostAsync(ApiFactory f, Guid userId) =>
        f.Services.GetRequiredService<RealtimeState>().RegisterAsync("conexion-fantasma-" + Guid.NewGuid().ToString("N"), userId);

    [Test]
    public async Task Expulsar_con_una_conexion_fantasma_responde_pronto_y_deja_fuera_a_la_real()
    {
        await using var f = await FactoryAsync();
        var w = await World.CreateAsync(f);
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        await using var member = await HubProbe.ConnectAsync(f, w.Member);
        await RegisterGhostAsync(f, w.Member.UserId);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var response = await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}");
        clock.Stop();

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(clock.Elapsed < TimeSpan.FromSeconds(8)).IsTrue().Because($"la respuesta tardó {clock.Elapsed.TotalSeconds:F1} s");
        await w.Owner.Post(Messages(w), new { content = "tras expulsar" });
        await owner.WaitForAsync(ChatEvents.MessageCreated, Text("tras expulsar"));
        await member.AssertNoneAsync(ChatEvents.MessageCreated, Text("tras expulsar"));
    }

    [Test]
    public async Task Abandonar_y_aceptar_una_invitacion_con_una_conexion_fantasma_responden_pronto()
    {
        await using var f = await FactoryAsync();
        var w = await World.CreateAsync(f);
        await RegisterGhostAsync(f, w.Member.UserId);
        await RegisterGhostAsync(f, w.Outsider.UserId);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.That((await w.Member.Delete($"{w.Base}/members/me")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(clock.Elapsed < TimeSpan.FromSeconds(8)).IsTrue().Because($"abandonar tardó {clock.Elapsed.TotalSeconds:F1} s");

        var invite = await w.CreateInviteAsync();
        clock.Restart();
        await Assert.That((await w.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(clock.Elapsed < TimeSpan.FromSeconds(8)).IsTrue().Because($"aceptar tardó {clock.Elapsed.TotalSeconds:F1} s");
    }

    [Test]
    public async Task La_conexion_que_no_responde_se_olvida_de_Redis()
    {
        await using var f = await FactoryAsync();
        var w = await World.CreateAsync(f);
        var state = f.Services.GetRequiredService<RealtimeState>();
        var ghostId = "conexion-fantasma-" + Guid.NewGuid().ToString("N");
        await state.RegisterAsync(ghostId, w.Member.UserId);
        await Assert.That(await state.GetConnectionsAsync(w.Member.UserId)).Contains(ghostId);

        await Assert.That((await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(await state.GetConnectionsAsync(w.Member.UserId)).DoesNotContain(ghostId);
    }

    [Test]
    public async Task El_latido_da_de_baja_las_conexiones_locales_ya_cerradas()
    {
        await using var f = await FactoryAsync();
        var w = await World.CreateAsync(f);
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        var state = f.Services.GetRequiredService<RealtimeState>();
        using var aborted = new CancellationTokenSource();

        await state.RegisterAsync("conexion-muerta", w.Member.UserId, aborted.Token);
        aborted.Cancel(); // la conexión murió y nadie llamó a OnDisconnected

        await f.Services.GetRequiredService<PresenceHeartbeatService>().RunOnceAsync();

        await Assert.That(await state.GetConnectionsAsync(w.Member.UserId)).IsEmpty();
        await Assert.That(state.LocalConnectionCount).IsEqualTo(1); // solo queda la del propietario
        await owner.WaitForAsync(ChatEvents.PresenceChanged,
            p => p.GetProperty("userId").GetGuid() == w.Member.UserId && !p.GetProperty("online").GetBoolean());
    }
}

[NotInParallel(nameof(RequestLogPrivacyTests))]
public class RequestLogPrivacyTests
{
    private static List<string> Run(Dictionary<string, string?> settings, string category)
    {
        var sink = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging(b =>
        {
            b.ClearProviders();
            b.AddConfiguration(config.GetSection("Logging"));
            b.AddProvider(new CaptureLoggerProvider(sink));
        });
        services.PostConfigure<LoggerFilterOptions>(RequestLogPrivacy.Apply);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<ILoggerFactory>().CreateLogger(category).LogInformation("mensaje");
        return [.. sink];
    }

    [Test]
    public async Task Con_solo_reglas_de_un_proveedor_y_sin_regla_general_el_log_de_peticiones_sigue_apagado()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Logging:Capture:LogLevel:Default"] = "Trace",
            ["Logging:Capture:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics"] = "Trace",
        };
        await Assert.That(Run(settings, RequestLogPrivacy.Category)).IsEmpty();
        await Assert.That(Run(settings, "Otra.Categoria")).HasSingleItem(); // el filtro no apaga lo demás
    }

    [Test]
    public async Task Sin_ninguna_configuracion_tambien_queda_apagado()
    {
        await Assert.That(Run([], RequestLogPrivacy.Category)).IsEmpty();
        await Assert.That(Run([], "Otra.Categoria")).HasSingleItem();
    }

    [Test]
    public async Task Una_regla_general_en_Trace_tampoco_lo_reactiva()
    {
        var settings = new Dictionary<string, string?> { ["Logging:LogLevel:Default"] = "Trace" };
        await Assert.That(Run(settings, RequestLogPrivacy.Category)).IsEmpty();
    }
}
