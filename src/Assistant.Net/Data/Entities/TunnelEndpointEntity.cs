using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Assistant.Net.Data.Enums;

namespace Assistant.Net.Data.Entities;

[Table("TunnelEndpoints")]
public class TunnelEndpointEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public int TunnelId { get; set; }

    [ForeignKey(nameof(TunnelId))] public TunnelEntity Tunnel { get; set; } = null!;

    public ulong GuildId { get; set; }

    [ForeignKey(nameof(GuildId))] public GuildEntity Guild { get; set; } = null!;

    public ulong ChannelId { get; set; }

    /// <summary>
    ///     Non-null when <see cref="ChannelId" /> is a thread; webhooks are created on the parent channel.
    /// </summary>
    public ulong? ParentChannelId { get; set; }

    public TunnelEndpointMode Mode { get; set; } = TunnelEndpointMode.TwoWay;

    public bool IsEnabled { get; set; } = true;

    [MaxLength(200)] public string? DisabledReason { get; set; }

    public ulong AddedByUserId { get; set; }

    [ForeignKey(nameof(AddedByUserId))] public UserEntity AddedByUser { get; set; } = null!;

    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
}