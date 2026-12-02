using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;
using NeverfadePos.Api.Services.Sales;
using NeverfadePos.Api.Services.Stock;

namespace NeverfadePos.Api.Controllers;

public sealed class SendStockLine
{
    public Guid ProductId { get; set; }
    public Guid? ProductVariantId { get; set; }
    [Range(1, int.MaxValue)] public int Quantity { get; set; }
}
public sealed class SendStockTransfer
{
    public Guid RequestId { get; set; }
    public Guid SourceOutletId { get; set; }
    public Guid DestinationOutletId { get; set; }
    [Required, MaxLength(200)] public string Reason { get; set; } = "";
    [Required] public List<SendStockLine> Lines { get; set; } = [];
}
public sealed class ReceiveStockLine
{
    public Guid LineId { get; set; }
    [Required, Range(0, int.MaxValue)] public int? Quantity { get; set; }
}
public sealed class ReceiveStockTransfer
{
    [MaxLength(200)] public string? DiscrepancyReason { get; set; }
    [Required] public List<ReceiveStockLine> Lines { get; set; } = [];
}

public sealed class ReconcileStockTransferLine
{
    [Required, Range(0, int.MaxValue)] public int? RecoveredQuantity { get; set; }
    [Required, MaxLength(200)] public string Reason { get; set; } = "";
}
public sealed record StockTransferResolution(Guid LineId, int RecoveredQuantity, int LostQuantity,
    string Reason, Guid ResolvedBy, DateTime ResolvedAt);

