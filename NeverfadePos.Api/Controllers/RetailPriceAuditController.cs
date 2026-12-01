using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Services.Outlet;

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
                x.Id, x.TransactionId, x.TransactionItemId, x.LineKey, x.ActorUserId,
                x.ReferenceUnitPrice, x.PreviousUnitPrice, x.AdjustedUnitPrice,
                x.Reason, x.InternalNote, x.CreatedAt
            }).ToListAsync(cancellationToken);
        return Ok(records);
    }
}
