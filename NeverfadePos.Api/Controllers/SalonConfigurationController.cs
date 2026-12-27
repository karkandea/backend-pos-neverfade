using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Salon;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Sales;
using NeverfadePos.Api.Services.Salon;

namespace NeverfadePos.Api.Controllers;
[ApiController]
[Authorize(Roles="owner,admin,kasir")]
[RequireOutletScope]
[RequireCapability(TenantCapabilities.Appointments)]
[Route("api/salon/configuration")]
public sealed class SalonConfigurationController(AppDbContext db,CurrentUser actor,IOutletExecutionContext scope):ControllerBase
{
    private Guid OutletId=>scope.OutletId??throw new UnauthorizedAccessException();
    private Guid TenantId=>actor.TenantId??throw new UnauthorizedAccessException();
    private async Task<SalonConfigurationView> View(Outlet outlet,CancellationToken ct)
    {
        var zone=outlet.TimeZoneId??await db.Tenants.Where(x=>x.Id==TenantId).Select(x=>x.TimeZoneId).SingleAsync(ct);
        var products=await db.Products.AsNoTracking().Where(x=>x.Active&&x.Type==ProductTypes.Service&&!x.TracksStock)
            .OrderBy(x=>x.Nama).Select(x=>new SalonOption(x.Id,x.Nama)).ToListAsync(ct);
        // Staff membership is explicitly selected by outlet owner/admin. No salary or contact fields.
        var staff=await db.Karyawans.AsNoTracking().Where(x=>x.Status=="aktif")
            .OrderBy(x=>x.Nama).Select(x=>new SalonOption(x.Id,x.Nama)).ToListAsync(ct);
        var config=SalonConfigurationRules.Read(outlet.SalonConfigurationJson);
        if(actor.Role is not ("owner" or "admin"))
        {
            var productIds=config.Services.Select(x=>x.ProductId).ToHashSet();
            var staffIds=config.Services.SelectMany(x=>x.StaffIds).ToHashSet();
            products=products.Where(x=>productIds.Contains(x.Id)).ToList();
            staff=staff.Where(x=>staffIds.Contains(x.Id)).ToList();
        }
        return new(SalonConfigurationRules.Version(outlet.SalonConfigurationJson,zone),zone,config,products,staff);
    }
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)=>
        Ok(await View(await db.Outlets.AsNoTracking().SingleAsync(x=>x.Id==OutletId,ct),ct));
    [HttpPut]
    [Authorize(Roles="owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Update(SalonConfigurationUpdate request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var row=await db.Outlets.SingleAsync(x=>x.Id==OutletId,ct);
        var previous=await View(row,ct);
        if(request.Version!=previous.Version)
            throw new TenantApiException(409,"SALON_CONFIG_STALE","Konfigurasi berubah. Muat ulang.");
        var config=SalonConfigurationRules.Normalize(request.Configuration,
            previous.AvailableServices.Select(x=>x.Id).ToHashSet(),previous.AvailableStaff.Select(x=>x.Id).ToHashSet());
        // Do not silently remove or reassign a physical chair with an existing future reservation.
        var live=await db.SalonAppointments.AsNoTracking().Where(x=>x.OutletId==OutletId &&
            (x.Status=="in_service" || x.Status=="booked" && x.BlockedUntilUtc>DateTime.UtcNow)).ToListAsync(ct);
        if(live.Any(x=>!config.Chairs.Any(c=>c.Id==x.ChairId && c.Active && c.Code==x.ChairCode) ||
            !config.Services.Any(p=>p.ProductId==x.ProductId && p.StaffIds.Contains(x.StaffId))))
            throw new TenantApiException(409,"SALON_CONFIG_BOOKING_CONFLICT","Ada booking aktif yang menggunakan jasa, stylist atau kursi tersebut.");
        row.SalonConfigurationJson=JsonSerializer.Serialize(config);
        db.TenantAuditEvents.Add(new TenantAuditEvent{TenantId=TenantId,ActorUserId=actor.UserId,
            EventType="SALON_CONFIGURATION_CHANGED",Metadata=JsonSerializer.Serialize(new {
                outletId=OutletId,previous=previous.Version,current=SalonConfigurationRules.Version(row.SalonConfigurationJson,previous.TimeZone),
                serviceCount=config.Services.Length,chairCount=config.Chairs.Length})});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(await View(row,ct));
    }
}
