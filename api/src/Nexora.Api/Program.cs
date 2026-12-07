using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Livekit.Server.Sdk.Dotnet;
using Microsoft.IdentityModel.Tokens;
using Nexora.Api.Attachments;
using Nexora.Api.Auth;
using Nexora.Api.Channels;
using Nexora.Api.Common;
using Nexora.Api.Data;
using Nexora.Api.Invites;
using Nexora.Api.Messages;
using Nexora.Api.Realtime;
using Nexora.Api.Servers;
using Nexora.Api.Voice;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;
var config = builder.Configuration;

// La URL del hub lleva el JWT en la query (access_token). El log de peticiones de Hosting la escribiría entera.
// Se fija en Warning DESPUÉS de leer la configuración y para todos los proveedores (ver RequestLogPrivacy):
// ningún appsettings puede reactivarlo.
builder.Services.PostConfigure<LoggerFilterOptions>(RequestLogPrivacy.Apply);

// Configuración. La clave de firma es obligatoria: la API no arranca sin ella o si es corta.
services.AddOptions<JwtOptions>().Bind(config.GetSection(JwtOptions.Section))
    .Validate(o => Encoding.UTF8.GetByteCount(o.SigningKey) >= 32, "Jwt:SigningKey es obligatoria y debe tener al menos 32 bytes.")
    .ValidateOnStart();
services.AddOptions<AuthOptions>().Bind(config.GetSection(AuthOptions.Section));
services.AddOptions<RateLimitingOptions>().Bind(config.GetSection(RateLimitingOptions.Section));
services.AddOptions<RedisOptions>().Bind(config.GetSection(RedisOptions.Section))
    .Validate(o => !string.IsNullOrWhiteSpace(o.ConnectionString), "Redis:ConnectionString es obligatoria.")
    .ValidateOnStart();
services.AddOptions<PresenceOptions>().Bind(config.GetSection(PresenceOptions.Section))
    .Validate(o => o.RevocationWindowMinutes > config.GetValue("Jwt:AccessTokenMinutes", 15),
        "Presence:RevocationWindowMinutes debe ser mayor que Jwt:AccessTokenMinutes.")
    .ValidateOnStart();
services.AddOptions<S3Options>().Bind(config.GetSection(S3Options.Section))
    .Validate(o => Uri.IsWellFormedUriString(o.Endpoint, UriKind.Absolute)
        && !string.IsNullOrWhiteSpace(o.AccessKey) && !string.IsNullOrWhiteSpace(o.SecretKey)
        && !string.IsNullOrWhiteSpace(o.Bucket),
        "S3:Endpoint, S3:AccessKey, S3:SecretKey y S3:Bucket son obligatorios.")
    .ValidateOnStart();
services.AddOptions<AttachmentOptions>().Bind(config.GetSection(AttachmentOptions.Section));
services.AddOptions<LiveKitOptions>().Bind(config.GetSection(LiveKitOptions.Section))
    .Validate(o => Uri.TryCreate(o.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "ws" or "wss",
        "LiveKit:Url es obligatoria (URL interna, p. ej. http://livekit:7880).")
    .Validate(o => Uri.TryCreate(o.PublicUrl, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "ws" or "wss",
        "LiveKit:PublicUrl es obligatoria (URL que ve el navegador, p. ej. ws://localhost:7880).")
    .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey) && Encoding.UTF8.GetByteCount(o.ApiSecret) >= 32,
        "LiveKit:ApiKey es obligatoria y LiveKit:ApiSecret debe tener al menos 32 bytes.")
    .Validate(o => o.TokenMinutes > 0 && o.MaxParticipantsPerRoom > 0 && o.RequestTimeoutSeconds > 0,
        "LiveKit:TokenMinutes, MaxParticipantsPerRoom y RequestTimeoutSeconds deben ser positivos.")
    .ValidateOnStart();
services.AddSingleton(TimeProvider.System);

// Redis: estado de conexiones y presencia, y backplane de SignalR (una sola conexión compartida).
services.AddSingleton<IConnectionMultiplexer>(sp =>
{
    var redis = sp.GetRequiredService<IOptions<RedisOptions>>().Value;
    var options = ConfigurationOptions.Parse(redis.ConnectionString);
    options.AbortOnConnectFail = false;
    return ConnectionMultiplexer.Connect(options);
});
services.AddSingleton<RealtimeState>();
services.AddSingleton<RealtimeNotifier>();
services.AddSingleton<PresenceHeartbeatService>();
services.AddHostedService(sp => sp.GetRequiredService<PresenceHeartbeatService>());
services.AddSingleton<GroupReconciliationService>();
services.AddHostedService(sp => sp.GetRequiredService<GroupReconciliationService>());
services.AddSignalR()
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false)))
    .AddStackExchangeRedis(_ => { });
services.AddOptions<Microsoft.AspNetCore.SignalR.StackExchangeRedis.RedisOptions>()
    .Configure<IConnectionMultiplexer, IOptions<RedisOptions>>((signalr, multiplexer, redis) =>
    {
        signalr.Configuration.ChannelPrefix = RedisChannel.Literal($"{redis.Value.Prefix}:signalr");
        signalr.ConnectionFactory = _ => Task.FromResult(multiplexer);
    });

