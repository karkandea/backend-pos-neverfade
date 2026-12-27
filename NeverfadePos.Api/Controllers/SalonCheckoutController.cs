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
[Route("api/salon/appointments/{id:guid}/checkout")]
public sealed class SalonCheckoutController(AppDbContext db,CurrentUser actor,IOutletExecutionContext scope,IConfiguration configuration):ControllerBase
{
    private Guid TenantId=>actor.TenantId??throw new UnauthorizedAccessException();
    private Guid ActorId=>actor.UserId??throw new UnauthorizedAccessException();
    private Guid OutletId=>scope.OutletId??throw new UnauthorizedAccessException();
    private static TenantApiException Conflict(string code,string message)=>new(409,code,message);
    private async Task<SalonAppointment> Load(Guid id,CancellationToken ct)=>await db.SalonAppointments
        .SingleOrDefaultAsync(x=>x.TenantId==TenantId&&x.OutletId==OutletId&&x.Id==id,ct)
        ??throw new TenantApiException(404,"SALON_APPOINTMENT_NOT_FOUND","Booking tidak ditemukan.");
    private Task<RegisterShift?> Shift(CancellationToken ct)=>db.RegisterShifts.SingleOrDefaultAsync(x=>
        x.TenantId==TenantId&&x.OutletId==OutletId&&x.CashierId==ActorId&&x.ClosedAt==null,ct);
    private void Audit(string type,object data)=>db.TenantAuditEvents.Add(new TenantAuditEvent{TenantId=TenantId,
        ActorUserId=ActorId,EventType=type,Metadata=JsonSerializer.Serialize(data)});
    private object View(SalonAppointment row)=>new {enabled=SalonCheckoutRules.Enabled(configuration,TenantId),
        row.Id,row.TransactionId,row.Price,row.Status,attempt=SalonCheckoutRules.Read(row.CheckoutJson)};
    [HttpGet]
    public async Task<IActionResult> Get(Guid id,CancellationToken ct)=>Ok(View(await Load(id,ct)));
    [HttpPost("prepare")]
    public async Task<IActionResult> Prepare(Guid id,PrepareSalonCheckout request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var row=await Load(id,ct);
        var existing=SalonCheckoutRules.Read(row.CheckoutJson);
        if(existing is not null)
        {
            if(existing.RequestId==request.RequestId&&existing.ActorId==ActorId&&existing.Cash==request.Cash)return Ok(View(row));
            throw Conflict("SALON_CHECKOUT_PENDING","Pulihkan percobaan pembayaran sebelumnya.");
        }
        if(!SalonCheckoutRules.Enabled(configuration,TenantId))
            throw new TenantApiException(403,"SALON_CHECKOUT_DISABLED","Checkout salon belum diaktifkan.");
        if(row.Status!="completed"||row.TransactionId.HasValue)
            throw Conflict("SALON_CHECKOUT_UNAVAILABLE","Layanan belum selesai atau sudah dibayar.");
        var settings=await db.Settings.AsNoTracking().FirstAsync(ct);
        if(settings.ShowTax&&settings.DefaultTax!=0)
            throw Conflict("SALON_CHECKOUT_TAX_UNSUPPORTED","Checkout sementara tanpa pajak.");
        SalonCheckoutRules.Change(row.Price,request.Cash);
        var key=$"SALON_CHECKOUT_{request.RequestId:N}";
        if(request.RequestId==Guid.Empty||await db.TenantAuditEvents.AnyAsync(x=>x.EventType==key,ct)
            ||await db.CashMovements.AnyAsync(x=>x.RequestId==request.RequestId,ct))
            throw Conflict("SALON_CHECKOUT_REFERENCE_USED","Referensi pembayaran sudah digunakan.");
        var shift=await Shift(ct)??throw Conflict("SALON_CHECKOUT_SHIFT_REQUIRED","Buka shift sebelum menerima uang.");
        row.CheckoutJson=JsonSerializer.Serialize(new SalonCheckoutAttempt(request.RequestId,ActorId,shift.Id,request.Cash,DateTime.UtcNow));
        Audit(key,new {appointmentId=id,shiftId=shift.Id,request.Cash});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(row));
    }

    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(Guid id,ResolveSalonCheckout request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var row=await Load(id,ct);
        var attempt=SalonCheckoutRules.Read(row.CheckoutJson);
        if(attempt is null||attempt.RequestId!=request.RequestId||attempt.ActorId!=ActorId||!request.CashReceived)
            throw Conflict("SALON_CHECKOUT_STALE","Konfirmasi uang fisik untuk percobaan asal.");
        if(attempt.ConfirmedAt.HasValue)
        {
            if(!row.TransactionId.HasValue||row.TransactionId!=attempt.TransactionId)
                throw Conflict("SALON_CHECKOUT_INCONSISTENT","Status pembayaran tidak konsisten.");
            return Ok(View(row));
        }
        var shift=await Shift(ct);
        if(shift?.Id!=attempt.ShiftId||row.Status!="completed"||row.TransactionId.HasValue||
            await db.CashMovements.AnyAsync(x=>x.RequestId==attempt.RequestId,ct))
            throw Conflict("SALON_CHECKOUT_STALE","Shift, layanan atau referensi berubah.");
        var change=SalonCheckoutRules.Change(row.Price,attempt.Cash);
        var product=await db.Products.SingleOrDefaultAsync(x=>x.Id==row.ProductId&&x.Type==ProductTypes.Service&&!x.TracksStock,ct)
            ??throw Conflict("SALON_CHECKOUT_SERVICE_INVALID","Jasa tidak dapat dibayar melalui checkout salon.");
        var now=DateTime.UtcNow;
        var sale=new Transaction{TenantId=TenantId,OutletId=OutletId,NoTrx=$"SLN-{row.Id:N}",Tanggal=now,
            Kasir=actor.Nama??"",KasirId=ActorId,CustomerId=row.CustomerId,CustomerNama=row.CustomerName,
            Subtotal=row.Price,Total=row.Price,Dibayar=attempt.Cash,Kembalian=change,
            MetodePembayaran="tunai",Status=TransactionStatuses.Paid,FinalizedAt=now};
        sale.Items.Add(new TransactionItem{TenantId=TenantId,ProductId=row.ProductId,Nama=row.ProductName,
            HargaJual=row.Price,BasePrice=row.Price,ReferenceUnitPrice=row.Price,PriceSource="salon",
            LineKey=row.Id.ToString("N"),Qty=1,Quantity=1,ProductType=ProductTypes.Service,TracksStock=false,
            QuantityPrecision=0,Unit=product.Satuan,Subtotal=row.Price,Note="Layanan salon",CostUnitSnapshot=null});
        db.Transactions.Add(sale);
        db.CashMovements.Add(new CashMovement{TenantId=TenantId,RegisterShiftId=attempt.ShiftId,
            RequestId=attempt.RequestId,ActorUserId=ActorId,Kind="sale",Amount=row.Price,TransactionId=sale.Id,
            Reason="Pembayaran salon"});
        row.TransactionId=sale.Id;
        row.CommissionAmount=row.CommissionPercentSnapshot is decimal rate ? SalonCommissionRules.Calculate(row.Price,rate) : null;
        row.CheckoutJson=JsonSerializer.Serialize(attempt with{ConfirmedAt=now,TransactionId=sale.Id});
        Audit("SALON_CHECKOUT_CONFIRMED",new {appointmentId=id,transactionId=sale.Id,attempt.RequestId,total=row.Price});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(row));
    }

    [HttpPost("abandon")]
    [Authorize(Roles="owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Abandon(Guid id,ResolveSalonCheckout request,CancellationToken ct)
    {
        var reason=request.Reason?.Trim()??"";
        if(request.CashReceived||reason.Length<3||reason.Length>200||reason.Any(char.IsControl))
            throw new TenantApiException(422,"SALON_CHECKOUT_INVALID","Uang belum diterima atau sudah dikembalikan; isi alasan.");
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var row=await Load(id,ct);
        var attempt=SalonCheckoutRules.Read(row.CheckoutJson);
        if(attempt is null||attempt.RequestId!=request.RequestId||attempt.ConfirmedAt.HasValue||row.TransactionId.HasValue)
            throw Conflict("SALON_CHECKOUT_STALE","Status pembayaran berubah.");
        row.CheckoutJson=null;
        Audit("SALON_CHECKOUT_ABANDONED",new {appointmentId=id,attempt,reason});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(row));
    }
}
