using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Laundry;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Laundry;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Sales;

namespace NeverfadePos.Api.Controllers;

[ApiController]
[Authorize(Roles = "owner,admin,kasir")]
[RequireOutletScope]
[RequireCapability(TenantCapabilities.WorkOrders)]
[Route("api/laundry/calendar")]
public sealed class LaundryCalendarController(AppDbContext db, CurrentUser actor, IOutletExecutionContext scope) : ControllerBase
{
    private Guid OutletId => scope.OutletId ?? throw new UnauthorizedAccessException();
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await LoadCalendar(db, OutletId, ct));
    [HttpGet("preview")]
    public async Task<IActionResult> Preview([FromQuery] int days, CancellationToken ct) =>
        Ok(await PricePlan(db, LaundryCalendar.Preview(await LoadCalendar(db, OutletId, ct), days, DateTime.UtcNow), ct));

    [HttpPut]
    [Authorize(Roles = "owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Update(LaundryCalendarUpdate request, CancellationToken ct)
    {
        var tenantId = actor.TenantId ?? throw new UnauthorizedAccessException();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, ct);
        var previous = await LoadCalendar(db, OutletId, ct);
        if (request.Version != previous.Version)
            throw new TenantApiException(409, "LAUNDRY_CALENDAR_STALE", "Kalender berubah. Muat ulang.");
        var row = await db.Outlets.SingleAsync(x => x.Id == OutletId, ct);
        var policy = LaundryCalendar.Normalize(request.Policy);
        foreach (var id in policy.FeeProducts!.Values.Distinct()) await LoadFee(db, id, ct);
        row.LaundryCalendarJson = JsonSerializer.Serialize(policy);
        db.TenantAuditEvents.Add(new TenantAuditEvent { TenantId = tenantId, ActorUserId = actor.UserId,
            EventType = "LAUNDRY_CALENDAR_CHANGED", Metadata = JsonSerializer.Serialize(new {
                outletId = OutletId, previous = previous.Policy, current = row.LaundryCalendarJson }) });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(LaundryCalendar.Read(row.LaundryCalendarJson, previous.TimeZone));
    }

    internal static async Task<Product> LoadFee(AppDbContext db, Guid id, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id &&
            x.Active && x.Type == ProductTypes.Service && !x.TracksStock && x.HargaJual >= 0, ct);
        return product ?? throw new TenantApiException(422, "LAUNDRY_FEE_INVALID", "Biaya paket harus berupa layanan aktif tanpa stok.");
    }

    internal static async Task<LaundryPlanSnapshot> PricePlan(AppDbContext db, LaundryPlanSnapshot plan, CancellationToken ct)
    {
        if (plan.Policy.FeeProducts is null || !plan.Policy.FeeProducts.TryGetValue(plan.ServiceDays, out var id))
            return plan;
        var product = await LoadFee(db, id, ct);
        return plan with { FeeProductId = id, Fee = product.HargaJual, FeeName = product.Nama };
    }

    internal static async Task<LaundryCalendarView> LoadCalendar(AppDbContext db, Guid outletId, CancellationToken ct)
    {
        var row = await db.Outlets.AsNoTracking().SingleAsync(x => x.Id == outletId, ct);
        var tenantZone = await db.Tenants.AsNoTracking().Where(x=>x.Id==row.TenantId)
            .Select(x=>x.TimeZoneId).SingleAsync(ct);
        var zone = string.IsNullOrWhiteSpace(row.TimeZoneId) ?
            (string.IsNullOrWhiteSpace(tenantZone) ? "Asia/Jakarta" : tenantZone) : row.TimeZoneId;
        return LaundryCalendar.Read(row.LaundryCalendarJson, zone);
    }
}
