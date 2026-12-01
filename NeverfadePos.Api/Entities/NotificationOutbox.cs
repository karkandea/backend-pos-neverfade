using NeverfadePos.Api.Common;

namespace NeverfadePos.Api.Entities;

public sealed class NotificationOutbox : BaseEntity
{
    public Guid OutletId { get; set; }
    public Guid EventId { get; set; }
    public Guid ConsentActorId { get; set; }
    public Guid? ConsentRecordId { get; set; }
    public DateTime ConsentedAt { get; set; }
    public string Template { get; set; } = "receipt_v1";
    public string Recipient { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string Message { get; set; } = "";
    public string State { get; set; } = "queued";
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? ProviderMessageId { get; set; }
    public string? ErrorCode { get; set; }
}
