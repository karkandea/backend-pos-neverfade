namespace NeverfadePos.Api.DTOs.StockHistory;

public sealed class StockHistoryDto
{
    public Guid Id { get; set; }

    public Guid? OutletId { get; set; }

    public Guid ProdukId { get; set; }

    public Guid? ProductVariantId { get; set; }
    public string VariantSku { get; set; } = string.Empty;
    public string VariantLabel { get; set; } = string.Empty;

    public string ProdukNama { get; set; } = string.Empty;

    public string Tipe { get; set; } = string.Empty;

    public int Jumlah { get; set; }

    public int StokAkhir { get; set; }

    public string Keterangan { get; set; } = string.Empty;

    public string User { get; set; } = string.Empty;

    // API field "tanggal" berasal dari CreatedAt entity.
    public DateTime Tanggal { get; set; }
}

public sealed record StockSkuDto(Guid? ProductVariantId, string Sku, string Label, int Stok);
