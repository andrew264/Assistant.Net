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

    public ulong SourceChannelId { get; set; }

    public ulong SourceMessageId { get; set; }

    public ulong TargetChannelId { get; set; }

    public ulong TargetMessageId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}