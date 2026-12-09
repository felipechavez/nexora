using System.Text;
using Nexora.Api.Account;

namespace Nexora.Api.Tests;

/// <summary>Imágenes mínimas (sintéticas, no decodificables) con la estructura que reconoce <see cref="AvatarImages"/>.</summary>
public static class TestImages
{
    public static byte[] Png()
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        bytes.AddRange([0, 0, 0, 13]);
        bytes.AddRange(Encoding.ASCII.GetBytes("IHDR"));
        bytes.AddRange(new byte[13]);
        bytes.AddRange(new byte[4]);
        bytes.AddRange([0, 0, 0, 0]);
        bytes.AddRange(Encoding.ASCII.GetBytes("IEND"));
        bytes.AddRange([0xAE, 0x42, 0x60, 0x82]);
        return [.. bytes];
    }

    public static byte[] Jpeg() => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0xFF, 0xD9];

    public static byte[] WebP()
    {
        var payload = new List<byte>();
        payload.AddRange(Encoding.ASCII.GetBytes("WEBP"));
        payload.AddRange(Encoding.ASCII.GetBytes("VP8 "));
        payload.AddRange(BitConverter.GetBytes(10));
        payload.AddRange(new byte[10]);
        var bytes = new List<byte>();
        bytes.AddRange(Encoding.ASCII.GetBytes("RIFF"));
        bytes.AddRange(BitConverter.GetBytes(payload.Count));
        bytes.AddRange(payload);
        return [.. bytes];
    }

    public static byte[] Gif() => [.. Encoding.ASCII.GetBytes("GIF89a"), 1, 0, 1, 0, 0, 0, 0, 0x3B];

    public static byte[] Svg() => Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1\" height=\"1\"></svg>");
}

public class AvatarImagesTests
{
    [Fact]
    public void Reconoce_png_jpeg_y_webp_por_sus_bytes()
    {
        Assert.Equal("image/png", AvatarImages.Detect(TestImages.Png()));
        Assert.Equal("image/jpeg", AvatarImages.Detect(TestImages.Jpeg()));
        Assert.Equal("image/webp", AvatarImages.Detect(TestImages.WebP()));
    }

    [Fact]
    public void Rechaza_gif_svg_y_vacio()
    {
        Assert.Null(AvatarImages.Detect(TestImages.Gif()));
        Assert.Null(AvatarImages.Detect(TestImages.Svg()));
        Assert.Null(AvatarImages.Detect([]));
        Assert.Null(AvatarImages.Detect(Encoding.ASCII.GetBytes("no soy una imagen en absoluto, ni de lejos")));
    }

    [Fact]
    public void Rechaza_cuerpos_truncados()
    {
        var png = TestImages.Png();
        var jpeg = TestImages.Jpeg();
        var webp = TestImages.WebP();
        Assert.Null(AvatarImages.Detect(png.AsSpan(0, png.Length - 1)));
        Assert.Null(AvatarImages.Detect(png.AsSpan(0, 8)));
        Assert.Null(AvatarImages.Detect(jpeg.AsSpan(0, jpeg.Length - 1)));
        Assert.Null(AvatarImages.Detect(jpeg.AsSpan(0, 3)));
        Assert.Null(AvatarImages.Detect(webp.AsSpan(0, webp.Length - 1)));
        Assert.Null(AvatarImages.Detect(webp.AsSpan(0, 12)));
    }

    [Fact]
    public void La_clave_usa_los_ids_sin_guiones()
    {
        var user = Guid.NewGuid();
        var avatar = Guid.NewGuid();
        Assert.Equal($"avatars/{user:N}/{avatar:N}", AvatarImages.Key(user, avatar));
    }
}
