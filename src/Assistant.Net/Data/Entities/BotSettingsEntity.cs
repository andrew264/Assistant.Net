using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Assistant.Net.Data.Enums;

namespace Assistant.Net.Data.Entities;

[Table("BotSettings")]
public class BotSettingsEntity
{
    [Key] public BotSettingKey Key { get; set; }

    [Column(TypeName = "jsonb")] public string Value { get; set; } = "[]";
}