using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Assistant.Net.Data.Entities;

[Table("Users")]
public class UserEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public ulong Id { get; set; }

    [MaxLength(4000)] public string? About { get; set; }

    public DateTime? LastSeen { get; set; }
    public ulong? DmRelayChannelId { get; set; }
}