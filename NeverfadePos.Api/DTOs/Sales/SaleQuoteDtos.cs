using System.ComponentModel.DataAnnotations;

namespace NeverfadePos.Api.DTOs.Sales;

public sealed class CreateSaleQuoteRequestDto
{
    public Guid OutletId { get; set; }
    public bool RequestPriceApproval { get; set; }
    public Guid? CustomerId { get; set; }
    public string? DiscountCode { get; set; }
    [Range(0, 100)]
    public decimal DiscountPercent { get; set; }
    [MinLength(1)]
    [MaxLength(100)]
    public List<SaleQuoteLineRequestDto> Lines { get; set; } = [];
}

public sealed class SaleQuoteLineRequestDto
{
    public Guid ProductId { get; set; }
    public Guid? VariantId { get; set; }
    public Guid? PriceLevelId { get; set; }
    [MaxLength(64)] public string? LineKey { get; set; }
    public PriceAdjustmentRequestDto? PriceAdjustment { get; set; }
    public decimal Quantity { get; set; }
    [StringLength(500)]
    public string? Note { get; set; }
}

public sealed class PriceAdjustmentRequestDto
{
    [Range(0.01, double.MaxValue)] public decimal UnitPrice { get; set; }
    [Required, MaxLength(200)] public string Reason { get; set; } = string.Empty;
    [MaxLength(500)] public string? InternalNote { get; set; }
}

public sealed class SaleQuoteLineDto
{
    public string LineKey { get; set; } = string.Empty;
    public Guid ProductId { get; set; }
    public Guid? VariantId { get; set; }
    public Guid? PriceLevelId { get; set; }
    public Guid? RequestedPriceLevelId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public string PriceLevelName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal BaseUnitPrice { get; set; }
    public decimal ReferenceUnitPrice { get; set; }
    public decimal UnitPrice { get; set; }
    public string PriceSource { get; set; } = "base";
    public Guid? PriceAdjustmentId { get; set; }
    public string? PriceAdjustmentReason { get; set; }
    public string? PriceAdjustmentInternalNote { get; set; }
    public decimal Subtotal { get; set; }
    public string Note { get; set; } = string.Empty;
}

public sealed class SaleQuoteDto
{
    public Guid QuoteId { get; set; }
    public Guid QuoteVersion { get; set; }
    public Guid OutletId { get; set; }
    public Guid? CustomerId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string Status { get; set; } = "quoted";
    public bool ApprovalRequired { get; set; }
    public Guid? ApprovalActorUserId { get; set; }
    public string? ApprovalDecisionReason { get; set; }
    public bool StockReserved { get; set; }
    public List<SaleQuoteLineDto> Lines { get; set; } = [];
    public decimal Subtotal { get; set; }
    public decimal Discount { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRatePercent { get; set; }
    public decimal Tax { get; set; }
    public decimal ServiceCharge { get; set; }
    public decimal Total { get; set; }
    public string Currency { get; set; } = "IDR";
    public List<string> Warnings { get; set; } = [];
}

public sealed class SaleQuoteResponseDto
{
    public SaleQuoteDto Data { get; set; } = new();
    public SaleQuoteMetaDto Meta { get; set; } = new();
}

public sealed class SaleQuoteMetaDto
{
    public string CorrelationId { get; set; } = string.Empty;
}
