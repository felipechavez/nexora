[assembly: ParallelLimiter<Nexora.Api.Tests.Support.ProcessorCountLimit>]

namespace Nexora.Api.Tests.Support;

/// <summary>Tantas pruebas a la vez como núcleos: el maxParallelThreads por defecto de xUnit 2.</summary>
public sealed class ProcessorCountLimit : TUnit.Core.Interfaces.IParallelLimit
{
    public int Limit { get; } = Environment.ProcessorCount;
}

/// <summary>Tandas de clases con ApiFactory propia: como mucho 6 fábricas de clase vivas a la vez.</summary>
public static class Tandas
{
    public const string T1 = "tanda-1";
    public const string T2 = "tanda-2";
    public const string T3 = "tanda-3";
}
