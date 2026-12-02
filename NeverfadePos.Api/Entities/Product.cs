using NeverfadePos.Api.Common;

namespace NeverfadePos.Api.Entities;

public class Product : BaseEntity
{
    public string Kode { get; set; } = string.Empty;

    public string Barcode { get; set; } = string.Empty;

    public string Nama { get; set; } = string.Empty;

    public bool Active { get; set; } = true;

    public string Kategori { get; set; } = string.Empty;

    public decimal HargaModal { get; set; }

    public decimal HargaJual { get; set; }

    public int Stok { get; set; }

    public string Supplier { get; set; } = string.Empty;

    public string Satuan { get; set; } = string.Empty;

    public string Deskripsi { get; set; } = string.Empty;
    public string? RestaurantModifiersJson { get; set; }
    public string? RestaurantStation { get; set; }

    public string Type { get; set; } = ProductTypes.Goods;

    public bool TracksStock { get; set; } = true;

    public int QuantityPrecision { get; set; }

    public Tenant? Tenant { get; set; }

    public ICollection<StockHistory> StockHistories { get; set; } = new List<StockHistory>();

    public ICollection<TransactionItem> TransactionItems { get; set; } = new List<TransactionItem>();

    public ICollection<ProductVariant> Variants { get; set; } = new List<ProductVariant>();

    public ICollection<ProductPrice> Prices { get; set; } = new List<ProductPrice>();
}
