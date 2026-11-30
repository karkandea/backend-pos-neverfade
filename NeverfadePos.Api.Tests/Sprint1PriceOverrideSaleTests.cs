using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Outlet;
using NeverfadePos.Api.DTOs.Sales;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed partial class AdvancedRetailApiTests
{
    [Fact]
    public async Task PriceOverride_QuoteAndCashCommitPersistPrivilegedAudit()
    {
        await using var factory = new AdvancedRetailFactory();
        await EnableFashionRetailAsync(factory);
        using var owner = await AuthClientAsync(factory, "owner");
        using var admin = await AuthClientAsync(factory, "admin");
        var priced = await CreatePricedVariantAsync(owner, "S1-PRICE-OVERRIDE");
        var outlet = Assert.Single((await owner.GetFromJsonAsync<List<OutletDto>>("/api/outlets"))!);
        owner.DefaultRequestHeaders.Add("X-Outlet-Id", outlet.Id.ToString());
        admin.DefaultRequestHeaders.Add("X-Outlet-Id", outlet.Id.ToString());
        var denied = await admin.PostAsJsonAsync("/api/v2/sales/quotes", new { outletId = outlet.Id,
            lines = new[] { new { productId = priced.Product.Id, variantId = priced.Variant.Id, quantity = 1m,
                priceAdjustment = new { unitPrice = 75m, reason = "Promo" } } } });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var missingReason = await owner.PostAsJsonAsync("/api/v2/sales/quotes", new { outletId = outlet.Id,
            lines = new[] { new { productId = priced.Product.Id, variantId = priced.Variant.Id, quantity = 1m,
                priceAdjustment = new { unitPrice = 75m, reason = " " } } } });
        Assert.Equal(HttpStatusCode.BadRequest, missingReason.StatusCode);
        var quoteResponse = await owner.PostAsJsonAsync("/api/v2/sales/quotes", new { outletId = outlet.Id,
            lines = new[] { new { productId = priced.Product.Id, variantId = priced.Variant.Id, quantity = 1m,
                priceAdjustment = new { unitPrice = 75m, reason = "Promo khusus", internalNote = "Disetujui owner" } } } });
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode);
        var quote = (await quoteResponse.Content.ReadFromJsonAsync<SaleQuoteResponseDto>())!.Data;
        var line = Assert.Single(quote.Lines);
        Assert.Equal(100m, line.ReferenceUnitPrice);
        Assert.Equal(75m, line.UnitPrice);
        Assert.Equal(75m, line.Subtotal);
        Assert.Equal("override", line.PriceSource);
        Assert.NotNull(line.PriceAdjustmentId);
        owner.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var commit = await owner.PostAsJsonAsync("/api/v2/sales/cash", new
            { quoteId = quote.QuoteId, quoteVersion = quote.QuoteVersion, amountReceived = quote.Total });
        Assert.Equal(HttpStatusCode.OK, commit.StatusCode);
        var sale = (await commit.Content.ReadFromJsonAsync<CashSaleResponseDto>())!.Data;
        var soldLine = Assert.Single(sale.Items);
        Assert.Equal(75m, soldLine.HargaJual);
        Assert.Equal(100m, soldLine.ReferenceUnitPrice);
        Assert.Equal("override", soldLine.PriceSource);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantId = await db.Tenants.Select(x => x.Id).SingleAsync();
        using var tenantScope = scope.ServiceProvider.GetRequiredService<ITrustedTenantExecutionScope>()
            .Begin(tenantId, "s1-price-override-audit");
        var audit = await db.PriceAdjustments.SingleAsync(x => x.Id == line.PriceAdjustmentId);
        Assert.Equal(sale.Id, audit.TransactionId);
        Assert.Equal(soldLine.TransactionItemId, audit.TransactionItemId);
        Assert.Equal(100m, audit.ReferenceUnitPrice);
        Assert.Equal(75m, audit.AdjustedUnitPrice);
        Assert.Equal("Promo khusus", audit.Reason);
    }
}
