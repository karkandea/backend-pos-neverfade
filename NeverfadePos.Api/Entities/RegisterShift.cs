using NeverfadePos.Api.Common;

namespace NeverfadePos.Api.Entities;

public sealed class RegisterShift : BaseEntity
{
    public Guid OutletId { get; set; }
    public Guid CashierId { get; set; }
    public Guid OpenRequestId { get; set; }
    public decimal OpeningCash { get; set; }
    public DateTime? ClosedAt { get; set; }
    public Guid? ClosedByUserId { get; set; }
    public decimal? ExpectedCash { get; set; }
    public decimal? ActualCash { get; set; }
    public decimal? Difference { get; set; }
    public string? CloseReason { get; set; }
}
public sealed class CashMovement : BaseEntity
{
    public Guid RegisterShiftId { get; set; }
    public Guid RequestId { get; set; }
    public Guid ActorUserId { get; set; }
    public string Kind { get; set; } = "";
    public decimal Amount { get; set; }
    public string Reason { get; set; } = "";
    public Guid? TransactionId { get; set; }
    public Guid? RetailReturnId { get; set; }
}
