using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Sales;
using NeverfadePos.Api.Services.WhatsApp;

namespace NeverfadePos.Api.Controllers;

[ApiController]
[Authorize(Roles = "owner,admin")]
[RequireOutletScope]
[Route("api/whatsapp/outbox")]
public sealed class WhatsAppOutboxController(AppDbContext db, CurrentUser actor,
    IOutletExecutionContext outlet, IConfiguration config) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var rows = await db.NotificationOutbox.AsNoTracking().Where(x => x.OutletId == outlet.OutletId)
            .OrderByDescending(x => x.CreatedAt).Take(100)
            .Select(x => new { x.Id, x.EventId, x.Template, x.Recipient, x.State, x.Attempts,
                x.ErrorCode, x.CreatedAt, x.UpdatedAt, x.NextAttemptAt, x.ProviderMessageId }).ToListAsync(ct);
        return Ok(rows.Select(x => new { x.Id, x.EventId, x.Template, phoneMasked = WhatsAppPhone.Mask(x.Recipient),
            x.State, x.Attempts, x.ErrorCode, x.CreatedAt, x.UpdatedAt, x.NextAttemptAt,
            providerAccepted = x.ProviderMessageId != null }));
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var tenantId = actor.TenantId ?? throw new UnauthorizedAccessException();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, ct);
        var row = await db.NotificationOutbox.SingleOrDefaultAsync(x => x.Id == id && x.OutletId == outlet.OutletId, ct)
            ?? throw new TenantApiException(404, "OUTBOX_NOT_FOUND", "Pesan tidak ditemukan di outlet ini.");
        if (row.State == "failed" && row.ErrorCode == "CANCELLED_BY_ADMIN") return Ok(new { row.Id, row.State });
        if (row.State is not ("queued" or "retry") || row.ProviderMessageId != null)
            throw new TenantApiException(409, "OUTBOX_CANCEL_UNSAFE", "Pesan sudah diproses atau tidak dapat dibatalkan.");
        row.State = "failed"; row.ErrorCode = "CANCELLED_BY_ADMIN"; row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(new { row.Id, row.State });
    }

    [HttpPost("{id:guid}/retry")]
    public async Task<IActionResult> Retry(Guid id, CancellationToken ct)
    {
        var tenantId = actor.TenantId ?? throw new UnauthorizedAccessException();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, ct);
        var row = await db.NotificationOutbox.SingleOrDefaultAsync(x => x.Id == id && x.OutletId == outlet.OutletId, ct)
            ?? throw new TenantApiException(404, "OUTBOX_NOT_FOUND", "Pesan tidak ditemukan di outlet ini.");
        if (row.State != "failed" || row.ErrorCode is not ("DEVICE_OFFLINE" or "PREFLIGHT_FAILED" or "ROUTE_UNAVAILABLE") ||
            row.ProviderMessageId != null || row.Attempts >= 10 || row.CreatedAt < DateTime.UtcNow.AddDays(-2) ||
            row.DeviceId != GowaRoute.Device(config, tenantId, row.OutletId))
            throw new TenantApiException(409, "OUTBOX_RETRY_UNSAFE", "Pesan belum aman untuk dikirim ulang; rekonsiliasi manual diperlukan.");
        row.State = "queued"; row.NextAttemptAt = DateTime.UtcNow; row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(new { row.Id, row.State });
    }
}