[ApiController]
[Authorize(Roles = "owner,admin")]
[RequireOutletScope]
[Route("api/stock-transfers")]
public sealed class StockTransfersController(AppDbContext db, CurrentUser actor,
    IOutletExecutionContext outlet, IOutletService outlets, IStockBalanceService stock,
    IConfiguration config) : ControllerBase
{
    private Guid TenantId => actor.TenantId ?? throw new UnauthorizedAccessException();
    private Guid OutletId => outlet.OutletId ?? throw new UnauthorizedAccessException();
    private Guid ActorId => actor.UserId ?? throw new UnauthorizedAccessException();
    private bool Enabled => (config["StockTransfers:EnabledTenantIds"] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(x => Guid.TryParse(x, out var id) && id == TenantId);

    [HttpGet("capability")]
    public IActionResult Capability() => Ok(new { enabled = Enabled, outletId = OutletId });

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var data = await db.StockTransfers.AsNoTracking().Include(x => x.Lines)
            .Where(x => x.SourceOutletId == OutletId || x.DestinationOutletId == OutletId)
            .OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
        return Ok(data);
    }

    [HttpPost]
    public async Task<IActionResult> Send(SendStockTransfer req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty || req.SourceOutletId != OutletId || req.DestinationOutletId == Guid.Empty ||
            req.DestinationOutletId == OutletId || string.IsNullOrWhiteSpace(req.Reason) ||
            req.Lines is null || req.Lines.Count is < 1 or > 50 ||
            req.Lines.Any(x => x is null || x.ProductId == Guid.Empty || x.ProductVariantId == Guid.Empty || x.Quantity <= 0) ||
            req.Lines.Select(x => (x.ProductId, x.ProductVariantId)).Distinct().Count() != req.Lines.Count)
            throw Invalid("TRANSFER_INVALID", "Tujuan, SKU, jumlah dan alasan transfer wajib valid.");
        await outlets.ResolveAsync(req.DestinationOutletId, ct);
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        var existing = await db.StockTransfers.Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.RequestId == req.RequestId, ct);
        if (existing is not null)
        {
            if (existing.SourceOutletId != OutletId || existing.DestinationOutletId != req.DestinationOutletId ||
                existing.Reason != req.Reason.Trim() || existing.Lines.Count != req.Lines.Count ||
                !req.Lines.All(l => existing.Lines.Any(x => x.ProductId == l.ProductId &&
                    x.ProductVariantId == l.ProductVariantId && x.SentQuantity == l.Quantity)))
                throw Conflict("TRANSFER_REQUEST_CONFLICT", "ID permintaan transfer sudah digunakan.");
            return Ok(existing);
        }
        EnsureEnabled(); // Existing attempts can be recovered even after new sends are disabled.
        var transfer = new StockTransfer { TenantId = TenantId, RequestId = req.RequestId,
            SourceOutletId = OutletId, DestinationOutletId = req.DestinationOutletId,
            SentByUserId = ActorId, Reason = req.Reason.Trim() };
        // Validate all lines before staging any stock mutation.
        var items = new List<(SendStockLine Line, Product Product, ProductVariant? Variant)>();
        foreach (var line in req.Lines)
        {
            var product = await db.Products.SingleOrDefaultAsync(x => x.Id == line.ProductId &&
                x.Active && x.TracksStock, ct) ?? throw Invalid("TRANSFER_SKU_INVALID", "Produk stok aktif tidak ditemukan.");
            var variant = line.ProductVariantId.HasValue
                ? await db.ProductVariants.SingleOrDefaultAsync(x => x.Id == line.ProductVariantId &&
                    x.ProductId == product.Id && x.Active, ct) : null;
            if (line.ProductVariantId.HasValue && variant is null ||
                variant is null && await db.ProductVariants.AnyAsync(x => x.ProductId == product.Id, ct))
                throw Invalid("TRANSFER_SKU_INVALID", "Varian aktif wajib sesuai produk.");
            var balances = await db.StockBalances.AsNoTracking().Where(x => x.ProductId == product.Id).ToListAsync(ct);
            if (balances.Any(x => x.LotId != null) || balances.Sum(x => x.OnHand) != product.Stok ||
                variant is not null && balances.Where(x => x.ProductVariantId == variant.Id).Sum(x => x.OnHand) != variant.Stok)
                throw Conflict("TRANSFER_ALLOCATION_REQUIRED", "Rekonsiliasi alokasi stok lama sebelum transfer.");
            var source = balances.SingleOrDefault(x => x.OutletId == OutletId && x.ProductVariantId == variant?.Id);
            if (source is null || source.Available < line.Quantity)
                throw Conflict("TRANSFER_STOCK_INSUFFICIENT", "Stok siap jual outlet asal tidak mencukupi.");
            items.Add((line, product, variant));
        }
        foreach (var (line, product, variant) in items)
        {
            var item = new StockTransferLine { TenantId = TenantId, StockTransferId = transfer.Id,
                ProductId = product.Id, ProductVariantId = variant?.Id, Sku = variant?.Sku ?? product.Kode,
                Label = variant?.Label ?? product.Nama, SentQuantity = line.Quantity };
            transfer.Lines.Add(item);
            await stock.AdjustAsync(product, variant, -line.Quantity, "transfer_keluar",
                $"Transfer {transfer.Id}: {transfer.Reason}", actor.Username ?? "", ct);
        }
        db.StockTransfers.Add(transfer);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Ok(transfer);
    }

    [HttpPost("{id:guid}/receive")]
    public async Task<IActionResult> Receive(Guid id, ReceiveStockTransfer req, CancellationToken ct)
    {
        if (req.Lines is null || req.Lines.Count is < 1 or > 50 || req.Lines.Any(x => x is null) || req.Lines.Select(x => x.LineId).Distinct().Count() != req.Lines.Count)
            throw Invalid("TRANSFER_RECEIPT_INVALID", "Jumlah terima tiap baris wajib diisi.");
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        var transfer = await db.StockTransfers.Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.Id == id && x.DestinationOutletId == OutletId, ct)
            ?? throw new TenantApiException(404, "TRANSFER_NOT_FOUND", "Transfer tidak ditemukan untuk outlet ini.");
        var reason = string.IsNullOrWhiteSpace(req.DiscrepancyReason) ? null : req.DiscrepancyReason.Trim();
        if (req.Lines.Count != transfer.Lines.Count || !req.Lines.All(x =>
            transfer.Lines.Any(y => y.Id == x.LineId && x.Quantity.HasValue && x.Quantity.Value >= 0 && x.Quantity.Value <= y.SentQuantity)))
            throw Invalid("TRANSFER_RECEIPT_INVALID", "Jumlah terima tidak boleh melebihi jumlah kirim.");
        if (transfer.Status != "in_transit")
        {
            if (transfer.DiscrepancyReason != reason ||
                !req.Lines.All(x => transfer.Lines.Any(y => y.Id == x.LineId && y.ReceivedQuantity == x.Quantity)))
                throw Conflict("TRANSFER_ALREADY_RECEIVED", "Penerimaan sudah tercatat.");
            return Ok(transfer);
        }
        var discrepancy = transfer.Lines.Any(l => req.Lines.Single(x => x.LineId == l.Id).Quantity != l.SentQuantity);
        if (discrepancy && reason is null)
            throw Invalid("TRANSFER_DISCREPANCY_REASON_REQUIRED", "Alasan selisih penerimaan wajib diisi.");
        if (!discrepancy && reason is not null)
            throw Invalid("TRANSFER_DISCREPANCY_NOT_PRESENT", "Tidak ada selisih penerimaan.");
        foreach (var line in transfer.Lines)
        {
            var quantity = req.Lines.Single(x => x.LineId == line.Id).Quantity!.Value;
            var product = await db.Products.SingleOrDefaultAsync(x => x.Id == line.ProductId && x.Active && x.TracksStock, ct)
                ?? throw Conflict("TRANSFER_SKU_INACTIVE", "Aktifkan kembali SKU sebelum rekonsiliasi penerimaan.");
            var variant = line.ProductVariantId.HasValue
                ? await db.ProductVariants.SingleOrDefaultAsync(x => x.Id == line.ProductVariantId && x.ProductId == product.Id && x.Active, ct) : null;
            if (line.ProductVariantId.HasValue && variant is null)
                throw Conflict("TRANSFER_SKU_INACTIVE", "Varian transfer tidak aktif.");
            if (quantity > 0)
                await stock.AdjustAsync(product, variant, quantity, "transfer_masuk",
                    $"Transfer {transfer.Id}: {reason ?? transfer.Reason}", actor.Username ?? "", ct);
            line.ReceivedQuantity = quantity;
        }
        transfer.Status = discrepancy ? "received_with_discrepancy" : "received";
        transfer.DiscrepancyReason = reason;
        transfer.ReceivedByUserId = ActorId;
        transfer.ReceivedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Ok(transfer);
    }

    private static string ResolutionKey(Guid lineId) => $"STOCK_TRANSFER_RESOLUTION_{lineId:N}";

    [HttpGet("{id:guid}/reconciliation")]
    public async Task<IActionResult> Reconciliation(Guid id, CancellationToken ct)
    {
        var transfer = await db.StockTransfers.AsNoTracking().Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.Id == id && (x.SourceOutletId == OutletId || x.DestinationOutletId == OutletId), ct)
            ?? throw new TenantApiException(404, "TRANSFER_NOT_FOUND", "Transfer tidak ditemukan untuk outlet ini.");
        var keys = transfer.Lines.Select(x => ResolutionKey(x.Id)).ToArray();
        var events = await db.TenantAuditEvents.AsNoTracking().Where(x => keys.Contains(x.EventType)).ToListAsync(ct);
        var resolutions = events.Select(x => JsonSerializer.Deserialize<StockTransferResolution>(x.Metadata!)!).ToList();
        return Ok(new { canReconcile = actor.Role == "owner" && transfer.DestinationOutletId == OutletId,
            resolutions });
    }

    [HttpPost("{id:guid}/reconciliation/{lineId:guid}")]
    [Authorize(Roles = "owner")]
    [RequireRecentSharedDeviceReauth]
    public async Task<IActionResult> Reconcile(Guid id, Guid lineId, ReconcileStockTransferLine req, CancellationToken ct)
    {
        var reason = req.Reason?.Trim() ?? "";
        if (!req.RecoveredQuantity.HasValue || req.RecoveredQuantity.Value < 0 || string.IsNullOrWhiteSpace(reason))
            throw Invalid("TRANSFER_RESOLUTION_INVALID", "Jumlah ditemukan dan alasan wajib diisi.");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await TenantStockLock.AcquireAsync(db, TenantId, ct);
        var transfer = await db.StockTransfers.Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.Id == id && x.DestinationOutletId == OutletId, ct)
            ?? throw new TenantApiException(404, "TRANSFER_NOT_FOUND", "Transfer tidak ditemukan untuk outlet ini.");
        var line = transfer.Lines.SingleOrDefault(x => x.Id == lineId);
        if (transfer.Status != "received_with_discrepancy" || line is null || !line.ReceivedQuantity.HasValue)
            throw Conflict("TRANSFER_NO_SHORTAGE", "Tidak ada selisih yang dapat direkonsiliasi.");
        var shortage = line.SentQuantity - line.ReceivedQuantity.Value;
        var recovered = req.RecoveredQuantity.Value;
        if (shortage <= 0 || recovered > shortage)
            throw Invalid("TRANSFER_RESOLUTION_INVALID", "Jumlah ditemukan tidak boleh melebihi selisih.");
        var key = ResolutionKey(lineId);
        var previous = await db.TenantAuditEvents.AsNoTracking().SingleOrDefaultAsync(x => x.EventType == key, ct);
        if (previous is not null)
        {
            var prior = JsonSerializer.Deserialize<StockTransferResolution>(previous.Metadata!)!;
            if (prior.RecoveredQuantity != recovered || prior.Reason != reason || prior.ResolvedBy != ActorId)
                throw Conflict("TRANSFER_RESOLUTION_EXISTS", "Keputusan selisih sudah dicatat dan tidak dapat diubah.");
            return Ok(prior);
        }
        if (recovered > 0)
        {
            var product = await db.Products.SingleOrDefaultAsync(x => x.Id == line.ProductId && x.Active && x.TracksStock, ct)
                ?? throw Conflict("TRANSFER_SKU_INACTIVE", "SKU harus aktif untuk penerimaan susulan.");
            var variant = line.ProductVariantId.HasValue
                ? await db.ProductVariants.SingleOrDefaultAsync(x => x.Id == line.ProductVariantId &&
                    x.ProductId == product.Id && x.Active, ct) : null;
            if (line.ProductVariantId.HasValue && variant is null ||
                variant is null && await db.ProductVariants.AnyAsync(x => x.ProductId == product.Id, ct))
                throw Conflict("TRANSFER_SKU_INVALID", "SKU transfer tidak lagi sesuai.");
            var balances = await db.StockBalances.AsNoTracking().Where(x => x.ProductId == product.Id).ToListAsync(ct);
            if (balances.Any(x => x.LotId != null) || balances.Sum(x => x.OnHand) != product.Stok ||
                variant is not null && balances.Where(x => x.ProductVariantId == variant.Id).Sum(x => x.OnHand) != variant.Stok)
                throw Conflict("TRANSFER_ALLOCATION_REQUIRED", "Rekonsiliasi alokasi stok terlebih dahulu.");
            await stock.AdjustAsync(product, variant, recovered, "transfer_masuk",
                $"Susulan {transfer.Id}: {reason}", actor.Username ?? "", ct);
        }
        var result = new StockTransferResolution(lineId, recovered, shortage - recovered, reason, ActorId, DateTime.UtcNow);
        db.TenantAuditEvents.Add(new TenantAuditEvent
        {
            TenantId = TenantId, ActorUserId = ActorId, EventType = key,
            Metadata = JsonSerializer.Serialize(result)
        });
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return Ok(result);
    }

    private void EnsureEnabled()
    {
        if (!Enabled) throw new TenantApiException(403, "TRANSFER_DISABLED", "Transfer menunggu verifikasi alokasi stok owner.");
    }
    private static TenantApiException Invalid(string code, string text) => new(422, code, text);
    private static TenantApiException Conflict(string code, string text) => new(409, code, text);
}
