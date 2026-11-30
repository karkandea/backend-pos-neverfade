using NeverfadePos.Api.Common;

namespace NeverfadePos.Api.Entities;

/// <summary>Append-only audit record for a privileged per-line price override.</summary>
public sealed class PriceAdjustment : BaseEntity
{
    public Guid QuoteId { get; set; }
    public string LineKey { get; set; } = string.Empty;
    public Guid QuoteVersion { get; set; }
    public Guid ActorUserId { get; set; }
    public Guid? TransactionId { get; set; }
    public Guid? TransactionItemId { get; set; }
    public decimal ReferenceUnitPrice { get; set; }
    public decimal PreviousUnitPrice { get; set; }
    public decimal AdjustedUnitPrice { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string InternalNote { get; set; } = string.Empty;

    public Tenant? Tenant { get; set; }
    public SaleQuote? Quote { get; set; }
    public User? ActorUser { get; set; }
    public Transaction? Transaction { get; set; }
    public TransactionItem? TransactionItem { get; set; }
}
