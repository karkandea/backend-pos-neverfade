using NeverfadePos.Api.Common;
using NeverfadePos.Api.Services.Laundry;
using Xunit;
namespace NeverfadePos.Api.Tests;
public sealed class LaundryBagTests
{
    [Fact]
    public void CodesAreDeterministicAndUniquePerOrder()
    {
        var id = Guid.NewGuid();
        var bags = LaundryBags.Create(id, 20);
        Assert.Equal(20, bags.Select(x => x.Code).Distinct().Count());
        Assert.Equal(bags, LaundryBags.Create(id,20));
        Assert.Empty(bags.Select(x=>x.Code).Intersect(LaundryBags.Create(Guid.NewGuid(),20).Select(x=>x.Code)));
        Assert.All(bags, bag => {
            var parsed=LaundryBags.Parse(bag.Code.ToLowerInvariant());
            Assert.Equal(id,parsed.OrderId);
            Assert.Equal(bag.Code,parsed.Code);
        });
    }
    [Fact]
    public void InvalidLabelsAndRackCodesAreRejected()
    {
        Assert.Throws<TenantApiException>(()=>LaundryBags.Create(Guid.NewGuid(),21));
        Assert.Throws<TenantApiException>(()=>LaundryBags.Parse("LDB-invalid-01"));
        Assert.Equal("A-01",LaundryBags.NormalizeRack(" a-01 "));
        Assert.Throws<TenantApiException>(()=>LaundryBags.NormalizeRack("<invalid>"));
    }
}
