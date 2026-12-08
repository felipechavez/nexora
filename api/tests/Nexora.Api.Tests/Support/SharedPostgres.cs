using Npgsql;
using Testcontainers.PostgreSql;

namespace Nexora.Api.Tests.Support;

/// <summary>Un único PostgreSQL real para toda la ejecución; cada fábrica de pruebas usa su propia base de datos.</summary>
public static class SharedPostgres
{
    private static readonly Lazy<Task<PostgreSqlContainer>> Container = new(async () =>
    {
        var container = new PostgreSqlBuilder("postgres:17.6-alpine@sha256:ef257d85f76e48da1c64832459b59fcaba1a4dac97bf5d7450c77753542eee94")
            // Cada fábrica tiene su propia base de datos y su propio pool: con decenas de fábricas, el límite por
            // defecto (100) se agotaba y daba «too many clients» de forma intermitente.
            .WithCommand("-c", "max_connections=400")
            .Build();
        await container.StartAsync();
        return container;
    });

    public static async Task<string> CreateDatabaseAsync()
    {
        var container = await Container.Value;
        var name = "nexora_" + Guid.NewGuid().ToString("N");

        await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
            await command.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(container.GetConnectionString())
        {
            Database = name,
            MaxPoolSize = 8,
            ConnectionIdleLifetime = 3,
            ConnectionPruningInterval = 1,
        }.ConnectionString;
    }
}
