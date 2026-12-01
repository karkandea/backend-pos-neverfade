using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Services.Sales;
using HistoryEntity = NeverfadePos.Api.Entities.StockHistory;
using NeverfadePos.Api.DTOs.StockHistory;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Stock;

namespace NeverfadePos.Api.Services.StockHistory;

public sealed class StockHistoryService(
    AppDbContext db,
    CurrentUser currentUser,
    IOutletExecutionContext outletContext,
    IStockBalanceService stockBalances)
    : IStockHistoryService
{
    public async Task<List<StockSkuDto>> GetSkusAsync(Guid produkId, CancellationToken cancellationToken = default)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == produkId && x.Active && x.TracksStock, cancellationToken)
            ?? throw new TenantApiException(404, "STOCK_PRODUCT_NOT_FOUND", "Produk stok aktif tidak ditemukan.");
        var variants = await db.ProductVariants.AsNoTracking().Where(x => x.ProductId == produkId)
            .OrderBy(x => x.Sku).ToListAsync(cancellationToken);
        if (variants.Count == 0)
            return [new(null, product.Kode, product.Nama,
                await stockBalances.GetProductAvailableUnitsAsync(produkId, cancellationToken))];
        var result = new List<StockSkuDto>();
        foreach (var variant in variants.Where(x => x.Active))
            result.Add(new(variant.Id, variant.Sku, variant.Label,
                await stockBalances.GetVariantAvailableUnitsAsync(produkId, variant.Id, cancellationToken)));
        return result;
    }

    public async Task<List<StockHistoryDto>> GetAllAsync(
        Guid? produkId,
        CancellationToken cancellationToken = default)
    {
        var outletId = outletContext.OutletId
            ?? throw new InvalidOperationException("Stock history requires an outlet scope.");
        var isDefault = await db.Outlets.AsNoTracking()
            .AnyAsync(x => x.Id == outletId && x.Active && x.IsDefault, cancellationToken);
        var query = db.StockHistories.AsNoTracking()
            .Where(x => x.OutletId == outletId || (isDefault && x.OutletId == null));

        if (produkId.HasValue)
            query = query.Where(x => x.ProdukId == produkId.Value);

        return await query.OrderByDescending(x => x.CreatedAt)
            .Select(x => new StockHistoryDto
            {
                Id = x.Id,
                OutletId = x.OutletId,
                ProdukId = x.ProdukId,
                ProdukNama = x.ProdukNama,
                ProductVariantId = x.ProductVariantId,
                VariantSku = x.VariantSku,
                VariantLabel = x.VariantLabel,
                Tipe = x.Tipe,
                Jumlah = x.Jumlah,
                StokAkhir = x.StokAkhir,
                Keterangan = x.Keterangan,
                User = x.User,
                Tanggal = x.CreatedAt
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<StockHistoryDto> CreateAsync(
        CreateStockHistoryDto request,
        CancellationToken cancellationToken = default)
    {
        var tenantId = currentUser.TenantId ?? throw new UnauthorizedAccessException();
        var outletId = outletContext.OutletId ?? throw new InvalidOperationException("Outlet scope required.");
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var product = await db.Products.SingleOrDefaultAsync(
            x => x.Id == request.ProdukId && x.Active && x.TracksStock, cancellationToken)
            ?? throw new TenantApiException(404, "STOCK_PRODUCT_NOT_FOUND", "Produk stok aktif tidak ditemukan.");
        var hasVariants = await db.ProductVariants.AnyAsync(x => x.ProductId == product.Id, cancellationToken);
        var variant = request.ProductVariantId.HasValue
            ? await db.ProductVariants.SingleOrDefaultAsync(x => x.Id == request.ProductVariantId &&
                x.ProductId == product.Id && x.Active, cancellationToken)
            : null;
        if (request.ProductVariantId.HasValue && variant is null || hasVariants && variant is null)
            throw new TenantApiException(422, "STOCK_VARIANT_REQUIRED", "Pilih varian aktif yang sesuai.");

        var reason = request.Keterangan?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(reason))
            throw new TenantApiException(422, "STOCK_REASON_REQUIRED", "Alasan mutasi stok wajib diisi.");
        var stockType = request.Tipe.Trim().ToLowerInvariant();
        if (request.MovementId == Guid.Empty)
            throw new TenantApiException(422, "STOCK_MOVEMENT_ID_INVALID", "ID mutasi tidak valid.");
        Guid? movementId = request.MovementId.HasValue
            ? new Guid(SHA256.HashData(tenantId.ToByteArray().Concat(request.MovementId.Value.ToByteArray()).ToArray()).AsSpan(0, 16))
            : null;
        if (movementId.HasValue)
        {
            var existing = await db.StockHistories.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == movementId.Value, cancellationToken);
            if (existing is not null)
            {
                var matchesQuantity = stockType switch
                {
                    "masuk" => request.Jumlah > 0 && existing.Jumlah == request.Jumlah,
                    "keluar" => request.Jumlah > 0 && existing.Jumlah == -request.Jumlah,
                    "penyesuaian" => existing.StokAkhir == request.StokFinal &&
                        (!request.ExpectedStok.HasValue || existing.StokAkhir - existing.Jumlah == request.ExpectedStok.Value),
                    _ => false
                };
                if (existing.OutletId != outletId || existing.ProdukId != product.Id ||
                    existing.ProductVariantId != variant?.Id || existing.Tipe != stockType ||
                    existing.Keterangan != reason || !matchesQuantity)
                    throw new TenantApiException(409, "STOCK_MOVEMENT_CONFLICT", "ID mutasi sudah digunakan.");
                return Map(existing);
            }
        }
        var oldStock = variant is null
            ? await stockBalances.GetProductAvailableUnitsAsync(product.Id, cancellationToken)
            : await stockBalances.GetVariantAvailableUnitsAsync(product.Id, variant.Id, cancellationToken);
        if (stockType == "penyesuaian" && await db.StockBalances.AnyAsync(x =>
            x.OutletId == outletId && x.ProductId == product.Id && x.ProductVariantId == request.ProductVariantId &&
            (x.Reserved > 0 || x.Quarantine > 0 || x.LotId != null), cancellationToken))
            throw new TenantApiException(409, "STOCK_COUNT_RECONCILIATION_REQUIRED", "Selesaikan stok reservasi, karantina atau lot sebelum opname.");
        if (request.ExpectedStok.HasValue && oldStock != request.ExpectedStok.Value)
            throw new TenantApiException(409, "STOCK_COUNT_STALE", "Stok berubah. Muat ulang sebelum menyimpan.");
        var delta = stockType switch
        {
            "masuk" when request.Jumlah > 0 => request.Jumlah,
            "keluar" when request.Jumlah > 0 => -request.Jumlah,
            "penyesuaian" when request.StokFinal.HasValue => request.StokFinal.Value - oldStock,
            _ => throw new TenantApiException(422, "STOCK_INPUT_INVALID", "Jumlah atau tipe stok tidak valid.")
        };
        await stockBalances.AdjustAsync(product, variant, delta, stockType, reason,
            currentUser.Username ?? "", cancellationToken, movementId);
        var entry = db.ChangeTracker.Entries<HistoryEntity>().SingleOrDefault(x => x.State == EntityState.Added)?.Entity;
        if (entry is null)
        {
            entry = new HistoryEntity { Id = movementId ?? Guid.NewGuid(), TenantId = tenantId, OutletId = outletId, ProdukId = product.Id,
                ProdukNama = product.Nama, ProductVariantId = variant?.Id, VariantSku = variant?.Sku ?? "",
                VariantLabel = variant?.Label ?? "", Tipe = stockType, Jumlah = 0, StokAkhir = oldStock,
                Keterangan = reason, User = currentUser.Username ?? "" };
            db.StockHistories.Add(entry);
        }
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return Map(entry);
    }

    private static StockHistoryDto Map(HistoryEntity entry) =>
        new() { Id = entry.Id, OutletId = entry.OutletId, ProdukId = entry.ProdukId,
            ProdukNama = entry.ProdukNama, ProductVariantId = entry.ProductVariantId, VariantSku = entry.VariantSku,
            VariantLabel = entry.VariantLabel, Tipe = entry.Tipe, Jumlah = entry.Jumlah, StokAkhir = entry.StokAkhir,
            Keterangan = entry.Keterangan, User = entry.User, Tanggal = entry.CreatedAt };
}