// Voz: LiveKit (RoomService para sacar gente y borrar salas, webhooks firmados) y estado visible en Redis.
services.AddHttpClient("livekit").ConfigureHttpClient((sp, client) =>
    client.Timeout = TimeSpan.FromSeconds(Math.Max(1, sp.GetRequiredService<IOptions<LiveKitOptions>>().Value.RequestTimeoutSeconds)));
services.AddSingleton<ILiveKitRooms, LiveKitRooms>();
services.AddSingleton(sp =>
{
    var livekit = sp.GetRequiredService<IOptions<LiveKitOptions>>().Value;
    return new WebhookReceiver(livekit.ApiKey, livekit.ApiSecret);
});
services.AddSingleton<VoiceState>();
services.AddSingleton<VoiceEventPublisher>();
services.AddSingleton<VoiceCleanupService>();
services.AddSingleton<VoiceWebhookHandler>();
services.AddSingleton<VoiceReconciliationService>();
services.AddHostedService(sp => sp.GetRequiredService<VoiceReconciliationService>());

// Almacenamiento de objetos (S3 estándar) y limpieza de adjuntos.
services.AddSingleton<IObjectStorage, S3ObjectStorage>();
services.AddHostedService<StorageInitializer>();
services.AddSingleton<AttachmentCleanupService>();
services.AddHostedService(sp => sp.GetRequiredService<AttachmentCleanupService>());

// Base de datos. EF no registra valores de parámetros SQL (EnableSensitiveDataLogging queda desactivado).
services.AddDbContext<NexoraDbContext>((sp, options) =>
{
    var connection = sp.GetRequiredService<IConfiguration>().GetConnectionString("Default")
        ?? throw new InvalidOperationException("Falta ConnectionStrings:Default.");
    options.UseNpgsql(connection);
    options.AddInterceptors(sp.GetServices<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>());
});

services.AddIdentityCore<User>(o =>
{
    o.User.RequireUniqueEmail = true;
    o.Password.RequiredLength = 10;
    o.Password.RequireDigit = false;
    o.Password.RequireLowercase = false;
    o.Password.RequireUppercase = false;
    o.Password.RequireNonAlphanumeric = false;
    o.Lockout.AllowedForNewUsers = true;
    o.Lockout.MaxFailedAccessAttempts = 5;
    o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
}).AddEntityFrameworkStores<NexoraDbContext>();
services.AddScoped<TokenService>();

services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        bearer.MapInboundClaims = false;
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        // WebSocket y SSE no pueden enviar cabeceras: el hub recibe el JWT en la query, solo en /hubs.
        bearer.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var token = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && context.Request.Path.StartsWithSegments("/hubs"))
                    context.Token = token;
                return Task.CompletedTask;
            },
        };
    });
services.AddAuthorization();

// Límite de peticiones en /api/auth; se puede desactivar o ajustar por configuración.
services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.AddPolicy("auth", context =>
    {
        var options = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
        if (!options.Enabled) return RateLimitPartition.GetNoLimiter("off");
        return RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = options.AuthPermitLimit,
                Window = TimeSpan.FromSeconds(options.AuthWindowSeconds),
                QueueLimit = 0,
            });
    });
    // Políticas por usuario (el limitador va después de la autenticación). Los contadores son por instancia
    // de la API: con varias instancias, el límite efectivo es el configurado por el número de instancias.
    void AddUserPolicy(string name, Func<RateLimitingOptions, (int Permit, int WindowSeconds)> limits) =>
        limiter.AddPolicy(name, context =>
        {
            var options = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
            if (!options.Enabled) return RateLimitPartition.GetNoLimiter("off");
            var (permit, window) = limits(options);
            return RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirst("sub")?.Value ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permit, Window = TimeSpan.FromSeconds(window), QueueLimit = 0 });
        });
    AddUserPolicy("messages", o => (o.MessagesPermitLimit, o.MessagesWindowSeconds));
    AddUserPolicy("message-edits", o => (o.EditsPermitLimit, o.EditsWindowSeconds));
    AddUserPolicy("uploads", o => (o.UploadsPermitLimit, o.UploadsWindowSeconds));
    AddUserPolicy("voice", o => (o.VoicePermitLimit, o.VoiceWindowSeconds));
    AddUserPolicy("voice-state", o => (o.VoiceStatePermitLimit, o.VoiceStateWindowSeconds));
    limiter.OnRejected = async (context, ct) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await Results.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Demasiadas peticiones",
            detail: "Has superado el límite de intentos. Inténtalo más tarde.")
            .ExecuteAsync(context.HttpContext);
    };
});

services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false)));
services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
services.AddProblemDetails();

var app = builder.Build();

if (config.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<NexoraDbContext>().Database.MigrateAsync();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/health", async (NexoraDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct)
        ? Results.Ok(new { status = "healthy" })
        : Results.Json(new { status = "unhealthy" }, statusCode: StatusCodes.Status503ServiceUnavailable))
    .AllowAnonymous();

AuthEndpoints.Map(app);
ServerEndpoints.Map(app);
ChannelEndpoints.Map(app);
MemberEndpoints.Map(app);
InviteEndpoints.Map(app);
MessageEndpoints.Map(app);
AttachmentEndpoints.Map(app);
ReadStateEndpoints.Map(app);
VoiceEndpoints.Map(app);
VoiceWebhookEndpoint.Map(app);
app.MapHub<ChatHub>("/hubs/chat");

app.Run();

public partial class Program;
