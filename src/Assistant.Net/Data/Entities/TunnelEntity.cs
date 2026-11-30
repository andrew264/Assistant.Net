using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Assistant.Net.Data.Enums;

namespace Assistant.Net.Data.Entities;

[Table("Tunnels")]
public class TunnelEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    [MaxLength(100)]
    public string? Name
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public bool IsEnabled { get; set; } = true;

    public bool SyncBotMessages { get; set; }

    public ulong CreatedByUserId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<TunnelEndpoint> Endpoints { get; set; } = [];
}

[ComplexType]
public class TunnelEndpoint
{
    public ulong GuildId { get; set; }
    public ulong ChannelId { get; set; }
    public ulong? ParentChannelId { get; set; }
    public TunnelEndpointMode Mode { get; set; } = TunnelEndpointMode.TwoWay;
    public bool IsEnabled { get; set; } = true;

    public string? DisabledReason
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value) ? null : value.Length > 200 ? value[..200] : value;
    }

    public ulong AddedByUserId { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
}