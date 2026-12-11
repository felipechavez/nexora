namespace Nexora.Api.Tests.Support;

/// <summary>Reloj fijo para las pruebas.</summary>
public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
