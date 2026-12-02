using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Restaurant;
using NeverfadePos.Api.Services.Restaurant;
using NeverfadePos.Api.Services.Sales;

namespace NeverfadePos.Api.Controllers;

[ApiController]
[Authorize(Roles = "owner,admin,kasir")]
[RequireOutletScope]
[RequireCapability(TenantCapabilities.TableOrders)]
[Route("api/restaurant/modifiers")]
public sealed class RestaurantModifiersController(AppDbContext db, CurrentUser actor) : ControllerBase
{
    [HttpGet("{productId:guid}")]
    public async Task<IActionResult> Get(Guid productId, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == productId && x.Active, ct)
            ?? throw new KeyNotFoundException("Menu tidak ditemukan.");
        return Ok(RestaurantModifiers.Read(product.RestaurantModifiersJson));
    }

    [HttpPut("{productId:guid}")]
    [Authorize(Roles = "owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Put(Guid productId, RestaurantModifierUpdate request, CancellationToken ct)
    {
        var tenantId = actor.TenantId ?? throw new UnauthorizedAccessException();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, ct);
        var product = await db.Products.SingleOrDefaultAsync(x => x.Id == productId && x.Active, ct)
            ?? throw new KeyNotFoundException("Menu tidak ditemukan.");
        if (RestaurantModifiers.Read(product.RestaurantModifiersJson).Version != request.Version)
            throw new TenantApiException(409, "RESTAURANT_MODIFIER_STALE", "Konfigurasi menu berubah. Muat ulang.");
        product.RestaurantModifiersJson = RestaurantModifiers.Normalize(request.Groups);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(RestaurantModifiers.Read(product.RestaurantModifiersJson));
    }
}
