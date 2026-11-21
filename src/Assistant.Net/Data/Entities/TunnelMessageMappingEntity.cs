using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Assistant.Net.Data.Entities;

[Table("TunnelMessageMappings")]
public class TunnelMessageMappingEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public int TunnelId { get; set; }

    [ForeignKey(nameof(TunnelId))] public TunnelEntity Tunnel { get; set; } = null!;

    public ulong OriginMessageId { get; set; }

    public ulong GuildId { get; set; }

    public ulong ChannelId { get; set; }

    public ulong MessageId { get; set; }

    public bool IsOrigin { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}