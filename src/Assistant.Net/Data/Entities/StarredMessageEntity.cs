using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Assistant.Net.Data.Entities;

[Table("StarredMessages")]
public class StarredMessageEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public ulong GuildId { get; set; }

    public ulong OriginalChannelId { get; set; }

    public ulong OriginalMessageId { get; set; }

    public ulong AuthorId { get; set; }

    public ulong? StarboardMessageId { get; set; }

    public bool IsPosted { get; set; }

    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public List<ulong> VoterIds { get; set; } = [];
    public uint Version { get; set; }
    [NotMapped] public int StarCount => VoterIds.Count;
}