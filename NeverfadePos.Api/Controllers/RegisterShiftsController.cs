using System.ComponentModel.DataAnnotations;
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
using NeverfadePos.Api.Services.Restaurant;
using NeverfadePos.Api.Services.Laundry;
using NeverfadePos.Api.Services.Salon;

namespace NeverfadePos.Api.Controllers;

public sealed class OpenRegisterShift
{
    public Guid RequestId { get; set; }
    public Guid OutletId { get; set; }
    [Required] public decimal? OpeningCash { get; set; }
}
public sealed class AddRegisterCashMovement
{
    public Guid RequestId { get; set; }
    [Required] public string Kind { get; set; } = "";
    [Required] public decimal? Amount { get; set; }
    [Required, MaxLength(200)] public string Reason { get; set; } = "";
    public Guid? RetailReturnId { get; set; }
}
public sealed class CloseRegisterShift
{
    [Required] public decimal? ActualCash { get; set; }
    public decimal? ExpectedCash { get; set; }
    [MaxLength(200)] public string? Reason { get; set; }
}
public sealed record RegisterShiftSummary(RegisterShift Shift, decimal CashSales, decimal CashIn,
    decimal CashOut, decimal Refunds, decimal ExpectedCash, IReadOnlyList<CashMovement> Movements);

