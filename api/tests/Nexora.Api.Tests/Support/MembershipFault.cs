using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Nexora.Api.Tests.Support;

/// <summary>
/// Inyecta un fallo o un retraso en la PRIMERA lectura de membresías del hub («SELECT m."ServerId" FROM "Members"»)
/// y se desarma sola. Mode: "throw" (lanza) o "delay" (espera después de leer, con datos ya viejos).
/// </summary>
public sealed class MembershipFault : DbCommandInterceptor
{
    public volatile string Mode = "";
    public SemaphoreSlim Entered { get; } = new(0);
    public SemaphoreSlim Release { get; } = new(0);

    private bool Hit(DbCommand command) =>
        Mode != "" && command.CommandText.StartsWith("SELECT m.\"ServerId\"", StringComparison.Ordinal);

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
    {
        if (Hit(command) && Mode == "throw")
        {
            Mode = "";
            throw new InvalidOperationException("fallo simulado");
        }
        return ValueTask.FromResult(result);
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken ct = default)
    {
        if (Hit(command) && Mode == "delay")
        {
            Mode = "";
            Entered.Release();
            await Release.WaitAsync(ct);
        }
        return result;
    }
}
