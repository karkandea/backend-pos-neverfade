using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
namespace NeverfadePos.Api.Controllers;

[ApiController]
[Authorize(Roles="owner,admin")]
[RequireOutletScope]
[RequireCapability(TenantCapabilities.Appointments)]
[Route("api/salon/commissions")]
public sealed class SalonCommissionsController(AppDbContext db,CurrentUser actor,IOutletExecutionContext scope):ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] DateOnly from,[FromQuery] DateOnly to,CancellationToken ct)
    {
        var tenantId=actor.TenantId??throw new UnauthorizedAccessException();
        var outletId=scope.OutletId??throw new UnauthorizedAccessException();
        if(from==default||to==default||to<from||to.DayNumber-from.DayNumber>92||to==DateOnly.MaxValue)
            throw new TenantApiException(422,"SALON_COMMISSION_DATE_INVALID","Pilih periode maksimal 93 hari.");
        var zone=TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows()?"SE Asia Standard Time":"Asia/Jakarta");
        var start=TimeZoneInfo.ConvertTimeToUtc(from.ToDateTime(TimeOnly.MinValue),zone);
        var end=TimeZoneInfo.ConvertTimeToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue),zone);
        var rows=await (from a in db.SalonAppointments.AsNoTracking()
            join t in db.Transactions.AsNoTracking() on a.TransactionId equals (Guid?)t.Id
            where a.TenantId==tenantId&&a.OutletId==outletId&&a.Status=="completed"&&
                t.TenantId==tenantId&&t.OutletId==outletId&&t.Status==TransactionStatuses.Paid&&
                t.FinalizedAt>=start&&t.FinalizedAt<end
            select new {a.StaffId,a.StaffName,a.CommissionAmount,a.CommissionPercentSnapshot,t.Total}).ToListAsync(ct);
        var staff=rows.GroupBy(x=>x.StaffId).Select(g=>new {
            staffId=g.Key,staffName=g.Select(x=>x.StaffName).OrderBy(x=>x).First(),
            paidServices=g.Count(),paidRevenue=g.Sum(x=>x.Total),
            commission=g.Sum(x=>x.CommissionAmount??0m),
            missingRate=g.Count(x=>x.CommissionPercentSnapshot==null||x.CommissionAmount==null)
        }).OrderBy(x=>x.staffName).ThenBy(x=>x.staffId).ToArray();
        return Ok(new {from,to,timeZone="Asia/Jakarta",paidServices=rows.Count,
            paidRevenue=rows.Sum(x=>x.Total),commission=rows.Sum(x=>x.CommissionAmount??0m),
            missingRate=rows.Count(x=>x.CommissionPercentSnapshot==null||x.CommissionAmount==null),staff});
    }
}
