using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

[NotInParallel(nameof(HubResilienceTests))]
public class HubResilienceTests
{
    private static string Messages(World w) => $"{w.Base}/channels/{w.GeneralChannelId}/messages";

    private static Func<System.Text.Json.JsonElement, bool> Text(string content) =>
        p => p.GetProperty("message").GetProperty("content").GetString() == content;

    private static async Task<bool> EventuallyAsync(Func<Task<bool>> condition, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return true;
            await Task.Delay(50);
        }
        return false;
    }

    private static async Task<ApiFactory> FactoryAsync(Action<ApiFactory>? configure = null)
    {
        var factory = new ApiFactory();
        await factory.InitializeAsync();
        configure?.Invoke(factory);
        return factory;
    }

    private static async Task<bool> IsOnlineAsync(World w, Guid userId)
    {
        var members = await (await w.Owner.Get($"{w.Base}/members")).ReadAsync<List<MemberResponse>>();
        return members.Single(m => m.UserId == userId).Online;
    }

    // ---- 1. OnConnectedAsync que falla ----

    [Test]
    public async Task Si_OnConnected_falla_la_conexion_no_queda_registrada_ni_online()
    {
        var fault = new MembershipFault();
        await using var f = await FactoryAsync(x => x.ConfigureTestServices = s => s.AddSingleton<IInterceptor>(fault));
        var w = await World.CreateAsync(f);
        var state = f.Services.GetRequiredService<RealtimeState>();

        fault.Mode = "throw";
        await using var failed = await HubProbe.ConnectAsync(f, w.Member, waitReady: false);

        // El servidor cierra la conexión tras el fallo (la limpieza ya se hizo antes de relanzar).
        await Assert.That(await EventuallyAsync(() => Task.FromResult(failed.Connection.State == HubConnectionState.Disconnected))).IsTrue();
        await Assert.That(await EventuallyAsync(async () =>
            state.LocalConnectionCount == 0 && (await state.GetConnectionsAsync(w.Member.UserId)).Length == 0)).IsTrue()
            .Because("la conexión sigue registrada");
        await Assert.That(await IsOnlineAsync(w, w.Member.UserId)).IsFalse();

        // Ni siquiera el latido la resucita.
        await f.Services.GetRequiredService<PresenceHeartbeatService>().RunOnceAsync();
        await Assert.That(await state.GetConnectionsAsync(w.Member.UserId)).IsEmpty();
        await Assert.That(await IsOnlineAsync(w, w.Member.UserId)).IsFalse();

        // Y el usuario puede conectar con normalidad después.
        await using var ok = await HubProbe.ConnectAsync(f, w.Member);
        await Assert.That(await IsOnlineAsync(w, w.Member.UserId)).IsTrue();
    }

    // ---- 2. Carrera entre conectar y expulsar ----

    [Test]
    public async Task Expulsion_durante_la_conexion_no_deja_al_ex_miembro_en_el_grupo()
    {
        var fault = new MembershipFault();
        await using var f = await FactoryAsync(x => x.ConfigureTestServices = s => s.AddSingleton<IInterceptor>(fault));
        var w = await World.CreateAsync(f);
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);

        // La conexión del expulsado lee sus membresías (aún es miembro) y se queda esperando.
        fault.Mode = "delay";
        var connecting = HubProbe.ConnectAsync(f, w.Member);
        await Assert.That(await fault.Entered.WaitAsync(10_000)).IsTrue();
        await Assert.That((await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        fault.Release.Release();
        await using var member = await connecting;

        await w.Owner.Post(Messages(w), new { content = "secreto tras la expulsion" });
        await owner.WaitForAsync(ChatEvents.MessageCreated, Text("secreto tras la expulsion"));
        await member.AssertNoneAsync(ChatEvents.MessageCreated);
    }

    // ---- 3. Caducidad del JWT y reconciliación ----

    private static async Task<string> ShortLivedTokenAsync(ApiFactory factory, Guid userId, TimeSpan lifetime)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.Settings["Jwt:SigningKey"]!));
        var stamp = Nexora.Api.Auth.TokenService.Hash(
            await factory.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.SecurityStamp!).SingleAsync()));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim("sub", userId.ToString()), new Claim("sst", stamp)]),
            Issuer = "nexora", Audience = "nexora",
            NotBefore = DateTime.UtcNow.AddSeconds(-1),
            Expires = DateTime.UtcNow.Add(lifetime),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });
    }

    [Test]
    public async Task La_conexion_se_cierra_al_caducar_el_jwt_y_se_puede_reconectar_con_otro()
    {
        await using var f = await FactoryAsync();
        var w = await World.CreateAsync(f);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var started = DateTime.UtcNow;
        await using var probe = await HubProbe.ConnectAsync(f, await ShortLivedTokenAsync(f, w.Member.UserId, TimeSpan.FromSeconds(3)));
        probe.Connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        await Task.Delay(1000);
        await Assert.That(probe.Connection.State).IsEqualTo(HubConnectionState.Connected); // aún no ha caducado

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.That(DateTime.UtcNow - started >= TimeSpan.FromSeconds(2)).IsTrue().Because("se cerró antes de tiempo");
        await Assert.That(await EventuallyAsync(async () => !await IsOnlineAsync(w, w.Member.UserId))).IsTrue();

        await using var again = await HubProbe.ConnectAsync(f, w.Member);
        await Assert.That(await IsOnlineAsync(w, w.Member.UserId)).IsTrue();
    }

    [Test]
    public async Task La_reconciliacion_saca_del_grupo_a_quien_ya_no_es_miembro()
    {
        await using var f = await FactoryAsync();
        var w = await World.CreateAsync(f);
        await using var owner = await HubProbe.ConnectAsync(f, w.Owner);
        await using var member = await HubProbe.ConnectAsync(f, w.Member);

        // La BD cambia sin que el hub se entere (equivale a un RemoveFromGroup perdido por un fallo de Redis).
        await f.WithDbAsync(db => db.Members.Where(m => m.ServerId == w.ServerId && m.UserId == w.Member.UserId).ExecuteDeleteAsync());
        await w.Owner.Post(Messages(w), new { content = "antes de reconciliar" });
        await member.WaitForAsync(ChatEvents.MessageCreated, Text("antes de reconciliar")); // el fallo existe

        var fixes = await f.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(default);
        await Assert.That(fixes >= 1).IsTrue();

        await w.Owner.Post(Messages(w), new { content = "despues de reconciliar" });
        await owner.WaitForAsync(ChatEvents.MessageCreated, Text("despues de reconciliar"));
        await member.AssertNoneAsync(ChatEvents.MessageCreated, Text("despues de reconciliar"));
    }

    [Test]
    public async Task La_reconciliacion_anade_al_grupo_a_quien_es_miembro_y_no_lo_estaba()
    {
        await using var f = await FactoryAsync();
        var w = await World.CreateAsync(f);
        await using var outsider = await HubProbe.ConnectAsync(f, w.Outsider);
        await f.AddMemberAsync(w.ServerId, w.Outsider, ServerRole.Member); // sin pasar por la API: nadie añadió la conexión

        await Assert.That(await f.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(default) >= 1).IsTrue();
        await w.Owner.Post(Messages(w), new { content = "ya estas dentro" });
        await outsider.WaitForAsync(ChatEvents.MessageCreated, Text("ya estas dentro"));

        // Una segunda pasada ya no tiene nada que corregir.
        await Assert.That(await f.Services.GetRequiredService<GroupReconciliationService>().RunOnceAsync(default)).IsEqualTo(0);
    }

    // ---- 6. Límites de Typing ----

    [Test]
    public async Task Typing_tiene_un_tope_por_usuario_aunque_cambie_de_canal()
    {
        await using var f = await FactoryAsync(x => x.Settings["Presence:TypingUserLimitPerMinute"] = "3");
        var w = await World.CreateAsync(f);
        await using var typist = await HubProbe.ConnectAsync(f, w.Member);
        await using var other = await HubProbe.ConnectAsync(f, w.Owner);

        var channels = new List<Guid> { w.GeneralChannelId };
        for (var i = 0; i < 4; i++) channels.Add((await w.CreateChannelAsync($"c{i}", "Text")).Id);
        foreach (var channel in channels)
            await typist.Connection.InvokeAsync("Typing", w.ServerId, channel); // cada canal tiene su propia cuenta atrás de 3 s

        await Task.Delay(800);
        await Assert.That(other.Count(ChatEvents.Typing)).IsEqualTo(3);
    }

    [Test]
    public async Task Typing_con_canales_inventados_falla_sin_reservar_hueco_y_cuenta_para_el_tope()
    {
        await using var f = await FactoryAsync(x => x.Settings["Presence:TypingUserLimitPerMinute"] = "5");
        var w = await World.CreateAsync(f);
        await using var typist = await HubProbe.ConnectAsync(f, w.Member);
        await using var other = await HubProbe.ConnectAsync(f, w.Owner);

        for (var i = 0; i < 4; i++)
            await Assert.That(() => typist.Connection.InvokeAsync("Typing", w.ServerId, Guid.NewGuid())).ThrowsExactly<HubException>();
        await typist.Connection.InvokeAsync("Typing", w.ServerId, w.GeneralChannelId); // 5.º intento: pasa
        await other.WaitForAsync(ChatEvents.Typing);

        // Con el tope agotado, ni inventando canales se esquiva: ya no hay más avisos (ni siquiera errores de validación).
        var state = f.Services.GetRequiredService<RealtimeState>();
        await Assert.That(await state.TryConsumeTypingBudgetAsync(w.Member.UserId)).IsFalse();
    }
}

