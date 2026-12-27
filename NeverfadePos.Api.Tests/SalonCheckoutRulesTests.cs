using NeverfadePos.Api.Common;
using NeverfadePos.Api.Services.Salon;
using Xunit;
namespace NeverfadePos.Api.Tests;
public sealed class SalonCheckoutRulesTests
{
    [Fact]
    public void ExactAndOverpaymentReturnCorrectChange()
    {
        Assert.Equal(0m,SalonCheckoutRules.Change(85000m,85000m));
        Assert.Equal(15000m,SalonCheckoutRules.Change(85000m,100000m));
    }
    [Theory]
    [InlineData(100,99)]
    [InlineData(0,100)]
    [InlineData(-1,100)]
    public void RejectInvalidTender(int total,int cash)
    {
        Assert.Throws<TenantApiException>(()=>SalonCheckoutRules.Change(total,cash));
    }
    [Fact]
    public void RejectSubcentAndExcessiveAmounts()
    {
        Assert.Throws<TenantApiException>(()=>SalonCheckoutRules.Change(100m,100.001m));
        Assert.Throws<TenantApiException>(()=>SalonCheckoutRules.Change(100m,1000000000001m));
    }
}
