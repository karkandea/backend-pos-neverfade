using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Outlet;
using NeverfadePos.Api.DTOs.Retail;
using NeverfadePos.Api.DTOs.Sales;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed partial class AdvancedRetailApiTests
{
    [Fact]
    public async Task PriceOverridePolicy_OwnerControlsAdminDelegationAndCashierCannotChangeIt()
    {
        await using var factory = new AdvancedRetailFactory();
        await EnableFashionRetailAsync(factory);
        using var owner = await AuthClientAsync(factory, "owner");
        using var admin = await AuthClientAsync(factory, "admin");
        using var cashier = await AuthClientAsync(factory, "kasir");
        var ownerPolicy = await owner.GetFromJsonAsync<RetailPriceOverridePolicyDto>("/api/retail/price-override-policy");
        var adminPolicy = await admin.GetFromJsonAsync<RetailPriceOverridePolicyDto>("/api/retail/price-override-policy");
        Assert.True(ownerPolicy!.CanOverride);
        Assert.False(adminPolicy!.CanOverride);
        var denied = await admin.PutAsJsonAsync("/api/retail/price-override-policy", new { enabled = true, allowedRoles = new[] { "admin" } });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var cashierDenied = await cashier.PutAsJsonAsync("/api/retail/price-override-policy", new { enabled = true, allowedRoles = new[] { "admin" } });
        Assert.Equal(HttpStatusCode.Forbidden, cashierDenied.StatusCode);
        var delegated = await owner.PutAsJsonAsync("/api/retail/price-override-policy", new { enabled = true, allowedRoles = new[] { "admin" } });
        Assert.Equal(HttpStatusCode.OK, delegated.StatusCode);
        var policy = (await delegated.Content.ReadFromJsonAsync<RetailPriceOverridePolicyDto>())!;
        Assert.Contains("owner", policy.AllowedRoles);
        Assert.Contains("admin", policy.AllowedRoles);
        Assert.True((await admin.GetFromJsonAsync<RetailPriceOverridePolicyDto>("/api/retail/price-override-policy"))!.CanOverride);
        Assert.False((await cashier.GetFromJsonAsync<RetailPriceOverridePolicyDto>("/api/retail/price-override-policy"))!.CanOverride);
    }
}
