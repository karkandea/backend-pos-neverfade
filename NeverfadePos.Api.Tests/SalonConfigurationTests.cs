using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Salon;
using NeverfadePos.Api.Services.Salon;
using Xunit;
namespace NeverfadePos.Api.Tests;
public sealed class SalonConfigurationTests
{
    [Fact]
    public void ValidProfilePreservesDurationBufferAndNormalizesChair()
    {
        var product=Guid.NewGuid();
        var employee=Guid.NewGuid();
        var config=new SalonConfiguration([new(product,30,10,[employee])],[new(Guid.NewGuid()," a-01 ",true)]);
        var saved=SalonConfigurationRules.Normalize(config,new(){product},new(){employee});
        Assert.Equal(30,saved.Services[0].DurationMinutes);
        Assert.Equal(10,saved.Services[0].BufferMinutes);
        Assert.Equal(employee,Assert.Single(saved.Services[0].StaffIds));
        Assert.Equal("A-01",saved.Chairs[0].Code);
    }

    [Fact]
    public void RejectsUnknownStaffAndDuplicateChairCodes()
    {
        var product=Guid.NewGuid();
        var employee=Guid.NewGuid();
        var config=new SalonConfiguration([new(product,30,10,[employee])],[new(Guid.NewGuid(),"A",true)]);
        Assert.Throws<TenantApiException>(()=>SalonConfigurationRules.Normalize(config,new(){product},new()));
        Assert.Throws<TenantApiException>(()=>SalonConfigurationRules.Normalize(config with {
            Chairs=[new(Guid.NewGuid(),"A",true),new(Guid.NewGuid()," a ",false)]
        },new(){product},new(){employee}));
        Assert.Throws<TenantApiException>(()=>SalonConfigurationRules.Normalize(config with {
            Services=[new(product,0,10,[employee])]
        },new(){product},new(){employee}));
    }
}
