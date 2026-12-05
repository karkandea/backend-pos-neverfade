using System.Text.Json;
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
    public static decimal Outstanding(LaundryWorkOrder order) =>
        order.PaymentStatus == LaundryConstants.PaymentPaid ? 0m :
        decimal.Round(order.Items.Sum(x=>x.Subtotal) - (Read(order.DepositJson) is { ConfirmedAt: not null } paid ? paid.Amount : 0m),
            2,MidpointRounding.AwayFromZero);
}
