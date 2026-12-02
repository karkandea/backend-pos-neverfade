using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Sales;

namespace NeverfadePos.Api.Controllers;

public sealed record RestaurantStationUpdate(string ExpectedStation, string Station);

[ApiController]
[Authorize(Roles = "owner,admin,kasir")]
[RequireOutletScope]
[RequireCapability(TenantCapabilities.TableOrders)]
[Route("api/restaurant/stations")]
public sealed class RestaurantStationsController(AppDbContext db, CurrentUser actor) : ControllerBase
{
    [HttpGet("{productId:guid}")]
    public async Task<IActionResult> Get(Guid productId, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == productId && x.Active, ct)
            ?? throw new KeyNotFoundException("Menu tidak ditemukan.");
        return Ok(new { station = product.RestaurantStation ?? "kitchen" });
    }

    [HttpPut("{productId:guid}")]
    [Authorize(Roles = "owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Put(Guid productId, RestaurantStationUpdate request, CancellationToken ct)
    {
        if (request.Station is not ("kitchen" or "bar") || request.ExpectedStation is not ("kitchen" or "bar"))
            throw new TenantApiException(422, "RESTAURANT_STATION_INVALID", "Pilih Kitchen atau Bar.");
        var tenantId = actor.TenantId ?? throw new UnauthorizedAccessException();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, ct);
        var product = await db.Products.SingleOrDefaultAsync(x => x.Id == productId && x.Active, ct)
            ?? throw new KeyNotFoundException("Menu tidak ditemukan.");
        var previous = product.RestaurantStation ?? "kitchen";
        if (previous == request.Station) return Ok(new { station = previous });
        if (previous != request.ExpectedStation)
            throw new TenantApiException(409, "RESTAURANT_STATION_STALE", "Station menu berubah. Muat ulang.");
        product.RestaurantStation = request.Station;
        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId, ActorUserId = actor.UserId,
            EventType = "RESTAURANT_STATION_CHANGED",
            Metadata = JsonSerializer.Serialize(new { productId, previous, station = request.Station })
        });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(new { station = request.Station });
    }
}
