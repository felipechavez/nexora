using Npgsql;
using Testcontainers.PostgreSql;

namespace Nexora.Api.Tests.Support;

/// <summary>Un único PostgreSQL real para toda la ejecución; cada fábrica de pruebas usa su propia base de datos.</summary>
public static class SharedPostgres
{
    private static readonly Lazy<Task<PostgreSqlContainer>> Container = new(async () =>
    {
        var container = new PostgreSqlBuilder("postgres:17.6-alpine").Build();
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
            MaxPoolSize = 10,
        }.ConnectionString;
    }
}
