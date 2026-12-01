using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Sales;
using NeverfadePos.Api.Services.WhatsApp;

namespace NeverfadePos.Api.Controllers;

public sealed record NotificationConsentRequest(string Purpose, bool Granted, string? ContactVersion);

[ApiController]
[Authorize(Roles = "owner,admin")]
[RequireOutletScope]
[Route("api/customers/{customerId:guid}/notification-consent")]
public sealed class NotificationConsentController(AppDbContext db, CurrentUser actor,
    IOutletExecutionContext outlet) : ControllerBase
{
    private Guid OutletId => outlet.OutletId ?? throw new UnauthorizedAccessException();
    private Guid TenantId => actor.TenantId ?? throw new UnauthorizedAccessException();

    [HttpGet]
    public async Task<IActionResult> Get(Guid customerId, CancellationToken ct)
    {
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == customerId, ct)
            ?? throw new TenantApiException(404, "CUSTOMER_NOT_FOUND", "Pelanggan tidak ditemukan.");
        var phone = NotificationConsent.Normalize(customer.Hp);
        var result = new List<object>();
        foreach (var purpose in new[] { NotificationConsent.Receipt, NotificationConsent.Laundry })
        {
            var row = await NotificationConsent.Latest(db, OutletId, customerId, purpose, ct);
            result.Add(new { purpose, granted = phone is not null && NotificationConsent.Matches(row, phone),
                updatedAt = row?.CreatedAt });
        }
        return Ok(new { outletId = OutletId, phoneMasked = phone is null ? null : WhatsAppPhone.Mask(phone), contactVersion = phone is null ? null : NotificationConsent.ContactHash(phone), purposes = result });
    }
    [HttpPost]
    public async Task<IActionResult> Set(Guid customerId, NotificationConsentRequest req, CancellationToken ct)
    {
        if (!NotificationConsent.ValidPurpose(req.Purpose))
            throw new TenantApiException(422, "CONSENT_PURPOSE_INVALID", "Tujuan izin tidak valid.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == customerId, ct)
            ?? throw new TenantApiException(404, "CUSTOMER_NOT_FOUND", "Pelanggan tidak ditemukan.");
        var phone = NotificationConsent.Normalize(customer.Hp);
        if (req.Granted && phone is null)
            throw new TenantApiException(422, "CONSENT_PHONE_INVALID", "Nomor WhatsApp pelanggan tidak valid.");
        if (req.Granted && req.ContactVersion != NotificationConsent.ContactHash(phone!))
            throw new TenantApiException(409, "CONSENT_CONTACT_CHANGED", "Nomor pelanggan berubah. Muat ulang dan konfirmasi izin.");
        var prior = await NotificationConsent.Latest(db, OutletId, customerId, req.Purpose, ct);
        if (phone is not null && req.Granted && NotificationConsent.Matches(prior, phone))
            return Ok(new { granted = true, purpose = req.Purpose });
        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = TenantId, ActorUserId = actor.UserId ?? throw new UnauthorizedAccessException(),
            EventType = NotificationConsent.Key(OutletId, customerId, req.Purpose),
            Metadata = JsonSerializer.Serialize(new NotificationConsent.Grant(req.Granted,
                phone is null ? "" : NotificationConsent.ContactHash(phone)))
        });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(new { granted = req.Granted, purpose = req.Purpose });
    }
}
