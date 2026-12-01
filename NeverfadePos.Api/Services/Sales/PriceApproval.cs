using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Sales;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Services.Sales;

public static class PriceApproval
{
    public const string Approved = "retail.price.approved";
    public const string Rejected = "retail.price.rejected";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public sealed record Decision(Guid QuoteVersion, Guid RequesterId, string Reason);

    public static SaleQuoteDto Read(SaleQuote quote) =>
        JsonSerializer.Deserialize<SaleQuoteDto>(quote.SnapshotJson, JsonOptions)
            ?? throw new InvalidOperationException("Stored quote snapshot invalid.");

    public static async Task ApplyStatusAsync(AppDbContext db, SaleQuote quote, SaleQuoteDto dto, CancellationToken ct)
    {
        if (!dto.ApprovalRequired) return;
        var decision = await db.TenantAuditEvents.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == quote.Id && (x.EventType == Approved || x.EventType == Rejected), ct);
        Decision? detail = decision?.Metadata is { } json ? JsonSerializer.Deserialize<Decision>(json, JsonOptions) : null;
        var valid = detail is not null && detail.QuoteVersion == quote.QuoteVersion &&
            detail.RequesterId == quote.CreatedByUserId && decision!.ActorUserId.HasValue &&
            decision.ActorUserId != quote.CreatedByUserId;
        if (valid)
        {
            dto.ApprovalActorUserId = decision!.ActorUserId;
            dto.ApprovalDecisionReason = detail!.Reason;
        }
        if (quote.Status == "consumed" || quote.Status == "abandoned") { dto.Status = quote.Status; return; }
        if (valid && decision!.EventType == Rejected) { dto.Status = "rejected"; return; }
        dto.Status = quote.ExpiresAt <= DateTime.UtcNow ? "expired" :
            valid && decision!.EventType == Approved ? "quoted" : "pending_approval";
    }

    public static async Task RequireApprovedAsync(AppDbContext db, SaleQuote quote, SaleQuoteDto dto,
        Guid actor, CancellationToken ct)
    {
        if (quote.CreatedByUserId != actor)
            throw new TenantApiException(403, "QUOTE_ACTOR_MISMATCH", "Quote hanya dapat digunakan oleh pembuatnya.");
        if (!dto.ApprovalRequired) return;
        await ApplyStatusAsync(db, quote, dto, ct);
        if (dto.Status != "quoted" || !dto.ApprovalActorUserId.HasValue)
            throw new TenantApiException(409, "PRICE_APPROVAL_REQUIRED", "Harga khusus belum disetujui owner atau sudah kedaluwarsa.");
        if (!await db.Settings.AsNoTracking().AnyAsync(x => x.RetailPriceOverrideEnabled, ct))
            throw new TenantApiException(403, "PRICE_OVERRIDE_NOT_ALLOWED", "Fitur perubahan harga dinonaktifkan.");
    }

    public static TenantAuditEvent CreateDecision(SaleQuote quote, Guid ownerId, bool approve, string reason) => new()
    {
        Id = quote.Id, TenantId = quote.TenantId, ActorUserId = ownerId,
        EventType = approve ? Approved : Rejected,
        Metadata = JsonSerializer.Serialize(new Decision(quote.QuoteVersion, quote.CreatedByUserId, reason), JsonOptions)
    };
}
