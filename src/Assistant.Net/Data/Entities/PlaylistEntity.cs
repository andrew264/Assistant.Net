using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Assistant.Net.Data.Entities;

[Table("Playlists")]
public class PlaylistEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public ulong UserId { get; set; }

    public ulong GuildId { get; set; }

    [Required] [MaxLength(100)] public string Name { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<PlaylistItemEntity> Items { get; set; } = new List<PlaylistItemEntity>();
}