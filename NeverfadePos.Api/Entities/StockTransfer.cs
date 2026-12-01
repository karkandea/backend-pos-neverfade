using NeverfadePos.Api.Common;

namespace NeverfadePos.Api.Entities;

public sealed class StockTransfer : BaseEntity
{
    public Guid RequestId { get; set; }
    public Guid SourceOutletId { get; set; }
    public Guid DestinationOutletId { get; set; }
    public Guid SentByUserId { get; set; }
    public Guid? ReceivedByUserId { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public string Status { get; set; } = "in_transit";
    public string Reason { get; set; } = "";
    public string? DiscrepancyReason { get; set; }
    public List<StockTransferLine> Lines { get; set; } = [];
}

public sealed class StockTransferLine : BaseEntity
{
    public Guid StockTransferId { get; set; }
    public Guid ProductId { get; set; }
    public Guid? ProductVariantId { get; set; }
    public string Sku { get; set; } = "";
    public string Label { get; set; } = "";
    public int SentQuantity { get; set; }
    public int? ReceivedQuantity { get; set; }
}
