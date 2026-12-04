using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Laundry;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Laundry;
using Xunit;
namespace NeverfadePos.Api.Tests;

public sealed class LaundryQualityTests
{
    [Fact]
    public void ConfiguredOrdersRequireQualityCheck()
    {
        var order = new LaundryWorkOrder();
        Assert.False(LaundryQuality.Required(order));
        order.BagsJson = "[]";
        Assert.True(LaundryQuality.Required(order));
    }

    [Fact]
    public void FailedQualityRequiresReasonAndStaysInProgress()
    {
        var request = new LaundryQualityRequest(Guid.NewGuid(),0,"failed","Noda tersisa");
        LaundryQuality.Validate(request,"in_progress","in_progress",0);
        Assert.Throws<TenantApiException>(()=>LaundryQuality.Validate(request with {Reason=""},"in_progress","in_progress",0));
        Assert.Throws<TenantApiException>(()=>LaundryQuality.Validate(request,"ready","in_progress",0));
    }

    [Fact]
    public void PassedQualityMustUseCurrentRevisionAndInProgressOrder()
    {
        var request = new LaundryQualityRequest(Guid.NewGuid(),1,"passed",null);
        LaundryQuality.Validate(request,"ready","in_progress",1);
        Assert.Throws<TenantApiException>(()=>LaundryQuality.Validate(request,"ready","in_progress",2));
        Assert.Throws<TenantApiException>(()=>LaundryQuality.Validate(request,"ready","received",1));
    }
}
