using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed class OutletArchitectureTests
{
    [Fact]
    public async Task StockBalance_ReusesAddedRowWithinSameUnitOfWork()
    {
        var tenantId = Guid.NewGuid();
        var outletId = Guid.NewGuid();
        var outletContext = new OutletExecutionContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AppDbContext(options,
            new TestTenantExecutionContext(tenantId), outletContext);
        using var scope = outletContext.Begin(outletId);
        var product = new Product
        {
            TenantId = tenantId, Nama = "Fixture product", Kode = "FIXTURE",
            Stok = 0, HargaModal = 1m, HargaJual = 2m
        };
        db.Outlets.Add(new Outlet { Id = outletId, TenantId = tenantId, Active = true, IsDefault = true });
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var service = new NeverfadePos.Api.Services.Stock.StockBalanceService(db, outletContext);
        await service.AdjustAsync(product, null, 2, "masuk", "Fixture A", "fixture");
        await service.AdjustAsync(product, null, 3, "masuk", "Fixture B", "fixture");
        Assert.Single(db.StockBalances.Local);
        await db.SaveChangesAsync();
        var balance = await db.StockBalances.SingleAsync();
        Assert.Equal(5m, balance.OnHand);
        Assert.Equal(5m, balance.Available);
        Assert.Equal(5, product.Stok);
        Assert.Equal(2, await db.StockHistories.CountAsync());
    }

    [Fact]
    public async Task AddedTransaction_GetsOutletSnapshotFromExecutionScope()
    {
        var tenantId = Guid.NewGuid();
        var outletId = Guid.NewGuid();
        var tenantContext = new TestTenantExecutionContext(tenantId);
        var outletContext = new OutletExecutionContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new AppDbContext(
            options,
            tenantContext,
            outletContext);

        using (outletContext.Begin(outletId))
        {
            db.Transactions.Add(new Transaction
            {
                TenantId = tenantId,
                NoTrx = "TRX-OUTLET-001",
                Kasir = "Kasir",
                KasirId = Guid.NewGuid(),
                MetodePembayaran = "tunai",
                Status = TransactionStatuses.Paid
            });

            await db.SaveChangesAsync();
        }

        var saved = await db.Transactions.SingleAsync();
        Assert.Equal(outletId, saved.OutletId);
    }

    [Fact]
    public async Task ExistingOutletSnapshot_IsNeverOverwritten()
    {
        var tenantId = Guid.NewGuid();
        var originalOutletId = Guid.NewGuid();
        var otherOutletId = Guid.NewGuid();
        var tenantContext = new TestTenantExecutionContext(tenantId);
        var outletContext = new OutletExecutionContext();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new AppDbContext(
            options,
            tenantContext,
            outletContext);

        using (outletContext.Begin(otherOutletId))
        {
            db.Transactions.Add(new Transaction
            {
                TenantId = tenantId,
                OutletId = originalOutletId,
                NoTrx = "TRX-OUTLET-002",
                Kasir = "Kasir",
                KasirId = Guid.NewGuid(),
                MetodePembayaran = "tunai",
                Status = TransactionStatuses.Paid
            });

            await db.SaveChangesAsync();
        }

        var saved = await db.Transactions.SingleAsync();
        Assert.Equal(originalOutletId, saved.OutletId);
    }

    [Fact]
    public void OutletExecutionScope_RejectsNestedOutletSwitch()
    {
        var context = new OutletExecutionContext();

        using var scope = context.Begin(Guid.NewGuid());

        Assert.Throws<InvalidOperationException>(
            () => context.Begin(Guid.NewGuid()));
    }

    private sealed class TestTenantExecutionContext(Guid tenantId)
        : ITenantExecutionContext
    {
        public TenantExecutionMode Mode =>
            TenantExecutionMode.AuthenticatedTenant;

        public Guid? TargetTenantId => tenantId;

        public string? OperationName => null;

        public bool HasTargetTenant => true;
    }
}
