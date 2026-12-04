namespace NeverfadePos.Api.DTOs.Restaurant;

public sealed record RestaurantSplitAllocation(Guid ItemId, int Quantity);
public sealed record RestaurantSplitRequest(Guid RequestId, long ExpectedVersion, List<List<RestaurantSplitAllocation>> Checks, decimal DiscountRate = 0m, decimal? ExpectedTaxRate = null);
public sealed record RestaurantSplitReset(Guid PlanId, long ExpectedVersion);
public sealed record RestaurantCheckLine(Guid ItemId, Guid ProductId, string Name, int Quantity, decimal UnitPrice, decimal Subtotal);
public sealed record RestaurantCheck(Guid Id, int Number, List<RestaurantCheckLine> Lines, decimal Subtotal, Guid? TransactionId = null, DateTime? PaidAt = null, Guid? PaidBy = null, string? TransactionNo = null, decimal DiscountAmount = 0m, decimal TaxAmount = 0m, decimal? Total = null, RestaurantCashAttempt? CashAttempt = null);
public sealed record RestaurantSplitPlan(Guid Id, Guid RequestId, Guid CreatedBy, long ExpectedVersion,
    DateTime CreatedAt, List<RestaurantCheck> Checks, decimal Subtotal, decimal DiscountRate = 0m, decimal? TaxRate = null,
    decimal DiscountAmount = 0m, decimal TaxAmount = 0m, decimal? Total = null, decimal? ExpectedTaxRate = null);

public sealed record RestaurantCashAttempt(Guid Id, Guid ActorId, Guid? ShiftId, decimal Cash, DateTime PreparedAt);
public sealed record PrepareRestaurantCheck(Guid PlanId, Guid AttemptId, long ExpectedVersion, decimal Cash);
public sealed record AbandonRestaurantCheck(Guid PlanId, Guid AttemptId, string Reason);
