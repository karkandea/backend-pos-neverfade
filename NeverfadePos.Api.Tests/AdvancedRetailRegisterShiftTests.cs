using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Outlet;
using NeverfadePos.Api.DTOs.Product;
using NeverfadePos.Api.DTOs.Retail;
using NeverfadePos.Api.DTOs.Transaction;
using NeverfadePos.Api.Entities;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed partial class AdvancedRetailApiTests
{
    [Fact]
    public async Task S4_RegisterShift_OwnerRecovery_RequiresReason_AndPreservesOriginalCashier()
    {
        await using var factory = new AdvancedRetailFactory();
        using var owner = await AuthClientAsync(factory, "owner");
        using var cashier = await AuthClientAsync(factory, "kasir");
        var outlet = Assert.Single((await owner.GetFromJsonAsync<List<OutletDto>>("/api/outlets"))!.Where(x => x.IsDefault));
        owner.DefaultRequestHeaders.Add("X-Outlet-Id", outlet.Id.ToString());
        cashier.DefaultRequestHeaders.Add("X-Outlet-Id", outlet.Id.ToString());
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantId = await db.Tenants.Where(x => x.Slug == "warung-lumpia-beef").Select(x => x.Id).SingleAsync();
        factory.Services.GetRequiredService<IConfiguration>()["RegisterShifts:EnabledTenantIds"] = tenantId.ToString();
        var opened = await cashier.PostAsJsonAsync("/api/register-shifts",
            new { requestId = Guid.NewGuid(), outletId = outlet.Id, openingCash = 100000m });
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var original = (await opened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("shift");
        var shiftId = original.GetProperty("id").GetGuid();
        var originalCashier = original.GetProperty("cashierId").GetGuid();
        var path = $"/api/register-shifts/{shiftId}";
        var close = new { actualCash = 100000m, expectedCash = 100000m, reason = "Kasir tidak tersedia, kas dihitung owner" };
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PostAsJsonAsync(path + "/recover-close", close)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(path + "/close", close)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsJsonAsync(path + "/recover-close",
            new { actualCash = 100000m, expectedCash = 100000m })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path + "/recover-close",
            new { actualCash = 100000m, expectedCash = 99999m, reason = close.reason })).StatusCode);
        using (scope.ServiceProvider.GetRequiredService<NeverfadePos.Api.Auth.ITrustedTenantExecutionScope>()
            .Begin(tenantId, "shift-recovery-pending-test"))
        {
            var attempt = new SaleQuote { TenantId = tenantId, OutletId = outlet.Id,
                CreatedByUserId = originalCashier, Total = 10000m, SnapshotJson = "{}",
                Status = "quoted", PreparedAt = DateTime.UtcNow,
                PreparedAmountReceived = 10000m, IdempotencyKey = "fixture-pending",
                ExpiresAt = DateTime.UtcNow.AddMinutes(5) };
            db.SaleQuotes.Add(attempt);
            await db.SaveChangesAsync();
            var blocked = await owner.PostAsJsonAsync(path + "/recover-close", close);
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            Assert.Contains("SHIFT_CASH_ATTEMPT_PENDING", await blocked.Content.ReadAsStringAsync());
            // Synthetic fixture represents an attempt already resolved outside this test.
            attempt.Status = "abandoned";
            await db.SaveChangesAsync();
        }
        var recovered = await owner.PostAsJsonAsync(path + "/recover-close", close);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        var shift = (await recovered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("shift");
        Assert.Equal(originalCashier, shift.GetProperty("cashierId").GetGuid());
        Assert.NotEqual(originalCashier, shift.GetProperty("closedByUserId").GetGuid());
        Assert.Equal(0m, shift.GetProperty("difference").GetDecimal());
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync(path + "/recover-close", close)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await cashier.PostAsJsonAsync(path + "/close", close)).StatusCode);
        using var tenant = scope.ServiceProvider.GetRequiredService<NeverfadePos.Api.Auth.ITrustedTenantExecutionScope>()
            .Begin(tenantId, "shift-recovery-test");
        Assert.Single(await db.TenantAuditEvents.AsNoTracking()
            .Where(x => x.EventType == "REGISTER_SHIFT_RECOVERY_CLOSED").ToListAsync());
    }

    [Fact]
    public async Task S4_RegisterShift_U03_CashRefundAndCloseReplay()
    {
        await using var factory = new AdvancedRetailFactory();
        await EnableFashionRetailAsync(factory);
        using var owner = await AuthClientAsync(factory, "owner");
        var productResponse = await owner.PostAsJsonAsync("/api/products", new CreateProductDto
        {
            Kode = "SHIFT-U03", Barcode = "SHIFT-U03-BC", Nama = "Shift QA",
            Kategori = "QA", HargaModal = 5000m, HargaJual = 10000m, Stok = 30,
            Supplier = "QA", Satuan = "pcs", Type = ProductTypes.Goods, TracksStock = true, QuantityPrecision = 0
        });
        Assert.Equal(HttpStatusCode.OK, productResponse.StatusCode);
        var product = (await productResponse.Content.ReadFromJsonAsync<ProductDto>())!;
        var outlet = Assert.Single((await owner.GetFromJsonAsync<List<OutletDto>>("/api/outlets"))!.Where(x => x.IsDefault));
        owner.DefaultRequestHeaders.Add("X-Outlet-Id", outlet.Id.ToString());
        var open = new { requestId = Guid.NewGuid(), outletId = outlet.Id, openingCash = 100000m };
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync("/api/register-shifts", open)).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantId = await db.Tenants.Where(x => x.Slug == "warung-lumpia-beef").Select(x => x.Id).SingleAsync();
            factory.Services.GetRequiredService<IConfiguration>()["RegisterShifts:EnabledTenantIds"] = tenantId.ToString();
        }
        // Legacy cash and v2 quote commit share the transaction service.
        var withoutShift = await PostCashAsync(owner, product.Id, null, null, 20, 10000m);
        Assert.Equal(HttpStatusCode.Conflict, withoutShift.StatusCode);
        Assert.Contains("REGISTER_SHIFT_REQUIRED", await withoutShift.Content.ReadAsStringAsync());
        var opened = await owner.PostAsJsonAsync("/api/register-shifts", open);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        var summary = await opened.Content.ReadFromJsonAsync<JsonElement>();
        var id = summary.GetProperty("shift").GetProperty("id").GetGuid();
        var root = $"/api/register-shifts/{id}";
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/register-shifts", open)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/register-shifts",
            new { requestId = Guid.NewGuid(), outletId = outlet.Id, openingCash = 100000m })).StatusCode);
        var saleResponse = await PostCashAsync(owner, product.Id, null, null, 20, 10000m);
        Assert.Equal(HttpStatusCode.OK, saleResponse.StatusCode);
        var sale = (await saleResponse.Content.ReadFromJsonAsync<TransactionDto>())!;
        var ret = await owner.PostAsJsonAsync("/api/retail/returns",
            NewReturnRequest(sale.Id, Assert.Single(sale.Items).TransactionItemId, 3, true, "shift-refund-u03"));
        Assert.Equal(HttpStatusCode.OK, ret.StatusCode);
        var refund = (await ret.Content.ReadFromJsonAsync<RetailReturnDto>())!;
        Assert.Equal(30000m, refund.RefundAmount);
        var beforeRefund = await owner.GetFromJsonAsync<JsonElement>(root);
        Assert.Equal(300000m, beforeRefund.GetProperty("expectedCash").GetDecimal());
        var movement = new { requestId = Guid.NewGuid(), kind = "refund", amount = 30000m,
            reason = "Refund sudah diserahkan", retailReturnId = refund.Id };
        var payout = await owner.PostAsJsonAsync(root + "/movements", movement);
        Assert.Equal(HttpStatusCode.OK, payout.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync(root + "/movements", movement)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(root + "/movements", new {
            requestId = Guid.NewGuid(), movement.kind, movement.amount, movement.reason, movement.retailReturnId })).StatusCode);
        var report = await owner.GetFromJsonAsync<JsonElement>(root);
        Assert.Equal(200000m, report.GetProperty("cashSales").GetDecimal());
        Assert.Equal(30000m, report.GetProperty("refunds").GetDecimal());
        Assert.Equal(270000m, report.GetProperty("expectedCash").GetDecimal());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await owner.PostAsJsonAsync(root + "/close", new { actualCash = 265000m })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await owner.PostAsJsonAsync(root + "/close", new { actualCash = 265000m, expectedCash = 300000m, reason = "Stale preview" })).StatusCode);
        var close = new { actualCash = 265000m, expectedCash = 270000m, reason = "Selisih hitung fisik" };
        var closed = await owner.PostAsJsonAsync(root + "/close", close);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        var closedReport = await closed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(-5000m, closedReport.GetProperty("shift").GetProperty("difference").GetDecimal());
        var replay = await owner.PostAsJsonAsync(root + "/close", close);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayReport = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(closedReport.GetProperty("shift").GetProperty("closedAt").GetString(),
            replayReport.GetProperty("shift").GetProperty("closedAt").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(root + "/close",
            new { actualCash = 270000m, reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(root + "/movements",
            new { requestId = Guid.NewGuid(), kind = "cash_in", amount = 100m, reason = "Late entry" })).StatusCode);
    }
}
