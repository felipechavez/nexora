using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;
using Nexora.Api.Data;

namespace Nexora.Api.Attachments;

public static class ObjectDeletionQueue
{
    /// <summary>Encola los objetos para que el servicio de limpieza los borre de S3. Guarda en la misma transacción que el borrado.</summary>
    public static async Task EnqueueAsync(NexoraDbContext db, IQueryable<string> keys, DateTimeOffset now, CancellationToken ct)
    {
        await EnqueueAsync(db, await keys.ToListAsync(ct), now, ct);
    }

    /// <summary>Igual que la sobrecarga de consulta, para claves sueltas (p. ej. el avatar de un usuario).</summary>
    public static async Task EnqueueAsync(NexoraDbContext db, IEnumerable<string> keys, DateTimeOffset now, CancellationToken ct)
    {
        var list = keys.Distinct().ToList();
        if (list.Count == 0) return;
        // ON CONFLICT: dos borrados simultáneos del mismo objeto no deben dar error.
        var array = list.ToArray();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "ObjectDeletions" ("ObjectKey", "CreatedAt")
            SELECT k, {now} FROM unnest({array}) AS k ON CONFLICT DO NOTHING
            """, ct);
    }
}

/// <summary>
/// Borra los adjuntos pendientes con más de 24 h (subida abandonada) y los objetos de mensajes, canales o
/// servidores eliminados (tabla ObjectDeletions). Es idempotente, así que varias instancias pueden ejecutarlo.
/// </summary>
public sealed class AttachmentCleanupService(
    IServiceScopeFactory scopes, IObjectStorage storage, IOptions<AttachmentOptions> options, TimeProvider time,
    ILogger<AttachmentCleanupService> logger) : BackgroundService
{
    private const int BatchSize = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.Value.CleanupIntervalSeconds)));
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falló la limpieza de adjuntos.");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    /// <summary>Devuelve el número de objetos borrados.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NexoraDbContext>();
        var now = time.GetUtcNow();

        // 1. Pendientes abandonados: pasan a la cola de borrado de objetos.
        var cutoff = now.AddHours(-options.Value.PendingTtlHours);
        // El DELETE vuelve a comprobar el estado: un adjunto reclamado por un mensaje justo ahora (Attached) no se toca.
        await db.Database.ExecuteSqlAsync($"""
            WITH gone AS (
                DELETE FROM "Attachments" WHERE "Id" IN (
                    SELECT "Id" FROM "Attachments"
                    WHERE "Status" = 'Pending' AND "CreatedAt" < {cutoff}
                    ORDER BY "CreatedAt" LIMIT {BatchSize} FOR UPDATE SKIP LOCKED)
                AND "Status" = 'Pending'
                RETURNING "ObjectKey")
            INSERT INTO "ObjectDeletions" ("ObjectKey", "CreatedAt")
            SELECT "ObjectKey", {now} FROM gone ON CONFLICT DO NOTHING
            """, ct);

        // 2. Cola de objetos. Si S3 falla, la fila queda y se reintenta en la siguiente pasada.
        var deleted = 0;
        var queue = await db.ObjectDeletions.OrderBy(d => d.CreatedAt).Take(BatchSize).ToListAsync(ct);
        foreach (var item in queue)
        {
            try
            {
                await storage.DeleteAsync(item.ObjectKey, ct);
                db.ObjectDeletions.Remove(item);
                await db.SaveChangesAsync(ct);
                deleted++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "No se pudo borrar el objeto {ObjectKey}; se reintentará.", item.ObjectKey);
                db.ChangeTracker.Clear();
            }
        }
        return deleted;
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }
}
