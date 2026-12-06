using Microsoft.Extensions.Logging;

namespace Nexora.Api.Common;

public static class RequestLogPrivacy
{
    /// <summary>
    /// Categoría que registra «Request starting ... ?access_token=...»: la URL del hub lleva el JWT en la query.
    /// </summary>
    public const string Category = "Microsoft.AspNetCore.Hosting.Diagnostics";

    /// <summary>
    /// Fija esa categoría en Warning para TODOS los proveedores, sea cual sea la configuración. Una regla
    /// específica de proveedor (p. ej. Logging:Console:LogLevel:...) gana a una general, así que además de la regla
    /// general se añade una igual por cada proveedor que tenga reglas propias. Los proveedores sin reglas propias
    /// usan la general, que se añade siempre (haya o no sección Logging). Va en un PostConfigure para ejecutarse
    /// después de toda la configuración.
    /// </summary>
    public static void Apply(LoggerFilterOptions filter)
    {
        var providers = filter.Rules.Select(r => r.ProviderName).Where(p => p is not null).Distinct().ToList();
        for (var i = filter.Rules.Count - 1; i >= 0; i--)
            if (filter.Rules[i].CategoryName?.StartsWith(Category, StringComparison.Ordinal) == true)
                filter.Rules.RemoveAt(i);

        filter.Rules.Add(new LoggerFilterRule(null, Category, LogLevel.Warning, null));
        foreach (var provider in providers)
            filter.Rules.Add(new LoggerFilterRule(provider, Category, LogLevel.Warning, null));
    }
}
