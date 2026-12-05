using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Restaurant;
using NeverfadePos.Api.Services.Laundry;
using NeverfadePos.Api.Services.Sales;

namespace NeverfadePos.Api.Controllers;

public sealed record RestaurantRefundRequest(Guid RequestId, decimal Amount, string Reason, bool CashReturned);
public sealed record AbandonRestaurantRefund(Guid RequestId, string Reason);

[ApiController]
[Authorize(Roles = "owner,admin")]
[RequireCapability(TenantCapabilities.TableOrders)]
[RequireOutletScope]
[Route("api/restaurant/refunds")]
public sealed class RestaurantRefundsController(AppDbContext db, CurrentUser actor, IOutletExecutionContext outlet) : ControllerBase
{
    private Guid TenantId => actor.TenantId ?? throw new UnauthorizedAccessException();
    private Guid ActorId => actor.UserId ?? throw new UnauthorizedAccessException();
    private Guid OutletId => outlet.OutletId ?? throw new UnauthorizedAccessException();
    private static string Key(Guid id) => $"restaurant-refund:{id:N}";
    private async Task<Transaction> FindSale(Guid id, CancellationToken ct) =>
        await db.Transactions.AsNoTracking().Include(x => x.Items).SingleOrDefaultAsync(x => x.Id == id &&
            x.OutletId == OutletId && x.Items.Any() && x.Items.All(i => i.PriceSource == "restaurant"), ct)
        ?? throw new TenantApiException(404, "RESTAURANT_RECEIPT_NOT_FOUND", "Struk restoran tidak ditemukan.");

    private async Task<bool> IsClosedOrder(Guid id, CancellationToken ct)
    {
        if (await db.RestaurantOrders.AnyAsync(x => x.OutletId == OutletId && x.Status == RestaurantConstants.OrderClosed &&
            x.TransactionId == id, ct)) return true;
        var reference = id.ToString();
        var plans = await db.RestaurantOrders.AsNoTracking().Where(x => x.OutletId == OutletId &&
            x.Status == RestaurantConstants.OrderClosed && x.SplitPlanJson != null && x.SplitPlanJson.Contains(reference))
            .Select(x => x.SplitPlanJson).ToListAsync(ct);
        return plans.Any(json => RestaurantSplitRules.Read(json)!.Checks.Any(c => c.TransactionId == id));
    }

