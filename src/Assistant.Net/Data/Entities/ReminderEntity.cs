using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Assistant.Net.Data.Entities;

[Table("Reminders")]
public class ReminderEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public ulong CreatorId { get; set; }

    public ulong? TargetUserId { get; set; }

    public ulong GuildId { get; set; }

    public ulong ChannelId { get; set; }

    [Required] [MaxLength(2000)] public string Message { get; set; } = null!;

    [MaxLength(200)]
    public string? Title
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public bool IsDm { get; set; }

    public ReminderSchedule Schedule { get; set; } = new();
}

[ComplexType]
public class ReminderSchedule
{
    public DateTime TriggerTime { get; set; }

    [MaxLength(50)]
    public string? Recurrence
    {
        get;
        set => field = value?.Equals("none", StringComparison.OrdinalIgnoreCase) ?? true
            ? null
            : value.ToLowerInvariant();
    }

    public DateTime? LastTriggered { get; set; }

    public bool IsActive { get; set; }
}