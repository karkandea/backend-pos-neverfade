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
using NeverfadePos.Api.Services.Restaurant;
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
        deposit=LaundryDepositRules.Read(order.DepositJson), outstandingBalance=LaundryDepositRules.Outstanding(order),
        transactionId=order.TransactionId, paymentStatus=order.PaymentStatus,
        fullPaymentEnabled=LaundryDepositRules.FullPaymentEnabled(configuration,TenantId),
        fullPayment=LaundryDepositRules.ReadFullPayment(order.FullPaymentJson) };

    [HttpGet]
    public async Task<IActionResult> Get(Guid id,CancellationToken ct)=>Ok(View(await Load(id,ct)));

    [HttpPost("prepare")]
    public async Task<IActionResult> Prepare(Guid id,PrepareLaundryDeposit request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        if(order.FullPaymentJson is not null)
            throw Conflict("LAUNDRY_FULL_PAYMENT_PENDING","Pembayaran penuh sudah disiapkan atau tercatat.");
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
        var settings=await db.Settings.AsNoTracking().FirstAsync(ct);
        if(settings.ShowTax && settings.DefaultTax != 0)
            throw Conflict("LAUNDRY_DEPOSIT_TAX_UNSUPPORTED","DP sementara hanya untuk tagihan tanpa pajak.");
        var ids=order.Items.Select(x=>x.ProductId).Distinct().ToList();
        if(order.Items.Any(x=>x.ProductType!=ProductTypes.Service) ||
            await db.Products.CountAsync(x=>ids.Contains(x.Id) && x.Type==ProductTypes.Service && !x.TracksStock,ct)!=ids.Count)
            throw Conflict("LAUNDRY_DEPOSIT_SERVICE_ONLY","DP sementara hanya untuk layanan nonstok.");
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

    [HttpPost("settlement/prepare")]
    public async Task<IActionResult> PrepareSettlement(Guid id,PrepareLaundrySettlement request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var dp=LaundryDepositRules.Read(order.DepositJson);
        if(dp is null || !dp.ConfirmedAt.HasValue || !dp.CashMovementId.HasValue)
            throw Conflict("LAUNDRY_DEPOSIT_REQUIRED","DP belum terkonfirmasi.");
        if(dp.Refund is not null)
            throw Conflict("LAUNDRY_REFUND_EXISTS","DP dalam proses refund atau sudah dikembalikan.");
        if(dp.Settlement is { } previous)
        {
            if(previous.RequestId==request.RequestId && previous.ActorId==ActorId && previous.Cash==request.Cash)
                return Ok(View(order));
            throw Conflict("LAUNDRY_SETTLEMENT_PENDING","Pelunasan sudah disiapkan. Periksa status.");
        }
        if(order.Status!=LaundryConstants.StatusReady || order.PaymentStatus!=LaundryConstants.PaymentUnpaid || order.TransactionId.HasValue ||
            (LaundryQuality.Required(order) && LaundryQuality.Read(order.QualityCheckJson)?.Result!="passed"))
            throw Conflict("LAUNDRY_SETTLEMENT_UNAVAILABLE","Pesanan belum siap atau sudah dibayar.");
        var due=LaundryDepositRules.SettlementAmounts(order.Items.Sum(x=>x.Subtotal),dp.Amount,request.Cash).Due;
        var key=$"LAUNDRY_SETTLE_{request.RequestId:N}";
        if(request.RequestId==Guid.Empty || await db.TenantAuditEvents.AnyAsync(x=>x.EventType==key,ct) ||
            await db.CashMovements.AnyAsync(x=>x.RequestId==request.RequestId,ct))
            throw Conflict("LAUNDRY_SETTLEMENT_REFERENCE_USED","Referensi pelunasan sudah digunakan.");
        await ValidateDepositLedger(order,dp,ct);
        await ValidateServiceItems(order,ct);
        var shift=await Shift(ct)??throw Conflict("LAUNDRY_SETTLEMENT_SHIFT_REQUIRED","Buka shift sebelum menerima pelunasan.");
        var attempt=new LaundrySettlementAttempt(request.RequestId,ActorId,shift.Id,request.Cash,DateTime.UtcNow);
        order.DepositJson=JsonSerializer.Serialize(dp with {Settlement=attempt});
        order.UpdatedAt=DateTime.UtcNow;
        Audit(key,new {orderId=id,attempt,due});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    private async Task ValidateDepositLedger(LaundryWorkOrder order,LaundryDeposit dp,CancellationToken ct)
    {
        if(!await db.CashMovements.AnyAsync(x=>x.Id==dp.CashMovementId && x.RequestId==dp.RequestId &&
            x.RegisterShiftId==dp.ShiftId && x.ActorUserId==dp.ActorId && x.Kind=="cash_in" && x.Amount==dp.Amount,ct) ||
            !await db.RegisterShifts.AnyAsync(x=>x.Id==dp.ShiftId && x.OutletId==order.OutletId,ct))
            throw Conflict("LAUNDRY_DEPOSIT_LEDGER_MISMATCH","Mutasi kas DP tidak cocok. Hubungi owner/admin.");
    }

    private async Task ValidateServiceItems(LaundryWorkOrder order,CancellationToken ct)
    {
        var ids=order.Items.Select(x=>x.ProductId).Distinct().ToList();
        if(ids.Count==0 || order.Items.Any(x=>x.ProductType!=ProductTypes.Service || x.Quantity<=0 ||
            x.Quantity>100000m || x.UnitPrice<0 || x.Subtotal!=decimal.Round(x.UnitPrice*x.Quantity,2,MidpointRounding.AwayFromZero)) ||
            await db.Products.CountAsync(x=>ids.Contains(x.Id) && x.Type==ProductTypes.Service && !x.TracksStock,ct)!=ids.Count)
            throw Conflict("LAUNDRY_DEPOSIT_SERVICE_ONLY","Item bukan layanan nonstok atau snapshot tidak valid. Hubungi admin.");
    }

    [HttpPost("settlement/confirm")]
    public async Task<IActionResult> ConfirmSettlement(Guid id,ResolveLaundryDeposit request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var dp=LaundryDepositRules.Read(order.DepositJson);
        var attempt=dp?.Settlement;
        if(dp is null || dp.Refund is not null || !dp.ConfirmedAt.HasValue || attempt is null || attempt.RequestId!=request.RequestId ||
            attempt.ActorId!=ActorId || !request.CashReceived)
            throw Conflict("LAUNDRY_SETTLEMENT_STALE","Periksa percobaan pelunasan asal dan uang fisik.");
        if(attempt.ConfirmedAt.HasValue)
        {
            if(order.TransactionId!=attempt.TransactionId || order.PaymentStatus!=LaundryConstants.PaymentPaid)
                throw Conflict("LAUNDRY_SETTLEMENT_INCONSISTENT","Status pembayaran tidak konsisten.");
            return Ok(View(order));
        }
        var shift=await Shift(ct);
        if(shift?.Id!=attempt.ShiftId || order.Status!=LaundryConstants.StatusReady ||
            order.PaymentStatus!=LaundryConstants.PaymentUnpaid || order.TransactionId.HasValue)
            throw Conflict("LAUNDRY_SETTLEMENT_STALE","Shift atau pesanan berubah.");
        await ValidateDepositLedger(order,dp,ct);
        await ValidateServiceItems(order,ct);
        var total=order.Items.Sum(x=>x.Subtotal);
        var amounts=LaundryDepositRules.SettlementAmounts(total,dp.Amount,attempt.Cash);
        var due=amounts.Due;
        if(due!=LaundryDepositRules.Outstanding(order) ||
            await db.CashMovements.AnyAsync(x=>x.RequestId==attempt.RequestId,ct))
            throw Conflict("LAUNDRY_SETTLEMENT_INCONSISTENT","Nominal atau referensi pelunasan tidak valid.");
        var sale=await StagePaidSale(order,attempt,dp.Amount,total,amounts,ct);
        var now=sale.FinalizedAt!.Value;
        order.DepositJson=JsonSerializer.Serialize(dp with {Settlement=attempt with {TransactionId=sale.Id,ConfirmedAt=now}});
        Audit("LAUNDRY_SETTLEMENT_CONFIRMED",new {orderId=id,transactionId=sale.Id,dp=dp.Amount,total,due,attempt.RequestId});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    private async Task<Transaction> StagePaidSale(LaundryWorkOrder order,LaundrySettlementAttempt attempt,
        decimal priorDeposit,decimal total,(decimal Due,decimal CombinedTender,decimal Change) amounts,CancellationToken ct)
    {
        var due=amounts.Due;
        var customer=await db.Customers.SingleAsync(x=>x.Id==order.CustomerId,ct);
        var now=DateTime.UtcNow;
        var sale=new Transaction {TenantId=TenantId,OutletId=OutletId,NoTrx=$"LDR-{order.Id:N}",Tanggal=now,
            Kasir=actor.Nama??"",KasirId=ActorId,CustomerId=customer.Id,CustomerNama=customer.Nama,
            Subtotal=total,Total=total,PriorDepositAmount=priorDeposit,Dibayar=amounts.CombinedTender,
            Kembalian=amounts.Change,MetodePembayaran="tunai",Status=TransactionStatuses.Paid,FinalizedAt=now};
        foreach(var item in order.Items)
            sale.Items.Add(new TransactionItem {TenantId=TenantId,ProductId=item.ProductId,Nama=item.Nama,
                HargaJual=item.UnitPrice,BasePrice=item.UnitPrice,ReferenceUnitPrice=item.UnitPrice,
                PriceSource="laundry",LineKey=item.Id.ToString("N"),Quantity=item.Quantity,
                Qty=checked((int)Math.Ceiling(item.Quantity)),ProductType=item.ProductType,TracksStock=false,
                QuantityPrecision=item.QuantityPrecision,Unit=item.Unit,Subtotal=item.Subtotal,
                CostUnitSnapshot=null,Note=item.IsPackageFee?"Biaya paket laundry":"Layanan laundry"});
        db.Transactions.Add(sale);
        db.CashMovements.Add(new CashMovement {TenantId=TenantId,RegisterShiftId=attempt.ShiftId,
            RequestId=attempt.RequestId,ActorUserId=ActorId,Kind="sale",Amount=due,TransactionId=sale.Id,
            Reason=priorDeposit>0?$"Pelunasan laundry {order.OrderNumber}":$"Pembayaran laundry {order.OrderNumber}"});
        order.TransactionId=sale.Id;order.PaymentStatus=LaundryConstants.PaymentPaid;order.PaidAt=now;order.UpdatedAt=now;
        return sale;
    }

    [HttpPost("settlement/abandon")]
    [Authorize(Roles="owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> AbandonSettlement(Guid id,ResolveLaundryDeposit request,CancellationToken ct)
    {
        var reason=request.Reason?.Trim()??"";
        if(request.CashReceived || reason.Length<3 || reason.Length>200)
            throw new TenantApiException(422,"LAUNDRY_SETTLEMENT_INVALID","Konfirmasi uang belum diterima atau dikembalikan; isi alasan.");
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var dp=LaundryDepositRules.Read(order.DepositJson);
        if(dp?.Settlement is not { } attempt || attempt.RequestId!=request.RequestId || attempt.ConfirmedAt.HasValue ||
            order.PaymentStatus!=LaundryConstants.PaymentUnpaid || order.TransactionId.HasValue)
            throw Conflict("LAUNDRY_SETTLEMENT_STALE","Status pelunasan berubah.");
        order.DepositJson=JsonSerializer.Serialize(dp with {Settlement=null});
        order.UpdatedAt=DateTime.UtcNow;
        Audit("LAUNDRY_SETTLEMENT_ABANDONED",new {orderId=id,attempt,reason});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    private async Task<decimal> ExpectedCash(RegisterShift shift,CancellationToken ct)
    {
        var rows=await db.CashMovements.AsNoTracking().Where(x=>x.RegisterShiftId==shift.Id).ToListAsync(ct);
        return shift.OpeningCash+rows.Sum(x=>x.Kind is "sale" or "cash_in"?x.Amount:-x.Amount);
    }

    [HttpPost("refund/prepare")]
    [Authorize(Roles="owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> PrepareRefund(Guid id,PrepareLaundryRefund request,CancellationToken ct)
    {
        var reason=request.Reason?.Trim()??"";
        if(request.RequestId==Guid.Empty || reason.Length<3 || reason.Length>200 || reason.Any(char.IsControl))
            throw new TenantApiException(422,"LAUNDRY_REFUND_INVALID","Alasan refund wajib diisi.");
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var dp=LaundryDepositRules.Read(order.DepositJson);
        if(dp is null || dp.ConfirmedAt is null || dp.Amount!=request.Amount)
            throw Conflict("LAUNDRY_REFUND_UNAVAILABLE","DP terkonfirmasi dan nominal penuh diperlukan.");
        if(dp.Refund is { } previous)
        {
            if(previous.RequestId==request.RequestId && previous.ActorId==ActorId && previous.Amount==request.Amount && previous.Reason==reason)
                return Ok(View(order));
            throw Conflict("LAUNDRY_REFUND_EXISTS","Refund sudah disiapkan atau tercatat.");
        }
        if(dp.Settlement is not null || order.TransactionId.HasValue || order.PaymentStatus!=LaundryConstants.PaymentUnpaid ||
            order.Status is not (LaundryConstants.StatusReceived or LaundryConstants.StatusInProgress or LaundryConstants.StatusReady))
            throw Conflict("LAUNDRY_REFUND_UNAVAILABLE","Hanya DP belum lunas tanpa pelunasan pending yang dapat direfund.");
        await ValidateDepositLedger(order,dp,ct);
        var key=$"LAUNDRY_DP_REFUND_{request.RequestId:N}";
        if(await db.TenantAuditEvents.AnyAsync(x=>x.EventType==key,ct) ||
            await db.CashMovements.AnyAsync(x=>x.RequestId==request.RequestId,ct))
            throw Conflict("LAUNDRY_REFUND_REFERENCE_USED","Referensi refund sudah digunakan.");
        var shift=await Shift(ct);
        if(shift is null || await LaundryDepositRules.HasPendingRefund(db,shift.Id,ct) ||
            await RestaurantRefundAttempts.HasPending(db,shift.Id,ct) || await ExpectedCash(shift,ct)<dp.Amount)
            throw Conflict("LAUNDRY_REFUND_CASH_REQUIRED","Shift aktif, kas mencukupi, tanpa refund pending diperlukan.");
        order.DepositJson=JsonSerializer.Serialize(dp with {Refund=new LaundryDepositRefund(request.RequestId,ActorId,
            shift.Id,dp.Amount,reason,DateTime.UtcNow)});
        order.UpdatedAt=DateTime.UtcNow;
        Audit(key,new {orderId=id,dp.Amount,shiftId=shift.Id,reason});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    [HttpPost("refund/confirm")]
    [Authorize(Roles="owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> ConfirmRefund(Guid id,ResolveLaundryRefund request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var dp=LaundryDepositRules.Read(order.DepositJson);
        var refund=dp?.Refund;
        if(dp is null || refund is null || refund.RequestId!=request.RequestId || refund.ActorId!=ActorId || !request.CashReturned)
            throw Conflict("LAUNDRY_REFUND_STALE","Konfirmasi uang fisik pada percobaan refund asal.");
        if(refund.ConfirmedAt.HasValue)return Ok(View(order));
        var shift=await Shift(ct);
        if(shift?.Id!=refund.ShiftId || dp.ConfirmedAt is null || dp.Amount!=refund.Amount || dp.Settlement is not null ||
            order.TransactionId.HasValue || order.PaymentStatus!=LaundryConstants.PaymentUnpaid ||
            order.Status is not (LaundryConstants.StatusReceived or LaundryConstants.StatusInProgress or LaundryConstants.StatusReady) ||
            await ExpectedCash(shift,ct)<refund.Amount || await db.CashMovements.AnyAsync(x=>x.RequestId==request.RequestId,ct))
            throw Conflict("LAUNDRY_REFUND_STALE","Shift, kas atau status pesanan berubah. Rekonsiliasi dahulu.");
        await ValidateDepositLedger(order,dp,ct);
        var movement=new CashMovement {TenantId=TenantId,RegisterShiftId=shift.Id,RequestId=request.RequestId,
            ActorUserId=ActorId,Kind="cash_out",Amount=refund.Amount,Reason=$"Refund DP laundry {order.OrderNumber}"};
        db.CashMovements.Add(movement);
        var now=DateTime.UtcNow;
        var previous=order.Status;
        order.DepositJson=JsonSerializer.Serialize(dp with {Refund=refund with {ConfirmedAt=now,CashMovementId=movement.Id}});
        order.Status=LaundryConstants.StatusCancelled;order.CancelledAt=now;order.UpdatedAt=now;order.CancellationReason=refund.Reason;
        db.LaundryWorkOrderStatusHistory.Add(new LaundryWorkOrderStatusHistory {TenantId=TenantId,LaundryWorkOrderId=id,
            ActorUserId=ActorId,ActorName=actor.Nama??actor.Username??"Pengguna",FromStatus=previous,
            ToStatus=LaundryConstants.StatusCancelled,Reason=refund.Reason});
        Audit("LAUNDRY_DP_REFUNDED",new {orderId=id,refund.RequestId,refund.Amount,movementId=movement.Id,refund.Reason});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    [HttpPost("refund/abandon")]
    [Authorize(Roles="owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> AbandonRefund(Guid id,ResolveLaundryRefund request,CancellationToken ct)
    {
        var reason=request.Reason?.Trim()??"";
        if(request.CashReturned || reason.Length<3 || reason.Length>200 || reason.Any(char.IsControl))
            throw new TenantApiException(422,"LAUNDRY_REFUND_INVALID","Konfirmasi uang belum diserahkan atau diterima kembali; isi alasan.");
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var dp=LaundryDepositRules.Read(order.DepositJson);
        if(dp?.Refund is not { } refund || refund.RequestId!=request.RequestId || refund.ConfirmedAt.HasValue)
            throw Conflict("LAUNDRY_REFUND_STALE","Status refund berubah.");
        order.DepositJson=JsonSerializer.Serialize(dp with {Refund=null});order.UpdatedAt=DateTime.UtcNow;
        Audit("LAUNDRY_DP_REFUND_ABANDONED",new {orderId=id,refund,reason});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    private static bool CanFullPay(LaundryWorkOrder order) =>
        order.ServicePlanJson is not null && order.DepositJson is null &&
        order.TransactionId is null && order.PaymentStatus==LaundryConstants.PaymentUnpaid &&
        order.Status is (LaundryConstants.StatusReceived or LaundryConstants.StatusInProgress or LaundryConstants.StatusReady) &&
        (order.Status!=LaundryConstants.StatusReady || !LaundryQuality.Required(order) ||
            LaundryQuality.Read(order.QualityCheckJson)?.Result=="passed");

    [HttpPost("full/prepare")]
    public async Task<IActionResult> PrepareFull(Guid id,PrepareLaundrySettlement request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var previous=LaundryDepositRules.ReadFullPayment(order.FullPaymentJson);
        if(previous is not null)
        {
            if(previous.RequestId==request.RequestId && previous.ActorId==ActorId && previous.Cash==request.Cash)
                return Ok(View(order));
            throw Conflict("LAUNDRY_FULL_PAYMENT_PENDING","Pembayaran penuh sudah disiapkan. Periksa status.");
        }
        if(!LaundryDepositRules.FullPaymentEnabled(configuration,TenantId))
            throw new TenantApiException(403,"LAUNDRY_FULL_PAYMENT_DISABLED","Pembayaran penuh khusus belum diaktifkan.");
        if(!CanFullPay(order))
            throw Conflict("LAUNDRY_FULL_PAYMENT_UNAVAILABLE","Pesanan tidak dapat dibayar penuh.");
        var settings=await db.Settings.AsNoTracking().FirstAsync(ct);
        if(settings.ShowTax && settings.DefaultTax!=0)
            throw Conflict("LAUNDRY_FULL_PAYMENT_TAX_UNSUPPORTED","Pembayaran penuh sementara tanpa pajak.");
        var amounts=LaundryDepositRules.FullPaymentAmounts(order.Items.Sum(x=>x.Subtotal),request.Cash);
        await ValidateServiceItems(order,ct);
        var key=$"LAUNDRY_FULL_{request.RequestId:N}";
        if(request.RequestId==Guid.Empty || await db.TenantAuditEvents.AnyAsync(x=>x.EventType==key,ct) ||
            await db.CashMovements.AnyAsync(x=>x.RequestId==request.RequestId,ct))
            throw Conflict("LAUNDRY_FULL_REFERENCE_USED","Referensi pembayaran sudah digunakan.");
        var shift=await Shift(ct)??throw Conflict("LAUNDRY_FULL_SHIFT_REQUIRED","Buka shift sebelum menerima pembayaran.");
        var attempt=new LaundrySettlementAttempt(request.RequestId,ActorId,shift.Id,request.Cash,DateTime.UtcNow);
        order.FullPaymentJson=JsonSerializer.Serialize(attempt);order.UpdatedAt=DateTime.UtcNow;
        Audit(key,new {orderId=id,attempt,total=amounts.Due});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    [HttpPost("full/confirm")]
    public async Task<IActionResult> ConfirmFull(Guid id,ResolveLaundryDeposit request,CancellationToken ct)
    {
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var attempt=LaundryDepositRules.ReadFullPayment(order.FullPaymentJson);
        if(attempt is null || attempt.RequestId!=request.RequestId || attempt.ActorId!=ActorId || !request.CashReceived)
            throw Conflict("LAUNDRY_FULL_PAYMENT_STALE","Konfirmasi uang fisik untuk percobaan asal.");
        if(attempt.ConfirmedAt.HasValue)
        {
            if(order.TransactionId!=attempt.TransactionId || order.PaymentStatus!=LaundryConstants.PaymentPaid)
                throw Conflict("LAUNDRY_FULL_PAYMENT_INCONSISTENT","Status pembayaran tidak konsisten.");
            return Ok(View(order));
        }
        var shift=await Shift(ct);
        if(shift?.Id!=attempt.ShiftId || !CanFullPay(order) ||
            await db.CashMovements.AnyAsync(x=>x.RequestId==attempt.RequestId,ct))
            throw Conflict("LAUNDRY_FULL_PAYMENT_STALE","Shift, pesanan atau referensi berubah.");
        await ValidateServiceItems(order,ct);
        var total=order.Items.Sum(x=>x.Subtotal);
        var amounts=LaundryDepositRules.FullPaymentAmounts(total,attempt.Cash);
        var sale=await StagePaidSale(order,attempt,0m,total,amounts,ct);
        order.FullPaymentJson=JsonSerializer.Serialize(attempt with {TransactionId=sale.Id,ConfirmedAt=sale.FinalizedAt});
        Audit("LAUNDRY_FULL_PAYMENT_CONFIRMED",new {orderId=id,transactionId=sale.Id,total,attempt.RequestId});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }

    [HttpPost("full/abandon")]
    [Authorize(Roles="owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> AbandonFull(Guid id,ResolveLaundryDeposit request,CancellationToken ct)
    {
        var reason=request.Reason?.Trim()??"";
        if(request.CashReceived || reason.Length<3 || reason.Length>200 || reason.Any(char.IsControl))
            throw new TenantApiException(422,"LAUNDRY_FULL_PAYMENT_INVALID","Uang belum diterima atau sudah dikembalikan; isi alasan.");
        await using var tx=db.Database.IsRelational()?await db.Database.BeginTransactionAsync(ct):null;
        await TenantStockLock.AcquireAsync(db,TenantId,ct);
        var order=await Load(id,ct);
        var attempt=LaundryDepositRules.ReadFullPayment(order.FullPaymentJson);
        if(attempt is null || attempt.RequestId!=request.RequestId || attempt.ConfirmedAt.HasValue ||
            order.PaymentStatus!=LaundryConstants.PaymentUnpaid || order.TransactionId.HasValue)
            throw Conflict("LAUNDRY_FULL_PAYMENT_STALE","Status pembayaran berubah.");
        order.FullPaymentJson=null;order.UpdatedAt=DateTime.UtcNow;
        Audit("LAUNDRY_FULL_PAYMENT_ABANDONED",new {orderId=id,attempt,reason});
        await db.SaveChangesAsync(ct);
        if(tx is not null)await tx.CommitAsync(ct);
        return Ok(View(order));
    }
}
