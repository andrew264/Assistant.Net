using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Assistant.Net.Data.Enums;

namespace Assistant.Net.Data.Entities;

[Table("Guilds")]
public class GuildEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public ulong Id { get; set; }

    public GuildMusicSettings Music { get; set; } = new();
    public StarboardSettings Starboard { get; set; } = new();
    public GuildLoggingSettings Logging { get; set; } = new();
    public uint Version { get; set; }
}

[ComplexType]
public class GuildMusicSettings
{
    public float? Volume
    {
        get;
        set => field = value.HasValue ? Math.Clamp(value.Value, 0.0f, 2.0f) : null;
    }
}

[ComplexType]
public class StarboardSettings
{
    public bool IsEnabled { get; set; }
    public ulong? ChannelId { get; set; }

    public string StarEmoji
    {
        get;
        set => field = value.Trim();
    } = "⭐";

    public int Threshold
    {
        get;
        set => field = Math.Max(1, value);
    } = 3;

    public bool AllowSelfStar { get; set; }
    public bool AllowBotMessages { get; set; }
    public bool IgnoreNsfwChannels { get; set; } = true;
    public bool DeleteIfUnStarred { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

[ComplexType]
public class GuildLoggingSettings
{
    public LogChannelConfig Message { get; set; } = new();
    public LogChannelConfig User { get; set; } = new();
    public LogChannelConfig Voice { get; set; } = new();
    public LogChannelConfig Presence { get; set; } = new();

    public LogChannelConfig Get(LogType logType) => logType switch
    {
        LogType.Message => Message, LogType.User => User, LogType.Voice => Voice,
        LogType.Presence => Presence,
        _ => throw new ArgumentOutOfRangeException(nameof(logType), logType, null)
    };
}

[ComplexType]
public class LogChannelConfig
{
    public bool IsEnabled { get; set; }
    public ulong? ChannelId { get; set; }
    public int DeleteDelayMs { get; set; } = 24 * 60 * 60 * 1000;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}