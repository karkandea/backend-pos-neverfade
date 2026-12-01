using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Sales;
using System.Text.Json;

namespace NeverfadePos.Api.Controllers;

[ApiController]
[Authorize(Roles = "owner,admin")]
[Route("api/retail/price-audit")]
public sealed class RetailPriceAuditController(AppDbContext db, IOutletService outletService) : ControllerBase
{
    [HttpGet("{transactionId:guid}")]
    public async Task<ActionResult> GetByTransaction(Guid transactionId,
        [FromHeader(Name = "X-Outlet-Id")] Guid? selectedOutletId,
        CancellationToken cancellationToken)
    {
        var outlet = await outletService.ResolveAsync(selectedOutletId, cancellationToken);
        var visible = await db.Transactions.AsNoTracking().AnyAsync(
            x => x.Id == transactionId && x.OutletId == outlet.Id, cancellationToken);
        if (!visible) return NotFound();
        var records = await db.PriceAdjustments.AsNoTracking()
            .Where(x => x.TransactionId == transactionId && x.TransactionItemId != null &&
                x.Transaction!.OutletId == outlet.Id)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Select(x => new {
                x.Id, x.QuoteId, x.TransactionId, x.TransactionItemId, x.LineKey, x.ActorUserId,
                actorName = x.ActorUser == null ? null : x.ActorUser.Nama,
                x.ReferenceUnitPrice, x.PreviousUnitPrice, x.AdjustedUnitPrice,
                x.Reason, x.InternalNote, x.CreatedAt
            }).ToListAsync(cancellationToken);
        var quoteIds = records.Select(x => x.QuoteId).Distinct().ToArray();
        var decisions = await db.TenantAuditEvents.AsNoTracking()
            .Where(x => quoteIds.Contains(x.Id) && x.EventType == PriceApproval.Approved)
            .Select(x => new { x.Id, x.ActorUserId, x.Metadata, x.CreatedAt, ActorName = x.ActorUser == null ? null : x.ActorUser.Nama })
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        return Ok(records.Select(x =>
        {
            decisions.TryGetValue(x.QuoteId, out var decision);
            var detail = decision?.Metadata is { } json
                ? JsonSerializer.Deserialize<PriceApproval.Decision>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)) : null;
            return new {
                x.Id, x.QuoteId, x.TransactionId, x.TransactionItemId, x.LineKey, x.ActorUserId, x.actorName,
                x.ReferenceUnitPrice, x.PreviousUnitPrice, x.AdjustedUnitPrice, x.Reason, x.InternalNote, x.CreatedAt,
                approvedByUserId = decision?.ActorUserId, approvedByName = decision?.ActorName,
                approvalReason = detail?.Reason, approvedAt = decision?.CreatedAt
            };
        }));
    }
}
