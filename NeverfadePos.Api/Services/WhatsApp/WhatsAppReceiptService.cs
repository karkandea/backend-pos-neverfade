using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Services.Sales;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Outlet;

namespace NeverfadePos.Api.Services.WhatsApp;

public sealed record WhatsAppConnectionStatus(
    bool Configured,
    string Status,
    string? PhoneNumber,
    string? PushName,
    Guid? OutletId = null,
    Guid? SenderId = null);

public sealed record WhatsAppReceiptResult(
    string PhoneMasked, string State = "accepted", Guid? MessageId = null);

// An availability check only; never implies that a receipt was delivered.
public sealed record WhatsAppReceiptAvailability(
    bool Configured,
    bool Connected,
    string Status, bool QueueAllowed = false);

public interface IWhatsAppReceiptService
{
    Task<WhatsAppReceiptAvailability> GetReceiptAvailabilityAsync(
        Guid transactionId,
        CancellationToken cancellationToken = default);

    Task<WhatsAppConnectionStatus> GetStatusAsync(
        Guid? outletId,
        CancellationToken cancellationToken = default);

    Task<WhatsAppConnectionStatus> ConnectAsync(
        Guid? outletId,
        CancellationToken cancellationToken = default);

    Task<WahaQrCode> GetQrAsync(
        Guid? outletId,
        CancellationToken cancellationToken = default);

    Task LogoutAsync(
        Guid? outletId,
        CancellationToken cancellationToken = default);

    Task<WhatsAppReceiptResult> SendReceiptAsync(
        Guid transactionId,
        string phoneNumber,
        CancellationToken cancellationToken = default, bool consent = false);
}

