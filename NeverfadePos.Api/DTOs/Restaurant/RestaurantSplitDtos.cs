namespace NeverfadePos.Api.DTOs.Restaurant;

public sealed record RestaurantSplitAllocation(Guid ItemId, int Quantity);
public sealed record RestaurantSplitRequest(Guid RequestId, long ExpectedVersion, List<List<RestaurantSplitAllocation>> Checks);
public sealed record RestaurantSplitReset(Guid PlanId, long ExpectedVersion);
public sealed record RestaurantCheckLine(Guid ItemId, Guid ProductId, string Name, int Quantity, decimal UnitPrice, decimal Subtotal);
public sealed record RestaurantCheck(Guid Id, int Number, List<RestaurantCheckLine> Lines, decimal Subtotal, Guid? TransactionId = null, DateTime? PaidAt = null, Guid? PaidBy = null, string? TransactionNo = null);
public sealed record RestaurantSplitPlan(Guid Id, Guid RequestId, Guid CreatedBy, long ExpectedVersion,
    DateTime CreatedAt, List<RestaurantCheck> Checks, decimal Subtotal);
