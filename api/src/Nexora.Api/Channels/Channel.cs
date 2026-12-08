namespace Nexora.Api.Channels;

public enum ChannelType
{
    Text = 0,
    Voice = 1,
}

public class Channel
{
    public Guid Id { get; set; }
    public Guid ServerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public ChannelType Type { get; set; }
    public int Position { get; set; }
    /// <summary>Solo canales de voz: el cliente cifra los medios con una contraseña compartida que el servidor nunca conoce.</summary>
    public bool E2ee { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
