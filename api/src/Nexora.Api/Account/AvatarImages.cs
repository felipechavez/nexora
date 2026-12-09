namespace Nexora.Api.Account;

/// <summary>
/// Reconoce el formato de un avatar por sus bytes (nunca por la cabecera Content-Type). Solo PNG, JPEG y WebP completos:
/// GIF y SVG se rechazan (el SVG puede llevar script y el GIF animado no aporta nada a un avatar).
/// </summary>
public static class AvatarImages
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string WebP = "image/webp";

    /// <summary>Clave del objeto en S3. Lleva un avatarId nuevo en cada subida: la URL cambia y no se sirve una imagen en caché.</summary>
    public static string Key(Guid userId, Guid avatarId) => $"avatars/{userId:N}/{avatarId:N}";

    /// <summary>Tipo MIME detectado, o null si no es un PNG, JPEG o WebP completo.</summary>
    public static string? Detect(ReadOnlySpan<byte> data)
    {
        if (IsPng(data)) return Png;
        if (IsJpeg(data)) return Jpeg;
        if (IsWebP(data)) return WebP;
        return null;
    }

    private static bool IsPng(ReadOnlySpan<byte> d)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        ReadOnlySpan<byte> ihdr = "IHDR"u8;
        ReadOnlySpan<byte> iend = "IEND"u8;
        // Firma + IHDR (8+25) + IEND (12): un PNG más corto no puede ser válido.
        return d.Length >= 45
            && d[..8].SequenceEqual(signature)
            && d.Slice(12, 4).SequenceEqual(ihdr)
            && d.Slice(d.Length - 8, 4).SequenceEqual(iend);
    }

    private static bool IsJpeg(ReadOnlySpan<byte> d) =>
        d.Length >= 4 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF
        // Marcador de fin de imagen (EOI): descarta los cuerpos truncados.
        && d[^2] == 0xFF && d[^1] == 0xD9;

    private static bool IsWebP(ReadOnlySpan<byte> d)
    {
        if (d.Length < 20 || !d[..4].SequenceEqual("RIFF"u8) || !d.Slice(8, 4).SequenceEqual("WEBP"u8)) return false;
        var chunk = d.Slice(12, 4);
        if (!chunk.SequenceEqual("VP8 "u8) && !chunk.SequenceEqual("VP8L"u8) && !chunk.SequenceEqual("VP8X"u8)) return false;
        // El tamaño declarado por RIFF (little endian) cuenta los bytes tras los 8 primeros: debe estar todo el archivo.
        var declared = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(4, 4)) + 8;
        return d.Length >= declared;
    }
}
