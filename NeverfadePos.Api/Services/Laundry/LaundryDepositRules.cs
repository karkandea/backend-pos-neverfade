using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Laundry;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Services.Laundry;
internal static class LaundryDepositRules
{
    public static LaundryDeposit? Read(string? json) => json is null ? null : JsonSerializer.Deserialize<LaundryDeposit>(json);
    public static bool Enabled(IConfiguration config, Guid tenantId) =>
        config.GetValue<bool>("LaundryDeposits:SettlementReady") &&
        (config["LaundryDeposits:EnabledTenantIds"] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(x => Guid.TryParse(x, out var id) && id == tenantId);
    public static LaundrySettlementAttempt? ReadFullPayment(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<LaundrySettlementAttempt>(json);

    public static bool FullPaymentEnabled(IConfiguration config, Guid tenantId) =>
        config.GetValue<bool>("LaundryFullPayments:Ready") &&
        (config["LaundryFullPayments:EnabledTenantIds"] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(x => Guid.TryParse(x,out var id) && id==tenantId);

    public static (decimal Due, decimal CombinedTender, decimal Change) FullPaymentAmounts(decimal total, decimal cash)
    {
        if(total<=0 || total>1000000000000m || decimal.Round(total,2)!=total ||
            cash<total || cash>1000000000000m || decimal.Round(cash,2)!=cash)
            throw new TenantApiException(422,"LAUNDRY_FULL_PAYMENT_AMOUNT_INVALID","Nominal pembayaran penuh tidak valid.");
        return (total,cash,cash-total);
    }

    public static void ValidateAmount(decimal amount, decimal total)
    {
        if (amount <= 0 || amount >= total || decimal.Round(amount,2) != amount || amount > 1000000000000m)
            throw new TenantApiException(422,"LAUNDRY_DEPOSIT_AMOUNT_INVALID","DP harus lebih dari nol dan kurang dari total tagihan.");
    }
    public static (decimal Due, decimal CombinedTender, decimal Change) SettlementAmounts(decimal total, decimal deposit, decimal cash)
    {
        var due=total-deposit;
        ValidateAmount(deposit,total);
        if(cash<due || cash>1000000000000m || decimal.Round(cash,2)!=cash)
            throw new TenantApiException(422,"LAUNDRY_SETTLEMENT_AMOUNT_INVALID","Nominal tunai tidak mencukupi atau tidak valid.");
        return (due,deposit+cash,cash-due);
    }
    public static decimal LiabilityAt(LaundryDeposit? deposit, DateTime exclusiveEnd) =>
        deposit?.ConfirmedAt is DateTime received && received < exclusiveEnd &&
        !(deposit.Settlement?.ConfirmedAt is DateTime settled && settled < exclusiveEnd) &&
        !(deposit.Refund?.ConfirmedAt is DateTime refunded && refunded < exclusiveEnd)
            ? deposit.Amount : 0m;

    public static async Task<bool> HasPendingRefund(AppDbContext db, Guid shiftId, CancellationToken ct)
    {
        var reference=shiftId.ToString();
        var rows=await db.LaundryWorkOrders.AsNoTracking().Where(x=>x.DepositJson!=null &&
            x.DepositJson.Contains(reference)).Select(x=>x.DepositJson).ToListAsync(ct);
        return rows.Any(json=>Read(json)?.Refund is {ConfirmedAt:null} refund && refund.ShiftId==shiftId);
    }

    public static decimal Outstanding(LaundryWorkOrder order) =>
        order.PaymentStatus == LaundryConstants.PaymentPaid || order.Status == LaundryConstants.StatusCancelled ? 0m :
        decimal.Round(order.Items.Sum(x=>x.Subtotal) - (Read(order.DepositJson) is { ConfirmedAt: not null } paid ? paid.Amount : 0m),
            2,MidpointRounding.AwayFromZero);
}
