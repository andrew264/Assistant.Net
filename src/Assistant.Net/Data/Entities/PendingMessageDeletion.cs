namespace Assistant.Net.Data.Entities;

public class PendingMessageDeletion
{
    public ulong MessageId { get; set; }
    public ulong ChannelId { get; set; }
    public ulong? WebhookId { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public int FailedAttempts { get; set; }
    public Guid? ClaimId { get; set; }
}