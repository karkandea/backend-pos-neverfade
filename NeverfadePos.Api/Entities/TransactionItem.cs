using NeverfadePos.Api.Common;

namespace NeverfadePos.Api.Entities;

public class TransactionItem : BaseEntity
{
    public Guid TransactionId { get; set; }

    public Guid ProductId { get; set; }

    public string Nama { get; set; } = string.Empty;

    public decimal HargaJual { get; set; }

    public Guid? ProductVariantId { get; set; }

    public string VariantSku { get; set; } = string.Empty;

    public string VariantLabel { get; set; } = string.Empty;

    public decimal BasePrice { get; set; }

    // Immutable at sale write; null means historical or missing cost data.
    public decimal? CostUnitSnapshot { get; set; }

    public Guid? PriceLevelId { get; set; }

    public string PriceLevelName { get; set; } = string.Empty;

    public string LineKey { get; set; } = string.Empty;
    public decimal ReferenceUnitPrice { get; set; }
    public string PriceSource { get; set; } = "legacy";

    public int Qty { get; set; }

    public decimal Quantity { get; set; }

    public string ProductType { get; set; } = ProductTypes.Goods;

    public bool TracksStock { get; set; } = true;

    public int QuantityPrecision { get; set; }

    public string Unit { get; set; } = string.Empty;

    public decimal Subtotal { get; set; }

    public string Note { get; set; } = string.Empty;

    public Tenant? Tenant { get; set; }

    public Transaction? Transaction { get; set; }

    public Product? Product { get; set; }
}
