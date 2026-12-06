namespace Nexora.Api.Attachments;

public enum AttachmentStatus
{
    Pending = 0,
    Attached = 1,
}

public class Attachment
{
    public Guid Id { get; set; }
    public Guid ChannelId { get; set; }
    public Guid UploaderId { get; set; }
    public Guid? MessageId { get; set; }

    /// <summary>Clave del objeto en S3. La genera el servidor; nunca se deriva del nombre del archivo.</summary>
    public string ObjectKey { get; set; } = string.Empty;

    /// <summary>Nombre saneado, solo para mostrar.</summary>
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long Size { get; set; }
    public AttachmentStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Objeto de S3 que hay que borrar (mensaje, canal o servidor eliminados; subida abandonada).</summary>
public class ObjectDeletion
{
    public string ObjectKey { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}
