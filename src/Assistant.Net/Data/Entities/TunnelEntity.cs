using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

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

    [ForeignKey(nameof(CreatedByUserId))] public UserEntity CreatedByUser { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<TunnelEndpointEntity> Endpoints { get; set; } = new List<TunnelEndpointEntity>();
}