using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Transaction;
using NeverfadePos.Api.DTOs.Restaurant;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Retail;
using NeverfadePos.Api.Services.Restaurant;
using NeverfadePos.Api.Services.Sales;
using NeverfadePos.Api.Services.Stock;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.WhatsApp;

namespace NeverfadePos.Api.Services.Transaction;

public sealed class TransactionService(
    AppDbContext db,
    CurrentUser currentUser,
    IRetailSaleResolver retailSaleResolver,
    IStockBalanceService stockBalances,
    IOutletExecutionContext outletContext,
    IConfiguration configuration)
    : ITransactionService
{
    public async Task<List<TransactionDto>> GetAllAsync(
        string? search,
        DateTime? startDate,
        DateTime? endDate,
        Guid outletId,
        CancellationToken cancellationToken = default)
    {
        var query = db.Transactions
            .AsNoTracking()
            .Where(x => x.OutletId == outletId)
            .Include(x => x.Items)
            .Include(x => x.Payment)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(x =>
                x.NoTrx.Contains(search) ||
                x.CustomerNama.Contains(search) ||
                x.Kasir.Contains(search));
        }

        if (startDate.HasValue)
        {
            query = query.Where(
                x => x.CreatedAt >= startDate.Value);
        }

        if (endDate.HasValue)
        {
            var end = endDate.Value.Date.AddDays(1);

            query = query.Where(
                x => x.CreatedAt < end);
        }

        return await query
            .OrderByDescending(x => x.CreatedAt)
            .Select(MapToDto())
            .ToListAsync(cancellationToken);
    }

    public async Task<TransactionDto> GetByIdAsync(
        Guid id,
        Guid outletId,
        CancellationToken cancellationToken = default)
    {
        var transaction = await db.Transactions
            .AsNoTracking()
            .Include(x => x.Items)
            .Include(x => x.Payment)
            .FirstOrDefaultAsync(
                x => x.Id == id && x.OutletId == outletId,
                cancellationToken);

        return transaction is null
            ? throw new KeyNotFoundException(
                "Transaction tidak ditemukan.")
            : MapToDto(transaction);
    }

    private async Task<string> GenerateNoTrxAsync(
        CancellationToken cancellationToken)
    {
        var prefix =
            $"TRX-{DateTime.UtcNow:yyyyMMdd}";

        var lastNo = await db.Transactions
            .Where(x => x.NoTrx.StartsWith(prefix))
            .OrderByDescending(x => x.NoTrx)
            .Select(x => x.NoTrx)
            .FirstOrDefaultAsync(cancellationToken);

        var next = 1;

        if (!string.IsNullOrWhiteSpace(lastNo))
        {
            var number =
                lastNo.Split('-').Last();

            if (int.TryParse(
                number,
                out var current))
            {
                next = current + 1;
            }
        }

        return $"{prefix}-{next:0000}";
    }

    public async Task<TransactionDto> CreateAsync(
        CreateTransactionDto request,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.TenantId.HasValue ||
            !currentUser.UserId.HasValue)
        {
            throw new UnauthorizedAccessException();
        }

        if (!string.Equals(
            request.MetodePembayaran,
            "tunai",
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Transaksi non-tunai harus dibuat melalui payment endpoint.");
        }

        if (request.Items.Count == 0)
        {
            throw new InvalidOperationException(
                "Item transaksi tidak boleh kosong.");
        }

        if (request.Disc < 0 ||
            request.Disc > 100)
        {
            throw new InvalidOperationException(
                "Diskon harus berada antara 0 sampai 100 persen.");
        }

        if (request.Tax < 0 ||
            request.Tax > 100)
        {
            throw new InvalidOperationException(
                "Pajak harus berada antara 0 sampai 100 persen.");
        }

        await using var ownedTransaction = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId.Value, cancellationToken);
        var activeOutlet = outletContext.OutletId
            ?? throw new InvalidOperationException("Cash sale requires outlet scope.");
        RestaurantOrder? restaurant = null;
        Dictionary<Guid, RestaurantOrderItem>? restaurantItems = null;
        RestaurantSplitPlan? splitPlan = null;
        RestaurantCheck? check = null;
        Dictionary<Guid, RestaurantCheckLine>? checkLines = null;
        if (request.RestaurantCashAttemptId.HasValue != request.RestaurantCheckId.HasValue ||
            request.RestaurantCheckId.HasValue != request.RestaurantSplitPlanId.HasValue ||
            request.RestaurantCheckId.HasValue && !request.RestaurantOrderId.HasValue)
            throw new TenantApiException(422, "RESTAURANT_CHECK_INVALID", "Referensi tagihan tidak lengkap.");

        if (request.RestaurantOrderId.HasValue || request.RestaurantOrderVersion.HasValue)
        {
            if (!request.RestaurantOrderId.HasValue || request.RestaurantOrderVersion is null ||
                request.SourceQuoteId.HasValue || currentUser.Role is not ("owner" or "admin" or "kasir"))
                throw new TenantApiException(422, "RESTAURANT_CHECKOUT_INVALID", "Konteks pembayaran restoran tidak valid.");
            restaurant = await db.RestaurantOrders.Include(x => x.Items).SingleOrDefaultAsync(x =>
                x.Id == request.RestaurantOrderId && x.OutletId == activeOutlet, cancellationToken)
                ?? throw new KeyNotFoundException("Pesanan restoran tidak ditemukan.");
            splitPlan = RestaurantSplitRules.Read(restaurant.SplitPlanJson);
            if (request.RestaurantCheckId.HasValue)
            {
                if (splitPlan is null || splitPlan.Id != request.RestaurantSplitPlanId)
                    throw new TenantApiException(409, "RESTAURANT_SPLIT_STALE", "Pembagian tagihan berubah.");
                check = splitPlan.Checks.SingleOrDefault(x => x.Id == request.RestaurantCheckId)
                    ?? throw new KeyNotFoundException("Tagihan tidak ditemukan.");
                if (check.CashAttempt is not { } attempt || attempt.Id != request.RestaurantCashAttemptId ||
                    attempt.ActorId != currentUser.UserId.Value || attempt.Cash != request.Dibayar)
                    throw new TenantApiException(409, "RESTAURANT_CASH_PENDING", "Siapkan atau pulihkan percobaan pembayaran yang sama.");
                if (request.CustomerId.HasValue)
                    throw new TenantApiException(422, "RESTAURANT_CHECK_UNSUPPORTED", "Split tunai sementara tanpa poin pelanggan.");
                if (request.Disc != splitPlan.DiscountRate || request.Tax != (splitPlan.TaxRate ?? 0m) ||
                    request.DiscAmt != check.DiscountAmount || request.TaxAmt != check.TaxAmount ||
                    request.Total != (check.Total ?? check.Subtotal))
                    throw new TenantApiException(409, "RESTAURANT_CHECK_AMOUNT_MISMATCH", "Nominal harus sesuai snapshot tagihan.");
            }
            else if (splitPlan is not null)
                RestaurantSplitRules.EnsureNotSplit(restaurant);
            var existingPayment = check?.TransactionId ?? (splitPlan is null &&
                restaurant.Status == RestaurantConstants.OrderClosed ? restaurant.TransactionId : null);
            if (existingPayment is Guid paidId)
            {
                var paidSale = await db.Transactions.AsNoTracking().Include(x => x.Items).SingleAsync(x => x.Id == paidId && x.OutletId == activeOutlet, cancellationToken);
                if (paidSale.KasirId != currentUser.UserId.Value || paidSale.Status != TransactionStatuses.Paid ||
                    paidSale.MetodePembayaran.ToLower() != "tunai" ||
                    paidSale.Total != Money(request.Total) || paidSale.Dibayar != Money(request.Dibayar) ||
                    paidSale.CustomerId != request.CustomerId || paidSale.Disc != request.Disc || paidSale.Tax != request.Tax ||
                    paidSale.Subtotal != Money(request.Subtotal) || paidSale.Kembalian != Money(request.Kembalian) ||
                    paidSale.DiscAmt != Money(request.DiscAmt) || paidSale.TaxAmt != Money(request.TaxAmt) ||
                    paidSale.Items.Count != request.Items.Count ||
                    request.Items.Select(x => x.RestaurantOrderItemId).Distinct().Count() != request.Items.Count ||
                    !request.Items.All(x => x.RestaurantOrderItemId is Guid lineId && paidSale.Items.Any(y =>
                        y.LineKey == lineId.ToString("N") && y.ProductId == x.Id && y.Qty == x.Qty &&
                        y.Quantity == (x.Quantity ?? x.Qty) && y.HargaJual == Money(x.HargaJual) &&
                        y.Subtotal == Money(x.Subtotal))))
                    throw new TenantApiException(409, "RESTAURANT_ALREADY_PAID", "Pesanan sudah dibayar. Periksa riwayat transaksi.");
                return await GetByIdAsync(paidId, activeOutlet, cancellationToken);
            }
            if (restaurant.Status != RestaurantConstants.OrderOpen || restaurant.Version != request.RestaurantOrderVersion.Value)
                throw new TenantApiException(409, "RESTAURANT_ORDER_STALE", "Pesanan berubah atau tidak aktif. Muat ulang.");
            if (check is not null)
            {
                if (splitPlan!.TaxRate is null && check.CashAttempt is null && !splitPlan.Checks.Any(x => x.TransactionId.HasValue))
                {
                    var settings = await db.Settings.AsNoTracking().FirstAsync(cancellationToken);
                    if (settings.ShowTax && settings.DefaultTax != 0)
                        throw new TenantApiException(409, "RESTAURANT_SPLIT_TAX_PENDING", "Reset pembagian lama agar pajak dapat dihitung.");
                }
                checkLines = check.Lines.ToDictionary(x => x.ItemId);
            }
            restaurantItems = restaurant.Items.Where(x => x.KitchenStatus != RestaurantConstants.KitchenCancelled)
                .ToDictionary(x => x.Id);
            if (checkLines is not null)
            {
                if (checkLines.Values.Any(x => !restaurantItems.TryGetValue(x.ItemId, out var original) ||
                    original.ProductId != x.ProductId || original.HargaJual != x.UnitPrice ||
                    x.Quantity < 1 || x.Quantity > original.Qty))
                    throw new TenantApiException(409, "RESTAURANT_CHECK_INVALID", "Snapshot tagihan tidak sesuai pesanan.");
                restaurantItems = restaurantItems.Where(x => checkLines.ContainsKey(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            }
            if (restaurantItems.Count == 0 || restaurantItems.Values.Any(x => x.KitchenStatus == RestaurantConstants.KitchenDraft) ||
                request.Items.Count != restaurantItems.Count)
                throw new TenantApiException(409, "RESTAURANT_CHECKOUT_INVALID", "Seluruh item aktif harus dikirim ke dapur sebelum pembayaran.");
        }
        var shift = await db.RegisterShifts.SingleOrDefaultAsync(x =>
            x.OutletId == activeOutlet && x.CashierId == currentUser.UserId.Value && x.ClosedAt == null,
            cancellationToken);
        if (check is not null && check.CashAttempt!.ShiftId != shift?.Id)
            throw new TenantApiException(409, "RESTAURANT_CASH_SHIFT_CHANGED", "Shift pembayaran berubah. Hubungi owner/admin.");
        if (shift is null && RegisterShiftPolicy.Enabled(configuration, currentUser.TenantId.Value))
            throw new TenantApiException(409, "REGISTER_SHIFT_REQUIRED", "Buka shift sebelum menerima pembayaran tunai.");


        NeverfadePos.Api.Entities.Customer?
            customer = null;

        if (request.CustomerId.HasValue)
        {
            customer = await db.Customers
                .FirstOrDefaultAsync(
                    x =>
                        x.Id ==
                        request.CustomerId.Value,
                    cancellationToken);

            if (customer is null)
            {
                throw new KeyNotFoundException(
                    "Customer tidak ditemukan.");
            }
        }

        var resolvedItems = new List<ResolvedTransactionItem>();
        var lineKeys = new HashSet<Guid>();

        foreach (var item in request.Items)
        {
            RestaurantOrderItem? orderItem = null;
            if (restaurantItems is not null)
            {
                if (!item.RestaurantOrderItemId.HasValue ||
                    !restaurantItems.TryGetValue(item.RestaurantOrderItemId.Value, out orderItem) ||
                    orderItem.ProductId != item.Id ||
                    item.Qty != (checkLines is null ? orderItem.Qty : checkLines[orderItem.Id].Quantity) ||
                    (item.Quantity.HasValue && item.Quantity != item.Qty) ||
                    item.ProductVariantId.HasValue || item.PriceLevelId.HasValue)
                    throw new TenantApiException(409, "RESTAURANT_ITEM_MISMATCH", "Item pembayaran tidak sesuai pesanan.");
                restaurantItems.Remove(orderItem.Id);
            }
            else if (item.RestaurantOrderItemId.HasValue)
                throw new TenantApiException(422, "RESTAURANT_CHECKOUT_INVALID", "Referensi item restoran tanpa pesanan.");
            var lineKey = orderItem?.Id.ToString("N") ?? item.LineKey ?? Guid.NewGuid().ToString("N");
            if (lineKey.Length > 64 || !Guid.TryParse(lineKey, out var parsedLineKey) || !lineKeys.Add(parsedLineKey))
                throw new InvalidOperationException("Line key transaksi tidak valid atau duplikat.");
            var resolved = await retailSaleResolver.ResolveAsync(
                item.Id,
                item.Qty,
                item.Quantity,
                item.ProductVariantId,
                item.PriceLevelId,
                enforceStock: true,
                cancellationToken);

            var referencePrice = item.ReferenceUnitPrice ?? resolved.UnitPrice;
            if (Money(referencePrice) != Money(resolved.UnitPrice))
                throw new InvalidOperationException("Harga acuan quote tidak sesuai harga server.");
            var effectivePrice = resolved.UnitPrice;
            var priceSource = resolved.PriceLevelId.HasValue ? "tier" : "base";
            if (orderItem is not null)
            {
                effectivePrice = orderItem.HargaJual;
                referencePrice = effectivePrice;
                ValidateMoney("harga snapshot pesanan", item.HargaJual, effectivePrice);
                priceSource = "restaurant";
            }
            else if (item.PriceAdjustmentId is { } adjustmentId)
            {
                if (request.SourceQuoteId is null || request.SourceQuoteVersion is null ||
                    !string.Equals(item.PriceSource, "override", StringComparison.Ordinal))
                    throw new InvalidOperationException("Price override hanya boleh berasal dari quote server.");
                var audit = await db.PriceAdjustments.SingleOrDefaultAsync(x =>
                    x.Id == adjustmentId && x.QuoteId == request.SourceQuoteId.Value &&
                    x.QuoteVersion == request.SourceQuoteVersion.Value && x.LineKey == lineKey &&
                    x.ActorUserId == currentUser.UserId.Value && x.TenantId == currentUser.TenantId.Value &&
                    x.ReferenceUnitPrice == referencePrice && x.AdjustedUnitPrice == item.HargaJual &&
                    x.TransactionId == null && x.TransactionItemId == null, cancellationToken);
                if (audit is null)
                    throw new InvalidOperationException("Audit perubahan harga tidak valid atau sudah digunakan.");
                effectivePrice = audit.AdjustedUnitPrice;
                priceSource = "override";
            }
            else
            {
                if (item.PriceSource == "override")
                    throw new InvalidOperationException("Price override tidak memiliki audit yang valid.");
                ValidateMoney("harga jual produk", item.HargaJual, resolved.UnitPrice);
            }
            var effectiveSubtotal = Money(effectivePrice * resolved.Quantity);
            ValidateMoney("subtotal item", item.Subtotal, effectiveSubtotal);

            resolvedItems.Add(new ResolvedTransactionItem(
                resolved.Product, resolved.Variant, resolved.LegacyQty, resolved.Quantity,
                orderItem is null ? resolved.BasePrice : Money(orderItem.HargaJual - RestaurantModifiers.Snapshot(orderItem.ModifiersJson).Sum(x => x.Price)),
                effectivePrice, orderItem is null ? resolved.PriceLevelId : null, orderItem is null ? resolved.PriceLevelName : string.Empty,
                effectiveSubtotal, orderItem is not null ? RestaurantItemNote(orderItem) : item.Note?.Trim() ?? string.Empty, lineKey,
                referencePrice, priceSource, item.PriceAdjustmentId));
        }

        var subtotal =
            Money(
                resolvedItems.Sum(
                    x => x.Subtotal));

        var discAmt = check?.DiscountAmount ??
            Money(
                subtotal *
                request.Disc /
                100m);

        var afterDiscount =
            Money(subtotal - discAmt);

        var taxAmt = check?.TaxAmount ??
            Money(
                afterDiscount *
                request.Tax /
                100m);

        var total =
            Money(
                afterDiscount +
                taxAmt);

        ValidateMoney(
            "subtotal transaksi",
            request.Subtotal,
            subtotal);

        ValidateMoney(
            "nilai diskon",
            request.DiscAmt,
            discAmt);

        ValidateMoney(
            "nilai pajak",
            request.TaxAmt,
            taxAmt);

        ValidateMoney(
            "total transaksi",
            request.Total,
            total);

        var dibayar =
            Money(request.Dibayar);

        if (dibayar < total)
        {
            throw new InvalidOperationException(
                "Jumlah pembayaran kurang dari total transaksi.");
        }

        var isTunai =
            string.Equals(
                request.MetodePembayaran,
                "tunai",
                StringComparison.OrdinalIgnoreCase);

        var kembalian =
            isTunai
                ? Money(dibayar - total)
                : 0m;

        ValidateMoney(
            "kembalian",
            request.Kembalian,
            kembalian);

        var noTrx =
            await GenerateNoTrxAsync(
                cancellationToken);

        var entity =
            new NeverfadePos.Api.Entities.Transaction
            {
                TenantId =
                    currentUser.TenantId.Value,

                NoTrx = noTrx,

                Kasir =
                    currentUser.Nama ?? "",

                KasirId =
                    currentUser.UserId.Value,

                CustomerId =
                    customer?.Id,

                CustomerNama =
                    customer?.Nama ?? "",

                Subtotal =
                    subtotal,

                Disc =
                    request.Disc,

                Tax =
                    request.Tax,

                DiscAmt =
                    discAmt,

                TaxAmt =
                    taxAmt,

                Total =
                    total,

                MetodePembayaran =
                    request.MetodePembayaran,

                Dibayar =
                    dibayar,

                Kembalian =
                    kembalian,

                Status =
                    TransactionStatuses.Paid,

                FinalizedAt =
                    DateTime.UtcNow
            };

        db.Transactions.Add(entity);
        await NotificationConsent.StageAsync(db, configuration, entity.TenantId, activeOutlet,
            entity.CustomerId, entity.Id, NotificationConsent.Receipt,
            $"Pembayaran berhasil. No. transaksi: {entity.NoTrx}. Total: Rp{entity.Total:N0}. Terima kasih.",
            cancellationToken);

        if (shift is not null && entity.Total > 0m)
        {
            db.CashMovements.Add(new CashMovement
            {
                TenantId = currentUser.TenantId.Value,
                RegisterShiftId = shift.Id,
                RequestId = Guid.NewGuid(),
                ActorUserId = currentUser.UserId.Value,
                Kind = "sale",
                Amount = entity.Total,
                Reason = $"Transaksi {entity.NoTrx}",
                TransactionId = entity.Id
            });
        }


        await db.SaveChangesAsync(
            cancellationToken);

        foreach (var item in resolvedItems)
        {
            db.TransactionItems.Add(
                new NeverfadePos.Api.Entities.TransactionItem
                {
                    TenantId =
                        currentUser.TenantId.Value,

                    TransactionId =
                        entity.Id,

                    ProductId =
                        item.Product.Id,

                    Nama =
                        item.Product.Nama,

                    HargaJual =
                        item.HargaJual,

                    CostUnitSnapshot =
                        NeverfadePos.Api.Common.CostSnapshot.Resolve(item.Product, item.Variant),

                    ProductVariantId =
                        item.Variant?.Id,

                    VariantSku =
                        item.Variant?.Sku ?? string.Empty,

                    VariantLabel =
                        item.Variant?.Label ?? string.Empty,

                    BasePrice =
                        item.BasePrice,

                    PriceLevelId =
                        item.PriceLevelId,

                    PriceLevelName =
                        item.PriceLevelName,

                    LineKey = item.LineKey,
                    ReferenceUnitPrice = item.ReferenceUnitPrice,
                    PriceSource = item.PriceSource,

                    Qty =
                        item.Qty,

                    Quantity =
                        item.Quantity,

                    ProductType =
                        item.Product.Type,

                    TracksStock =
                        item.Product.TracksStock,

                    QuantityPrecision =
                        item.Product.QuantityPrecision,

                    Unit =
                        item.Product.Satuan,

                    Note = item.Note,

                    Subtotal =
                        item.Subtotal
                });

            if (!item.Product.TracksStock)
            {
                continue;
            }

            var stockUnits =
                ProductQuantityRules.ToStockUnits(
                    item.Product,
                    item.Quantity);

            await stockBalances.AdjustAsync(
                item.Product,
                item.Variant,
                -stockUnits,
                "transaksi",
                $"Transaksi {noTrx}",
                currentUser.Username ?? string.Empty,
                cancellationToken);
        }

        if (customer is not null)
        {
            var settings =
                await db.Settings
                    .FirstAsync(
                        cancellationToken);

            customer.Poin +=
                (int)Math.Floor(
                    total / 1000m) *
                settings.PoinRate;

            customer.TotalTransaksi++;
        }

        if (restaurant is not null && check is not null && splitPlan is not null)
        {
            var paid = check with { TransactionId = entity.Id, PaidAt = DateTime.UtcNow,
                PaidBy = currentUser.UserId.Value, TransactionNo = entity.NoTrx };
            var checks = splitPlan.Checks.Select(x => x.Id == check.Id ? paid : x).ToList();
            restaurant.SplitPlanJson = JsonSerializer.Serialize(splitPlan with { Checks = checks });
            restaurant.UpdatedAt = DateTime.UtcNow;
            restaurant.Version++;
            if (checks.All(x => x.TransactionId.HasValue))
            {
                restaurant.Status = RestaurantConstants.OrderClosed;
                restaurant.ClosedAt = restaurant.UpdatedAt;
                // All receipts remain in the plan. The legacy single transaction field is not used.
            }
            db.TenantAuditEvents.Add(new TenantAuditEvent
            {
                TenantId = entity.TenantId, ActorUserId = currentUser.UserId,
                EventType = "RESTAURANT_CHECK_PAID",
                Metadata = JsonSerializer.Serialize(new { orderId = restaurant.Id, planId = splitPlan.Id,
                    checkId = check.Id, transactionId = entity.Id, transactionNo = entity.NoTrx,
                    total = entity.Total, remaining = checks.Where(x => !x.TransactionId.HasValue).Sum(x => x.Total ?? x.Subtotal) })
            });
        }
        else if (restaurant is not null)
        {
            restaurant.TransactionId = entity.Id;
            restaurant.Status = RestaurantConstants.OrderClosed;
            restaurant.ClosedAt = DateTime.UtcNow;
            restaurant.UpdatedAt = restaurant.ClosedAt.Value;
            restaurant.Version++;
            db.TenantAuditEvents.Add(new TenantAuditEvent
            {
                TenantId = entity.TenantId, ActorUserId = currentUser.UserId,
                EventType = "RESTAURANT_ORDER_CLOSED",
                Metadata = JsonSerializer.Serialize(new { orderId = restaurant.Id, transactionId = entity.Id,
                    orderNumber = restaurant.OrderNumber, transactionNo = entity.NoTrx })
            });
        }
        await db.SaveChangesAsync(
            cancellationToken);

        if (ownedTransaction is not null)
            await ownedTransaction.CommitAsync(cancellationToken);

        return await GetByIdAsync(
            entity.Id,
            entity.OutletId ?? throw new InvalidOperationException("Transaksi belum memiliki outlet."),
            cancellationToken);
    }

    private static string RestaurantItemNote(RestaurantOrderItem item)
    {
        var modifiers = RestaurantModifiers.Snapshot(item.ModifiersJson);
        return string.Join(" · ", new[] { item.Note ?? "" }.Concat(modifiers.Select(x => $"{x.Group}: {x.Label}"))
            .Where(x => !string.IsNullOrWhiteSpace(x)));
    }

    private static decimal Money(
        decimal value)
    {
        return decimal.Round(
            value,
            2,
            MidpointRounding.AwayFromZero);
    }

    private static void ValidateMoney(
        string field,
        decimal clientValue,
        decimal serverValue)
    {
        if (Money(clientValue) !=
            Money(serverValue))
        {
            throw new InvalidOperationException(
                $"Nilai {field} tidak sesuai data server.");
        }
    }

    private sealed record
        ResolvedTransactionItem(
            NeverfadePos.Api.Entities.Product Product,
            ProductVariant? Variant,
            int Qty,
            decimal Quantity,
            decimal BasePrice,
            decimal HargaJual,
            Guid? PriceLevelId,
            string PriceLevelName,
            decimal Subtotal,
            string Note,
            string LineKey,
            decimal ReferenceUnitPrice,
            string PriceSource,
            Guid? PriceAdjustmentId);

    private static System.Linq.Expressions.Expression<
        Func<
            NeverfadePos.Api.Entities.Transaction,
            TransactionDto>>
        MapToDto()
    {
        return x => new TransactionDto
        {
            Id = x.Id,
            NoTrx = x.NoTrx,
            Tanggal = x.CreatedAt,
            Kasir = x.Kasir,
            CustomerId = x.CustomerId,
            CustomerNama = x.CustomerNama,

            Items = x.Items
                .Select(i =>
                    new TransactionItemDto
                    {
                        Id = i.ProductId,
                        TransactionItemId = i.Id,
                        Nama = i.Nama,
                        HargaJual = i.HargaJual,
                        ProductVariantId = i.ProductVariantId,
                        VariantSku = i.VariantSku,
                        VariantLabel = i.VariantLabel,
                        BasePrice = i.BasePrice > 0m ? i.BasePrice : i.HargaJual,
                        PriceLevelId = i.PriceLevelId,
                        PriceLevelName = i.PriceLevelName,
                        LineKey = i.LineKey,
                        ReferenceUnitPrice = i.ReferenceUnitPrice > 0m ? i.ReferenceUnitPrice : i.HargaJual,
                        PriceSource = i.PriceSource,
                        Qty = i.Qty,
                        Quantity = i.Quantity > 0m ? i.Quantity : i.Qty,
                        ProductType = i.ProductType,
                        TracksStock = i.TracksStock,
                        QuantityPrecision = i.QuantityPrecision,
                        Unit = i.Unit,
                        Note = i.Note,
                        Subtotal = i.Subtotal
                    })
                .ToList(),

            Subtotal = x.Subtotal,
            Disc = x.Disc,
            Tax = x.Tax,
            DiscAmt = x.DiscAmt,
            TaxAmt = x.TaxAmt,
            Total = x.Total,

            MetodePembayaran =
                x.MetodePembayaran,

            PriorDepositAmount = x.PriorDepositAmount,
            Dibayar = x.Dibayar,
            Kembalian = x.Kembalian,
            Status = x.Status,
            PaymentStatus = x.Payment == null ? null : x.Payment.Status,
            PaymentFailureCode = x.Payment == null ? null : x.Payment.FailureCode
        };
    }

    private static TransactionDto MapToDto(
        NeverfadePos.Api.Entities.Transaction x)
    {
        return new TransactionDto
        {
            Id = x.Id,
            NoTrx = x.NoTrx,
            Tanggal = x.CreatedAt,
            Kasir = x.Kasir,
            CustomerId = x.CustomerId,
            CustomerNama = x.CustomerNama,

            Items = x.Items
                .Select(i =>
                    new TransactionItemDto
                    {
                        Id = i.ProductId,
                        TransactionItemId = i.Id,
                        Nama = i.Nama,
                        HargaJual = i.HargaJual,
                        ProductVariantId = i.ProductVariantId,
                        VariantSku = i.VariantSku,
                        VariantLabel = i.VariantLabel,
                        BasePrice = i.BasePrice > 0m ? i.BasePrice : i.HargaJual,
                        PriceLevelId = i.PriceLevelId,
                        PriceLevelName = i.PriceLevelName,
                        LineKey = i.LineKey,
                        ReferenceUnitPrice = i.ReferenceUnitPrice > 0m ? i.ReferenceUnitPrice : i.HargaJual,
                        PriceSource = i.PriceSource,
                        Qty = i.Qty,
                        Quantity = i.Quantity > 0m ? i.Quantity : i.Qty,
                        ProductType = i.ProductType,
                        TracksStock = i.TracksStock,
                        QuantityPrecision = i.QuantityPrecision,
                        Unit = i.Unit,
                        Note = i.Note,
                        Subtotal = i.Subtotal
                    })
                .ToList(),

            Subtotal = x.Subtotal,
            Disc = x.Disc,
            Tax = x.Tax,
            DiscAmt = x.DiscAmt,
            TaxAmt = x.TaxAmt,
            Total = x.Total,

            MetodePembayaran =
                x.MetodePembayaran,

            PriorDepositAmount = x.PriorDepositAmount,
            Dibayar = x.Dibayar,
            Kembalian = x.Kembalian,
            Status = x.Status,
            PaymentStatus = x.Payment?.Status,
            PaymentFailureCode = x.Payment?.FailureCode
        };
    }
}
