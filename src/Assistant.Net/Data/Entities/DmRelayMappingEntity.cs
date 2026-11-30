using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Assistant.Net.Data.Entities;

[Table("DmRelayMappings")]
public class DmRelayMappingEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public ulong UserId { get; set; }

    public ulong OriginalMessageId { get; set; }

    public ulong RelayMessageId { get; set; }
}