[ApiController]
[Authorize(Roles = "owner,admin,kasir")]
[RequireOutletScope]
[Route("api/register-shifts")]
public sealed class RegisterShiftsController(AppDbContext db, CurrentUser actor,
    IOutletExecutionContext outlet, IConfiguration config) : ControllerBase
{
    private Guid TenantId => actor.TenantId ?? throw new UnauthorizedAccessException();
    private Guid ActorId => actor.UserId ?? throw new UnauthorizedAccessException();
    private Guid OutletId => outlet.OutletId ?? throw new UnauthorizedAccessException();
    private bool CanReview => actor.Role is "owner" or "admin";
    private bool Enabled => RegisterShiftPolicy.Enabled(config, TenantId);
    private static bool ValidMoney(decimal? amount, bool positive = false) =>
        amount.HasValue && amount.Value >= (positive ? 0.01m : 0m) &&
        amount.Value <= 9999999999999999.99m && decimal.Round(amount.Value, 2) == amount.Value;

    [HttpGet("current")]
    public async Task<IActionResult> Current(CancellationToken ct)
    {
        var shift = await db.RegisterShifts.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OutletId == OutletId && x.CashierId == ActorId && x.ClosedAt == null, ct);
        return Ok(new { enabled = Enabled, outletId = OutletId, cashierId = ActorId,
            current = shift is null ? null : await Summary(shift, ct) });
    }
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var query = db.RegisterShifts.AsNoTracking().Where(x => x.OutletId == OutletId);
        if (!CanReview) query = query.Where(x => x.CashierId == ActorId);
        return Ok(await query.OrderBy(x => x.ClosedAt != null).ThenByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct));
    }
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct) =>
        Ok(await Summary(await Find(id, CanReview, ct), ct));

    [HttpPost]
    public async Task<IActionResult> Open(OpenRegisterShift req, CancellationToken ct)
    {
        if (req.OutletId != OutletId || req.RequestId == Guid.Empty || !ValidMoney(req.OpeningCash))
            throw Invalid("SHIFT_OPEN_INVALID", "Outlet, referensi dan modal awal wajib valid.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        var existing = await db.RegisterShifts.SingleOrDefaultAsync(x => x.OpenRequestId == req.RequestId, ct);
        if (existing is not null)
        {
            if (existing.OutletId != OutletId || existing.CashierId != ActorId || existing.OpeningCash != req.OpeningCash)
                throw Conflict("SHIFT_REQUEST_CONFLICT", "Referensi buka shift sudah dipakai.");
            return Ok(await Summary(existing, ct));
        }
        if (!Enabled) throw new TenantApiException(403, "SHIFT_DISABLED", "Fitur shift belum diaktifkan.");
        if (await db.RegisterShifts.AnyAsync(x => x.OutletId == OutletId && x.CashierId == ActorId && x.ClosedAt == null, ct))
            throw Conflict("SHIFT_ALREADY_OPEN", "Shift kasir masih terbuka.");
        var shift = new RegisterShift { TenantId = TenantId, OutletId = OutletId, CashierId = ActorId,
            OpenRequestId = req.RequestId, OpeningCash = req.OpeningCash!.Value };
        db.RegisterShifts.Add(shift);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(await Summary(shift, ct));
    }

    [HttpPost("{id:guid}/movements")]
    public async Task<IActionResult> Move(Guid id, AddRegisterCashMovement req, CancellationToken ct)
    {
        var reason = req.Reason?.Trim() ?? "";
        if (req.RequestId == Guid.Empty || !ValidMoney(req.Amount, true) || string.IsNullOrWhiteSpace(reason) ||
            req.Kind is not ("cash_in" or "cash_out" or "refund") ||
            (req.Kind == "refund") != req.RetailReturnId.HasValue)
            throw Invalid("CASH_MOVEMENT_INVALID", "Jenis, nominal, alasan dan referensi kas wajib valid.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        var shift = await Find(id, false, ct);
        var existing = await db.CashMovements.SingleOrDefaultAsync(x => x.RequestId == req.RequestId, ct);
        if (existing is not null)
        {
            if (existing.RegisterShiftId != id || existing.ActorUserId != ActorId ||
                existing.Kind != req.Kind || existing.Amount != req.Amount ||
                existing.Reason != reason || existing.RetailReturnId != req.RetailReturnId)
                throw Conflict("CASH_MOVEMENT_CONFLICT", "Referensi mutasi kas sudah dipakai.");
            return Ok(await Summary(shift, ct));
        }
        if (shift.ClosedAt is not null) throw Conflict("SHIFT_CLOSED", "Shift sudah ditutup.");
        if (req.Kind != "cash_in" && (await RestaurantRefundAttempts.HasPending(db, shift.Id, ct) ||
            await LaundryDepositRules.HasPendingRefund(db, shift.Id, ct)))
            throw Conflict("SHIFT_REFUND_PENDING", "Selesaikan refund pending sebelum pengeluaran kas lain.");
        if (req.Kind == "refund")
        {
            var refund = await db.RetailReturns.AsNoTracking().Include(x => x.Transaction)
                .SingleOrDefaultAsync(x => x.Id == req.RetailReturnId && x.Type == RetailReturnTypes.Return &&
                    x.Transaction != null && x.Transaction.OutletId == OutletId &&
                    x.Transaction.Status == TransactionStatuses.Paid && x.Transaction.MetodePembayaran.ToLower() == "tunai", ct);
            if (refund is null || refund.RefundAmount != req.Amount)
                throw Invalid("CASH_REFUND_INVALID", "Retur tunai dan nominal harus sesuai audit retur outlet.");
            if (await db.CashMovements.AnyAsync(x => x.RetailReturnId == refund.Id, ct))
                throw Conflict("CASH_REFUND_RECORDED", "Pengeluaran refund ini sudah tercatat.");
        }
        var current = await Summary(shift, ct);
        if (req.Kind != "cash_in" && current.ExpectedCash < req.Amount!.Value)
            throw Conflict("CASH_INSUFFICIENT", "Kas sistem tidak mencukupi untuk pengeluaran ini.");
        db.CashMovements.Add(new CashMovement { TenantId = TenantId, RegisterShiftId = id,
            RequestId = req.RequestId, ActorUserId = ActorId, Kind = req.Kind,
            Amount = req.Amount!.Value, Reason = reason, RetailReturnId = req.RetailReturnId });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(await Summary(shift, ct));
    }

    [HttpPost("{id:guid}/close")]
    public Task<IActionResult> Close(Guid id, CloseRegisterShift req, CancellationToken ct) =>
        CloseCore(id, req, false, ct);

    [HttpPost("{id:guid}/recover-close")]
    [Authorize(Roles = "owner")]
    [RequireRecentSharedDeviceReauth]
    public Task<IActionResult> RecoverClose(Guid id, CloseRegisterShift req, CancellationToken ct) =>
        CloseCore(id, req, true, ct);

    private async Task<IActionResult> CloseCore(Guid id, CloseRegisterShift req, bool recovery, CancellationToken ct)
    {
        if (!ValidMoney(req.ActualCash)) throw Invalid("SHIFT_CLOSE_INVALID", "Kas aktual wajib valid.");
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if (recovery && (reason is null || req.ExpectedCash is null))
            throw Invalid("SHIFT_RECOVERY_DETAILS_REQUIRED", "Pemulihan shift wajib menyertakan alasan dan kas ekspektasi terbaru.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        var shift = await Find(id, recovery, ct);
        if (recovery && shift.CashierId == ActorId)
            throw Conflict("SHIFT_RECOVERY_NOT_REQUIRED", "Gunakan tutup shift biasa untuk shift sendiri.");
        if (shift.ClosedAt is not null)
        {
            if (shift.ActualCash != req.ActualCash || shift.CloseReason != reason ||
                shift.ClosedByUserId != ActorId ||
                req.ExpectedCash.HasValue && shift.ExpectedCash != req.ExpectedCash)
                throw Conflict("SHIFT_CLOSE_CONFLICT", "Shift sudah ditutup dengan ringkasan lain.");
            return Ok(await Summary(shift, ct));
        }
        if (await db.SaleQuotes.AsNoTracking().AnyAsync(x => x.OutletId == OutletId &&
            x.CreatedByUserId == shift.CashierId && x.Status == "quoted" && x.PreparedAt != null &&
            x.IdempotencyKey != null, ct))
            throw Conflict("SHIFT_CASH_ATTEMPT_PENDING", "Pulihkan atau selesaikan transaksi tunai yang belum pasti sebelum menutup shift.");
        if (await RestaurantRefundAttempts.HasPending(db, shift.Id, ct))
            throw Conflict("SHIFT_REFUND_PENDING", "Selesaikan refund restoran sebelum menutup shift.");
        var depositPlans = await db.LaundryWorkOrders.AsNoTracking().Where(x=>x.OutletId==OutletId && x.DepositJson!=null)
            .Select(x=>x.DepositJson).ToListAsync(ct);
        if(depositPlans.Any(json=>LaundryDepositRules.Read(json) is { } d &&
            (d.ConfirmedAt is null && d.ShiftId==shift.Id || d.Settlement is {ConfirmedAt:null} a && a.ShiftId==shift.Id ||
                d.Refund is {ConfirmedAt:null} r && r.ShiftId==shift.Id)))
            throw Conflict("SHIFT_CASH_ATTEMPT_PENDING","Selesaikan DP laundry yang belum pasti sebelum menutup shift.");
        if(await SalonCheckoutRules.HasPendingAsync(db,shift.Id,ct))
            throw Conflict("SHIFT_CASH_ATTEMPT_PENDING","Selesaikan pembayaran salon yang belum pasti sebelum menutup shift.");
        var fullPlans=await db.LaundryWorkOrders.AsNoTracking().Where(x=>x.OutletId==OutletId && x.FullPaymentJson!=null)
            .Select(x=>x.FullPaymentJson).ToListAsync(ct);
        if(fullPlans.Any(json=>LaundryDepositRules.ReadFullPayment(json) is {ConfirmedAt:null} f && f.ShiftId==shift.Id))
            throw Conflict("SHIFT_CASH_ATTEMPT_PENDING","Selesaikan pembayaran laundry pending sebelum menutup shift.");
        var splitPlans = await db.RestaurantOrders.AsNoTracking().Where(x =>
            x.OutletId == OutletId && x.Status == RestaurantConstants.OrderOpen && x.SplitPlanJson != null)
            .Select(x => x.SplitPlanJson).ToListAsync(ct);
        if (splitPlans.Any(json => RestaurantSplitRules.Read(json)!.Checks.Any(c =>
            !c.TransactionId.HasValue && c.CashAttempt?.ActorId == shift.CashierId)))
            throw Conflict("SHIFT_CASH_ATTEMPT_PENDING", "Selesaikan pembayaran split yang belum pasti sebelum menutup shift.");
        var summary = await Summary(shift, ct);
        if (req.ExpectedCash.HasValue && req.ExpectedCash.Value != summary.ExpectedCash)
            throw Conflict("SHIFT_EXPECTED_CHANGED", "Kas ekspektasi berubah. Muat ulang sebelum menutup shift.");
        var difference = req.ActualCash!.Value - summary.ExpectedCash;
        if (difference != 0 && reason is null)
            throw Invalid("SHIFT_DIFFERENCE_REASON_REQUIRED", "Alasan selisih kas wajib diisi.");
        shift.ExpectedCash = summary.ExpectedCash;
        shift.ActualCash = req.ActualCash;
        shift.Difference = difference;
        shift.CloseReason = reason;
        shift.ClosedAt = DateTime.UtcNow;
        shift.ClosedByUserId = ActorId;
        if (recovery)
            db.TenantAuditEvents.Add(new TenantAuditEvent
            {
                TenantId = TenantId, ActorUserId = ActorId,
                EventType = "REGISTER_SHIFT_RECOVERY_CLOSED",
                Metadata = JsonSerializer.Serialize(new
                {
                    shiftId = shift.Id, outletId = shift.OutletId, cashierId = shift.CashierId,
                    expectedCash = summary.ExpectedCash, actualCash = req.ActualCash,
                    difference, reason
                })
            });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(await Summary(shift, ct));
    }
    private async Task<RegisterShift> Find(Guid id, bool review, CancellationToken ct) =>
        await db.RegisterShifts.SingleOrDefaultAsync(x => x.Id == id && x.OutletId == OutletId &&
            (review || x.CashierId == ActorId), ct)
        ?? throw new TenantApiException(404, "SHIFT_NOT_FOUND", "Shift tidak ditemukan di outlet ini.");

    private async Task<RegisterShiftSummary> Summary(RegisterShift shift, CancellationToken ct)
    {
        var movements = await db.CashMovements.AsNoTracking().Where(x => x.RegisterShiftId == shift.Id)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(ct);
        decimal Total(string kind) => movements.Where(x => x.Kind == kind).Sum(x => x.Amount);
        var sales = Total("sale"); var cashIn = Total("cash_in");
        var cashOut = Total("cash_out"); var refunds = Total("refund");
        return new(shift, sales, cashIn, cashOut, refunds,
            shift.ExpectedCash ?? shift.OpeningCash + sales + cashIn - cashOut - refunds, movements);
    }
    private static TenantApiException Invalid(string code, string message) => new(422, code, message);
    private static TenantApiException Conflict(string code, string message) => new(409, code, message);
}
