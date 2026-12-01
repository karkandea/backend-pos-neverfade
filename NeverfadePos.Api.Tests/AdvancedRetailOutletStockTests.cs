using System.Net;
using System.Net.Http.Json;
using NeverfadePos.Api.DTOs.Outlet;
using NeverfadePos.Api.DTOs.Product;
using NeverfadePos.Api.DTOs.StockHistory;
using NeverfadePos.Api.DTOs.Transaction;
using NeverfadePos.Api.Entities;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed partial class AdvancedRetailApiTests
{
    [Fact]
    public async Task OutletStock_Isolated_AndInactiveOutletCannotCheckout()
    {
        await using var factory = new AdvancedRetailFactory();
        using var main = await AuthClientAsync(factory, "owner");

        var createProduct = await main.PostAsJsonAsync("/api/products", new CreateProductDto
        {
            Kode = "OUTLET-STOCK-01",
            Barcode = "OUTLET-STOCK-BC",
            Nama = "Outlet Stock QA",
            Kategori = "QA",
            HargaModal = 40m,
            HargaJual = 100m,
            Stok = 5,
            Supplier = "QA",
            Satuan = "pcs",
            Type = ProductTypes.Goods,
            TracksStock = true,
            QuantityPrecision = 0
        });
        Assert.Equal(HttpStatusCode.OK, createProduct.StatusCode);
        var product = (await createProduct.Content.ReadFromJsonAsync<ProductDto>())!;
        Assert.Equal(5, product.Stok);

        var branchResponse = await main.PostAsJsonAsync("/api/outlets", new CreateOutletDto
        {
            Code = "BRANCH-QA",
            Name = "Branch QA",
            Address = "",
            Phone = "",
            IsDefault = false
        });
        Assert.Equal(HttpStatusCode.OK, branchResponse.StatusCode);
        var branch = (await branchResponse.Content.ReadFromJsonAsync<OutletDto>())!;

        using var branchClient = await AuthClientAsync(factory, "owner");
        branchClient.DefaultRequestHeaders.Add("X-Outlet-Id", branch.Id.ToString());

        var branchProduct = await branchClient.GetFromJsonAsync<ProductDto>(
            $"/api/products/{product.Id}");
        Assert.NotNull(branchProduct);
        Assert.Equal(0, branchProduct!.Stok);

        var blocked = await PostOutletCashAsync(branchClient, branch.Id, product.Id, 1);
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        Assert.Contains("PRODUCT_STOCK_INSUFFICIENT", await blocked.Content.ReadAsStringAsync());

        var stockIn = await branchClient.PostAsJsonAsync(
            "/api/stock-history",
            new CreateStockHistoryDto
            {
                ProdukId = product.Id,
                Tipe = "masuk",
                Jumlah = 3,
                Keterangan = "Branch opening stock"
            });
        Assert.Equal(HttpStatusCode.OK, stockIn.StatusCode);
        var movement = (await stockIn.Content.ReadFromJsonAsync<StockHistoryDto>())!;
        Assert.Equal(branch.Id, movement.OutletId);
        Assert.Equal(3, movement.StokAkhir);
        var skuList = await branchClient.GetFromJsonAsync<List<StockSkuDto>>(
            $"/api/stock-history/skus?produkId={product.Id}");
        Assert.Equal(3, Assert.Single(skuList!).Stok);

        // Missing reason and stale stocktake must not mutate any outlet balance.
        var invalid = await branchClient.PostAsJsonAsync("/api/stock-history",
            new { produkId = product.Id, tipe = "penyesuaian", stokFinal = 4, keterangan = "" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var stale = await branchClient.PostAsJsonAsync("/api/stock-history",
            new { produkId = product.Id, tipe = "penyesuaian", stokFinal = 4, expectedStok = 2, keterangan = "Opname QA" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("STOCK_COUNT_STALE", await stale.Content.ReadAsStringAsync());

        // A zero-delta count is recorded as its own audit entry, not a prior movement.
        var countRequest = new { movementId = Guid.NewGuid(), produkId = product.Id,
            tipe = "penyesuaian", stokFinal = 3, expectedStok = 3, keterangan = "Opname cocok" };
        var same = await branchClient.PostAsJsonAsync("/api/stock-history", countRequest);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        var count = (await same.Content.ReadFromJsonAsync<StockHistoryDto>())!;
        Assert.NotEqual(movement.Id, count.Id);
        Assert.Equal(branch.Id, count.OutletId);
        Assert.Equal(0, count.Jumlah);
        Assert.Equal(3, count.StokAkhir);
        var replay = await branchClient.PostAsJsonAsync("/api/stock-history", countRequest);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(count.Id, (await replay.Content.ReadFromJsonAsync<StockHistoryDto>())!.Id);
        var wrongOutlet = await main.PostAsJsonAsync("/api/stock-history", countRequest);
        Assert.Equal(HttpStatusCode.Conflict, wrongOutlet.StatusCode);
        var changed = await branchClient.PostAsJsonAsync("/api/stock-history",
            new { countRequest.movementId, countRequest.produkId, countRequest.tipe,
                stokFinal = 4, countRequest.expectedStok, countRequest.keterangan });
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        var history = await branchClient.GetFromJsonAsync<List<StockHistoryDto>>("/api/stock-history");
        Assert.Single(history!.Where(x => x.Id == count.Id));

        branchProduct = await branchClient.GetFromJsonAsync<ProductDto>(
            $"/api/products/{product.Id}");
        var mainProduct = await main.GetFromJsonAsync<ProductDto>(
            $"/api/products/{product.Id}");
        Assert.Equal(3, branchProduct!.Stok);
        Assert.Equal(5, mainProduct!.Stok);

        var sale = await PostOutletCashAsync(branchClient, branch.Id, product.Id, 2);
        Assert.Equal(HttpStatusCode.OK, sale.StatusCode);
        var transaction = await sale.Content.ReadFromJsonAsync<TransactionDto>();
        Assert.NotNull(transaction);

        branchProduct = await branchClient.GetFromJsonAsync<ProductDto>(
            $"/api/products/{product.Id}");
        mainProduct = await main.GetFromJsonAsync<ProductDto>(
            $"/api/products/{product.Id}");
        Assert.Equal(1, branchProduct!.Stok);
        Assert.Equal(5, mainProduct!.Stok);

        var deactivate = await main.PutAsJsonAsync(
            $"/api/outlets/{branch.Id}",
            new UpdateOutletDto
            {
                Code = branch.Code,
                Name = branch.Name,
                Address = branch.Address,
                Phone = branch.Phone,
                IsDefault = false,
                Active = false
            });
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        var inactiveSale = await PostOutletCashAsync(branchClient, branch.Id, product.Id, 1);
        Assert.Equal(HttpStatusCode.NotFound, inactiveSale.StatusCode);
    }

    private static Task<HttpResponseMessage> PostOutletCashAsync(
        HttpClient client,
        Guid outletId,
        Guid productId,
        int quantity)
    {
        var subtotal = 100m * quantity;
        return client.PostAsJsonAsync("/api/transactions", new
        {
            outletId,
            customerId = (Guid?)null,
            items = new[]
            {
                new
                {
                    id = productId,
                    nama = "ignored",
                    hargaJual = 100m,
                    qty = quantity,
                    quantity = (decimal)quantity,
                    subtotal
                }
            },
            subtotal,
            disc = 0m,
            tax = 0m,
            discAmt = 0m,
            taxAmt = 0m,
            total = subtotal,
            metodePembayaran = "tunai",
            dibayar = subtotal,
            kembalian = 0m
        });
    }
}
