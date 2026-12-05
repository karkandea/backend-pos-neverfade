using System.Text.Json;
using Microsoft.Extensions.Configuration;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Laundry;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Laundry;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed class LaundryDepositRulesTests
{
    [Fact]
    public void DepositRequiresBothReleaseGateAndTenantAllowlist()
    {
        var tenant = Guid.NewGuid();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["LaundryDeposits:EnabledTenantIds"] = tenant.ToString()
        }).Build();
        Assert.False(LaundryDepositRules.Enabled(config, tenant));
        config["LaundryDeposits:SettlementReady"] = "true";
        Assert.True(LaundryDepositRules.Enabled(config, tenant));
        Assert.False(LaundryDepositRules.Enabled(config, Guid.NewGuid()));
    }

    [Fact]
    public void OnlyConfirmedDepositReducesOutstanding()
    {
        var order = new LaundryWorkOrder { Items = new List<LaundryWorkOrderItem>
            { new() { Subtotal = 100000m } } };
        var dp = new LaundryDeposit(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),40000m,DateTime.UtcNow);
        order.DepositJson = JsonSerializer.Serialize(dp);
        Assert.Equal(100000m,LaundryDepositRules.Outstanding(order));
        order.DepositJson = JsonSerializer.Serialize(dp with {ConfirmedAt = DateTime.UtcNow,CashMovementId = Guid.NewGuid()});
        Assert.Equal(60000m,LaundryDepositRules.Outstanding(order));
        order.PaymentStatus=LaundryConstants.PaymentPaid;
        Assert.Equal(0m,LaundryDepositRules.Outstanding(order));
    }

    [Fact]
    public void SettlementRecognizesFullSaleButReceivesOnlyOutstandingCash()
    {
        var amounts=LaundryDepositRules.SettlementAmounts(100000m,40000m,70000m);
        Assert.Equal(60000m,amounts.Due);
        Assert.Equal(110000m,amounts.CombinedTender);
        Assert.Equal(10000m,amounts.Change);
        Assert.Equal(100000m,amounts.CombinedTender-amounts.Change);
        Assert.Equal(100000m,40000m+amounts.Due);
        Assert.Throws<TenantApiException>(()=>LaundryDepositRules.SettlementAmounts(100000m,40000m,59999m));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100)]
    [InlineData(101)]
    public void InvalidDepositAmountIsRejected(int amount) =>
        Assert.Throws<TenantApiException>(()=>LaundryDepositRules.ValidateAmount(amount,100m));
}
