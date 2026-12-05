using System.Text.Json;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Laundry;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Laundry;
using Xunit;
namespace NeverfadePos.Api.Tests;
public sealed class LaundryPickupRulesTests
{
    [Fact]
    public void RequiresEveryBagExactlyOnce()
    {
        var order=new LaundryWorkOrder();
        var bags=LaundryBags.Create(order.Id,2);
        order.BagsJson=JsonSerializer.Serialize(bags);
        var request=new LaundryPickupRequest(Guid.NewGuid(),"Fixture","customer","ORDER",
            bags.Select(x=>x.Code.ToLowerInvariant()).Reverse().ToList(),true);
        Assert.Equal(bags.Select(x=>x.Code),LaundryPickupRules.Codes(request,order));
        Assert.Throws<TenantApiException>(()=>LaundryPickupRules.Codes(request with {BagCodes=[bags[0].Code]},order));
        Assert.Throws<TenantApiException>(()=>LaundryPickupRules.Codes(request with {BagCodes=[bags[0].Code,bags[0].Code]},order));
        Assert.Throws<TenantApiException>(()=>LaundryPickupRules.Codes(request with {BagCodes=LaundryBags.Create(Guid.NewGuid(),2).Select(x=>x.Code).ToList()},order));
    }

    [Fact]
    public void RequiresReadyPaidQualityAndPhysicalConfirmation()
    {
        var order=new LaundryWorkOrder{Status=LaundryConstants.StatusReady,PaymentStatus=LaundryConstants.PaymentPaid,
            TransactionId=Guid.NewGuid(),ServicePlanJson="{}"};
        var request=new LaundryPickupRequest(Guid.NewGuid(),"Fixture","customer","ORDER",[],true);
        Assert.Throws<TenantApiException>(()=>LaundryPickupRules.Validate(order,request));
        order.QualityCheckJson=JsonSerializer.Serialize(new LaundryQualityCheck(1,"passed","",DateTime.UtcNow,"Fixture"));
        LaundryPickupRules.Validate(order,request);
        Assert.Throws<TenantApiException>(()=>LaundryPickupRules.Validate(order,request with {PhysicallyVerified=false}));
        order.PaymentStatus=LaundryConstants.PaymentUnpaid;
        Assert.Throws<TenantApiException>(()=>LaundryPickupRules.Validate(order,request));
    }

    [Fact]
    public void RequiresDepositSettlementToMatchLinkedTransaction()
    {
        var order=new LaundryWorkOrder{Status=LaundryConstants.StatusReady,PaymentStatus=LaundryConstants.PaymentPaid,
            TransactionId=Guid.NewGuid()};
        var dp=new LaundryDeposit(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),10000m,DateTime.UtcNow,DateTime.UtcNow,Guid.NewGuid());
        order.DepositJson=JsonSerializer.Serialize(dp);
        var request=new LaundryPickupRequest(Guid.NewGuid(),"Fixture","representative","ORDER",[],true);
        Assert.Throws<TenantApiException>(()=>LaundryPickupRules.Validate(order,request));
        order.DepositJson=JsonSerializer.Serialize(dp with {Settlement=new LaundrySettlementAttempt(Guid.NewGuid(),
            Guid.NewGuid(),Guid.NewGuid(),15000m,DateTime.UtcNow,order.TransactionId,DateTime.UtcNow)});
        LaundryPickupRules.Validate(order,request);
    }
}
