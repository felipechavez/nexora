using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexora.Api.Attachments;

public static partial class FileNames
{
    public const int MaxLength = 100;
    private const string Fallback = "archivo";

    // Seguras para mostrar inline: nunca HTML ni SVG.
    private static readonly HashSet<string> SafeImageTypes =
        new(StringComparer.OrdinalIgnoreCase) { "image/png", "image/jpeg", "image/gif", "image/webp" };

    public static bool IsSafeImage(string contentType) => SafeImageTypes.Contains(contentType);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9!#$&^_.+-]{0,62}/[a-z0-9][a-z0-9!#$&^_.+-]{0,62}$", RegexOptions.IgnoreCase)]
    private static partial Regex MimeType();

    /// <summary>Tipo MIME simple «tipo/subtipo» sin parámetros.</summary>
    public static bool IsValidContentType(string? value) =>
        value is { Length: <= 127 } && MimeType().IsMatch(value);

    /// <summary>
    /// Nombre para mostrar: sin ruta, sin caracteres de control ni de formato (p. ej. inversión de texto),
    /// sin caracteres problemáticos, sin puntos o espacios en los extremos y de longitud acotada.
    /// </summary>
    public static string Sanitize(string? raw)
    {
        var name = raw ?? string.Empty;
        var slash = name.LastIndexOfAny(['/', '\\']);
        if (slash >= 0) name = name[(slash + 1)..];

        var builder = new StringBuilder(name.Length);
        foreach (var ch in name.Normalize(NormalizationForm.FormC))
        {
            var category = char.GetUnicodeCategory(ch);
            if (char.IsControl(ch) || category == UnicodeCategory.Format) continue;
            builder.Append("\"<>:|?*;,%".Contains(ch) ? '_' : ch);
        }

        var clean = builder.ToString().Trim().Trim('.', ' ');
        if (clean.Length == 0) return Fallback;
        if (clean.Length > MaxLength)
        {
            var dot = clean.LastIndexOf('.');
            var extension = dot > 0 && clean.Length - dot <= 20 ? clean[dot..] : string.Empty;
            clean = clean[..(MaxLength - extension.Length)] + extension;
        }
        // No cortar un par sustituto por la mitad.
        if (char.IsHighSurrogate(clean[^1])) clean = clean[..^1];
        return clean;
    }

    /// <summary>Parámetros de Content-Disposition (RFC 6266 / 5987): alternativa ASCII y nombre UTF-8.</summary>
    public static string ContentDispositionParameters(string fileName)
    {
        var ascii = new string(fileName.Select(c => c is < ' ' or > '~' or '"' or '\\' ? '_' : c).ToArray());
        return $"filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
    }
}
