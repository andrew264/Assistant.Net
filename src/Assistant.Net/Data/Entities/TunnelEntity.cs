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

    public ulong ChannelAId { get; set; }

    public ulong GuildAId { get; set; }

    [ForeignKey(nameof(GuildAId))] public GuildEntity GuildA { get; set; } = null!;

    public ulong ChannelBId { get; set; }

    public ulong GuildBId { get; set; }

    [ForeignKey(nameof(GuildBId))] public GuildEntity GuildB { get; set; } = null!;

    public TunnelDirection Direction { get; set; } = TunnelDirection.TwoWay;

    public bool IsEnabled { get; set; } = true;

    public bool SyncBotMessages { get; set; }

    public ulong CreatedByUserId { get; set; }

    [ForeignKey(nameof(CreatedByUserId))] public UserEntity CreatedByUser { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}