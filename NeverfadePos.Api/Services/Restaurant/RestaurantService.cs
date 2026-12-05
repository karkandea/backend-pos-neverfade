using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Restaurant;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Sales;
using NeverfadePos.Api.Services.Stock;

namespace NeverfadePos.Api.Services.Restaurant;

public sealed class RestaurantService(
    AppDbContext db,
    CurrentUser currentUser,
    IOutletExecutionContext outletContext, IStockBalanceService stock, IConfiguration configuration)
    : IRestaurantService
{
    public async Task<IReadOnlyList<RestaurantTableDto>> GetTablesAsync(
        CancellationToken cancellationToken = default)
    {
        RequireUser();

        var outletId = RequireOutletId();
        var tables = await db.RestaurantTables
            .AsNoTracking()
            .Where(x => x.OutletId == outletId)
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Code)
            .ToListAsync(cancellationToken);

        var openOrders = await db.RestaurantOrders
            .AsNoTracking()
            .Include(x => x.Items)
            .Where(x => x.Status == RestaurantConstants.OrderOpen && x.OutletId == outletId && x.TableId != null)
            .ToListAsync(cancellationToken);

        var orderByTable = openOrders
            .ToDictionary(x => x.TableId!.Value);

        return tables
            .Select(table => MapTable(
                table,
                orderByTable.GetValueOrDefault(table.Id)))
            .ToList();
    }

    public async Task<RestaurantTableDto> CreateTableAsync(
        UpsertRestaurantTableRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, _) = RequireAdmin();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);
        var input = NormalizeTable(request);

        if (await db.RestaurantTables.AnyAsync(
            x => x.OutletId == RequireOutletId() && x.Code == input.Code,
            cancellationToken))
        {
            throw Conflict(
                "RESTAURANT_TABLE_CODE_EXISTS",
                "Kode meja sudah digunakan.");
        }

        var table = new RestaurantTable
        {
            TenantId = tenantId,
            OutletId = RequireOutletId(),
            Code = input.Code,
            Name = input.Name,
            Capacity = input.Capacity,
            Active = input.Active,
            SortOrder = input.SortOrder,
            UpdatedAt = DateTime.UtcNow
        };

        db.RestaurantTables.Add(table);
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);

        return MapTable(table, null);
    }

    public async Task<RestaurantTableDto> UpdateTableAsync(
        Guid tableId,
        UpsertRestaurantTableRequestDto request,
        CancellationToken cancellationToken = default)
    {
        RequireAdmin();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);
        var input = NormalizeTable(request);

        var table = await db.RestaurantTables
            .SingleOrDefaultAsync(x => x.Id == tableId && x.OutletId == RequireOutletId(), cancellationToken)
            ?? throw new KeyNotFoundException("Meja tidak ditemukan.");

        if (!input.Active)
        {
            var hasOpenOrder = await db.RestaurantOrders.AnyAsync(
                x =>
                    x.TableId == tableId &&
                    x.Status == RestaurantConstants.OrderOpen,
                cancellationToken);

            if (hasOpenOrder)
            {
                throw Conflict(
                    "RESTAURANT_TABLE_OCCUPIED",
                    "Meja dengan pesanan aktif tidak dapat dinonaktifkan.");
            }
        }

        if (await db.RestaurantTables.AnyAsync(
            x => x.OutletId == RequireOutletId() && x.Id != tableId && x.Code == input.Code,
            cancellationToken))
        {
            throw Conflict(
                "RESTAURANT_TABLE_CODE_EXISTS",
                "Kode meja sudah digunakan.");
        }

        table.Code = input.Code;
        table.Name = input.Name;
        table.Capacity = input.Capacity;
        table.Active = input.Active;
        table.SortOrder = input.SortOrder;
        table.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapTable(table, null);
    }

    public async Task<IReadOnlyList<RestaurantOrderDto>> GetOpenOrdersAsync(
        CancellationToken cancellationToken = default)
    {
        RequireUser();

        var orders = await db.RestaurantOrders
            .AsNoTracking()
            .Include(x => x.Table)
            .Include(x => x.Items)
            .Where(x => x.Status == RestaurantConstants.OrderOpen && x.OutletId == RequireOutletId())
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);

        return orders.Select(MapOrder).ToList();
    }

    public async Task<RestaurantOrderDto> GetOrderAsync(
        Guid orderId,
        CancellationToken cancellationToken = default)
    {
        RequireUser();

        var order = await LoadOrderAsync(
            orderId,
            tracking: false,
            cancellationToken);

        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> OpenOrderAsync(
        OpenRestaurantOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, userId) = RequireUser();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);

        var type = request.OrderType?.Trim().ToLowerInvariant();
        if (type is not ("dine_in" or "takeaway") ||
            type == "takeaway" && (request.TableId.HasValue || request.RequestId is null || request.RequestId == Guid.Empty || request.GuestCount.HasValue) ||
            type == "dine_in" && (request.TableId is null || request.TableId == Guid.Empty || request.RequestId.HasValue))
            throw new TenantApiException(422, "RESTAURANT_ORDER_TYPE_INVALID", "Pesanan bungkus memerlukan referensi unik tanpa meja atau jumlah tamu.");

        RestaurantTable? table = null;
        if (type == "takeaway")
        {
            var previous = await db.RestaurantOrders.Include(x => x.Table).Include(x => x.Items)
                .SingleOrDefaultAsync(x => x.OpenRequestId == request.RequestId, cancellationToken);
            if (previous is not null)
            {
                if (previous.OutletId != RequireOutletId() || previous.TableId != null || previous.OpenedByUserId != userId)
                    throw Conflict("RESTAURANT_REQUEST_CONFLICT", "Referensi pesanan sudah digunakan.");
                return MapOrder(previous);
            }
        }
        else
        {
            table = await db.RestaurantTables
                .SingleOrDefaultAsync(
                    x => x.Id == request.TableId && x.OutletId == RequireOutletId(),
                    cancellationToken)
                ?? throw new KeyNotFoundException("Meja tidak ditemukan.");

            if (!table.Active)
            {
                throw Conflict(
                    "RESTAURANT_TABLE_INACTIVE",
                    "Meja sedang tidak aktif.");
            }

            var existing = await db.RestaurantOrders
                .Include(x => x.Table)
                .Include(x => x.Items)
                .SingleOrDefaultAsync(
                    x =>
                        x.TableId == table.Id &&
                        x.Status == RestaurantConstants.OrderOpen,
                    cancellationToken);

            if (existing is not null)
            {
                return MapOrder(existing);
            }

            if (request.GuestCount is int guests && (guests < 1 || guests > table.Capacity))
                throw Conflict("RESTAURANT_GUEST_CAPACITY", "Jumlah tamu melebihi kapasitas meja.");
        }
        var now = DateTime.UtcNow;
        var order = new RestaurantOrder
        {
            TenantId = tenantId,
            TableId = table?.Id,
            OutletId = RequireOutletId(),
            OpenRequestId = request.RequestId,
            GuestCount = request.GuestCount,
            OpenedByUserId = userId,
            OrderNumber = GenerateOrderNumber(now),
            Status = RestaurantConstants.OrderOpen,
            UpdatedAt = now,
            Table = table
        };

        db.RestaurantOrders.Add(order);

        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);

        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> AddItemAsync(
        Guid orderId,
        AddRestaurantOrderItemRequestDto request,
        CancellationToken cancellationToken = default, long? expectedVersion = null)
    {
        var (tenantId, _) = RequireUser();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);

        var order = await LoadOpenOrderAsync(orderId, cancellationToken);
        RestaurantSplitRules.EnsureNotSplit(order);
        EnsureVersion(order, expectedVersion);

        var product = await db.Products
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == request.ProductId && x.Active,
                cancellationToken)
            ?? throw new KeyNotFoundException("Produk tidak ditemukan.");

        if (request.Qty <= 0)
        {
            throw new TenantApiException(
                StatusCodes.Status400BadRequest,
                "RESTAURANT_ITEM_QTY_INVALID",
                "Jumlah item harus lebih dari 0.");
        }

        var available = await stock.GetProductAvailableUnitsAsync(product.Id, cancellationToken);
        var alreadyOrdered = order.Items.Where(x => x.ProductId == product.Id &&
            x.KitchenStatus != RestaurantConstants.KitchenCancelled).Sum(x => x.Qty);
        if (product.TracksStock && (long)alreadyOrdered + request.Qty > available)
        {
            throw Conflict(
                "RESTAURANT_STOCK_INSUFFICIENT",
                $"Stok {product.Nama} tidak mencukupi.");
        }

        var modifiers = RestaurantModifiers.Select(product.RestaurantModifiersJson, request.ModifierOptionIds, request.ModifierCatalogVersion);
        var snapshot = modifiers.Count == 0 ? null : JsonSerializer.Serialize(modifiers);
        var station = product.RestaurantStation ?? "kitchen";
        var price = Money(product.HargaJual + modifiers.Sum(x => x.Price));
        var note = CleanNote(request.Note);
        if (modifiers.Count > 0 && (note.Length + modifiers.Sum(x => x.Group.Length + x.Label.Length + 5)) > 470)
            throw new TenantApiException(422, "RESTAURANT_NOTE_TOO_LONG", "Catatan dan pilihan modifier terlalu panjang.");

        var draft = await db.RestaurantOrderItems
            .FirstOrDefaultAsync(
                x =>
                    x.RestaurantOrderId == orderId &&
                    x.ProductId == product.Id &&
                    x.KitchenStatus == RestaurantConstants.KitchenDraft &&
                    (x.Note ?? string.Empty) == note && x.HargaJual == price &&
                    x.ModifiersJson == snapshot && (x.KitchenStation ?? "kitchen") == station,
                cancellationToken);

        if (draft is not null)
        {
            var nextQty = draft.Qty + request.Qty;

            if (nextQty > 999)
            {
                throw Conflict(
                    "RESTAURANT_STOCK_INSUFFICIENT",
                    $"Stok {product.Nama} tidak mencukupi.");
            }

            draft.Qty = nextQty;
            draft.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            db.RestaurantOrderItems.Add(new RestaurantOrderItem
            {
                TenantId = tenantId,
                RestaurantOrderId = orderId,
                ProductId = product.Id,
                Nama = product.Nama,
                HargaJual = price,
                ModifiersJson = snapshot,
                KitchenStation = station,
                Qty = request.Qty,
                Note = note,
                KitchenStatus = RestaurantConstants.KitchenDraft,
                UpdatedAt = DateTime.UtcNow
            });
        }

        order.UpdatedAt = DateTime.UtcNow;
        order.Version++;
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);

        return await GetOrderAsync(
            orderId,
            cancellationToken);
    }

    public async Task<RestaurantOrderDto> UpdateDraftItemAsync(
        Guid orderId,
        Guid itemId,
        UpdateRestaurantOrderItemRequestDto request,
        CancellationToken cancellationToken = default, long? expectedVersion = null)
    {
        RequireUser();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);
        var order = await LoadOpenOrderAsync(orderId, cancellationToken);
        RestaurantSplitRules.EnsureNotSplit(order);
        EnsureVersion(order, expectedVersion);

        var item = order.Items.SingleOrDefault(x => x.Id == itemId)
            ?? throw new KeyNotFoundException("Item pesanan tidak ditemukan.");

        EnsureDraft(item);

        var product = await db.Products
            .SingleOrDefaultAsync(
                x => x.Id == item.ProductId,
                cancellationToken)
            ?? throw new KeyNotFoundException("Produk tidak ditemukan.");

        var available = await stock.GetProductAvailableUnitsAsync(product.Id, cancellationToken);
        var otherQty = order.Items.Where(x => x.ProductId == product.Id && x.Id != item.Id &&
            x.KitchenStatus != RestaurantConstants.KitchenCancelled).Sum(x => x.Qty);
        if (!product.Active || request.Qty <= 0 || request.Qty > 999 ||
            product.TracksStock && (long)otherQty + request.Qty > available)
        {
            throw Conflict(
                "RESTAURANT_STOCK_INSUFFICIENT",
                $"Stok {product.Nama} tidak mencukupi.");
        }

        item.Qty = request.Qty;
        var note = CleanNote(request.Note);
        var modifiers = RestaurantModifiers.Snapshot(item.ModifiersJson);
        if (modifiers.Count > 0 && note.Length + modifiers.Sum(x => x.Group.Length + x.Label.Length + 5) > 470)
            throw new TenantApiException(422, "RESTAURANT_NOTE_TOO_LONG", "Catatan dan pilihan modifier terlalu panjang.");
        item.Note = note;
        item.UpdatedAt = DateTime.UtcNow;
        order.UpdatedAt = item.UpdatedAt;
        order.Version++;

        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> RemoveDraftItemAsync(
        Guid orderId,
        Guid itemId,
        CancellationToken cancellationToken = default, long? expectedVersion = null)
    {
        RequireUser();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);
        var order = await LoadOpenOrderAsync(orderId, cancellationToken);
        RestaurantSplitRules.EnsureNotSplit(order);
        EnsureVersion(order, expectedVersion);

        var item = order.Items.SingleOrDefault(x => x.Id == itemId)
            ?? throw new KeyNotFoundException("Item pesanan tidak ditemukan.");

        EnsureDraft(item);

        db.RestaurantOrderItems.Remove(item);
        order.UpdatedAt = DateTime.UtcNow;
        order.Version++;

        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> SendToKitchenAsync(
        Guid orderId,
        CancellationToken cancellationToken = default, long? expectedVersion = null)
    {
        RequireUser();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);
        var order = await LoadOpenOrderAsync(orderId, cancellationToken);
        RestaurantSplitRules.EnsureNotSplit(order);
        var draftItems = order.Items
            .Where(x => x.KitchenStatus == RestaurantConstants.KitchenDraft)
            .ToList();

        if (draftItems.Count == 0)
        {
            return MapOrder(order);
        }

        EnsureVersion(order, expectedVersion);
        var now = DateTime.UtcNow;

        // Sent lines are retained, so the highest recorded revision never regresses.
        var revision = checked(order.Items.Max(x => x.DispatchRevision ?? 0) + 1);
        foreach (var item in draftItems)
        {
            item.KitchenStation ??= "kitchen";
            item.DispatchRevision = revision;
            item.KitchenStatus = RestaurantConstants.KitchenQueued;
            item.QueuedAt = now;
            item.UpdatedAt = now;
        }

        order.UpdatedAt = now;
        order.Version++;
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);

        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> CreateSplitAsync(Guid orderId, RestaurantSplitRequest request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, actorId) = RequireUser();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var order = await LoadOrderAsync(orderId, true, cancellationToken);
        var previous = RestaurantSplitRules.Read(order.SplitPlanJson);
        if (previous is not null)
        {
            if (RestaurantSplitRules.Matches(previous, request, actorId)) return MapOrder(order);
            throw Conflict("RESTAURANT_SPLIT_ACTIVE", "Pembagian tagihan sudah ada.");
        }
        if (order.Status != RestaurantConstants.OrderOpen || order.TransactionId.HasValue)
            throw Conflict("RESTAURANT_ORDER_NOT_OPEN", "Pesanan tidak aktif.");
        EnsureVersion(order, request.ExpectedVersion);
        var key = $"RESTAURANT_SPLIT_{request.RequestId:N}";
        if (await db.TenantAuditEvents.AnyAsync(x => x.EventType == key, cancellationToken))
            throw Conflict("RESTAURANT_SPLIT_REPLAY_CONFLICT", "Referensi pembagian sudah digunakan.");
        if (request.DiscountRate > 0 && currentUser.Role is not ("owner" or "admin"))
            throw new TenantApiException(403, "RESTAURANT_SPLIT_DISCOUNT_FORBIDDEN", "Diskon split memerlukan owner/admin.");
        var settings = await db.Settings.AsNoTracking().FirstAsync(cancellationToken);
        var plan = RestaurantSplitRules.Create(order, request, actorId, settings.ShowTax ? settings.DefaultTax : 0m);
        order.SplitPlanJson = JsonSerializer.Serialize(plan);
        order.UpdatedAt = DateTime.UtcNow;
        order.Version++;
        db.TenantAuditEvents.Add(new TenantAuditEvent {
            TenantId = tenantId, ActorUserId = actorId, EventType = key,
            Metadata = JsonSerializer.Serialize(new { orderId, planId = plan.Id, count = plan.Checks.Count, plan.Subtotal, plan.DiscountRate, plan.TaxRate, plan.DiscountAmount, plan.TaxAmount, plan.Total })
        });
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> PrepareCheckAsync(Guid orderId, Guid checkId,
        PrepareRestaurantCheck request, CancellationToken cancellationToken = default)
    {
        var (tenantId, actorId) = RequireUser();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var order = await LoadOrderAsync(orderId, true, cancellationToken);
        var plan = RestaurantSplitRules.Read(order.SplitPlanJson);
        if (plan is null || plan.Id != request.PlanId || order.Status != RestaurantConstants.OrderOpen)
            throw Conflict("RESTAURANT_SPLIT_STALE", "Pembagian tagihan berubah atau sudah selesai.");
        var check = plan.Checks.SingleOrDefault(x => x.Id == checkId) ?? throw new KeyNotFoundException("Tagihan tidak ditemukan.");
        if (check.TransactionId.HasValue) throw Conflict("RESTAURANT_ALREADY_PAID", "Tagihan sudah dibayar.");
        if (check.CashAttempt is { } prior)
        {
            if (prior.Id == request.AttemptId && prior.ActorId == actorId && prior.Cash == request.Cash)
                return MapOrder(order);
            throw Conflict("RESTAURANT_CASH_PENDING", "Percobaan pembayaran sudah aktif. Selesaikan atau pulihkan dahulu.");
        }
        EnsureVersion(order, request.ExpectedVersion);
        if (request.AttemptId == Guid.Empty || request.Cash < (check.Total ?? check.Subtotal) ||
            request.Cash > 1000000000000m || decimal.Round(request.Cash, 2) != request.Cash)
            throw new TenantApiException(422, "RESTAURANT_CASH_INVALID", "Nominal tunai tidak valid.");
        var key = $"RESTAURANT_PREPARE_{request.AttemptId:N}";
        if (await db.TenantAuditEvents.AnyAsync(x => x.EventType == key, cancellationToken))
            throw Conflict("RESTAURANT_CASH_PENDING", "Referensi pembayaran sudah pernah digunakan.");
        if (plan.TaxRate is null && !plan.Checks.Any(x => x.TransactionId.HasValue))
        {
            var settings = await db.Settings.AsNoTracking().FirstAsync(cancellationToken);
            if (settings.ShowTax && settings.DefaultTax != 0)
                throw Conflict("RESTAURANT_SPLIT_TAX_PENDING", "Reset pembagian lama sebelum menerima uang.");
        }
        var shift = await db.RegisterShifts.AsNoTracking().SingleOrDefaultAsync(x =>
            x.OutletId == RequireOutletId() && x.CashierId == actorId && x.ClosedAt == null, cancellationToken);
        if (shift is null && RegisterShiftPolicy.Enabled(configuration, tenantId))
            throw Conflict("REGISTER_SHIFT_REQUIRED", "Buka shift sebelum menerima pembayaran tunai.");
        var plans = await db.RestaurantOrders.AsNoTracking().Where(x => x.OutletId == RequireOutletId() &&
            x.Status == RestaurantConstants.OrderOpen && x.SplitPlanJson != null)
            .Select(x => x.SplitPlanJson).ToListAsync(cancellationToken);
        if (plans.Any(json => RestaurantSplitRules.Read(json)!.Checks.Any(c =>
            !c.TransactionId.HasValue && c.CashAttempt?.ActorId == actorId)))
            throw Conflict("RESTAURANT_CASH_PENDING", "Selesaikan percobaan pembayaran Anda yang lain dahulu.");
        var attempt = new RestaurantCashAttempt(request.AttemptId, actorId, shift?.Id, request.Cash, DateTime.UtcNow);
        order.SplitPlanJson = JsonSerializer.Serialize(plan with {
            Checks = plan.Checks.Select(c => c.Id == checkId ? c with { CashAttempt = attempt } : c).ToList()
        });
        order.Version++;
        order.UpdatedAt = DateTime.UtcNow;
        db.TenantAuditEvents.Add(new TenantAuditEvent { TenantId = tenantId, ActorUserId = actorId,
            EventType = key, Metadata = JsonSerializer.Serialize(new { orderId, checkId, planId = plan.Id, attempt }) });
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> AbandonCheckAsync(Guid orderId, Guid checkId,
        AbandonRestaurantCheck request, CancellationToken cancellationToken = default)
    {
        var (tenantId, actorId) = RequireAdmin();
        var reason = request.Reason?.Trim() ?? "";
        if (reason.Length < 3 || reason.Length > 200)
            throw new TenantApiException(422, "RESTAURANT_CASH_INVALID", "Alasan rekonsiliasi wajib diisi.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var order = await LoadOrderAsync(orderId, true, cancellationToken);
        var plan = RestaurantSplitRules.Read(order.SplitPlanJson);
        var check = plan?.Checks.SingleOrDefault(x => x.Id == checkId);
        if (plan is null || plan.Id != request.PlanId || order.Status != RestaurantConstants.OrderOpen ||
            check is null || check.TransactionId.HasValue || check.CashAttempt?.Id != request.AttemptId)
            throw Conflict("RESTAURANT_CASH_STALE", "Percobaan sudah berubah atau dibayar. Periksa status.");
        order.SplitPlanJson = JsonSerializer.Serialize(plan with {
            Checks = plan.Checks.Select(c => c.Id == checkId ? c with { CashAttempt = null } : c).ToList()
        });
        order.Version++;
        order.UpdatedAt = DateTime.UtcNow;
        db.TenantAuditEvents.Add(new TenantAuditEvent { TenantId = tenantId, ActorUserId = actorId,
            EventType = "RESTAURANT_CASH_ABANDONED", Metadata = JsonSerializer.Serialize(new {
                orderId, checkId, planId = plan.Id, attempt = check.CashAttempt, reason }) });
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> ResetSplitAsync(Guid orderId, RestaurantSplitReset request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, actorId) = RequireAdmin();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var order = await LoadOrderAsync(orderId, true, cancellationToken);
        var plan = RestaurantSplitRules.Read(order.SplitPlanJson);
        if (plan is null || plan.Id != request.PlanId)
            throw Conflict("RESTAURANT_SPLIT_STALE", "Pembagian tagihan sudah berubah.");
        if (order.Status != RestaurantConstants.OrderOpen || order.TransactionId.HasValue ||
            plan.Checks.Any(x => x.TransactionId.HasValue || x.CashAttempt != null))
            throw Conflict("RESTAURANT_SPLIT_PAID", "Tagihan yang sudah dibayar tidak dapat direset.");
        EnsureVersion(order, request.ExpectedVersion);
        order.SplitPlanJson = null;
        order.UpdatedAt = DateTime.UtcNow;
        order.Version++;
        db.TenantAuditEvents.Add(new TenantAuditEvent {
            TenantId = tenantId, ActorUserId = actorId, EventType = "RESTAURANT_SPLIT_RESET",
            Metadata = JsonSerializer.Serialize(new { orderId, planId = plan.Id, plan.Subtotal })
        });
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    private sealed record TableMoveReceipt(Guid OrderId, Guid SourceTableId, Guid TargetTableId,
        Guid OutletId, long ExpectedVersion, Guid ActorId);

    public async Task<RestaurantOrderDto> MoveTableAsync(Guid orderId, MoveRestaurantTableRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, actorId) = RequireUser();
        if (request.RequestId == Guid.Empty || request.SourceTableId == Guid.Empty ||
            request.TargetTableId == Guid.Empty || request.SourceTableId == request.TargetTableId ||
            request.ExpectedVersion < 1)
            throw new TenantApiException(422, "RESTAURANT_TABLE_MOVE_INVALID", "Pilih meja tujuan yang berbeda.");
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var order = await LoadOrderAsync(orderId, true, cancellationToken);
        var key = $"RESTAURANT_MOVE_{request.RequestId:N}";
        var receipt = new TableMoveReceipt(orderId, request.SourceTableId, request.TargetTableId,
            RequireOutletId(), request.ExpectedVersion, actorId);
        var prior = await db.TenantAuditEvents.AsNoTracking().SingleOrDefaultAsync(x => x.EventType == key, cancellationToken);
        if (prior is not null)
        {
            if (JsonSerializer.Deserialize<TableMoveReceipt>(prior.Metadata!) != receipt)
                throw Conflict("RESTAURANT_MOVE_REPLAY_CONFLICT", "Referensi pindah meja sudah digunakan.");
            // Return the current order, not an obsolete table snapshot. Never repeat the move.
            return MapOrder(order);
        }
        if (order.Status != RestaurantConstants.OrderOpen || order.TransactionId.HasValue ||
            order.TableId != request.SourceTableId)
            throw Conflict("RESTAURANT_TABLE_MOVE_STALE", "Pesanan atau meja asal sudah berubah.");
        EnsureVersion(order, request.ExpectedVersion);
        var target = await db.RestaurantTables.SingleOrDefaultAsync(x =>
            x.Id == request.TargetTableId && x.OutletId == RequireOutletId(), cancellationToken)
            ?? throw new KeyNotFoundException("Meja tujuan tidak ditemukan.");
        if (!target.Active)
            throw Conflict("RESTAURANT_TABLE_INACTIVE", "Meja tujuan tidak aktif.");
        if (order.GuestCount is int guests && guests > target.Capacity)
            throw Conflict("RESTAURANT_GUEST_CAPACITY", "Kapasitas meja tujuan tidak mencukupi.");
        if (await db.RestaurantOrders.AnyAsync(x => x.TableId == target.Id &&
            x.Status == RestaurantConstants.OrderOpen, cancellationToken))
            throw Conflict("RESTAURANT_TABLE_OCCUPIED", "Meja tujuan sudah terisi.");

        // Move the session itself, preserving every item, ticket revision and price snapshot.
        order.TableId = target.Id;
        order.Table = target;
        order.UpdatedAt = DateTime.UtcNow;
        order.Version++;
        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId, ActorUserId = actorId, EventType = key,
            Metadata = JsonSerializer.Serialize(receipt)
        });
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> VoidItemAsync(Guid orderId, Guid itemId,
        VoidRestaurantItemRequestDto request, CancellationToken cancellationToken = default)
    {
        var (tenantId, userId) = RequireAdmin();
        var reason = RequiredText(request.Reason, 3, 500, "Alasan void wajib diisi.");
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var order = await LoadOpenOrderAsync(orderId, cancellationToken);
        RestaurantSplitRules.EnsureNotSplit(order);
        var item = order.Items.SingleOrDefault(x => x.Id == itemId)
            ?? throw new KeyNotFoundException("Item pesanan tidak ditemukan.");
        if (item.KitchenStatus == RestaurantConstants.KitchenCancelled)
        {
            if (item.VoidedBy == userId && item.VoidReason == reason) return MapOrder(order);
            throw Conflict("RESTAURANT_ITEM_ALREADY_VOIDED", "Item sudah dibatalkan.");
        }
        EnsureVersion(order, request.ExpectedVersion);
        if (item.KitchenStatus is not (RestaurantConstants.KitchenQueued or RestaurantConstants.KitchenPreparing or RestaurantConstants.KitchenReady))
            throw Conflict("RESTAURANT_VOID_NOT_ALLOWED", "Void hanya untuk item terkirim yang belum disajikan. Gunakan hapus untuk draft.");
        var now = DateTime.UtcNow;
        MarkVoid(item, reason, userId, now);
        order.UpdatedAt = now;
        order.Version++;
        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId, ActorUserId = userId, EventType = "RESTAURANT_ITEM_VOIDED",
            Metadata = JsonSerializer.Serialize(new { orderId, itemId, productId = item.ProductId,
                qty = item.Qty, station = item.KitchenStation ?? "kitchen",
                previousStatus = item.VoidPreviousStatus, item.DispatchRevision, reason })
        });
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    private static void MarkVoid(RestaurantOrderItem item, string reason, Guid actorId, DateTime now)
    {
        if (item.KitchenStatus == RestaurantConstants.KitchenCancelled) return;
        item.VoidPreviousStatus = item.KitchenStatus;
        item.VoidReason = reason;
        item.VoidedAt = now;
        item.VoidedBy = actorId;
        item.KitchenStatus = RestaurantConstants.KitchenCancelled;
        item.UpdatedAt = now;
        // Unsent drafts never generated a kitchen ticket.
        if (item.QueuedAt is null)
        {
            item.VoidAcknowledgedAt = now;
            item.VoidAcknowledgedBy = actorId;
        }
    }

    public async Task<RestaurantOrderItemDto> AcknowledgeVoidAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var (tenantId, userId) = RequireKitchenUser();
        if (currentUser.Role is not ("owner" or "admin" or "dapur"))
            throw new TenantApiException(403, "RESTAURANT_VOID_ACK_FORBIDDEN", "Konfirmasi pembatalan hanya untuk dapur atau pengelola.");
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var item = await db.RestaurantOrderItems.Include(x => x.RestaurantOrder)
            .SingleOrDefaultAsync(x => x.Id == itemId && x.RestaurantOrder!.OutletId == RequireOutletId(), cancellationToken)
            ?? throw new KeyNotFoundException("Item dapur tidak ditemukan.");
        if (item.KitchenStatus != RestaurantConstants.KitchenCancelled || item.VoidedAt is null || item.QueuedAt is null)
            throw Conflict("RESTAURANT_VOID_ACK_INVALID", "Tidak ada pembatalan dapur untuk item ini.");
        if (item.VoidAcknowledgedAt is not null) return MapItem(item);
        item.VoidAcknowledgedAt = DateTime.UtcNow;
        item.VoidAcknowledgedBy = userId;
        item.UpdatedAt = item.VoidAcknowledgedAt.Value;
        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId, ActorUserId = userId, EventType = "RESTAURANT_VOID_ACKNOWLEDGED",
            Metadata = JsonSerializer.Serialize(new { orderId = item.RestaurantOrderId, itemId,
                station = item.KitchenStation ?? "kitchen" })
        });
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapItem(item);
    }

    public async Task<RestaurantOrderDto> CancelOrderAsync(
        Guid orderId,
        CancelRestaurantOrderRequestDto request,
        CancellationToken cancellationToken = default, long? expectedVersion = null)
    {
        var (tenantId, userId) = RequireAdmin();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);
        var order = await LoadOpenOrderAsync(orderId, cancellationToken);
        RestaurantSplitRules.EnsureNotSplit(order);
        EnsureVersion(order, expectedVersion);
        var reason = RequiredText(
            request.Reason,
            3,
            500,
            "Alasan pembatalan wajib diisi.");

        var now = DateTime.UtcNow;
        order.Status = RestaurantConstants.OrderCancelled;
        order.CancellationReason = reason;
        order.CancelledAt = now;
        order.UpdatedAt = now;
        order.Version++;

        foreach (var item in order.Items.Where(
            x => x.KitchenStatus != RestaurantConstants.KitchenServed))
        {
            MarkVoid(item, reason, userId, now);
        }

        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId,
            ActorUserId = userId,
            EventType = "RESTAURANT_ORDER_CANCELLED",
            Metadata = JsonSerializer.Serialize(new
            {
                orderId = order.Id,
                orderNumber = order.OrderNumber,
                tableId = order.TableId,
                reason
            })
        });

        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    public async Task<RestaurantOrderDto> CloseOrderAsync(
        Guid orderId,
        CloseRestaurantOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, userId) = RequireUser();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);

        var order = await LoadOrderAsync(
            orderId,
            tracking: true,
            cancellationToken);

        if (order.Status == RestaurantConstants.OrderClosed)
        {
            if (order.TransactionId == request.TransactionId)
            {
                return MapOrder(order);
            }

            throw Conflict(
                "RESTAURANT_ORDER_ALREADY_CLOSED",
                "Pesanan sudah ditutup dengan transaksi lain.");
        }

        if (order.Status != RestaurantConstants.OrderOpen)
        {
            throw Conflict(
                "RESTAURANT_ORDER_NOT_OPEN",
                "Pesanan sudah tidak aktif.");
        }

        RestaurantSplitRules.EnsureNotSplit(order);
        var transaction = await db.Transactions
            .AsNoTracking()
            .Include(x => x.Items)
            .SingleOrDefaultAsync(
                x => x.Id == request.TransactionId && x.OutletId == RequireOutletId(),
                cancellationToken)
            ?? throw new KeyNotFoundException("Transaksi tidak ditemukan.");

        if (transaction.Items.Any(x => x.PriceSource == "restaurant" || x.PriceSource == "laundry"))
            throw Conflict("RESTAURANT_TRANSACTION_ALREADY_LINKED", "Transaksi restoran sudah terikat ke pesanan asal.");
        if (transaction.Status != TransactionStatuses.Paid ||
            !transaction.FinalizedAt.HasValue)
        {
            throw Conflict(
                "RESTAURANT_TRANSACTION_NOT_PAID",
                "Pesanan hanya dapat ditutup dengan transaksi yang sudah dibayar.");
        }

        var activeItems = order.Items
            .Where(x => x.KitchenStatus != RestaurantConstants.KitchenCancelled)
            .ToList();

        if (activeItems.Count == 0)
        {
            throw Conflict(
                "RESTAURANT_ORDER_EMPTY",
                "Pesanan tidak memiliki item yang dapat dibayar.");
        }

        if (activeItems.Any(x => x.ModifiersJson != null))
            throw Conflict("RESTAURANT_ATOMIC_CHECKOUT_REQUIRED", "Pesanan dengan modifier harus dibayar melalui checkout restoran.");

        var orderGroups = activeItems
            .GroupBy(x => x.ProductId)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(x => x.Qty));

        var transactionGroups = transaction.Items
            .GroupBy(x => x.ProductId)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(x => x.Qty));

        var itemsMatch =
            orderGroups.Count == transactionGroups.Count &&
            orderGroups.All(pair =>
                transactionGroups.TryGetValue(pair.Key, out var transactionQty) &&
                transactionQty == pair.Value);

        if (!itemsMatch)
        {
            throw Conflict(
                "RESTAURANT_TRANSACTION_MISMATCH",
                "Item transaksi tidak sesuai dengan pesanan meja.");
        }

        var transactionUsed = await db.RestaurantOrders
            .AnyAsync(
                x =>
                    x.Id != order.Id &&
                    x.TransactionId == transaction.Id,
                cancellationToken);

        if (transactionUsed)
        {
            throw Conflict(
                "RESTAURANT_TRANSACTION_ALREADY_LINKED",
                "Transaksi sudah terhubung ke pesanan lain.");
        }

        var now = DateTime.UtcNow;
        order.TransactionId = transaction.Id;
        order.Status = RestaurantConstants.OrderClosed;
        order.ClosedAt = now;
        order.UpdatedAt = now;
        order.Version++;

        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId,
            ActorUserId = userId,
            EventType = "RESTAURANT_ORDER_CLOSED",
            Metadata = JsonSerializer.Serialize(new
            {
                orderId = order.Id,
                orderNumber = order.OrderNumber,
                transactionId = transaction.Id,
                transactionNo = transaction.NoTrx
            })
        });

        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapOrder(order);
    }

    public async Task<IReadOnlyList<KitchenQueueOrderDto>> GetKitchenQueueAsync(
        CancellationToken cancellationToken = default, string? station = null)
    {
        RequireKitchenUser();
        if (station is not (null or "kitchen" or "bar"))
            throw new TenantApiException(422, "RESTAURANT_STATION_INVALID", "Station tidak valid.");

        var orders = await db.RestaurantOrders
            .AsNoTracking()
            .Include(x => x.Table)
            .Include(x => x.Items)
            .Where(x => x.OutletId == RequireOutletId() && x.Items.Any(i =>
                (x.Status != RestaurantConstants.OrderCancelled &&
                    (i.KitchenStatus == RestaurantConstants.KitchenQueued ||
                     i.KitchenStatus == RestaurantConstants.KitchenPreparing ||
                     i.KitchenStatus == RestaurantConstants.KitchenReady)) ||
                (i.KitchenStatus == RestaurantConstants.KitchenCancelled && i.VoidedAt != null &&
                    i.QueuedAt != null && i.VoidAcknowledgedAt == null)))
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);

        var visible = new HashSet<string>(StringComparer.Ordinal)
        {
            RestaurantConstants.KitchenQueued,
            RestaurantConstants.KitchenPreparing,
            RestaurantConstants.KitchenReady
        };

        return orders
            .Select(order => new KitchenQueueOrderDto
            {
                OrderId = order.Id,
                OrderNumber = order.OrderNumber,
                TableId = order.TableId,
                TableCode = order.Table?.Code ?? string.Empty,
                TableName = order.Table?.Name ?? "Takeaway",
                OrderType = order.TableId.HasValue ? "dine_in" : "takeaway",
                OpenedAt = order.CreatedAt,
                Items = order.Items
                    .Where(item => ((order.Status != RestaurantConstants.OrderCancelled && visible.Contains(item.KitchenStatus)) ||
                        (item.KitchenStatus == RestaurantConstants.KitchenCancelled && item.VoidedAt != null &&
                         item.QueuedAt != null && item.VoidAcknowledgedAt == null)) &&
                        (station == null || (item.KitchenStation ?? "kitchen") == station))
                    .OrderBy(item => item.QueuedAt ?? item.CreatedAt)
                    .Select(MapItem)
                    .ToList()
            })
            .Where(order => order.Items.Count > 0)
            .ToList();
    }

    public async Task<RestaurantOrderItemDto> UpdateKitchenStatusAsync(
        Guid itemId,
        UpdateKitchenStatusRequestDto request,
        CancellationToken cancellationToken = default)
    {
        RequireKitchenUser();
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, currentUser.TenantId ?? throw new UnauthorizedAccessException(), cancellationToken);

        var item = await db.RestaurantOrderItems
            .Include(x => x.RestaurantOrder)
            .SingleOrDefaultAsync(x => x.Id == itemId &&
                x.RestaurantOrder!.OutletId == RequireOutletId(), cancellationToken)
            ?? throw new KeyNotFoundException("Item dapur tidak ditemukan.");

        if (item.RestaurantOrder is null || item.RestaurantOrder.Status == RestaurantConstants.OrderCancelled)
        {
            throw Conflict(
                "RESTAURANT_ORDER_NOT_OPEN",
                "Pesanan sudah tidak aktif.");
        }

        var requested = (request.Status ?? string.Empty)
            .Trim()
            .ToLowerInvariant();

        if (item.KitchenStatus == RestaurantConstants.KitchenCancelled ||
            requested is not (RestaurantConstants.KitchenPreparing or RestaurantConstants.KitchenReady or RestaurantConstants.KitchenServed))
            throw Conflict("RESTAURANT_KITCHEN_INVALID_TRANSITION", "Item dibatalkan atau status tidak valid.");
        if (requested == item.KitchenStatus)
        {
            return MapItem(item);
        }

        var allowedNext = item.KitchenStatus switch
        {
            RestaurantConstants.KitchenQueued =>
                RestaurantConstants.KitchenPreparing,
            RestaurantConstants.KitchenPreparing =>
                RestaurantConstants.KitchenReady,
            RestaurantConstants.KitchenReady =>
                RestaurantConstants.KitchenServed,
            _ => string.Empty
        };

        if (!string.Equals(requested, allowedNext, StringComparison.Ordinal))
        {
            throw Conflict(
                "RESTAURANT_KITCHEN_INVALID_TRANSITION",
                "Perubahan status dapur tidak valid.");
        }

        var now = DateTime.UtcNow;
        item.KitchenStatus = requested;
        item.UpdatedAt = now;

        if (requested == RestaurantConstants.KitchenPreparing)
        {
            item.PreparingAt = now;
        }
        else if (requested == RestaurantConstants.KitchenReady)
        {
            item.ReadyAt = now;
        }
        else if (requested == RestaurantConstants.KitchenServed)
        {
            item.ServedAt = now;
        }

        if (item.RestaurantOrder is not null)
        {
            item.RestaurantOrder.UpdatedAt = now;
            item.RestaurantOrder.Version++;
        }

        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return MapItem(item);
    }

    private async Task<RestaurantOrder> LoadOpenOrderAsync(
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var order = await LoadOrderAsync(
            orderId,
            tracking: true,
            cancellationToken);

        if (order.Status != RestaurantConstants.OrderOpen)
        {
            throw Conflict(
                "RESTAURANT_ORDER_NOT_OPEN",
                "Pesanan sudah tidak aktif.");
        }

        return order;
    }

    private async Task<RestaurantOrder> LoadOrderAsync(
        Guid orderId,
        bool tracking,
        CancellationToken cancellationToken)
    {
        IQueryable<RestaurantOrder> query = db.RestaurantOrders;

        if (!tracking)
        {
            query = query.AsNoTracking();
        }

        var order = await query
            .Include(x => x.Table)
            .Include(x => x.Items)
            .SingleOrDefaultAsync(x => x.Id == orderId && x.OutletId == RequireOutletId(), cancellationToken);

        return order
            ?? throw new KeyNotFoundException("Pesanan meja tidak ditemukan.");
    }

    private Guid RequireOutletId() => outletContext.OutletId
        ?? throw new InvalidOperationException("Restaurant requires an active outlet scope.");

    private (Guid TenantId, Guid UserId) RequireUser()
    {
        if (!currentUser.TenantId.HasValue ||
            !currentUser.UserId.HasValue ||
            currentUser.Role is not ("owner" or "admin" or "kasir"))
        {
            throw new UnauthorizedAccessException();
        }

        return (currentUser.TenantId.Value, currentUser.UserId.Value);
    }

    private (Guid TenantId, Guid UserId) RequireKitchenUser()
    {
        if (currentUser.Role == "dapur" &&
            currentUser.TenantId.HasValue && currentUser.UserId.HasValue)
            return (currentUser.TenantId.Value, currentUser.UserId.Value);
        return RequireUser();
    }

    private (Guid TenantId, Guid UserId) RequireAdmin()
    {
        var identity = RequireUser();

        if (currentUser.Role is not ("owner" or "admin"))
        {
            throw new UnauthorizedAccessException();
        }

        return identity;
    }

    private static void EnsureVersion(RestaurantOrder order, long? expectedVersion)
    {
        if (expectedVersion.HasValue && order.Version != expectedVersion.Value)
            throw Conflict("RESTAURANT_ORDER_STALE", "Pesanan telah berubah. Muat ulang sebelum melanjutkan.");
    }

    private static void EnsureDraft(RestaurantOrderItem item)
    {
        if (item.KitchenStatus != RestaurantConstants.KitchenDraft)
        {
            throw Conflict(
                "RESTAURANT_ITEM_ALREADY_SENT",
                "Item yang sudah dikirim ke dapur tidak dapat diubah.");
        }
    }

    private static RestaurantTableDto MapTable(
        RestaurantTable table,
        RestaurantOrder? openOrder)
    {
        var activeItems = openOrder?.Items
            .Where(x => x.KitchenStatus != RestaurantConstants.KitchenCancelled)
            .ToList() ?? [];

        return new RestaurantTableDto
        {
            Id = table.Id,
            Code = table.Code,
            Name = table.Name,
            Capacity = table.Capacity,
            Active = table.Active,
            SortOrder = table.SortOrder,
            Status = openOrder is null ? "available" : "occupied",
            OpenOrderId = openOrder?.Id,
            OpenOrderNumber = openOrder?.OrderNumber,
            GuestCount = openOrder?.GuestCount,
            OpenedAt = openOrder?.CreatedAt,
            KitchenReadyItems = activeItems.Count(x => x.KitchenStatus == RestaurantConstants.KitchenReady),
            OpenOrderSubtotal = Money(
                activeItems.Sum(x => x.HargaJual * x.Qty)),
            KitchenPendingItems = activeItems.Count(x =>
                x.KitchenStatus is
                    RestaurantConstants.KitchenQueued or
                    RestaurantConstants.KitchenPreparing or
                    RestaurantConstants.KitchenReady)
        };
    }

    private static RestaurantOrderDto MapOrder(RestaurantOrder order)
    {
        var items = order.Items
            .OrderBy(x => x.CreatedAt)
            .Select(MapItem)
            .ToList();

        return new RestaurantOrderDto
        {
            Id = order.Id,
            GuestCount = order.GuestCount,
            SplitPlan = RestaurantSplitRules.Read(order.SplitPlanJson),
            Version = order.Version,
            OrderNumber = order.OrderNumber,
            TableId = order.TableId,
            TableCode = order.Table?.Code ?? string.Empty,
            TableName = order.Table?.Name ?? "Takeaway",
                OrderType = order.TableId.HasValue ? "dine_in" : "takeaway",
            Status = order.Status,
            TransactionId = order.TransactionId,
            CancellationReason = order.CancellationReason,
            OpenedAt = order.CreatedAt,
            UpdatedAt = order.UpdatedAt,
            ClosedAt = order.ClosedAt,
            CancelledAt = order.CancelledAt,
            Subtotal = Money(items
                .Where(x => x.KitchenStatus != RestaurantConstants.KitchenCancelled)
                .Sum(x => x.Subtotal)),
            Items = items
        };
    }

    private static RestaurantOrderItemDto MapItem(RestaurantOrderItem item) =>
        new()
        {
            Id = item.Id,
            ProductId = item.ProductId,
            Nama = item.Nama,
            HargaJual = Money(item.HargaJual),
            Qty = item.Qty,
            Subtotal = Money(item.HargaJual * item.Qty),
            Note = item.Note ?? string.Empty,
            Modifiers = RestaurantModifiers.Snapshot(item.ModifiersJson),
            KitchenStation = item.KitchenStation ?? "kitchen",
            DispatchRevision = item.DispatchRevision,
            VoidReason = item.VoidReason,
            VoidPreviousStatus = item.VoidPreviousStatus,
            VoidedAt = item.VoidedAt,
            VoidAcknowledgedAt = item.VoidAcknowledgedAt,
            KitchenStatus = item.KitchenStatus,
            CreatedAt = item.CreatedAt,
            QueuedAt = item.QueuedAt,
            PreparingAt = item.PreparingAt,
            ReadyAt = item.ReadyAt,
            ServedAt = item.ServedAt
        };

    private static TableInput NormalizeTable(
        UpsertRestaurantTableRequestDto request)
    {
        var code = RequiredText(
            request.Code,
            1,
            30,
            "Kode meja wajib diisi.")
            .ToUpperInvariant();

        var name = RequiredText(
            request.Name,
            1,
            100,
            "Nama meja wajib diisi.");

        if (request.Capacity is < 1 or > 100)
        {
            throw new TenantApiException(
                StatusCodes.Status400BadRequest,
                "RESTAURANT_TABLE_CAPACITY_INVALID",
                "Kapasitas meja harus antara 1 sampai 100.");
        }

        return new TableInput(
            code,
            name,
            request.Capacity,
            request.Active,
            Math.Max(0, request.SortOrder));
    }

    private static string CleanNote(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return RequiredText(
            value,
            1,
            500,
            "Catatan item tidak valid.");
    }

    private static string RequiredText(
        string? value,
        int min,
        int max,
        string message)
    {
        var normalized = value?.Trim() ?? string.Empty;

        if (normalized.Length < min ||
            normalized.Length > max ||
            normalized.Any(char.IsControl))
        {
            throw new TenantApiException(
                StatusCodes.Status400BadRequest,
                "VALIDATION_ERROR",
                message);
        }

        return normalized;
    }

    private static string GenerateOrderNumber(DateTime now) =>
        $"FNB-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..32]
            .ToUpperInvariant();

    private static decimal Money(decimal value) =>
        decimal.Round(
            value,
            2,
            MidpointRounding.AwayFromZero);

    private static TenantApiException Conflict(
        string code,
        string message) =>
        new(
            StatusCodes.Status409Conflict,
            code,
            message);

    private sealed record TableInput(
        string Code,
        string Name,
        int Capacity,
        bool Active,
        int SortOrder);
}
