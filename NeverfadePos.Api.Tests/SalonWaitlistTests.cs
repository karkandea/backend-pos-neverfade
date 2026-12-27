using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Controllers;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Salon;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed class SalonWaitlistTests
{
    private sealed class TenantScope(Guid id):ITenantExecutionContext
    {
        public TenantExecutionMode Mode=>TenantExecutionMode.AuthenticatedTenant;
        public Guid? TargetTenantId=>id;
        public string? OperationName=>null;
        public bool HasTargetTenant=>true;
    }

    [Fact]
    public async Task JoinReplayDuplicateCancelAndOutletIsolation()
    {
        var tenant=Guid.NewGuid();
        var actor=Guid.NewGuid();
        var outlet=new Outlet{TenantId=tenant,TimeZoneId="Asia/Jakarta"};
        var other=new Outlet{TenantId=tenant,TimeZoneId="Asia/Jakarta"};
        var product=new Product{TenantId=tenant,Nama="Haircut",Type=ProductTypes.Service,TracksStock=false,HargaJual=50000};
        var customer=new Customer{TenantId=tenant,Nama="Fixture"};
        outlet.SalonConfigurationJson=JsonSerializer.Serialize(new SalonConfiguration([new(product.Id,30,0,[])],[]));
        other.SalonConfigurationJson=outlet.SalonConfigurationJson;
        var scope=new OutletExecutionContext();
        await using var db=new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,new TenantScope(tenant),scope);
        db.AddRange(outlet,other,product,customer);
        await db.SaveChangesAsync();
        var accessor=new HttpContextAccessor{HttpContext=new DefaultHttpContext{User=new ClaimsPrincipal(
            new ClaimsIdentity([new Claim("tenant_id",tenant.ToString()),new Claim(ClaimTypes.NameIdentifier,actor.ToString())],"fixture"))}};
        var controller=new SalonAppointmentsController(db,new CurrentUser(accessor),scope);
        var request=new JoinSalonWaitlist(Guid.NewGuid(),product.Id,customer.Id);
        Guid entryId;
        using(scope.Begin(outlet.Id))
        {
            Assert.IsType<OkObjectResult>(await controller.JoinWaitlist(request,default));
            Assert.IsType<OkObjectResult>(await controller.JoinWaitlist(request,default));
            var entry=await db.SalonWaitlist.SingleAsync();
            entryId=entry.Id;
            var duplicate=await Assert.ThrowsAsync<TenantApiException>(()=>controller.JoinWaitlist(request with {RequestId=Guid.NewGuid()},default));
            Assert.Equal("SALON_WAITLIST_DUPLICATE",duplicate.Code);
        }
        using(scope.Begin(other.Id))
        {
            var denied=await Assert.ThrowsAsync<TenantApiException>(()=>controller.CancelWaitlist(entryId,default));
            Assert.Equal(404,denied.StatusCode);
        }
        using(scope.Begin(outlet.Id))
        {
            await controller.CancelWaitlist(entryId,default);
            await controller.CancelWaitlist(entryId,default);
            Assert.Equal("cancelled",(await db.SalonWaitlist.SingleAsync()).Status);
            Assert.IsType<OkObjectResult>(await controller.JoinWaitlist(request with {RequestId=Guid.NewGuid()},default));
            Assert.Equal(2,await db.SalonWaitlist.CountAsync());
            Assert.Equal(1,await db.TenantAuditEvents.CountAsync(x=>x.EventType=="SALON_WAITLIST_CANCELLED"));
        }
    }
}
