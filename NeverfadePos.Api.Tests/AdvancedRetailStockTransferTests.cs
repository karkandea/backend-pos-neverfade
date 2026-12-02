using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Outlet;
using NeverfadePos.Api.DTOs.Product;
using NeverfadePos.Api.Entities;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed partial class AdvancedRetailApiTests
{
    [Fact]
    public async Task S4_TransferTransit_DiscrepancyAndReplay_DoNotDuplicateStock()
    {
        await using var factory = new AdvancedRetailFactory();
        using var main = await AuthClientAsync(factory, "owner");
        var product = await CreateProductAsync(main, "TRANSFER-01");
        var add = await main.PostAsJsonAsync("/api/stock-history", new
        {
            produkId = product.Id, tipe = "masuk", jumlah = 5, keterangan = "Transfer QA opening"
        });
        Assert.Equal(HttpStatusCode.OK, add.StatusCode);
        var outlets = (await main.GetFromJsonAsync<List<OutletDto>>("/api/outlets"))!;
        var origin = Assert.Single(outlets.Where(x => x.IsDefault));
        main.DefaultRequestHeaders.Add("X-Outlet-Id", origin.Id.ToString());
        var create = await main.PostAsJsonAsync("/api/outlets", new CreateOutletDto
        {
            Code = "TRANSFER-BRANCH", Name = "Transfer Branch", Address = "", Phone = "", IsDefault = false
        });
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        var branch = (await create.Content.ReadFromJsonAsync<OutletDto>())!;
        using var receiver = await AuthClientAsync(factory, "owner");
        receiver.DefaultRequestHeaders.Add("X-Outlet-Id", branch.Id.ToString());
        using var cashier = await AuthClientAsync(factory, "kasir");
        var send = new
        {
            requestId = Guid.NewGuid(), sourceOutletId = origin.Id, destinationOutletId = branch.Id,
            reason = "Redistribusi QA", lines = new[] { new { productId = product.Id, quantity = 3 } }
        };
        var disabled = await main.PostAsJsonAsync("/api/stock-transfers", send);
        Assert.Equal(HttpStatusCode.Forbidden, disabled.StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantId = await db.Tenants.Where(x => x.Slug == "warung-lumpia-beef")
                .Select(x => x.Id).SingleAsync();
            factory.Services.GetRequiredService<IConfiguration>()["StockTransfers:EnabledTenantIds"] = tenantId.ToString();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PostAsJsonAsync("/api/stock-transfers", send)).StatusCode);
        var sent = await main.PostAsJsonAsync("/api/stock-transfers", send);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var transfer = (await sent.Content.ReadFromJsonAsync<StockTransfer>())!;
        Assert.Equal("in_transit", transfer.Status);
        Assert.Equal(3, Assert.Single(transfer.Lines).SentQuantity);
        Assert.Equal(2, (await main.GetFromJsonAsync<ProductDto>($"/api/products/{product.Id}"))!.Stok);
        Assert.Equal(0, (await receiver.GetFromJsonAsync<ProductDto>($"/api/products/{product.Id}"))!.Stok);
        var replay = await main.PostAsJsonAsync("/api/stock-transfers", send);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(transfer.Id, (await replay.Content.ReadFromJsonAsync<StockTransfer>())!.Id);
        var different = new
        {
            send.requestId, send.sourceOutletId, send.destinationOutletId, send.reason,
            lines = new[] { new { productId = product.Id, quantity = 4 } }
        };
        Assert.Equal(HttpStatusCode.Conflict, (await main.PostAsJsonAsync("/api/stock-transfers", different)).StatusCode);
        var path = $"/api/stock-transfers/{transfer.Id}/receive";
        var lines = new[] { new { lineId = transfer.Lines[0].Id, quantity = 2 } };
        Assert.Equal(HttpStatusCode.NotFound, (await main.PostAsJsonAsync(path, new { lines, discrepancyReason = "QA" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await receiver.PostAsJsonAsync(path, new { lines })).StatusCode);
        var received = await receiver.PostAsJsonAsync(path, new { lines, discrepancyReason = "1 unit kurang" });
        Assert.Equal(HttpStatusCode.OK, received.StatusCode);
        var result = (await received.Content.ReadFromJsonAsync<StockTransfer>())!;
        Assert.Equal("received_with_discrepancy", result.Status);
        Assert.Equal(2, result.Lines[0].ReceivedQuantity);
        Assert.Equal("1 unit kurang", result.DiscrepancyReason);
        var receiptReplay = await receiver.PostAsJsonAsync(path, new { lines, discrepancyReason = "1 unit kurang" });
        Assert.Equal(HttpStatusCode.OK, receiptReplay.StatusCode);
        Assert.Equal(2, (await main.GetFromJsonAsync<ProductDto>($"/api/products/{product.Id}"))!.Stok);
        Assert.Equal(2, (await receiver.GetFromJsonAsync<ProductDto>($"/api/products/{product.Id}"))!.Stok);
        Assert.Single((await main.GetFromJsonAsync<List<StockTransfer>>("/api/stock-transfers"))!);
        Assert.Single((await receiver.GetFromJsonAsync<List<StockTransfer>>("/api/stock-transfers"))!);

        var resolutionRoot = $"/api/stock-transfers/{transfer.Id}/reconciliation";
        var resolutionPath = resolutionRoot + "/" + transfer.Lines[0].Id;
        var recovered = new { recoveredQuantity = 1, reason = "Barang susulan dihitung fisik" };
        Assert.Equal(HttpStatusCode.NotFound, (await main.PostAsJsonAsync(resolutionPath, recovered)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PostAsJsonAsync(resolutionPath, recovered)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await receiver.PostAsJsonAsync(resolutionPath,
            new { recoveredQuantity = 2, reason = "Melebihi selisih" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await receiver.PostAsJsonAsync(resolutionPath, recovered)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await receiver.PostAsJsonAsync(resolutionPath, recovered)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await receiver.PostAsJsonAsync(resolutionPath,
            new { recoveredQuantity = 0, reason = "Keputusan berbeda" })).StatusCode);
        Assert.Equal(3, (await receiver.GetFromJsonAsync<ProductDto>($"/api/products/{product.Id}"))!.Stok);
        Assert.Equal(2, (await main.GetFromJsonAsync<ProductDto>($"/api/products/{product.Id}"))!.Stok);
        var audit = await main.GetFromJsonAsync<JsonElement>(resolutionRoot);
        var resolution = Assert.Single(audit.GetProperty("resolutions").EnumerateArray());
        Assert.Equal(1, resolution.GetProperty("recoveredQuantity").GetInt32());
        Assert.Equal(0, resolution.GetProperty("lostQuantity").GetInt32());
        Assert.Equal(2, Assert.Single((await receiver.GetFromJsonAsync<List<StockTransfer>>("/api/stock-transfers"))!)
            .Lines[0].ReceivedQuantity); // Original physical receipt remains immutable.

        var sentAgain = await main.PostAsJsonAsync("/api/stock-transfers", new
        {
            requestId = Guid.NewGuid(), sourceOutletId = origin.Id, destinationOutletId = branch.Id,
            reason = "Loss fixture", lines = new[] { new { productId = product.Id, quantity = 1 } }
        });
        Assert.Equal(HttpStatusCode.OK, sentAgain.StatusCode);
        var second = (await sentAgain.Content.ReadFromJsonAsync<StockTransfer>())!;
        Assert.Equal(HttpStatusCode.OK, (await receiver.PostAsJsonAsync($"/api/stock-transfers/{second.Id}/receive",
            new { lines = new[] { new { lineId = second.Lines[0].Id, quantity = 0 } }, discrepancyReason = "Tidak tiba" })).StatusCode);
        var lostPath = $"/api/stock-transfers/{second.Id}/reconciliation/{second.Lines[0].Id}";
        var lost = await receiver.PostAsJsonAsync(lostPath, new { recoveredQuantity = 0, reason = "Hilang setelah pemeriksaan" });
        Assert.Equal(HttpStatusCode.OK, lost.StatusCode);
        Assert.Equal(1, (await lost.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("lostQuantity").GetInt32());
        Assert.Equal(3, (await receiver.GetFromJsonAsync<ProductDto>($"/api/products/{product.Id}"))!.Stok);
        Assert.Equal(1, (await main.GetFromJsonAsync<ProductDto>($"/api/products/{product.Id}"))!.Stok);

    }
}
