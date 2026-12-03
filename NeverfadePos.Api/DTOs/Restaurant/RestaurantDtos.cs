using System.ComponentModel.DataAnnotations;

namespace NeverfadePos.Api.DTOs.Restaurant;

public sealed class RestaurantTableDto
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Capacity { get; set; }
    public bool Active { get; set; }
    public int SortOrder { get; set; }
    public string Status { get; set; } = "available";
    public Guid? OpenOrderId { get; set; }
    public string? OpenOrderNumber { get; set; }
    public decimal OpenOrderSubtotal { get; set; }
    public int KitchenPendingItems { get; set; }
    public int? GuestCount { get; set; }
    public DateTime? OpenedAt { get; set; }
    public int KitchenReadyItems { get; set; }
}

public sealed class UpsertRestaurantTableRequestDto
{
    [Required, StringLength(30, MinimumLength = 1)]
    public string Code { get; set; } = string.Empty;

    [Required, StringLength(100, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    [Range(1, 100)]
    public int Capacity { get; set; } = 4;

    public bool Active { get; set; } = true;

    [Range(0, 10000)]
    public int SortOrder { get; set; }
}

public sealed class RestaurantOrderItemDto
{
    public string? VoidReason { get; set; }
    public string? VoidPreviousStatus { get; set; }
    public DateTime? VoidedAt { get; set; }
    public DateTime? VoidAcknowledgedAt { get; set; }

    public string KitchenStation { get; set; } = "kitchen";
    public int? DispatchRevision { get; set; }
    public List<RestaurantModifierSnapshot> Modifiers { get; set; } = [];
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string Nama { get; set; } = string.Empty;
    public decimal HargaJual { get; set; }
    public int Qty { get; set; }
    public decimal Subtotal { get; set; }
    public string Note { get; set; } = string.Empty;
    public string KitchenStatus { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? QueuedAt { get; set; }
    public DateTime? PreparingAt { get; set; }
    public DateTime? ReadyAt { get; set; }
    public DateTime? ServedAt { get; set; }
}

public sealed class RestaurantOrderDto
{
    public RestaurantSplitPlan? SplitPlan { get; set; }
    public string OrderType { get; set; } = "dine_in";
    public int? GuestCount { get; set; }
    public long Version { get; set; }
    public Guid Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public Guid? TableId { get; set; }
    public string TableCode { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public Guid? TransactionId { get; set; }
    public string? CancellationReason { get; set; }
    public DateTime OpenedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public decimal Subtotal { get; set; }
    public List<RestaurantOrderItemDto> Items { get; set; } = new();
}

public sealed class OpenRestaurantOrderRequestDto
{
    public Guid? RequestId { get; set; }
    public string OrderType { get; set; } = "dine_in";
    [Range(1, 100)] public int? GuestCount { get; set; }
    public Guid? TableId { get; set; }
}

public sealed class AddRestaurantOrderItemRequestDto
{
    [MaxLength(12)] public List<Guid> ModifierOptionIds { get; set; } = [];
    public string? ModifierCatalogVersion { get; set; }
    public Guid ProductId { get; set; }

    [Range(1, 999)]
    public int Qty { get; set; } = 1;

    [StringLength(500)]
    public string? Note { get; set; }
}

public sealed class UpdateRestaurantOrderItemRequestDto
{
    [Range(1, 999)]
    public int Qty { get; set; } = 1;

    [StringLength(500)]
    public string? Note { get; set; }
}

public sealed class UpdateKitchenStatusRequestDto
{
    [Required]
    public string Status { get; set; } = string.Empty;
}

public sealed class CancelRestaurantOrderRequestDto
{
    [Required, StringLength(500, MinimumLength = 3)]
    public string Reason { get; set; } = string.Empty;
}

public sealed class CloseRestaurantOrderRequestDto
{
    public Guid TransactionId { get; set; }
}

public sealed class KitchenQueueOrderDto
{
    public string OrderType { get; set; } = "dine_in";
    public Guid OrderId { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public Guid? TableId { get; set; }
    public string TableCode { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public DateTime OpenedAt { get; set; }
    public List<RestaurantOrderItemDto> Items { get; set; } = new();
}

public sealed class VoidRestaurantItemRequestDto
{
    [Required, StringLength(500, MinimumLength = 3)]
    public string Reason { get; set; } = string.Empty;
    [Range(1, long.MaxValue)]
    public long ExpectedVersion { get; set; }
}

public sealed class MoveRestaurantTableRequestDto
{
    public Guid SourceTableId { get; set; }
    public Guid TargetTableId { get; set; }
    [Range(1, long.MaxValue)]
    public long ExpectedVersion { get; set; }
    public Guid RequestId { get; set; }
}
