using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CashierPriceApproval_RequiresExactOwnerDecision(bool approve)
    {
        await using var factory = new AdvancedRetailFactory();
        await EnableFashionRetailAsync(factory);
        using var owner = await AuthClientAsync(factory, "owner");
        using var cashier = await AuthClientAsync(factory, "kasir");
        var priced = await CreatePricedVariantAsync(owner, "S2-APPROVAL");
        var outlet = Assert.Single((await owner.GetFromJsonAsync<List<OutletDto>>("/api/outlets"))!);
        foreach (var client in new[] { owner, cashier })
            client.DefaultRequestHeaders.Add("X-Outlet-Id", outlet.Id.ToString());

        var quoteResponse = await cashier.PostAsJsonAsync("/api/v2/sales/quotes", new {
            outletId = outlet.Id, requestPriceApproval = true,
            lines = new[] { new { productId = priced.Product.Id, variantId = priced.Variant.Id,
                quantity = 1m, lineKey = Guid.NewGuid().ToString(), priceAdjustment = new { unitPrice = 75m, reason = "Promo" } } }
        });
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode);
        var quote = (await quoteResponse.Content.ReadFromJsonAsync<SaleQuoteResponseDto>())!.Data;
        Assert.Equal("pending_approval", quote.Status);
        Assert.True(quote.ApprovalRequired);
        cashier.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var tender = new { quoteId = quote.QuoteId, quoteVersion = quote.QuoteVersion, amountReceived = quote.Total };
        var pending = await cashier.PostAsJsonAsync("/api/v2/sales/cash/prepare", tender);
        Assert.Equal(HttpStatusCode.Conflict, pending.StatusCode);
        Assert.Contains("PRICE_APPROVAL_REQUIRED", await pending.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await cashier.PostAsJsonAsync("/api/v2/sales/cash", tender)).StatusCode);
        var path = $"/api/retail/price-approvals/{quote.QuoteId}/decision";
        var decision = new { quoteVersion = quote.QuoteVersion, approve, reason = "Owner review" };
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PostAsJsonAsync(path, decision)).StatusCode);
        var inbox = await owner.GetFromJsonAsync<JsonElement>("/api/retail/price-approvals");
        Assert.Equal(quote.QuoteId, Assert.Single(inbox.EnumerateArray()).GetProperty("quote").GetProperty("quoteId").GetGuid());
        var wrongVersion = await owner.PostAsJsonAsync(path, new { quoteVersion = Guid.NewGuid(), approve, reason = "Invalid" });
        Assert.Equal(HttpStatusCode.Conflict, wrongVersion.StatusCode);
        var result = await owner.PostAsJsonAsync(path, decision);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path, decision)).StatusCode);
        var refreshed = (await cashier.GetFromJsonAsync<SaleQuoteResponseDto>($"/api/v2/sales/quotes/{quote.QuoteId}"))!.Data;
        Assert.Equal(approve ? "quoted" : "rejected", refreshed.Status);
        Assert.NotNull(refreshed.ApprovalActorUserId);
        Assert.Equal("Owner review", refreshed.ApprovalDecisionReason);
        if (approve)
        {
            Assert.Equal(HttpStatusCode.OK, (await cashier.PostAsJsonAsync("/api/v2/sales/cash/prepare", tender)).StatusCode);
            var commit = await cashier.PostAsJsonAsync("/api/v2/sales/cash", tender);
            Assert.Equal(HttpStatusCode.OK, commit.StatusCode);
            var replay = await cashier.PostAsJsonAsync("/api/v2/sales/cash", tender);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            await AssertStockAsync(factory, priced.Product.Id, priced.Variant.Id, 9, 9);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Conflict, (await cashier.PostAsJsonAsync("/api/v2/sales/cash", tender)).StatusCode);
            await AssertStockAsync(factory, priced.Product.Id, priced.Variant.Id, 10, 10);
        }
    }
}
