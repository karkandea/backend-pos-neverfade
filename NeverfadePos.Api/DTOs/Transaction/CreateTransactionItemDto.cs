using System.ComponentModel.DataAnnotations;

namespace NeverfadePos.Api.DTOs.Transaction;

public sealed class CreateTransactionItemDto
{
    public Guid Id { get; set; }
    public Guid? RestaurantOrderItemId { get; set; }

    [Required]
    [MaxLength(200)]
    public string Nama { get; set; } = string.Empty;

    [Range(0, double.MaxValue)]
    public decimal HargaJual { get; set; }

    public Guid? ProductVariantId { get; set; }

    public Guid? PriceLevelId { get; set; }

    [Range(1, int.MaxValue)]
    public int Qty { get; set; }

    [Range(0.001, double.MaxValue)]
    public decimal? Quantity { get; set; }

    [Range(0, double.MaxValue)]
    public decimal Subtotal { get; set; }

    [StringLength(500)]
    public string? Note { get; set; }

    // Internal metadata set only by the server's immutable quote snapshot.
    internal string? LineKey { get; set; }
    internal decimal? ReferenceUnitPrice { get; set; }
    internal string? PriceSource { get; set; }
    internal Guid? PriceAdjustmentId { get; set; }
}
