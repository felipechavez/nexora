using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Microsoft.Extensions.Options;
using Nexora.Api.Common;

namespace Nexora.Api.Attachments;

/// <summary>URL PUT prefirmada y las cabeceras que el cliente debe enviar tal cual.</summary>
public sealed record UploadTarget(string Url, IReadOnlyDictionary<string, string> Headers, DateTimeOffset ExpiresAt);

/// <summary>Almacenamiento de objetos sobre S3 estándar: cambiar de proveedor solo requiere configuración.</summary>
public interface IObjectStorage
{
    /// <summary>Crea el bucket si no existe y aplica CORS cuando el proveedor lo permite.</summary>
    Task EnsureReadyAsync(CancellationToken ct);

    /// <summary>PUT prefirmado para el host público, con Content-Type y Content-Length firmados.</summary>
    UploadTarget CreateUploadUrl(string key, string contentType, long size, TimeSpan lifetime);

    /// <summary>GET prefirmado. Con <paramref name="inline"/> falso fuerza descarga y tipo genérico.</summary>
    string CreateDownloadUrl(string key, string contentType, string fileName, bool inline, TimeSpan lifetime);

    /// <summary>Tamaño del objeto, o null si no existe (HEAD).</summary>
    Task<long?> GetSizeAsync(string key, CancellationToken ct);

    /// <summary>Borra el objeto. Es idempotente: borrar uno inexistente no falla.</summary>
    Task DeleteAsync(string key, CancellationToken ct);

    /// <summary>Escribe el objeto desde la API (avatares). Sobrescribe si existe.</summary>
    Task PutAsync(string key, string contentType, byte[] content, CancellationToken ct);
}

public sealed class S3ObjectStorage : IObjectStorage, IDisposable
{
    private readonly S3Options _options;
    private readonly TimeProvider _time;
    private readonly ILogger<S3ObjectStorage> _logger;
    private readonly AmazonS3Client _internal;
    private readonly AmazonS3Client _public;
    private readonly Protocol _publicProtocol;

    public S3ObjectStorage(IOptions<S3Options> options, TimeProvider time, ILogger<S3ObjectStorage> logger)
    {
        _options = options.Value;
        _time = time;
        _logger = logger;
        var publicEndpoint = string.IsNullOrWhiteSpace(_options.PublicEndpoint) ? _options.Endpoint : _options.PublicEndpoint;
        _publicProtocol = new Uri(publicEndpoint).Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS;
        _internal = CreateClient(_options.Endpoint);
        // Cliente solo para firmar: nunca se conecta. Firma para el host que ve el navegador.
        _public = CreateClient(publicEndpoint);
    }

    private AmazonS3Client CreateClient(string endpoint) => new(
        new Amazon.Runtime.BasicAWSCredentials(_options.AccessKey, _options.SecretKey),
        new AmazonS3Config
        {
            ServiceURL = endpoint,
            AuthenticationRegion = _options.Region,
            ForcePathStyle = _options.ForcePathStyle,
            // Los proveedores compatibles con S3 no siempre aceptan los checksums por defecto del SDK 4.
            RequestChecksumCalculation = Amazon.Runtime.RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = Amazon.Runtime.ResponseChecksumValidation.WHEN_REQUIRED,
        });

    public async Task EnsureReadyAsync(CancellationToken ct)
    {
        if (!await AmazonS3Util.DoesS3BucketExistV2Async(_internal, _options.Bucket))
            await _internal.PutBucketAsync(new PutBucketRequest { BucketName = _options.Bucket }, ct);

        try
        {
            await _internal.PutCORSConfigurationAsync(new PutCORSConfigurationRequest
            {
                BucketName = _options.Bucket,
                Configuration = new CORSConfiguration
                {
                    Rules =
                    [
                        new CORSRule
                        {
                            AllowedOrigins = [.. _options.CorsAllowedOrigins],
                            AllowedMethods = ["GET", "PUT", "HEAD"],
                            AllowedHeaders = ["*"],
                            ExposeHeaders = ["ETag"],
                            MaxAgeSeconds = 3000,
                        },
                    ],
                },
            }, ct);
        }
        catch (AmazonS3Exception ex)
        {
            // MinIO no admite CORS por bucket: se configura en el servidor (MINIO_API_CORS_ALLOW_ORIGIN).
            _logger.LogWarning("El proveedor S3 no aplicó CORS al bucket ({Status}); configúralo en el servidor.", (int)ex.StatusCode);
        }
    }

    public UploadTarget CreateUploadUrl(string key, string contentType, long size, TimeSpan lifetime)
    {
        var expires = _time.GetUtcNow().Add(lifetime);
        var request = new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            Protocol = _publicProtocol,
            Expires = expires.UtcDateTime,
            ContentType = contentType,
        };
        // Content-Length firmado: S3 rechaza un cuerpo de otro tamaño.
        request.Headers["Content-Length"] = size.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var url = _public.GetPreSignedURL(request);
        return new UploadTarget(url, new Dictionary<string, string> { ["Content-Type"] = contentType }, expires);
    }

    public string CreateDownloadUrl(string key, string contentType, string fileName, bool inline, TimeSpan lifetime)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = key,
            Verb = HttpVerb.GET,
            Protocol = _publicProtocol,
            Expires = _time.GetUtcNow().Add(lifetime).UtcDateTime,
        };
        request.ResponseHeaderOverrides.ContentType = inline ? contentType : "application/octet-stream";
        request.ResponseHeaderOverrides.ContentDisposition =
            (inline ? "inline" : "attachment") + "; " + FileNames.ContentDispositionParameters(fileName);
        return _public.GetPreSignedURL(request);
    }

    public async Task<long?> GetSizeAsync(string key, CancellationToken ct)
    {
        try
        {
            var response = await _internal.GetObjectMetadataAsync(
                new GetObjectMetadataRequest { BucketName = _options.Bucket, Key = key }, ct);
            return response.ContentLength;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task DeleteAsync(string key, CancellationToken ct) =>
        _internal.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _options.Bucket, Key = key }, ct);

    public async Task PutAsync(string key, string contentType, byte[] content, CancellationToken ct)
    {
        using var stream = new MemoryStream(content, writable: false);
        await _internal.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = key,
            InputStream = stream,
            ContentType = contentType,
        }, ct);
    }

    public void Dispose()
    {
        _internal.Dispose();
        _public.Dispose();
    }
}

/// <summary>Arranque: asegura el bucket con unos reintentos por si el almacenamiento aún no está listo.</summary>
public sealed class StorageInitializer(IObjectStorage storage, IOptions<S3Options> options, ILogger<StorageInitializer> logger)
    : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        if (!options.Value.EnsureBucket) return;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await storage.EnsureReadyAsync(ct);
                return;
            }
            catch (Exception ex) when (attempt < 5 && ex is not OperationCanceledException)
            {
                logger.LogWarning("Almacenamiento S3 no disponible (intento {Attempt}): {Error}", attempt, ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
