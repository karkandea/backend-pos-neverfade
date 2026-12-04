using System.ComponentModel.DataAnnotations;

namespace NeverfadePos.Api.DTOs.Transaction;

public sealed class CreateTransactionDto
{
    public Guid? OutletId { get; set; }
    public Guid? RestaurantOrderId { get; set; }
    public long? RestaurantOrderVersion { get; set; }
    public Guid? RestaurantCheckId { get; set; }
    public Guid? RestaurantSplitPlanId { get; set; }
    public Guid? RestaurantCashAttemptId { get; set; }

    public Guid? CustomerId { get; set; }

    [MinLength(1)]
    public List<CreateTransactionItemDto> Items { get; set; } = new();

    [Range(0, double.MaxValue)]
    public decimal Subtotal { get; set; }

    [Range(0, 100)]
    public decimal Disc { get; set; }

    [Range(0, 100)]
    public decimal Tax { get; set; }

    [Range(0, double.MaxValue)]
    public decimal DiscAmt { get; set; }

    [Range(0, double.MaxValue)]
    public decimal TaxAmt { get; set; }

    [Range(0, double.MaxValue)]
    public decimal Total { get; set; }

    [Required]
    [MaxLength(50)]
    public string MetodePembayaran { get; set; } = string.Empty;

    [Range(0, double.MaxValue)]
    public decimal Dibayar { get; set; }

    public decimal Kembalian { get; set; }

    internal Guid? SourceQuoteId { get; set; }
    internal Guid? SourceQuoteVersion { get; set; }
}