public sealed class WhatsAppReceiptService(
    AppDbContext db,
    IOutletService outletService,
    IWhatsAppSenderResolver senderResolver,
    IWahaClient wahaClient,
    IConfiguration? config = null, CurrentUser? actor = null, GowaClient? gowa = null)
    : IWhatsAppReceiptService
{
    public async Task<WhatsAppReceiptAvailability> GetReceiptAvailabilityAsync(
        Guid transactionId,
        CancellationToken cancellationToken = default)
    {
        // Transaction entity is scoped by the application's tenant query filters.
        var transaction = await db.Transactions.AsNoTracking()
            .Where(x => x.Id == transactionId)
            .Select(x => new { x.OutletId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Transaksi tidak ditemukan.");

        // Legacy transactions may have no outlet snapshot; sender resolver
        // then resolves the tenant's default active outlet, like SendReceiptAsync.
        // Enforce object-level outlet assignment before disclosing sender readiness.
        var outlet = await outletService.ResolveAsync(transaction.OutletId, cancellationToken);
        if (config is not null && GowaRoute.Selected(config, outlet.TenantId, outlet.Id))
        {
            var device = GowaRoute.Device(config, outlet.TenantId, outlet.Id);
            var ready = device is not null && gowa?.Configured == true;
            var gowaConnected = false;
            if (ready)
            {
                try { gowaConnected = await gowa!.ConnectedAsync(device!, cancellationToken); }
                catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            }
            return new WhatsAppReceiptAvailability(ready, gowaConnected,
                gowaConnected ? "WORKING" : ready ? "DEVICE_OFFLINE" : "NOT_CONFIGURED", ready);
        }
        var sender = await senderResolver.FindDefaultAsync(
            outlet.Id, cancellationToken);
        if (sender is null)
        {
            return new WhatsAppReceiptAvailability(
                false, false, "NOT_CONFIGURED");
        }

        var session = await wahaClient.GetSessionAsync(
            sender.SessionName, cancellationToken);
        var connected = string.Equals(session?.Status, "WORKING",
            StringComparison.OrdinalIgnoreCase);
        return new WhatsAppReceiptAvailability(
            true, connected, session?.Status ?? "DISCONNECTED");
    }

    public async Task<WhatsAppConnectionStatus> GetStatusAsync(
        Guid? outletId,
        CancellationToken cancellationToken = default)
    {
        var outlet = await outletService.ResolveAsync(
            outletId,
            cancellationToken);
        if (config is not null && GowaRoute.Selected(config, outlet.TenantId, outlet.Id))
        {
            var device = GowaRoute.Device(config, outlet.TenantId, outlet.Id);
            var configured = device is not null && gowa?.Configured == true;
            var connected = false;
            if (configured)
            {
                try { connected = await gowa!.ConnectedAsync(device!, cancellationToken); }
                catch (Exception) when (!cancellationToken.IsCancellationRequested) { }
            }
            return new WhatsAppConnectionStatus(configured, connected ? "WORKING" : "GOWA_DEVICE_OFFLINE",
                null, "GOWA", outlet.Id);
        }
        var sender = await senderResolver.FindDefaultAsync(
            outlet.Id,
            cancellationToken);

        if (sender is null)
        {
            return new WhatsAppConnectionStatus(
                false,
                "NOT_CONFIGURED",
                null,
                null,
                outlet.Id,
                null);
        }

        var session = await wahaClient.GetSessionAsync(
            sender.SessionName,
            cancellationToken);

        if (session is null)
        {
            return new WhatsAppConnectionStatus(
                false,
                "NOT_CONFIGURED",
                sender.PhoneNumber,
                sender.DisplayName,
                outlet.Id,
                sender.Id);
        }

        await senderResolver.SyncStatusAsync(
            sender,
            session,
            cancellationToken);

        return ToStatus(outlet.Id, sender, session);
    }

    public async Task<WhatsAppConnectionStatus> ConnectAsync(
        Guid? outletId,
        CancellationToken cancellationToken = default)
    {
        var outlet = await outletService.ResolveAsync(
            outletId,
            cancellationToken);
        if (config is not null && GowaRoute.Selected(config, outlet.TenantId, outlet.Id))
            throw new TenantApiException(409, "GOWA_MANAGED_DEVICE", "Kelola koneksi perangkat GOWA melalui admin ops.");

        var sender = await senderResolver.GetOrCreateDefaultAsync(
            outlet.Id,
            cancellationToken);
        var session = await wahaClient.EnsureSessionAsync(
            sender.SessionName,
            cancellationToken);

        await senderResolver.SyncStatusAsync(
            sender,
            session,
            cancellationToken);

        return ToStatus(outlet.Id, sender, session);
    }

    public async Task<WahaQrCode> GetQrAsync(
        Guid? outletId,
        CancellationToken cancellationToken = default)
    {
        var outlet = await outletService.ResolveAsync(
            outletId,
            cancellationToken);
        if (config is not null && GowaRoute.Selected(config, outlet.TenantId, outlet.Id))
            throw new TenantApiException(409, "GOWA_MANAGED_DEVICE", "Kelola koneksi perangkat GOWA melalui admin ops.");

        var sender = await senderResolver.GetOrCreateDefaultAsync(
            outlet.Id,
            cancellationToken);

        await wahaClient.EnsureSessionAsync(
            sender.SessionName,
            cancellationToken);

        return await wahaClient.GetQrAsync(
            sender.SessionName,
            cancellationToken);
    }

    public async Task LogoutAsync(
        Guid? outletId,
        CancellationToken cancellationToken = default)
    {
        var outlet = await outletService.ResolveAsync(
            outletId,
            cancellationToken);
        if (config is not null && GowaRoute.Selected(config, outlet.TenantId, outlet.Id))
            throw new TenantApiException(409, "GOWA_MANAGED_DEVICE", "Kelola koneksi perangkat GOWA melalui admin ops.");

        var sender = await senderResolver.FindDefaultAsync(
            outlet.Id,
            cancellationToken);

        if (sender is null)
        {
            return;
        }

        await wahaClient.LogoutAsync(
            sender.SessionName,
            cancellationToken);

        var session = await wahaClient.GetSessionAsync(
            sender.SessionName,
            cancellationToken);

        if (session is not null)
        {
            await senderResolver.SyncStatusAsync(
                sender,
                session,
                cancellationToken);
        }
    }

    public async Task<WhatsAppReceiptResult> SendReceiptAsync(
        Guid transactionId,
        string phoneNumber,
        CancellationToken cancellationToken = default, bool consent = false)
    {
        var phone = WhatsAppPhone.NormalizeIndonesia(phoneNumber);

        var transaction = await db.Transactions
            .AsNoTracking()
            .Include(x => x.Items)
            .Include(x => x.Outlet)
            .FirstOrDefaultAsync(
                x => x.Id == transactionId,
                cancellationToken)
            ?? throw new KeyNotFoundException(
                "Transaksi tidak ditemukan.");

        if (!string.Equals(
                transaction.Status,
                TransactionStatuses.Paid,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Struk WhatsApp hanya dapat dikirim untuk transaksi yang sudah berhasil.");
        }

        // Sending a receipt must not bypass a revoked outlet assignment.
        var outlet = await outletService.ResolveAsync(transaction.OutletId, cancellationToken);
        var settings = await db.Settings
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException(
                "Settings tidak ditemukan.");

        var header = BuildOutletReceiptHeader(
            settings.HeaderStruk,
            settings.NamaToko,
            transaction.Outlet);

        var message = BuildReceiptText(
            settings.NamaToko,
            header,
            settings.FooterStruk,
            transaction.NoTrx,
            transaction.Tanggal,
            transaction.Items
                .Select(x => new ReceiptLine(
                    BuildItemName(x.Nama, x.VariantLabel),
                    x.Quantity > 0 ? x.Quantity : x.Qty,
                    x.HargaJual,
                    x.Subtotal,
                    x.Unit))
                .ToList(),
            transaction.Subtotal,
            transaction.DiscAmt,
            transaction.TaxAmt,
            transaction.Total,
            transaction.MetodePembayaran,
            transaction.Dibayar,
            transaction.Kembalian);

        var prior = await db.NotificationOutbox.AsNoTracking().SingleOrDefaultAsync(x =>
            x.EventId == transaction.Id && x.Recipient == phone && x.Template == "receipt_v1", cancellationToken);
        if (prior is not null)
            return new WhatsAppReceiptResult(WhatsAppPhone.Mask(phone), prior.State, prior.Id);
        if (config is not null && GowaRoute.Selected(config, transaction.TenantId, outlet.Id))
        {
            if (!await db.Tenants.AsNoTracking().AnyAsync(x => x.Id == transaction.TenantId &&
                x.Status == "active" && x.Mode == "live", cancellationToken))
                throw new TenantApiException(403, "GOWA_LIVE_TENANT_REQUIRED", "Pengiriman GOWA hanya tersedia untuk bisnis aktif non-demo.");
            if (!consent || actor?.UserId is not Guid userId)
                throw new TenantApiException(422, "RECEIPT_CONSENT_REQUIRED", "Konfirmasi izin pelanggan sebelum mengirim struk.");
            var device = GowaRoute.Device(config, transaction.TenantId, outlet.Id);
            if (device is null || gowa?.Configured != true)
                throw new TenantApiException(409, "GOWA_ROUTE_UNAVAILABLE", "Perangkat GOWA outlet belum dikonfigurasi.");
            if (message.Length > 12000)
                throw new TenantApiException(422, "RECEIPT_TOO_LONG", "Struk terlalu panjang untuk WhatsApp.");
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
            await TenantStockLock.AcquireAsync(db, transaction.TenantId, cancellationToken);
            prior = await db.NotificationOutbox.SingleOrDefaultAsync(x => x.EventId == transaction.Id &&
                x.Recipient == phone && x.Template == "receipt_v1", cancellationToken);
            if (prior is not null)
                return new WhatsAppReceiptResult(WhatsAppPhone.Mask(phone), prior.State, prior.Id);
            var now = DateTime.UtcNow;
            var row = new NotificationOutbox { TenantId = transaction.TenantId, OutletId = outlet.Id,
                EventId = transaction.Id, ConsentActorId = userId, ConsentedAt = now,
                Recipient = phone, DeviceId = device, Message = message, NextAttemptAt = now, UpdatedAt = now };
            db.NotificationOutbox.Add(row);
            await db.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);
            return new WhatsAppReceiptResult(WhatsAppPhone.Mask(phone), row.State, row.Id);
        }

        var sender = await senderResolver.FindDefaultAsync(
            outlet.Id,
            cancellationToken)
            ?? throw new InvalidOperationException(
                "WhatsApp outlet belum dikonfigurasi.");

        var session = await wahaClient.GetSessionAsync(
            sender.SessionName,
            cancellationToken);

        if (session is null ||
            !string.Equals(
                session.Status,
                "WORKING",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "WhatsApp outlet belum terhubung.");
        }

        await senderResolver.SyncStatusAsync(
            sender,
            session,
            cancellationToken);

        await wahaClient.SendTextAsync(
            sender.SessionName,
            phone,
            message,
            cancellationToken);

        return new WhatsAppReceiptResult(
            WhatsAppPhone.Mask(phone));
    }

    private static WhatsAppConnectionStatus ToStatus(
        Guid outletId,
        WhatsAppSender sender,
        WahaSessionInfo session)
    {
        return new WhatsAppConnectionStatus(
            true,
            session.Status,
            session.PhoneNumber,
            session.PushName,
            outletId,
            sender.Id);
    }

    private static string BuildOutletReceiptHeader(
        string configuredHeader,
        string storeName,
        NeverfadePos.Api.Entities.Outlet? outlet)
    {
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(configuredHeader))
        {
            parts.Add(configuredHeader.Trim());
        }

        if (outlet is not null &&
            !string.Equals(
                outlet.Name.Trim(),
                storeName.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            parts.Add($"Outlet: {outlet.Name.Trim()}");
        }

        if (outlet is not null &&
            !string.IsNullOrWhiteSpace(outlet.Address))
        {
            parts.Add(outlet.Address.Trim());
        }

        return string.Join(Environment.NewLine, parts);
    }

    private static string BuildItemName(
        string name,
        string variantLabel)
    {
        return string.IsNullOrWhiteSpace(variantLabel)
            ? name
            : $"{name} ({variantLabel})";
    }

    internal static string BuildReceiptText(
        string storeName,
        string header,
        string footer,
        string transactionNumber,
        DateTime transactionDate,
        IReadOnlyCollection<ReceiptLine> items,
        decimal subtotal,
        decimal discount,
        decimal tax,
        decimal total,
        string paymentMethod,
        decimal paid,
        decimal change)
    {
        var culture = CultureInfo.GetCultureInfo("id-ID");
        var text = new StringBuilder();
        var localTransactionDate = ToJakartaTime(transactionDate);

        text.AppendLine($"*{storeName.Trim()}*");
        if (!string.IsNullOrWhiteSpace(header))
        {
            text.AppendLine(header.Trim());
        }

        text.AppendLine($"No. Transaksi: {transactionNumber}");
        text.AppendLine(
            localTransactionDate.ToString(
                "dd MMM yyyy, HH:mm",
                culture));
        text.AppendLine("------------------------------");

        foreach (var item in items)
        {
            var qty = item.Quantity.ToString(
                item.Quantity % 1 == 0 ? "0" : "0.###",
                culture);
            var unit = string.IsNullOrWhiteSpace(item.Unit)
                ? string.Empty
                : $" {item.Unit}";

            text.AppendLine(item.Name);
            text.AppendLine(
                $"{qty}{unit} × {Money(item.UnitPrice, culture)} = {Money(item.Subtotal, culture)}");
        }

        text.AppendLine("------------------------------");
        text.AppendLine($"Subtotal: {Money(subtotal, culture)}");

        if (discount > 0)
        {
            text.AppendLine($"Diskon: -{Money(discount, culture)}");
        }

        if (tax > 0)
        {
            text.AppendLine($"Pajak: {Money(tax, culture)}");
        }

        text.AppendLine($"*Total: {Money(total, culture)}*");
        text.AppendLine($"Pembayaran: {paymentMethod}");

        if (paid > 0)
        {
            text.AppendLine($"Dibayar: {Money(paid, culture)}");
        }

        if (change > 0)
        {
            text.AppendLine($"Kembalian: {Money(change, culture)}");
        }

        if (!string.IsNullOrWhiteSpace(footer))
        {
            text.AppendLine();
            text.AppendLine(footer.Trim());
        }

        return text.ToString().Trim();
    }

    private static DateTime ToJakartaTime(DateTime value)
    {
        var jakarta = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jakarta");

        return value.Kind switch
        {
            DateTimeKind.Utc => TimeZoneInfo.ConvertTimeFromUtc(value, jakarta),
            DateTimeKind.Local => TimeZoneInfo.ConvertTime(value, jakarta),
            _ => TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(value, DateTimeKind.Utc),
                jakarta)
        };
    }

    private static string Money(
        decimal value,
        CultureInfo culture)
    {
        return $"Rp{value.ToString("N0", culture)}";
    }

    internal sealed record ReceiptLine(
        string Name,
        decimal Quantity,
        decimal UnitPrice,
        decimal Subtotal,
        string Unit);
}
