using NeverfadePos.Api.Common;
using NeverfadePos.Api.Services.Salon;
using Xunit;
namespace NeverfadePos.Api.Tests;
public sealed class SalonCommissionRulesTests
{
    [Fact]
    public void CommissionUsesPaidServiceValueAndRoundsToCents()
    {
        Assert.Equal(15000m,SalonCommissionRules.Calculate(100000m,15m));
        Assert.Equal(0m,SalonCommissionRules.Calculate(100000m,0m));
        Assert.Equal(100000m,SalonCommissionRules.Calculate(100000m,100m));
        Assert.Equal(0.01m,SalonCommissionRules.Calculate(0.05m,10m));
    }
    [Fact]
    public void InvalidPercentIsRejected()
    {
        Assert.Throws<TenantApiException>(()=>SalonCommissionRules.Calculate(100m,101m));
        Assert.Throws<TenantApiException>(()=>SalonCommissionRules.Calculate(100m,-1m));
        Assert.Throws<TenantApiException>(()=>SalonCommissionRules.Calculate(100m,1.001m));
    }
}
