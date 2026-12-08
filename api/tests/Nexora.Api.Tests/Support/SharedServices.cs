using System.Security.Cryptography;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Testcontainers.Redis;

namespace Nexora.Api.Tests.Support;

/// <summary>Un único Redis real (la misma versión que el compose) para toda la ejecución.</summary>
public static class SharedRedis
{
    private static readonly Lazy<Task<RedisContainer>> Container = new(async () =>
    {
        var container = new RedisBuilder("redis:7.4-alpine@sha256:7f7d30b7fdd09467bac58198a1f166dd69789d348d4fe859cccb20e0cf287fbe").Build();
        await container.StartAsync();
        return container;
    });

    /// <summary>Cadena de conexión de StackExchange.Redis.</summary>
    public static async Task<string> ConnectionStringAsync() => (await Container.Value).GetConnectionString();
}

/// <summary>Un único MinIO real, con la imagen del compose (fijada por digest), para toda la ejecución.</summary>
public static class SharedMinio
{
    // Debe coincidir con infra/docker-compose.yml.
    private const string Image =
        "pgsty/minio:RELEASE.2026-08-04T00-00-00Z@sha256:b6bfe7239bfc83fb90d31612d9704d86039dd714f7904b3f1ad68f211e602372";

    public sealed record Info(string Endpoint, string AccessKey, string SecretKey);

    private static readonly Lazy<Task<Info>> Instance = new(async () =>
    {
        var accessKey = "nx" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        var secretKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var container = new ContainerBuilder(Image)
            .WithCommand("server", "/data")
            .WithEnvironment("MINIO_ROOT_USER", accessKey)
            .WithEnvironment("MINIO_ROOT_PASSWORD", secretKey)
            .WithPortBinding(9000, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(9000).ForPath("/minio/health/live")))
            .Build();
        await container.StartAsync();
        return new Info($"http://{container.Hostname}:{container.GetMappedPublicPort(9000)}", accessKey, secretKey);
    });

    public static Task<Info> GetAsync() => Instance.Value;
}
