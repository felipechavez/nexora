using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Api.Auth;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Nexora.Api.Common;
using Nexora.Api.Tests.Support;

namespace Nexora.Api.Tests;

/// <summary>El JWT de acceso se valida por emisor, audiencia, vigencia, algoritmo y firma.</summary>
public class JwtValidationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);

    private JwtOptions Options => factory.Services.GetRequiredService<IOptions<JwtOptions>>().Value;

    /// <summary>Huella del SecurityStamp actual del usuario: el claim «sst» que exige la API.</summary>
    private async Task<string> StampOfAsync(Guid userId) =>
        TokenService.Hash(await factory.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.SecurityStamp!).SingleAsync()));

    private string Token(
        Guid userId, string? stamp, string? issuer = null, string? audience = null, DateTime? expires = null, byte[]? key = null)
    {
        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new System.Security.Claims.ClaimsIdentity([
                new System.Security.Claims.Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
                ..(stamp is null ? Array.Empty<System.Security.Claims.Claim>() : [new System.Security.Claims.Claim("sst", stamp)]),
            ]),
            Issuer = issuer ?? Options.Issuer,
            Audience = audience ?? Options.Audience,
            NotBefore = now.AddHours(-2),
            Expires = expires ?? now.AddMinutes(10),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(key ?? Encoding.UTF8.GetBytes(Options.SigningKey)), SecurityAlgorithms.HmacSha256),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private static string Base64Url(string json) => Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(json));

    private string AlgNoneToken(Guid userId)
    {
        var exp = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds();
        var header = Base64Url("""{"alg":"none","typ":"JWT"}""");
        var payload = Base64Url($$"""{"sub":"{{userId}}","iss":"{{Options.Issuer}}","aud":"{{Options.Audience}}","exp":{{exp}}}""");
        return $"{header}.{payload}.";
    }

    private async Task<HttpStatusCode> MeAsync(string token)
    {
        var http = factory.CreateAnonymous();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await http.GetAsync("/api/me")).StatusCode;
    }

    [Fact]
    public async Task Token_valido_da_200()
    {
        var session = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.OK, await MeAsync(Token(session.UserId, await StampOfAsync(session.UserId))));
    }

    [Fact]
    public async Task Token_sin_sst_da_401()
    {
        var session = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(Token(session.UserId, stamp: null)));
    }

    [Fact]
    public async Task Token_con_stamp_antiguo_da_401()
    {
        var session = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(Token(session.UserId, TokenService.Hash("stamp-antiguo"))));
    }

    [Fact]
    public async Task Emisor_erroneo_da_401()
    {
        var session = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(Token(session.UserId, await StampOfAsync(session.UserId), issuer: "otro-emisor")));
    }

    [Fact]
    public async Task Audiencia_erronea_da_401()
    {
        var session = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(Token(session.UserId, await StampOfAsync(session.UserId), audience: "otra-audiencia")));
    }

    [Fact]
    public async Task Token_caducado_fuera_de_la_tolerancia_da_401()
    {
        var session = await factory.CreateUserAsync();
        var expired = DateTime.UtcNow - Skew - TimeSpan.FromMinutes(1);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(Token(session.UserId, await StampOfAsync(session.UserId), expires: expired)));
    }

    [Fact]
    public async Task Algoritmo_none_da_401()
    {
        var session = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(AlgNoneToken(session.UserId)));
    }

    [Fact]
    public async Task Firma_con_otra_clave_da_401()
    {
        var session = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.Unauthorized,
            await MeAsync(Token(session.UserId, await StampOfAsync(session.UserId), key: RandomNumberGenerator.GetBytes(32))));
    }
}
