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
[Route("api/laundry/work-orders/{id:guid}/deposit")]
public sealed class LaundryDepositsController(AppDbContext db, CurrentUser actor, IOutletExecutionContext outlet,
    IConfiguration configuration) : ControllerBase
{
    private Guid TenantId => actor.TenantId ?? throw new UnauthorizedAccessException();
    private Guid ActorId => actor.UserId ?? throw new UnauthorizedAccessException();
    private Guid OutletId => outlet.OutletId ?? throw new UnauthorizedAccessException();
    private async Task<LaundryWorkOrder> Load(Guid id, CancellationToken ct) =>
        await db.LaundryWorkOrders.Include(x=>x.Items).SingleOrDefaultAsync(x=>x.Id==id && x.OutletId==OutletId,ct)
            ?? throw new KeyNotFoundException("Pesanan laundry tidak ditemukan.");
    private async Task<RegisterShift?> Shift(CancellationToken ct) =>
        await db.RegisterShifts.SingleOrDefaultAsync(x=>x.OutletId==OutletId && x.CashierId==ActorId && x.ClosedAt==null,ct);
    private static TenantApiException Conflict(string code,string message)=>new(409,code,message);
    private void Audit(string type,object data)=>db.TenantAuditEvents.Add(new TenantAuditEvent {
        TenantId=TenantId,ActorUserId=ActorId,EventType=type,Metadata=JsonSerializer.Serialize(data) });
    private object View(LaundryWorkOrder order)=>new { enabled=LaundryDepositRules.Enabled(configuration,TenantId),
        deposit=LaundryDepositRules.Read(order.DepositJson), outstandingBalance=LaundryDepositRules.Outstanding(order) };

    [HttpGet]
    public async Task<IActionResult> Get(Guid id,CancellationToken ct)=>Ok(View(await Load(id,ct)));

    [HttpPost("prepare")]
    public async Task<IActionResult> Prepare(Guid id,PrepareLaundryDeposit request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var previous=LaundryDepositRules.Read(order.DepositJson);
        if(previous is not null)
        {
            if(previous.RequestId==request.RequestId && previous.ActorId==ActorId && previous.Amount==request.Amount)
                return Ok(View(order));
            throw Conflict("LAUNDRY_DEPOSIT_EXISTS","DP sudah disiapkan atau diterima.");
        }
        if(!LaundryDepositRules.Enabled(configuration,TenantId))
            throw new TenantApiException(403,"LAUNDRY_DEPOSIT_DISABLED","DP belum diaktifkan.");
        if(order.ServicePlanJson is null || order.PaymentStatus!=LaundryConstants.PaymentUnpaid ||
            order.Status is not (LaundryConstants.StatusReceived or LaundryConstants.StatusInProgress))
            throw Conflict("LAUNDRY_DEPOSIT_UNAVAILABLE","DP hanya untuk pesanan paket aktif sebelum siap.");
        LaundryDepositRules.ValidateAmount(request.Amount,order.Items.Sum(x=>x.Subtotal));
        var key=$"LAUNDRY_DP_{request.RequestId:N}";
        if(request.RequestId==Guid.Empty || await db.TenantAuditEvents.AnyAsync(x=>x.EventType==key,ct) ||
            await db.CashMovements.AnyAsync(x=>x.RequestId==request.RequestId,ct))
            throw Conflict("LAUNDRY_DEPOSIT_REFERENCE_USED","Referensi DP sudah digunakan.");
        var shift=await Shift(ct)??throw Conflict("LAUNDRY_DEPOSIT_SHIFT_REQUIRED","Buka shift sebelum menerima DP.");
        var attempt=new LaundryDeposit(request.RequestId,ActorId,shift.Id,request.Amount,DateTime.UtcNow);
        order.DepositJson=JsonSerializer.Serialize(attempt);
        order.UpdatedAt=DateTime.UtcNow;
        Audit(key,new {orderId=id,attempt});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(Guid id,ResolveLaundryDeposit request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var attempt=LaundryDepositRules.Read(order.DepositJson);
        if(attempt is null||attempt.RequestId!=request.RequestId||attempt.ActorId!=ActorId||!request.CashReceived)
            throw Conflict("LAUNDRY_DEPOSIT_STALE","Periksa percobaan DP asal dan konfirmasi uang fisik.");
        if(attempt.ConfirmedAt.HasValue)return Ok(View(order));
        var shift=await Shift(ct);
        if(shift?.Id!=attempt.ShiftId || order.PaymentStatus!=LaundryConstants.PaymentUnpaid ||
            order.Status is LaundryConstants.StatusCompleted or LaundryConstants.StatusCancelled)
            throw Conflict("LAUNDRY_DEPOSIT_STALE","Shift atau pesanan berubah. Hubungi owner/admin.");
        if(await db.CashMovements.AnyAsync(x=>x.RequestId==request.RequestId,ct))
            throw Conflict("LAUNDRY_DEPOSIT_REFERENCE_USED","Referensi mutasi kas telah digunakan.");
        var movement=new CashMovement {TenantId=TenantId,RegisterShiftId=attempt.ShiftId,RequestId=attempt.RequestId,
            ActorUserId=ActorId,Kind="cash_in",Amount=attempt.Amount,Reason=$"DP laundry {order.OrderNumber}"};
        db.CashMovements.Add(movement);
        order.DepositJson=JsonSerializer.Serialize(attempt with {ConfirmedAt=DateTime.UtcNow,CashMovementId=movement.Id});
        order.UpdatedAt=DateTime.UtcNow;
        Audit("LAUNDRY_DEPOSIT_CONFIRMED",new {orderId=id,requestId=attempt.RequestId,movementId=movement.Id,attempt.Amount});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    [HttpPost("abandon")]
    [Authorize(Roles="owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Abandon(Guid id,ResolveLaundryDeposit request,CancellationToken ct)
    {
        var reason=request.Reason?.Trim()??"";
        if(request.CashReceived || reason.Length<3 || reason.Length>200)
            throw new TenantApiException(422,"LAUNDRY_DEPOSIT_INVALID","Konfirmasi uang belum diterima atau sudah dikembalikan dan isi alasan.");
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var attempt=LaundryDepositRules.Read(order.DepositJson);
        if(attempt is null||attempt.RequestId!=request.RequestId||attempt.ConfirmedAt.HasValue)
            throw Conflict("LAUNDRY_DEPOSIT_STALE","DP sudah berubah atau tercatat. Periksa status.");
        order.DepositJson=null;order.UpdatedAt=DateTime.UtcNow;
        Audit("LAUNDRY_DEPOSIT_ABANDONED",new {orderId=id,attempt,reason});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }
}
