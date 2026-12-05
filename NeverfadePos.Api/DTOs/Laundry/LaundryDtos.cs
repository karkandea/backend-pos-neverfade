using System.ComponentModel.DataAnnotations;

namespace NeverfadePos.Api.DTOs.Laundry;

public sealed class LaundryWorkOrderDto
{
    public LaundryPlanSnapshot? ServicePlan { get; set; }
    public List<LaundryBagDto> Bags { get; set; } = [];
    public bool RequiresQualityCheck { get; set; }
    public LaundryDeposit? Deposit { get; set; }
    public LaundrySettlementAttempt? FullPayment { get; set; }
    public bool FullPaymentEnabled { get; set; }
    public LaundryPickupReceipt? Pickup { get; set; }
    public bool RequiresPickupVerification { get; set; }
    public decimal OutstandingBalance { get; set; }
    public LaundryQualityCheck? QualityCheck { get; set; }
    public Guid Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string CustomerPhone { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string PaymentStatus { get; set; } = string.Empty;
    public Guid? TransactionId { get; set; }
    public decimal Total { get; set; }
    public string Notes { get; set; } = string.Empty;
    public string? CancellationReason { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime PromisedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<LaundryWorkOrderItemDto> Items { get; set; } = new();
    public List<LaundryWorkOrderStatusHistoryDto> StatusHistory { get; set; } = new();
}

public sealed class LaundryWorkOrderItemDto
{
    public string? IntakeCondition { get; set; }
    public bool IsPackageFee { get; set; }
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string Nama { get; set; } = string.Empty;
    public string ProductType { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public int QuantityPrecision { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Subtotal { get; set; }
}

public sealed class LaundryWorkOrderStatusHistoryDto
{
    public Guid Id { get; set; }
    public string FromStatus { get; set; } = string.Empty;
    public string ToStatus { get; set; } = string.Empty;
    public string ActorName { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTime At { get; set; }
}

public sealed class CreateLaundryWorkOrderRequestDto
{
    public Guid? RequestId { get; set; }
    [Range(1,20)] public int? BagCount { get; set; }
    public decimal? ExpectedFee { get; set; }
    public int? ServiceDays { get; set; }
    public string? CalendarVersion { get; set; }
    public Guid CustomerId { get; set; }

    [MinLength(1)]
    public List<CreateLaundryWorkOrderItemRequestDto> Items { get; set; } = new();

    public DateTime PromisedAt { get; set; }

    [MaxLength(1000)]
    public string Notes { get; set; } = string.Empty;
}

public sealed class CreateLaundryWorkOrderItemRequestDto
{
    [MaxLength(500)] public string? IntakeCondition { get; set; }
    public Guid ProductId { get; set; }

    [Range(0.001, double.MaxValue)]
    public decimal Quantity { get; set; }
}

public sealed class UpdateLaundryWorkOrderStatusRequestDto
{
    public LaundryQualityRequest? Quality { get; set; }
    public LaundryPickupRequest? Pickup { get; set; }
    [Required]
    [MaxLength(20)]
    public string Status { get; set; } = string.Empty;

    [MaxLength(500)]
    public string Reason { get; set; } = string.Empty;
}

public sealed class CompleteLaundryPaymentRequestDto
{
    public Guid TransactionId { get; set; }
}

public sealed record LaundryBagDto(string Code, int Number, string? Rack = null);
public sealed record LaundryRackRequest(string? ExpectedRack, string Rack, Guid RequestId);

public sealed record LaundryQualityRequest(Guid RequestId, int ExpectedRevision, string Result, string? Reason);
public sealed record LaundryQualityCheck(int Revision, string Result, string Reason, DateTime CheckedAt, string CheckedBy);

public sealed record LaundryDeposit(Guid RequestId, Guid ActorId, Guid ShiftId, decimal Amount,
    DateTime PreparedAt, DateTime? ConfirmedAt = null, Guid? CashMovementId = null, LaundrySettlementAttempt? Settlement = null, LaundryDepositRefund? Refund = null);
public sealed record PrepareLaundryDeposit(Guid RequestId, decimal Amount);
public sealed record ResolveLaundryDeposit(Guid RequestId, bool CashReceived, string? Reason);

public sealed record LaundrySettlementAttempt(Guid RequestId, Guid ActorId, Guid ShiftId, decimal Cash,
    DateTime PreparedAt, Guid? TransactionId = null, DateTime? ConfirmedAt = null);
public sealed record PrepareLaundrySettlement(Guid RequestId, decimal Cash);

public sealed record LaundryPickupRequest(Guid RequestId, string CollectorName, string Relationship,
    string ProofReference, List<string> BagCodes, bool PhysicallyVerified);
public sealed record LaundryPickupReceipt(Guid RequestId, Guid ActorId, string ActorName, string CollectorName,
    string Relationship, string ProofType, List<string> BagCodes, Guid TransactionId, DateTime At);

public sealed record LaundryDepositRefund(Guid RequestId, Guid ActorId, Guid ShiftId, decimal Amount,
    string Reason, DateTime PreparedAt, DateTime? ConfirmedAt = null, Guid? CashMovementId = null);
public sealed record PrepareLaundryRefund(Guid RequestId, decimal Amount, string Reason);
public sealed record ResolveLaundryRefund(Guid RequestId, bool CashReturned, string? Reason);
