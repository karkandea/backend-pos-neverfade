using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Laundry;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.WhatsApp;
using NeverfadePos.Api.Services.Sales;

namespace NeverfadePos.Api.Services.Laundry;

public sealed class LaundryService(
    AppDbContext db,
    CurrentUser currentUser,
    IOutletExecutionContext outletContext, IConfiguration configuration)
    : ILaundryService
{
    public async Task<IReadOnlyList<LaundryWorkOrderDto>> GetAllAsync(
        string? status,
        CancellationToken cancellationToken = default)
    {
        RequireWorkUser();

        var normalizedStatus = string.IsNullOrWhiteSpace(status)
            ? null
            : status.Trim().ToLowerInvariant();

        if (normalizedStatus is not null &&
            !LaundryConstants.Statuses.Contains(normalizedStatus))
        {
            throw BadRequest(
                "LAUNDRY_STATUS_INVALID",
                "Status pesanan laundry tidak valid.");
        }

        var query = db.LaundryWorkOrders
            .AsNoTracking()
            .Where(x => x.OutletId == RequireOutletId())
            .Include(x => x.Customer)
            .Include(x => x.Items)
            .Include(x => x.StatusHistory)
            .AsQueryable();

        if (normalizedStatus is not null)
        {
            query = query.Where(x => x.Status == normalizedStatus);
        }

        var orders = await query
            .OrderBy(x =>
                x.Status == LaundryConstants.StatusInProgress || x.Status == LaundryConstants.StatusReceived ? 0 :
                x.Status == LaundryConstants.StatusReady ? 1 :
                x.Status == LaundryConstants.StatusCompleted ? 3 : 4)
            .ThenBy(x => x.PromisedAt)
            .ThenByDescending(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
        return orders.Select(Map).ToList();
    }

    public async Task<LaundryWorkOrderDto> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        RequireWorkUser();

        var order = await LoadAsync(
            id,
            tracking: false,
            cancellationToken);

        return Map(order);
    }

    public async Task<LaundryWorkOrderDto> CreateAsync(
        CreateLaundryWorkOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, userId) = RequireUser();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        if (request.Items is null || request.Items.Count is < 1 or > 200 ||
            request.Items.Any(x => x is null || x.Quantity <= 0 || x.Quantity > 100000m))
            throw BadRequest("LAUNDRY_ITEMS_INVALID", "Jumlah dan item laundry tidak valid.");
        if (request.RequestId == Guid.Empty)
            throw BadRequest("LAUNDRY_REQUEST_INVALID", "Referensi intake tidak valid.");
        var key = request.RequestId.HasValue ? $"LAUNDRY_INTAKE_{request.RequestId.Value:N}" : null;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));
        if (key is not null)
        {
            var prior = await db.TenantAuditEvents.AsNoTracking().SingleOrDefaultAsync(x => x.EventType == key, cancellationToken);
            if (prior is not null)
            {
                var receipt = JsonSerializer.Deserialize<IntakeReceipt>(prior.Metadata!)!;
                if (receipt.OutletId != RequireOutletId() || receipt.ActorId != userId || receipt.Hash != hash)
                    throw Conflict("LAUNDRY_INTAKE_CONFLICT", "Referensi intake telah digunakan.");
                return await GetByIdAsync(receipt.OrderId, cancellationToken);
            }
        }
        var calendar = await NeverfadePos.Api.Controllers.LaundryCalendarController.LoadCalendar(db, RequireOutletId(), cancellationToken);
        LaundryPlanSnapshot? plan = null;
        if (calendar.Configured || request.ServiceDays.HasValue || request.CalendarVersion is not null)
        {
            if (request.CalendarVersion != calendar.Version || !request.ServiceDays.HasValue)
                throw Conflict("LAUNDRY_CALENDAR_STALE", "Pilih paket dan perbarui estimasi sebelum menyimpan.");
            if (request.RequestId is null)
                throw BadRequest("LAUNDRY_REQUEST_INVALID", "Referensi intake wajib diisi.");
            plan = await NeverfadePos.Api.Controllers.LaundryCalendarController.PricePlan(db,
                LaundryCalendar.Preview(calendar, request.ServiceDays.Value, DateTime.UtcNow), cancellationToken);
            if ((request.ExpectedFee ?? 0m) != plan.Fee)
                throw Conflict("LAUNDRY_FEE_STALE", "Biaya paket berubah. Periksa estimasi terbaru.");
            if (NormalizeUtc(request.PromisedAt) != plan.PromisedAt)
                throw Conflict("LAUNDRY_PROMISE_STALE", "Tenggat berubah. Periksa estimasi terbaru.");
        }


        if (request.Items.Count == 0)
        {
            throw BadRequest(
                "LAUNDRY_ITEMS_REQUIRED",
                "Pesanan laundry harus memiliki minimal satu item.");
        }

        if (request.CustomerId == Guid.Empty)
        {
            throw BadRequest(
                "LAUNDRY_CUSTOMER_REQUIRED",
                "Pelanggan wajib dipilih.");
        }

        var customer = await db.Customers
            .SingleOrDefaultAsync(
                x => x.Id == request.CustomerId,
                cancellationToken)
            ?? throw new KeyNotFoundException(
                "Pelanggan tidak ditemukan.");

        var promisedAt = plan?.PromisedAt ?? NormalizeUtc(request.PromisedAt);
        if (promisedAt == DateTime.MinValue)
        {
            throw BadRequest(
                "LAUNDRY_ETA_REQUIRED",
                "Estimasi selesai wajib diisi.");
        }

        var groupedRequests = request.Items
            .GroupBy(x => x.ProductId)
            .Select(group => new
            {
                ProductId = group.Key,
                Quantity = group.Sum(x => x.Quantity),
                Condition = string.Join("; ", group.Select(x => (x.IntakeCondition ?? "").Trim()).Where(x => x.Length > 0).Distinct())
            })
            .ToList();

        if (groupedRequests.Any(x => x.Condition.Length > 500 || x.Quantity > 100000m ||
            (calendar.Policy.FeeProducts?.Values.Contains(x.ProductId) ?? false)))
            throw BadRequest("LAUNDRY_ITEMS_INVALID", "Catatan/jumlah melebihi batas atau biaya paket dipilih sebagai item biasa.");
        if (groupedRequests.Any(x => x.ProductId == Guid.Empty))
        {
            throw BadRequest(
                "LAUNDRY_PRODUCT_INVALID",
                "Item layanan tidak valid.");
        }

        var productIds = groupedRequests
            .Select(x => x.ProductId)
            .ToList();

        var products = await db.Products
            .Where(x => productIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        if (products.Count != productIds.Count)
        {
            throw new KeyNotFoundException(
                "Salah satu produk atau layanan tidak ditemukan.");
        }

        var order = new LaundryWorkOrder
        {
            TenantId = tenantId,
            OutletId = RequireOutletId(),
            CustomerId = customer.Id,
            CreatedByUserId = userId,
            OrderNumber = GenerateOrderNumber(DateTime.UtcNow),
            Status = LaundryConstants.StatusReceived,
            PaymentStatus = LaundryConstants.PaymentUnpaid,
            Notes = CleanOptional(request.Notes, 1000),
            PromisedAt = promisedAt,
            ServicePlanJson = plan is null ? null : JsonSerializer.Serialize(plan),
            UpdatedAt = DateTime.UtcNow
        };

        if (request.BagCount.HasValue || plan is not null)
            order.BagsJson = JsonSerializer.Serialize(LaundryBags.Create(order.Id, request.BagCount ?? 1));

        foreach (var requested in groupedRequests)
        {
            var product = products[requested.ProductId];

            if (!product.Active) throw BadRequest("LAUNDRY_PRODUCT_INVALID", "Layanan tidak aktif.");
            if (product.Satuan.Trim().ToLowerInvariant() is "pcs" or "potong" or "piece" &&
                requested.Quantity != decimal.Truncate(requested.Quantity))
                throw BadRequest("LAUNDRY_PIECES_INTEGER", "Jumlah potong harus bilangan bulat.");
            ProductQuantityRules.Validate(
                product,
                requested.Quantity,
                enforceStock: true);

            var subtotal = Money(
                product.HargaJual * requested.Quantity);

            order.Items.Add(new LaundryWorkOrderItem
            {
                TenantId = tenantId,
                ProductId = product.Id,
                IntakeCondition = requested.Condition,
                Nama = product.Nama,
                ProductType = product.Type,
                Unit = product.Satuan,
                Quantity = requested.Quantity,
                QuantityPrecision = product.QuantityPrecision,
                UnitPrice = Money(product.HargaJual),
                Subtotal = subtotal
            });
        }

        if (plan?.FeeProductId is Guid feeId)
        {
            var feeProduct = await NeverfadePos.Api.Controllers.LaundryCalendarController.LoadFee(db, feeId, cancellationToken);
            order.Items.Add(new LaundryWorkOrderItem {
                TenantId = tenantId, ProductId = feeId, Nama = feeProduct.Nama,
                ProductType = ProductTypes.Service, Unit = feeProduct.Satuan,
                Quantity = 1, QuantityPrecision = feeProduct.QuantityPrecision,
                UnitPrice = Money(plan.Fee), Subtotal = Money(plan.Fee), IsPackageFee = true
            });
        }
        if (key is not null)
            db.TenantAuditEvents.Add(new TenantAuditEvent { TenantId = tenantId, ActorUserId = userId,
                EventType = key, Metadata = JsonSerializer.Serialize(new IntakeReceipt(order.Id, order.OutletId, userId, hash)) });

        order.StatusHistory.Add(new LaundryWorkOrderStatusHistory
        {
            TenantId = tenantId,
            ActorUserId = userId,
            FromStatus = string.Empty,
            ToStatus = LaundryConstants.StatusReceived,
            ActorName = currentUser.Nama ?? currentUser.Username ?? "Pengguna",
            Reason = "Pesanan diterima."
        });

        db.LaundryWorkOrders.Add(order);
        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId,
            ActorUserId = userId,
            EventType = "LAUNDRY_WORK_ORDER_CREATED",
            Metadata = JsonSerializer.Serialize(new
            {
                orderId = order.Id,
                orderNumber = order.OrderNumber,
                customerId = customer.Id,
                itemCount = order.Items.Count,
                promisedAt = order.PromisedAt
            })
        });

        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);

        return await GetByIdAsync(order.Id, cancellationToken);
    }

    public async Task<LaundryWorkOrderDto> FindBagAsync(string code, CancellationToken cancellationToken = default)
    {
        RequireWorkUser();
        var parsed = LaundryBags.Parse(code);
        var order = await LoadAsync(parsed.OrderId, false, cancellationToken);
        if (!LaundryBags.Read(order.BagsJson).Any(x => x.Code == parsed.Code))
            throw new KeyNotFoundException("Tas laundry tidak ditemukan.");
        return Map(order);
    }

    private sealed record RackReceipt(string Code, Guid OutletId, Guid ActorId, string ExpectedRack, string Rack);
    public async Task<LaundryWorkOrderDto> SetRackAsync(string code, LaundryRackRequest request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, actorId) = RequireWorkUser();
        var parsed = LaundryBags.Parse(code);
        var rack = LaundryBags.NormalizeRack(request.Rack);
        var expected = LaundryBags.NormalizeRack(request.ExpectedRack);
        if (request.RequestId == Guid.Empty)
            throw BadRequest("LAUNDRY_RACK_INVALID", "Referensi perubahan rak wajib diisi.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var order = await LoadAsync(parsed.OrderId, true, cancellationToken);
        var bags = LaundryBags.Read(order.BagsJson);
        var bag = bags.SingleOrDefault(x => x.Code == parsed.Code)
            ?? throw new KeyNotFoundException("Tas laundry tidak ditemukan.");
        var key = $"LAUNDRY_RACK_{request.RequestId:N}";
        var receipt = new RackReceipt(parsed.Code, RequireOutletId(), actorId, expected, rack);
        var prior = await db.TenantAuditEvents.AsNoTracking().SingleOrDefaultAsync(x => x.EventType == key, cancellationToken);
        if (prior is not null)
        {
            if (JsonSerializer.Deserialize<RackReceipt>(prior.Metadata!) != receipt)
                throw Conflict("LAUNDRY_RACK_CONFLICT", "Referensi perubahan rak telah digunakan.");
            return await GetByIdAsync(order.Id, cancellationToken);
        }
        if (order.Status is LaundryConstants.StatusCompleted or LaundryConstants.StatusCancelled)
            throw Conflict("LAUNDRY_RACK_CLOSED", "Pesanan telah selesai atau dibatalkan.");
        if ((bag.Rack ?? "") != expected)
            throw Conflict("LAUNDRY_RACK_STALE", "Lokasi tas berubah. Muat ulang.");
        order.BagsJson = JsonSerializer.Serialize(bags.Select(b => b.Code == parsed.Code
            ? b with { Rack = rack.Length == 0 ? null : rack } : b).ToList());
        order.UpdatedAt = DateTime.UtcNow;
        db.TenantAuditEvents.Add(new TenantAuditEvent { TenantId = tenantId, ActorUserId = actorId,
            EventType = key, Metadata = JsonSerializer.Serialize(receipt) });
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);
        return await GetByIdAsync(order.Id, cancellationToken);
    }

    private sealed record QualityReceipt(Guid OrderId, Guid OutletId, Guid ActorId, int ExpectedRevision,
        string Result, string ReasonHash, string TargetStatus);

    public async Task<LaundryWorkOrderDto> UpdateStatusAsync(
        Guid id,
        UpdateLaundryWorkOrderStatusRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, userId) = RequireWorkUser();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);

        var order = await LoadAsync(
            id,
            tracking: true,
            cancellationToken);

        var next = request.Status?.Trim().ToLowerInvariant() ?? string.Empty;
        if (currentUser.Role == "laundry_operator" &&
            next is not (LaundryConstants.StatusInProgress or LaundryConstants.StatusReady))
            throw new TenantApiException(StatusCodes.Status403Forbidden,
                "LAUNDRY_OPERATOR_STATUS_FORBIDDEN",
                "Operator hanya dapat memulai pekerjaan atau menandainya siap diambil.");


        if (!LaundryConstants.Statuses.Contains(next))
        {
            throw BadRequest(
                "LAUNDRY_STATUS_INVALID",
                "Status pesanan laundry tidak valid.");
        }

        if (LaundryDepositRules.Read(order.DepositJson)?.Refund is {ConfirmedAt:null} && next != order.Status)
            throw Conflict("LAUNDRY_REFUND_PENDING","Selesaikan refund DP sebelum mengubah status.");

        if (request.Pickup is not null && (next != LaundryConstants.StatusCompleted || request.Quality is not null))
            throw BadRequest("LAUNDRY_PICKUP_INVALID","Verifikasi hanya untuk serah terima.");
        if (next == LaundryConstants.StatusCompleted && request.Pickup is { } pickup)
        {
            var name=LaundryPickupRules.Name(pickup.CollectorName);
            var relation=LaundryPickupRules.Relation(pickup.Relationship);
            var codes=LaundryPickupRules.Codes(pickup,order);
            if(pickup.RequestId==Guid.Empty || !pickup.PhysicallyVerified)
                throw BadRequest("LAUNDRY_PICKUP_INVALID","Konfirmasi pemeriksaan fisik wajib.");
            var proof=pickup.ProofReference?.Trim().ToUpperInvariant()??"";
            var sale=await db.Transactions.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==order.TransactionId &&
                x.OutletId==order.OutletId && x.Status==TransactionStatuses.Paid && x.FinalizedAt!=null,cancellationToken);
            var proofType=proof.Length>0 && proof==order.OrderNumber.ToUpperInvariant()?"order_number":
                proof.Length>0 && sale is not null && proof==sale.NoTrx.ToUpperInvariant()?"payment_receipt":null;
            if(proofType is null)
                throw BadRequest("LAUNDRY_PICKUP_PROOF_INVALID","Nomor bukti pesanan atau struk tidak cocok.");
            var key=$"LAUNDRY_PICKUP_{pickup.RequestId:N}";
            var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(new {orderId=order.Id,order.OutletId,userId,name,relation,proofType,codes}))));
            var prior=await db.TenantAuditEvents.AsNoTracking().SingleOrDefaultAsync(x=>x.EventType==key,cancellationToken);
            if(prior is not null)
            {
                if(prior.Metadata!=hash || LaundryPickupRules.Read(order.PickupJson)?.RequestId!=pickup.RequestId)
                    throw Conflict("LAUNDRY_PICKUP_REPLAY_CONFLICT","Referensi serah terima telah digunakan.");
                return await GetByIdAsync(order.Id,cancellationToken);
            }
            LaundryPickupRules.Validate(order,pickup);
            if(sale is null || sale.CustomerId!=order.CustomerId ||
                Money(sale.Total)!=Money(order.Items.Sum(x=>x.Subtotal)) ||
                await db.RetailReturns.AnyAsync(x=>x.TransactionId==sale.Id,cancellationToken))
                throw Conflict("LAUNDRY_PICKUP_PAYMENT_MISMATCH","Pembayaran atau refund perlu direkonsiliasi.");
            order.PickupJson=JsonSerializer.Serialize(new LaundryPickupReceipt(pickup.RequestId,userId,
                currentUser.Nama??currentUser.Username??"Pengguna",name,relation,proofType,codes,sale.Id,DateTime.UtcNow));
            db.TenantAuditEvents.Add(new TenantAuditEvent {TenantId=tenantId,ActorUserId=userId,
                EventType=key,Metadata=hash});
        }
        else if(next==LaundryConstants.StatusCompleted && order.Status!=LaundryConstants.StatusCompleted &&
            LaundryPickupRules.Required(order))
            throw Conflict("LAUNDRY_PICKUP_REQUIRED","Verifikasi pengambil dan seluruh tas wajib sebelum selesai.");

        if (request.Quality is { } qc)
        {
            var key = $"LAUNDRY_QC_{qc.RequestId:N}";
            var reasonQc = LaundryQuality.NormalizeReason(qc.Reason);
            var receipt = new QualityReceipt(order.Id, order.OutletId, userId, qc.ExpectedRevision, qc.Result, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(reasonQc))), next);
            var prior = await db.TenantAuditEvents.AsNoTracking().SingleOrDefaultAsync(x => x.EventType == key, cancellationToken);
            if (prior is not null)
            {
                if (JsonSerializer.Deserialize<QualityReceipt>(prior.Metadata!) != receipt)
                    throw Conflict("LAUNDRY_QC_REPLAY_CONFLICT", "Referensi QC telah digunakan.");
                return await GetByIdAsync(order.Id, cancellationToken);
            }
            var revision = LaundryQuality.Read(order.QualityCheckJson)?.Revision ?? 0;
            LaundryQuality.Validate(qc, next, order.Status, revision);
            order.QualityCheckJson = JsonSerializer.Serialize(new LaundryQualityCheck(checked(revision + 1),
                qc.Result, reasonQc, DateTime.UtcNow, currentUser.Nama ?? currentUser.Username ?? "Pengguna"));
            db.TenantAuditEvents.Add(new TenantAuditEvent { TenantId = tenantId, ActorUserId = userId,
                EventType = key, Metadata = JsonSerializer.Serialize(receipt) });
        }
        else
        {
            if (next == order.Status)
                return await GetByIdAsync(order.Id, cancellationToken);
            if (next == LaundryConstants.StatusReady && LaundryQuality.Required(order))
                throw Conflict("LAUNDRY_QC_REQUIRED", "Lakukan QC sebelum menandai siap diambil.");
        }

        if (request.Quality?.Result != "failed") EnsureTransition(order, next);

        var reason = request.Quality is { } quality ? LaundryQuality.NormalizeReason(quality.Reason) : CleanOptional(request.Reason, 500);
        if (next == LaundryConstants.StatusCancelled &&
            reason.Length < 3)
        {
            throw BadRequest(
                "LAUNDRY_CANCELLATION_REASON_REQUIRED",
                "Alasan pembatalan wajib diisi.");
        }

        if (next == LaundryConstants.StatusCompleted &&
            order.PaymentStatus != LaundryConstants.PaymentPaid)
        {
            throw Conflict(
                "LAUNDRY_PAYMENT_REQUIRED",
                "Pesanan hanya dapat diselesaikan setelah pembayaran berhasil.");
        }

        if(next==LaundryConstants.StatusCancelled && order.FullPaymentJson is not null)
            throw Conflict("LAUNDRY_FULL_PAYMENT_PENDING","Rekonsiliasi pembayaran penuh sebelum membatalkan pesanan.");
        if (next == LaundryConstants.StatusCancelled && order.DepositJson is not null)
            throw Conflict("LAUNDRY_DEPOSIT_EXISTS","Selesaikan atau rekonsiliasi DP sebelum membatalkan pesanan.");

        if (next == LaundryConstants.StatusCancelled &&
            order.PaymentStatus == LaundryConstants.PaymentPaid)
        {
            throw Conflict(
                "LAUNDRY_PAID_CANNOT_CANCEL",
                "Pesanan yang sudah dibayar tidak dapat dibatalkan tanpa proses refund.");
        }

        var previous = order.Status;
        var now = DateTime.UtcNow;

        order.Status = next;
        order.UpdatedAt = now;

        if (next == LaundryConstants.StatusCompleted)
        {
            order.CompletedAt = now;
        }
        else if (next == LaundryConstants.StatusCancelled)
        {
            order.CancellationReason = reason;
            order.CancelledAt = now;
        }

        db.LaundryWorkOrderStatusHistory.Add(
            new LaundryWorkOrderStatusHistory
            {
                TenantId = tenantId,
                LaundryWorkOrderId = order.Id,
                ActorUserId = userId,
                FromStatus = previous,
                ToStatus = next,
                ActorName = currentUser.Nama ?? currentUser.Username ?? "Pengguna",
                Reason = reason
            });

        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId,
            ActorUserId = userId,
            EventType = "LAUNDRY_WORK_ORDER_STATUS_CHANGED",
            Metadata = JsonSerializer.Serialize(new
            {
                orderId = order.Id,
                orderNumber = order.OrderNumber,
                fromStatus = previous,
                toStatus = next,
                reason
            })
        });

        if (next == LaundryConstants.StatusReady)
            await NotificationConsent.StageAsync(db, configuration, tenantId, order.OutletId, order.CustomerId,
                order.Id, NotificationConsent.Laundry,
                $"Pesanan laundry {order.OrderNumber} siap diambil. Terima kasih.", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (tx is not null) await tx.CommitAsync(cancellationToken);

        return await GetByIdAsync(
            order.Id,
            cancellationToken);
    }

    public async Task<LaundryWorkOrderDto> CompletePaymentAsync(
        Guid id,
        CompleteLaundryPaymentRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var (tenantId, userId) = RequireUser();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await TenantStockLock.AcquireAsync(db, tenantId, cancellationToken);
        var order = await LoadAsync(
            id,
            tracking: true,
            cancellationToken);

        if(order.FullPaymentJson is not null || (order.ServicePlanJson is not null &&
            LaundryDepositRules.FullPaymentEnabled(configuration,tenantId)))
        {
            if(order.PaymentStatus==LaundryConstants.PaymentPaid && order.TransactionId==request.TransactionId)
                return await GetByIdAsync(order.Id,cancellationToken);
            throw Conflict("LAUNDRY_FULL_PAYMENT_REQUIRED","Gunakan pembayaran penuh terikat pesanan.");
        }

        if (order.DepositJson is not null)
            throw Conflict("LAUNDRY_DEPOSIT_SETTLEMENT_REQUIRED","Gunakan pelunasan khusus DP. Jangan bayar penuh melalui POS biasa.");

        if (request.TransactionId == Guid.Empty)
        {
            throw BadRequest(
                "LAUNDRY_TRANSACTION_REQUIRED",
                "Transaksi pembayaran wajib dipilih.");
        }

        if (order.Status == LaundryConstants.StatusCancelled)
        {
            throw Conflict(
                "LAUNDRY_ORDER_CANCELLED",
                "Pesanan yang sudah dibatalkan tidak dapat menerima pembayaran.");
        }

        if (order.PaymentStatus == LaundryConstants.PaymentPaid)
        {
            if (order.TransactionId == request.TransactionId)
            {
                return await GetByIdAsync(
                    order.Id,
                    cancellationToken);
            }

            throw Conflict(
                "LAUNDRY_ALREADY_PAID",
                "Pesanan sudah dibayar dengan transaksi lain.");
        }

        if (order.Status != LaundryConstants.StatusReady)
        {
            throw Conflict(
                "LAUNDRY_NOT_READY_FOR_PAYMENT",
                "Pembayaran laundry hanya dapat diselesaikan saat pesanan siap diambil.");
        }

        var transaction = await db.Transactions
            .AsNoTracking()
            .Include(x => x.Items)
            .SingleOrDefaultAsync(
                x => x.Id == request.TransactionId && x.OutletId == RequireOutletId(),
                cancellationToken)
            ?? throw new KeyNotFoundException(
                "Transaksi tidak ditemukan.");

        if (transaction.Status != TransactionStatuses.Paid ||
            !transaction.FinalizedAt.HasValue)
        {
            throw Conflict(
                "LAUNDRY_TRANSACTION_NOT_PAID",
                "Pesanan hanya dapat ditautkan ke transaksi yang sudah dibayar.");
        }

        if (await db.RetailReturns.AnyAsync(x=>x.TransactionId==transaction.Id,cancellationToken))
            throw Conflict("LAUNDRY_TRANSACTION_REFUNDED","Transaksi dengan refund tidak dapat ditautkan ke pesanan.");
        if (transaction.Items.Any(x => x.PriceSource == "laundry" || x.PriceSource == "restaurant"))
            throw Conflict("LAUNDRY_TRANSACTION_ALREADY_LINKED","Struk terikat ke pesanan asal.");

        if (transaction.CustomerId != order.CustomerId)
        {
            throw Conflict(
                "LAUNDRY_TRANSACTION_CUSTOMER_MISMATCH",
                "Pelanggan transaksi tidak sesuai dengan pesanan laundry.");
        }

        if (
            transaction.Disc != 0m ||
            transaction.Tax != 0m ||
            Money(transaction.Total) !=
                Money(order.Items.Sum(x => x.Subtotal)))
        {
            throw Conflict(
                "LAUNDRY_TRANSACTION_TOTAL_MISMATCH",
                "Total transaksi tidak sesuai dengan pesanan laundry.");
        }

        var orderGroups = order.Items
            .GroupBy(x => x.ProductId)
            .ToDictionary(
                group => group.Key,
                group => new
                {
                    Quantity = group.Sum(x => x.Quantity),
                    Subtotal = Money(group.Sum(x => x.Subtotal))
                });

        var transactionGroups = transaction.Items
            .GroupBy(x => x.ProductId)
            .ToDictionary(
                group => group.Key,
                group => new
                {
                    Quantity = group.Sum(TransactionQuantity),
                    Subtotal = Money(group.Sum(x => x.Subtotal))
                });

        var itemsMatch =
            orderGroups.Count == transactionGroups.Count &&
            orderGroups.All(pair =>
                transactionGroups.TryGetValue(pair.Key, out var transactionItem) &&
                transactionItem.Quantity == pair.Value.Quantity &&
                transactionItem.Subtotal == pair.Value.Subtotal);

        if (!itemsMatch)
        {
            throw Conflict(
                "LAUNDRY_TRANSACTION_MISMATCH",
                "Item transaksi tidak sesuai dengan pesanan laundry.");
        }

        var transactionUsed = await db.LaundryWorkOrders
            .AnyAsync(
                x =>
                    x.Id != order.Id &&
                    x.TransactionId == transaction.Id,
                cancellationToken);

        if (transactionUsed)
        {
            throw Conflict(
                "LAUNDRY_TRANSACTION_ALREADY_LINKED",
                "Transaksi sudah terhubung ke pesanan laundry lain.");
        }

        var now = DateTime.UtcNow;
        order.TransactionId = transaction.Id;
        order.PaymentStatus = LaundryConstants.PaymentPaid;
        order.PaidAt = now;
        order.UpdatedAt = now;

        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = tenantId,
            ActorUserId = userId,
            EventType = "LAUNDRY_WORK_ORDER_PAID",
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

        return await GetByIdAsync(
            order.Id,
            cancellationToken);
    }

    private async Task<LaundryWorkOrder> LoadAsync(
        Guid id,
        bool tracking,
        CancellationToken cancellationToken)
    {
        IQueryable<LaundryWorkOrder> query = db.LaundryWorkOrders;

        if (!tracking)
        {
            query = query.AsNoTracking();
        }

        if (tracking)
        {
            query = query
                .Include(x => x.Items);
        }
        else
        {
            query = query
                .Include(x => x.Customer)
                .Include(x => x.Items)
                .Include(x => x.StatusHistory);
        }

        var order = await query
            .SingleOrDefaultAsync(
                x => x.Id == id && x.OutletId == RequireOutletId(),
                cancellationToken);

        return order ??
            throw new KeyNotFoundException(
                "Pesanan laundry tidak ditemukan.");
    }

    private static void EnsureTransition(
        LaundryWorkOrder order,
        string next)
    {
        var valid = order.Status switch
        {
            LaundryConstants.StatusReceived =>
                next is
                    LaundryConstants.StatusInProgress or
                    LaundryConstants.StatusCancelled,

            LaundryConstants.StatusInProgress =>
                next is
                    LaundryConstants.StatusReady or
                    LaundryConstants.StatusCancelled,

            LaundryConstants.StatusReady =>
                next == LaundryConstants.StatusCompleted,

            _ => false
        };

        if (!valid)
        {
            throw Conflict(
                "LAUNDRY_INVALID_TRANSITION",
                $"Status {order.Status} tidak dapat diubah menjadi {next}.");
        }
    }

    private Guid RequireOutletId() => outletContext.OutletId
        ?? throw new InvalidOperationException("Laundry requires an active outlet scope.");

    private (Guid TenantId, Guid UserId) RequireWorkUser()
    {
        if (currentUser.Role == "laundry_operator" &&
            currentUser.TenantId.HasValue && currentUser.UserId.HasValue)
            return (currentUser.TenantId.Value, currentUser.UserId.Value);
        return RequireUser();
    }

    private (Guid TenantId, Guid UserId) RequireUser()
    {
        if (!currentUser.TenantId.HasValue ||
            !currentUser.UserId.HasValue ||
            currentUser.Role is not ("owner" or "admin" or "kasir"))
        {
            throw new UnauthorizedAccessException();
        }

        return (
            currentUser.TenantId.Value,
            currentUser.UserId.Value);
    }

    private sealed record IntakeReceipt(Guid OrderId, Guid OutletId, Guid ActorId, string Hash);

    private LaundryWorkOrderDto Map(
        LaundryWorkOrder order) =>
        new()
        {
            Id = order.Id,
            OrderNumber = order.OrderNumber,
            CustomerId = order.CustomerId,
            CustomerName = order.Customer?.Nama ?? string.Empty,
            CustomerPhone = order.Customer?.Hp ?? string.Empty,
            Status = order.Status,
            PaymentStatus = order.PaymentStatus,
            TransactionId = order.TransactionId,
            Total = Money(order.Items.Sum(x => x.Subtotal)),
            Bags = LaundryBags.Read(order.BagsJson),
            RequiresQualityCheck = LaundryQuality.Required(order),
            Deposit = LaundryDepositRules.Read(order.DepositJson),
            FullPayment = LaundryDepositRules.ReadFullPayment(order.FullPaymentJson),
            FullPaymentEnabled = order.ServicePlanJson is not null && LaundryDepositRules.FullPaymentEnabled(configuration,order.TenantId),
            Pickup = LaundryPickupRules.Read(order.PickupJson),
            RequiresPickupVerification = LaundryPickupRules.Required(order),
            OutstandingBalance = LaundryDepositRules.Outstanding(order),
            QualityCheck = LaundryQuality.Read(order.QualityCheckJson),
            ServicePlan = order.ServicePlanJson is null ? null : JsonSerializer.Deserialize<LaundryPlanSnapshot>(order.ServicePlanJson),
            Notes = order.Notes,
            CancellationReason = order.CancellationReason,
            ReceivedAt = order.CreatedAt,
            PromisedAt = order.PromisedAt,
            UpdatedAt = order.UpdatedAt,
            PaidAt = order.PaidAt,
            CompletedAt = order.CompletedAt,
            CancelledAt = order.CancelledAt,
            Items = order.Items
                .OrderBy(x => x.CreatedAt)
                .Select(x => new LaundryWorkOrderItemDto
                {
                    Id = x.Id,
                    ProductId = x.ProductId,
                    IntakeCondition = x.IntakeCondition, IsPackageFee = x.IsPackageFee,
                    Nama = x.Nama,
                    ProductType = x.ProductType,
                    Unit = x.Unit,
                    Quantity = x.Quantity,
                    QuantityPrecision = x.QuantityPrecision,
                    UnitPrice = x.UnitPrice,
                    Subtotal = x.Subtotal
                })
                .ToList(),
            StatusHistory = order.StatusHistory
                .OrderBy(x => x.CreatedAt)
                .Select(x => new LaundryWorkOrderStatusHistoryDto
                {
                    Id = x.Id,
                    FromStatus = x.FromStatus,
                    ToStatus = x.ToStatus,
                    ActorName = x.ActorName,
                    Reason = x.Reason,
                    At = x.CreatedAt
                })
                .ToList()
        };

    private static decimal TransactionQuantity(
        TransactionItem item) =>
        item.Quantity > 0m
            ? item.Quantity
            : item.Qty;

    private static string CleanOptional(
        string? value,
        int max)
    {
        var cleaned = value?.Trim() ?? string.Empty;

        if (cleaned.Length > max ||
            cleaned.Any(char.IsControl))
        {
            throw BadRequest(
                "VALIDATION_ERROR",
                "Teks yang dimasukkan tidak valid.");
        }

        return cleaned;
    }

    private static DateTime NormalizeUtc(DateTime value)
    {
        if (value == default)
        {
            return DateTime.MinValue;
        }

        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }

    private static string GenerateOrderNumber(DateTime now) =>
        $"LDR-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..32]
            .ToUpperInvariant();

    private static decimal Money(decimal value) =>
        decimal.Round(
            value,
            2,
            MidpointRounding.AwayFromZero);

    private static TenantApiException BadRequest(
        string code,
        string message) =>
        new(
            StatusCodes.Status400BadRequest,
            code,
            message);

    private static TenantApiException Conflict(
        string code,
        string message) =>
        new(
            StatusCodes.Status409Conflict,
            code,
            message);
}
