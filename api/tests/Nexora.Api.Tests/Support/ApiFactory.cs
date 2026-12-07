using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Nexora.Api.Auth;
using Nexora.Api.Data;
using Nexora.Api.Servers;
using Nexora.Api.Voice;

namespace Nexora.Api.Tests.Support;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Options))!;
}

/// <summary>API real contra un PostgreSQL real, con su propia base de datos.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string TestPass = "correct-horse-battery";

    /// <summary>Configuración aplicada al arrancar. Se puede modificar antes de la primera petición.</summary>
    public Dictionary<string, string?> Settings { get; } = new()
    {
        ["RateLimiting:Enabled"] = "false",
        ["Database:MigrateOnStartup"] = "true",
        ["Jwt:SigningKey"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
    };

    /// <summary>Clave y secreto de LiveKit de la API de prueba (generados por fábrica; no son reales).</summary>
    public string LiveKitKey { get; } = "nx" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
    public string LiveKitSecret { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Doble de RoomService. Si es null, la API habla con el LiveKit de Settings (prueba con LiveKit real).</summary>
    public FakeLiveKitRooms? FakeRooms { get; set; } = new();

    /// <summary>Todo lo que la API ha registrado (mensaje formateado y excepción), para comprobar que no filtra datos.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Logs { get; } = new();

    /// <summary>Registros adicionales de servicios (p. ej. interceptores de EF) para pruebas de fallos. Antes de la primera petición.</summary>
    public Action<IServiceCollection>? ConfigureTestServices { get; set; }

    public async Task InitializeAsync()
    {
        Settings["ConnectionStrings:Default"] = await SharedPostgres.CreateDatabaseAsync();
        Settings["LiveKit:Url"] = "http://127.0.0.1:7880";
        Settings["LiveKit:PublicUrl"] = "ws://localhost:7880";
        Settings["LiveKit:ApiKey"] = LiveKitKey;
        Settings["LiveKit:ApiSecret"] = LiveKitSecret;
        Settings["LiveKit:RequestTimeoutSeconds"] = "2";
        Settings["Redis:ConnectionString"] = await SharedRedis.ConnectionStringAsync();
        // Prefijo y bucket propios: las fábricas comparten Redis y MinIO pero no se ven entre sí.
        Settings["Redis:Prefix"] = "t" + Guid.NewGuid().ToString("N")[..12];
        var minio = await SharedMinio.GetAsync();
        // La API se conecta por 127.0.0.1, pero las URL prefirmadas deben firmarse para el host público.
        var publicUri = new Uri(minio.Endpoint);
        Settings["S3:Endpoint"] = $"http://127.0.0.1:{publicUri.Port}";
        Settings["S3:PublicEndpoint"] = minio.Endpoint;
        Settings["S3:AccessKey"] = minio.AccessKey;
        Settings["S3:SecretKey"] = minio.SecretKey;
        Settings["S3:Bucket"] = "t" + Guid.NewGuid().ToString("N")[..20];
    }

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(Settings));
        builder.ConfigureServices(services =>
        {
            if (FakeRooms is not null)
            {
                services.RemoveAll<ILiveKitRooms>();
                services.AddSingleton<ILiveKitRooms>(FakeRooms);
            }
            ConfigureTestServices?.Invoke(services);
        });
        builder.ConfigureLogging(logging => logging.AddProvider(new CaptureLoggerProvider(Logs)));
    }

    public HttpClient CreateAnonymous() =>
        CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    public async Task<T> WithDbAsync<T>(Func<NexoraDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<NexoraDbContext>());
    }

    public Task WithDbAsync(Func<NexoraDbContext, Task> action) =>
        WithDbAsync<int>(async db => { await action(db); return 0; });

    /// <summary>Crea un usuario directamente en la base de datos e inicia sesión por la API.</summary>
    public async Task<Session> CreateUserAsync(string displayName = "Usuario")
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        using (var scope = Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = new User
            {
                Id = Guid.NewGuid(), UserName = email, Email = email,
                DisplayName = displayName, CreatedAt = DateTimeOffset.UtcNow,
            };
            var result = await users.CreateAsync(user, TestPass);
            Assert.True(result.Succeeded);
        }
        return await LoginAsync(email, TestPass);
    }

    public async Task<Session> LoginAsync(string email, string pass)
    {
        var http = CreateAnonymous();
        var response = await http.PostAsJsonAsync("/api/auth/login", new { email, password = pass });
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return await Session.FromAuthAsync(http, response);
    }

    public Task AddMemberAsync(Guid serverId, Session user, ServerRole role) =>
        WithDbAsync(async db =>
        {
            db.Members.Add(new Member { ServerId = serverId, UserId = user.UserId, Role = role, JoinedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
}

public sealed record AuthBody(string AccessToken, int ExpiresIn, AuthUser User);
public sealed record AuthUser(Guid Id, string DisplayName, string Email);

public sealed class Session
{
    public required HttpClient Http { get; init; }
    public required Guid UserId { get; init; }
    public required string Email { get; init; }
    public required string AccessToken { get; init; }
    public required string RefreshCookie { get; init; }

    public static async Task<Session> FromAuthAsync(HttpClient http, HttpResponseMessage response)
    {
        var body = await response.ReadAsync<AuthBody>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.AccessToken);
        return new Session
        {
            Http = http, UserId = body.User.Id, Email = body.User.Email,
            AccessToken = body.AccessToken, RefreshCookie = RefreshCookieOf(response)!,
        };
    }

    /// <summary>Valor de la cookie de refresh en una respuesta, o null si no la establece.</summary>
    public static string? RefreshCookieOf(HttpResponseMessage response)
    {
        var header = SetCookieOf(response);
        return header?.Split(';')[0].Split('=', 2)[1];
    }

    public static string? SetCookieOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(v => v.StartsWith("nexora_refresh=", StringComparison.Ordinal))
            : null;

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json.Options);
        return Http.SendAsync(request);
    }

    public Task<HttpResponseMessage> Get(string url) => SendAsync(HttpMethod.Get, url);
    public Task<HttpResponseMessage> Post(string url, object? body = null) => SendAsync(HttpMethod.Post, url, body ?? new { });
    public Task<HttpResponseMessage> Patch(string url, object body) => SendAsync(HttpMethod.Patch, url, body);
    public Task<HttpResponseMessage> Delete(string url) => SendAsync(HttpMethod.Delete, url);
    public Task<HttpResponseMessage> Put(string url, object body) => SendAsync(HttpMethod.Put, url, body);

    public static Task<HttpResponseMessage> RefreshWith(HttpClient http, string? cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        if (cookie is not null) request.Headers.Add("Cookie", $"nexora_refresh={cookie}");
        return http.SendAsync(request);
    }
}

[ProviderAlias("Capture")]
public sealed class CaptureLoggerProvider(System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new CaptureLogger(categoryName, sink);
    public void Dispose() { }

    private sealed class CaptureLogger(string category, System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            sink.Enqueue($"{category}: {formatter(state, exception)} {exception}");
    }
}