    private async Task<RegisterShift?> CurrentShift(CancellationToken ct) =>
        await db.RegisterShifts.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OutletId == OutletId && x.CashierId == ActorId && x.ClosedAt == null, ct);

    private async Task<decimal> ExpectedCash(RegisterShift shift, CancellationToken ct)
    {
        var rows = await db.CashMovements.AsNoTracking().Where(x => x.RegisterShiftId == shift.Id).ToListAsync(ct);
        return shift.OpeningCash + rows.Sum(x => x.Kind is "sale" or "cash_in" ? x.Amount : -x.Amount);
    }

    private static bool Eligible(Transaction sale) => sale.Status == TransactionStatuses.Paid &&
        sale.MetodePembayaran.ToLowerInvariant() == "tunai" && sale.CustomerId == null &&
        sale.Total > 0 && sale.Subtotal > 0 && sale.Items.All(x => x.Qty > 0 && x.Quantity == x.Qty && x.Subtotal >= 0) &&
        sale.Items.Sum(x => x.Subtotal) == sale.Subtotal;

    private static object Receipt(RetailReturn refund) => new {
        refund.Id, refund.ReturnNumber, refund.TransactionId, refund.RefundAmount, refund.Reason, refund.CreatedAt
    };

    [HttpGet("{transactionId:guid}")]
    public async Task<IActionResult> Get(Guid transactionId, CancellationToken ct)
    {
        var sale = await FindSale(transactionId, ct);
        var existing = await db.RetailReturns.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == Key(transactionId) && x.TransactionId == transactionId && x.ReturnNumber.StartsWith("FBR-"), ct);
        var shift = await CurrentShift(ct);
        var attempt = await RestaurantRefundAttempts.Latest(db, transactionId, ct);
        var canRefund = existing is null && attempt?.State != "pending" && Eligible(sale) && await IsClosedOrder(sale.Id, ct) &&
            !await db.RetailReturns.AnyAsync(x => x.TransactionId == sale.Id, ct) &&
            shift is not null && !await RestaurantRefundAttempts.HasPending(db, shift.Id, ct) && !await LaundryDepositRules.HasPendingRefund(db,shift.Id,ct) && await ExpectedCash(shift, ct) >= sale.Total;
        return Ok(new { sale.Id, amount = sale.Total, canRefund, shiftId = shift?.Id,
            refund = existing is null ? null : Receipt(existing),
            attempt = attempt?.State == "pending" ? attempt : null });
    }

    [HttpPost("{transactionId:guid}/prepare")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Prepare(Guid transactionId, RestaurantRefundRequest request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim() ?? "";
        if (request.RequestId == Guid.Empty || reason.Length < 3 || reason.Length > 200 || request.CashReturned)
            throw new TenantApiException(422, "RESTAURANT_REFUND_INVALID", "Siapkan refund sebelum menyerahkan uang.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        var sale = await FindSale(transactionId, ct);
        var previous = await RestaurantRefundAttempts.Latest(db, transactionId, ct);
        if (previous?.State == "pending")
        {
            if (previous.RequestId == request.RequestId && previous.ActorId == ActorId &&
                previous.Amount == request.Amount && previous.Reason == reason) return Ok(previous);
            throw new TenantApiException(409, "RESTAURANT_REFUND_PENDING", "Refund sedang direkonsiliasi. Jangan menyerahkan uang lagi.");
        }
        if (previous?.RequestId == request.RequestId ||
            await db.CashMovements.AnyAsync(x => x.RequestId == request.RequestId, ct) ||
            await db.RetailReturns.AnyAsync(x => x.TransactionId == sale.Id, ct) ||
            !Eligible(sale) || request.Amount != sale.Total || !await IsClosedOrder(sale.Id, ct))
            throw new TenantApiException(409, "RESTAURANT_REFUND_UNAVAILABLE", "Refund tidak tersedia atau referensi sudah digunakan.");
        var shift = await CurrentShift(ct);
        if (shift is null || await RestaurantRefundAttempts.HasPending(db, shift.Id, ct) || await LaundryDepositRules.HasPendingRefund(db,shift.Id,ct) || await ExpectedCash(shift, ct) < sale.Total)
            throw new TenantApiException(409, "RESTAURANT_REFUND_CASH_REQUIRED", "Shift aktif, kas mencukupi, dan tanpa refund pending diperlukan.");
        var attempt = new RestaurantRefundAttempt(sale.Id, request.RequestId, ActorId, shift.Id, sale.Total, reason, "pending");
        RestaurantRefundAttempts.Append(db, TenantId, ActorId, attempt);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(attempt);
    }

    [HttpPost("{transactionId:guid}/abandon")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Abandon(Guid transactionId, AbandonRestaurantRefund request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim() ?? "";
        if (reason.Length < 3 || reason.Length > 200)
            throw new TenantApiException(422, "RESTAURANT_REFUND_INVALID", "Alasan rekonsiliasi wajib diisi.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        await FindSale(transactionId, ct);
        var attempt = await RestaurantRefundAttempts.Latest(db, transactionId, ct);
        if (attempt is null || attempt.State != "pending" || attempt.RequestId != request.RequestId)
            throw new TenantApiException(409, "RESTAURANT_REFUND_STALE", "Status refund berubah. Periksa status.");
        RestaurantRefundAttempts.Append(db, TenantId, ActorId, attempt with { State = "abandoned", ResolutionReason = reason });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(new { state = "abandoned" });
    }

    [HttpPost("{transactionId:guid}")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Confirm(Guid transactionId, RestaurantRefundRequest request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim() ?? "";
        if (request.RequestId == Guid.Empty || reason.Length < 3 || reason.Length > 200 || !request.CashReturned)
            throw new TenantApiException(422, "RESTAURANT_REFUND_INVALID", "Konfirmasi pengembalian uang fisik dan alasan wajib diisi.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        var sale = await FindSale(transactionId, ct);
        var existing = await db.RetailReturns.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == Key(transactionId) && x.TransactionId == transactionId && x.ReturnNumber.StartsWith("FBR-"), ct);
        if (existing is not null)
        {
            var movement = await db.CashMovements.AsNoTracking().SingleOrDefaultAsync(x => x.RetailReturnId == existing.Id, ct);
            if (existing.TransactionId != sale.Id || existing.CreatedByUserId != ActorId || existing.RefundAmount != request.Amount ||
                existing.Reason != reason || movement?.RequestId != request.RequestId)
                throw new TenantApiException(409, "RESTAURANT_REFUND_EXISTS", "Refund sudah tercatat. Periksa riwayat sebelum mengembalikan uang lagi.");
            return Ok(Receipt(existing));
        }
        if (!Eligible(sale) || request.Amount != sale.Total || !await IsClosedOrder(sale.Id, ct) ||
            await db.RetailReturns.AnyAsync(x => x.TransactionId == sale.Id, ct))
            throw new TenantApiException(409, "RESTAURANT_REFUND_UNAVAILABLE", "Hanya struk tunai penuh dari pesanan selesai tanpa retur atau poin yang dapat direfund.");
        var attempt = await RestaurantRefundAttempts.Latest(db, sale.Id, ct);
        var shift = await CurrentShift(ct);
        if (attempt is null || attempt.State != "pending" || attempt.RequestId != request.RequestId ||
            attempt.ActorId != ActorId || attempt.ShiftId != shift?.Id || attempt.Amount != request.Amount || attempt.Reason != reason)
            throw new TenantApiException(409, "RESTAURANT_REFUND_PENDING", "Selesaikan percobaan refund yang sama pada shift asal.");
        if (shift is null || await ExpectedCash(shift, ct) < sale.Total)
            throw new TenantApiException(409, "RESTAURANT_REFUND_CASH_REQUIRED", "Shift aktif dan kas mencukupi diperlukan.");
        if (await db.CashMovements.AnyAsync(x => x.RequestId == request.RequestId, ct))
            throw new TenantApiException(409, "RESTAURANT_REFUND_REFERENCE_USED", "Referensi kas sudah digunakan.");
        var refund = new RetailReturn {
            TenantId = TenantId, ReturnNumber = $"FBR-{Guid.NewGuid():N}", IdempotencyKey = Key(sale.Id),
            TransactionId = sale.Id, TransactionNumber = sale.NoTrx, Type = RetailReturnTypes.Return,
            Reason = reason, Notes = "Restaurant full cash refund; no restock", RefundAmount = sale.Total,
            CreatedByUserId = ActorId, CreatedByName = actor.Nama ?? actor.Username ?? ""
        };
        decimal cumulative = 0, allocated = 0;
        foreach (var item in sale.Items.OrderBy(x => x.Id))
        {
            cumulative += item.Subtotal;
            var next = decimal.Round(sale.Total * cumulative / sale.Subtotal, 2, MidpointRounding.AwayFromZero);
            refund.Items.Add(new RetailReturnItem {
                TenantId = TenantId, TransactionItemId = item.Id, ProductId = item.ProductId,
                ProductName = item.Nama, OriginalVariantId = item.ProductVariantId, OriginalVariantSku = item.VariantSku,
                OriginalVariantLabel = item.VariantLabel, Quantity = item.Qty, OriginalUnitPrice = item.HargaJual,
                RefundAmount = next - allocated, Restock = false
            });
            allocated = next;
        }
        db.RetailReturns.Add(refund);
        db.CashMovements.Add(new CashMovement { TenantId = TenantId, RegisterShiftId = shift.Id,
            RequestId = request.RequestId, ActorUserId = ActorId, Kind = "refund",
            Amount = sale.Total, RetailReturnId = refund.Id, Reason = reason });
        db.TenantAuditEvents.Add(new TenantAuditEvent { TenantId = TenantId, ActorUserId = ActorId,
            EventType = "RESTAURANT_FULL_REFUND", Metadata = JsonSerializer.Serialize(new {
                transactionId = sale.Id, refundId = refund.Id, shiftId = shift.Id, amount = sale.Total, reason }) });
        RestaurantRefundAttempts.Append(db, TenantId, ActorId, attempt with { State = "confirmed" });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(Receipt(refund));
    }
}