[NotInParallel(nameof(TwoInstanceTests))]
public class TwoInstanceTests
{
    private static string Messages(World w) => $"{w.Base}/channels/{w.GeneralChannelId}/messages";

    private static Func<System.Text.Json.JsonElement, bool> Text(string content) =>
        p => p.GetProperty("message").GetProperty("content").GetString() == content;

    /// <summary>Dos hosts de la API con la misma BD, el mismo Redis y el mismo MinIO.</summary>
    private static async Task<(ApiFactory A, ApiFactory B)> StartAsync()
    {
        var a = new ApiFactory();
        await a.InitializeAsync();
        _ = a.Server;
        var b = new ApiFactory();
        foreach (var (key, value) in a.Settings) b.Settings[key] = value;
        _ = b.Server;
        return (a, b);
    }

    [Test]
    public async Task Difusion_y_expulsion_funcionan_entre_instancias()
    {
        var (a, b) = await StartAsync();
        await using var _a = a;
        await using var _b = b;
        var w = await World.CreateAsync(a);
        await using var memberOnB = await HubProbe.ConnectAsync(b, w.Member);
        await using var adminOnB = await HubProbe.ConnectAsync(b, w.Admin);
        await using var ownerOnA = await HubProbe.ConnectAsync(a, w.Owner);

        // Difusión A -> B, y B -> A.
        await w.Owner.Post(Messages(w), new { content = "de A" });
        await memberOnB.WaitForAsync(ChatEvents.MessageCreated, Text("de A"));
        var viaB = b.CreateClient();
        viaB.DefaultRequestHeaders.Authorization = new("Bearer", w.Admin.AccessToken);
        await Assert.That((await viaB.PostAsJsonAsync(Messages(w), new { content = "de B" })).StatusCode).IsEqualTo(HttpStatusCode.Created);
        await ownerOnA.WaitForAsync(ChatEvents.MessageCreated, Text("de B"));

        // Presencia entre instancias: la conexión de B se ve como online desde A.
        var members = await (await w.Owner.Get($"{w.Base}/members")).ReadAsync<List<MemberResponse>>();
        await Assert.That(members.Single(m => m.UserId == w.Member.UserId).Online).IsTrue();

        // Expulsión pedida a A, con la conexión del expulsado en B.
        await Assert.That((await w.Owner.Delete($"{w.Base}/members/{w.Member.UserId}")).StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await memberOnB.WaitForAsync(ChatEvents.MemberLeft);
        await adminOnB.WaitForAsync(ChatEvents.MemberLeft);
        await w.Owner.Post(Messages(w), new { content = "despues de expulsar" });
        await adminOnB.WaitForAsync(ChatEvents.MessageCreated, Text("despues de expulsar"));
        await memberOnB.AssertNoneAsync(ChatEvents.MessageCreated, Text("despues de expulsar"));
    }

    [Test]
    public async Task Unirse_en_una_instancia_añade_la_conexion_abierta_en_otra()
    {
        var (a, b) = await StartAsync();
        await using var _a = a;
        await using var _b = b;
        var w = await World.CreateAsync(a);
        await using var outsiderOnB = await HubProbe.ConnectAsync(b, w.Outsider);
        var invite = await w.CreateInviteAsync();

        await Assert.That((await w.Outsider.Post($"/api/invites/{invite.Code}/accept")).StatusCode).IsEqualTo(HttpStatusCode.OK);
        await w.Owner.Post(Messages(w), new { content = "bienvenido" });
        await outsiderOnB.WaitForAsync(ChatEvents.MessageCreated, Text("bienvenido"));
    }
}
