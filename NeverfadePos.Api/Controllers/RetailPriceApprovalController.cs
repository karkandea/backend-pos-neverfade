using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Sales;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Sales;

namespace NeverfadePos.Api.Controllers;

[ApiController]
[Authorize(Roles = "owner")]
[RequireOutletScope]
[Route("api/retail/price-approvals")]
public sealed class RetailPriceApprovalController(AppDbContext db, CurrentUser user,
    IOutletExecutionContext outletContext) : ControllerBase
{
    public sealed class DecisionRequest
    {
        public Guid QuoteVersion { get; set; }
        [Required] public bool? Approve { get; set; }
        [Required, MaxLength(200)] public string Reason { get; set; } = "";
    }
    [HttpGet]
    public async Task<ActionResult> List(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var now = DateTime.UtcNow;
        var candidates = await db.SaleQuotes.AsNoTracking()
            .Where(q => q.OutletId == outletContext.OutletId && q.ExpiresAt > now &&
                q.Status == "quoted" && q.SnapshotJson.Contains("\"approvalRequired\":true"))
            .OrderByDescending(q => q.CreatedAt).Take(100).ToListAsync(ct);
        var result = new List<object>();
        foreach (var quote in candidates)
        {
            var dto = PriceApproval.Read(quote);
            if (!dto.ApprovalRequired) continue;
            await PriceApproval.ApplyStatusAsync(db, quote, dto, ct);
            if (dto.Status == "pending_approval") result.Add(new { requesterId = quote.CreatedByUserId, quote = dto });
        }
        return Ok(result);
    }

    [HttpPost("{quoteId:guid}/decision")]
    public async Task<ActionResult<SaleQuoteDto>> Decide(Guid quoteId, DecisionRequest request, CancellationToken ct)
    {
        if (user.TenantId is not { } tenant || user.UserId is not { } owner) throw new UnauthorizedAccessException();
        if (string.IsNullOrWhiteSpace(request.Reason)) return BadRequest(new { message = "Alasan keputusan wajib diisi." });
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, tenant, ct);
        var quote = await db.SaleQuotes.SingleOrDefaultAsync(
            q => q.Id == quoteId && q.OutletId == outletContext.OutletId, ct)
            ?? throw new TenantApiException(404, "QUOTE_NOT_FOUND", "Pengajuan tidak ditemukan.");
        var dto = PriceApproval.Read(quote);
        await PriceApproval.ApplyStatusAsync(db, quote, dto, ct);
        if (!dto.ApprovalRequired || quote.CreatedByUserId == owner || request.QuoteVersion != quote.QuoteVersion ||
            dto.Status != "pending_approval" || quote.PreparedAt != null || quote.IdempotencyKey != null)
            throw new TenantApiException(409, "PRICE_APPROVAL_NOT_PENDING", "Pengajuan tidak lagi dapat diproses.");
        if (request.Approve == true && !await db.Settings.AsNoTracking().AnyAsync(x => x.RetailPriceOverrideEnabled, ct))
            throw new TenantApiException(403, "PRICE_OVERRIDE_NOT_ALLOWED", "Fitur perubahan harga dinonaktifkan.");
        db.TenantAuditEvents.Add(PriceApproval.CreateDecision(quote, owner, request.Approve == true, request.Reason.Trim()));
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        await PriceApproval.ApplyStatusAsync(db, quote, dto, ct);
        return Ok(dto);
    }
}
