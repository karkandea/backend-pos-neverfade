using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Restaurant;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Restaurant;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed class RestaurantSplitRoundingTests
{
    [Fact]
    public void AllocatedMoney_EqualsRoundedOrderTotal()
    {
        var item = new RestaurantOrderItem { Id = Guid.NewGuid(), ProductId = Guid.NewGuid(),
            Nama = "Fixture", HargaJual = .05m, Qty = 3, KitchenStatus = RestaurantConstants.KitchenQueued };
        var order = new RestaurantOrder { Items = new List<RestaurantOrderItem> { item } };
        var request = new RestaurantSplitRequest(Guid.NewGuid(), 1,
            new() { new() { new(item.Id, 1) }, new() { new(item.Id, 1) }, new() { new(item.Id, 1) } }, 10m, 11m);
        var actor = Guid.NewGuid();
        var plan = RestaurantSplitRules.Create(order, request, actor, 11m);
        Assert.Equal(.15m, plan.Subtotal);
        Assert.Equal(.02m, plan.DiscountAmount);
        Assert.Equal(.01m, plan.TaxAmount);
        Assert.Equal(.14m, plan.Total!.Value);
        Assert.Equal(plan.DiscountAmount, plan.Checks.Sum(x => x.DiscountAmount));
        Assert.Equal(plan.TaxAmount, plan.Checks.Sum(x => x.TaxAmount));
        Assert.Equal(plan.Total.Value, plan.Checks.Sum(x => x.Total!.Value));
        Assert.All(plan.Checks, x => Assert.Equal(x.Subtotal - x.DiscountAmount + x.TaxAmount, x.Total!.Value));
        Assert.True(RestaurantSplitRules.Matches(plan, request, actor));
        Assert.False(RestaurantSplitRules.Matches(plan, request with { DiscountRate = 11m }, actor));
        Assert.Throws<TenantApiException>(() => RestaurantSplitRules.Create(order, request, actor, 10m));
    }

    [Fact]
    public void FullDiscount_DoesNotProduceNegativeCheckOrTax()
    {
        var item = new RestaurantOrderItem { Id = Guid.NewGuid(), ProductId = Guid.NewGuid(),
            Nama = "Fixture", HargaJual = .05m, Qty = 2, KitchenStatus = RestaurantConstants.KitchenQueued };
        var order = new RestaurantOrder { Items = new List<RestaurantOrderItem> { item } };
        var request = new RestaurantSplitRequest(Guid.NewGuid(), 1,
            new() { new() { new(item.Id, 1) }, new() { new(item.Id, 1) } }, 100m, 11m);
        var plan = RestaurantSplitRules.Create(order, request, Guid.NewGuid(), 11m);
        Assert.Equal(0m, plan.Total!.Value);
        Assert.All(plan.Checks, x => { Assert.Equal(0m, x.TaxAmount); Assert.Equal(0m, x.Total!.Value); });
    }
}
