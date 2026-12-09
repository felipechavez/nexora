using System.Security.Claims;

namespace Nexora.Api.Common;

/// <summary>Respuestas de error uniformes (ProblemDetails) y utilidades de petición.</summary>
public static class ApiResults
{
    public static IResult NotFound(string detail = "El recurso no existe.") =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "No encontrado", detail: detail);

    public static IResult Forbidden(string detail = "No tienes permiso para realizar esta acción.") =>
        Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Prohibido", detail: detail);

    public static IResult Unauthorized(string title, string detail) =>
        Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: title, detail: detail);

    public static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflicto", detail: detail);

    public static IResult Conflict(string detail, IDictionary<string, object?> extensions) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflicto", detail: detail, extensions: extensions);

    public static IResult BadRequest(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Petición no válida", detail: detail);
}

public static class ClaimsPrincipalExtensions
{
    /// <summary>ID interno del usuario autenticado (claim «sub»).</summary>
    public static Guid GetUserId(this ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue("sub") ?? throw new InvalidOperationException("Falta el claim sub."));
}

/// <summary>Acumula errores de validación por campo.</summary>
public sealed class ValidationErrors
{
    private readonly Dictionary<string, string[]> _errors = [];

    public bool Any => _errors.Count > 0;

    public void Add(string field, string message) => _errors[field] = [message];

    /// <summary>Valida un nombre obligatorio: sin espacios en los extremos, longitud y sin caracteres de control.</summary>
    public string Name(string field, string? raw, int maxLength)
    {
        var value = raw?.Trim() ?? string.Empty;
        if (value.Length == 0 || value.Length > maxLength)
            Add(field, $"Debe tener entre 1 y {maxLength} caracteres.");
        else if (value.Any(char.IsControl))
            Add(field, "No puede contener caracteres de control.");
        return value;
    }

    public IResult ToResult() => Results.ValidationProblem(_errors);
}
