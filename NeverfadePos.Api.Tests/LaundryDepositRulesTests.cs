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
    public void FullPaymentHasIndependentReleaseGate()
    {
        var tenant=Guid.NewGuid();
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["LaundryFullPayments:EnabledTenantIds"]=tenant.ToString()
        }).Build();
        Assert.False(LaundryDepositRules.FullPaymentEnabled(config,tenant));
        config["LaundryFullPayments:Ready"]="true";
        Assert.True(LaundryDepositRules.FullPaymentEnabled(config,tenant));
        Assert.False(LaundryDepositRules.FullPaymentEnabled(config,Guid.NewGuid()));
        Assert.False(LaundryDepositRules.Enabled(config,tenant));
    }

    [Fact]
    public void FullPaymentCashAndChangeMatchOrderWithoutDeposit()
    {
        var amounts=LaundryDepositRules.FullPaymentAmounts(45000m,50000m);
        Assert.Equal(45000m,amounts.Due);
        Assert.Equal(50000m,amounts.CombinedTender);
        Assert.Equal(5000m,amounts.Change);
        Assert.Throws<TenantApiException>(()=>LaundryDepositRules.FullPaymentAmounts(45000m,44999m));
        Assert.Throws<TenantApiException>(()=>LaundryDepositRules.FullPaymentAmounts(0m,50000m));
        Assert.Throws<TenantApiException>(()=>LaundryDepositRules.FullPaymentAmounts(45000m,50000.001m));
    }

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
    public void DepositLiabilityFollowsReceiptAndRefundDates()
    {
        var received=new DateTime(2026,12,1,3,0,0,DateTimeKind.Utc);
        var refundDate=received.AddDays(3);
        var deposit=new LaundryDeposit(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),40000m,
            received,received,Guid.NewGuid());
        Assert.Equal(0m,LaundryDepositRules.LiabilityAt(deposit,received));
        Assert.Equal(40000m,LaundryDepositRules.LiabilityAt(deposit,received.AddHours(1)));
        var refund=new LaundryDepositRefund(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),40000m,
            "Fixture refund",refundDate);
        deposit=deposit with {Refund=refund};
        Assert.Equal(40000m,LaundryDepositRules.LiabilityAt(deposit,refundDate.AddHours(1)));
        deposit=deposit with {Refund=refund with {ConfirmedAt=refundDate,CashMovementId=Guid.NewGuid()}};
        Assert.Equal(40000m,LaundryDepositRules.LiabilityAt(deposit,refundDate));
        Assert.Equal(0m,LaundryDepositRules.LiabilityAt(deposit,refundDate.AddHours(1)));
        var order=new LaundryWorkOrder {Status=LaundryConstants.StatusCancelled,DepositJson=JsonSerializer.Serialize(deposit)};
        Assert.Equal(0m,LaundryDepositRules.Outstanding(order));
    }

    [Fact]
    public void SettledDepositLiabilityEndsOnlyAtConfirmedSettlement()
    {
        var received=new DateTime(2026,12,1,3,0,0,DateTimeKind.Utc);
        var settled=received.AddDays(1);
        var dp=new LaundryDeposit(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),40000m,received,received,Guid.NewGuid(),
            new LaundrySettlementAttempt(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),60000m,settled));
        Assert.Equal(40000m,LaundryDepositRules.LiabilityAt(dp,settled.AddHours(1)));
        dp=dp with {Settlement=dp.Settlement! with {ConfirmedAt=settled,TransactionId=Guid.NewGuid()}};
        Assert.Equal(40000m,LaundryDepositRules.LiabilityAt(dp,settled));
        Assert.Equal(0m,LaundryDepositRules.LiabilityAt(dp,settled.AddHours(1)));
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
