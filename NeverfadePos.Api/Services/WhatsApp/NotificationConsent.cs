using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Services.WhatsApp;

// Append-only purpose-specific consent using the existing tenant audit store.
// The hashed contact prevents an old grant from silently authorizing a new number.
internal static class NotificationConsent
{
    public const string Receipt = "receipt_v1";
    public const string Laundry = "laundry_ready_v1";
    public static bool ValidPurpose(string purpose) => purpose is Receipt or Laundry;
    internal static string Key(Guid outlet, Guid customer, string purpose) =>
        "WA_CONSENT_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{outlet:N}:{customer:N}:{purpose}")));
    internal static string ContactHash(string phone) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(phone)));

    public sealed record Grant(bool Granted, string ContactHash);
    public static async Task<TenantAuditEvent?> Latest(AppDbContext db, Guid outlet, Guid customer,
        string purpose, CancellationToken ct)
    {
        var key = Key(outlet, customer, purpose);
        return await db.TenantAuditEvents.AsNoTracking().Where(x => x.EventType == key)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
    }
    public static bool Matches(TenantAuditEvent? row, string phone)
    {
        if (row?.Metadata is null || row.ActorUserId is null) return false;
        try
        {
            var data = JsonSerializer.Deserialize<Grant>(row.Metadata);
            return data?.Granted == true && data.ContactHash == ContactHash(phone);
        }
        catch (JsonException) { return false; }
    }
    public static string? Normalize(string? phone)
    {
        try { return WhatsAppPhone.NormalizeIndonesia(phone ?? ""); }
        catch (ArgumentException) { return null; }
    }

    // Stage only, no SaveChanges or network. Caller must persist together with the business event.
    public static async Task StageAsync(AppDbContext db, IConfiguration config, Guid tenantId, Guid outletId,
        Guid? customerId, Guid eventId, string purpose, string message, CancellationToken ct)
    {
        if (!customerId.HasValue || !config.GetValue<bool>("Gowa:Enabled") ||
            !GowaRoute.Selected(config, tenantId, outletId) || !ValidPurpose(purpose)) return;
        if (!await db.Tenants.AsNoTracking().AnyAsync(x => x.Id == tenantId &&
            x.Status == "active" && x.Mode == "live", ct)) return;
        var device = GowaRoute.Device(config, tenantId, outletId);
        if (device is null || string.IsNullOrWhiteSpace(message) || message.Length > 12000) return;
        var phone = Normalize(await db.Customers.AsNoTracking().Where(x => x.Id == customerId.Value)
            .Select(x => x.Hp).SingleOrDefaultAsync(ct));
        if (phone is null) return;
        var grant = await Latest(db, outletId, customerId.Value, purpose, ct);
        if (!Matches(grant, phone)) return;
        if (db.NotificationOutbox.Local.Any(x => x.EventId == eventId && x.Recipient == phone && x.Template == purpose) ||
            await db.NotificationOutbox.AnyAsync(x => x.EventId == eventId && x.Recipient == phone && x.Template == purpose, ct)) return;
        var now = DateTime.UtcNow;
        db.NotificationOutbox.Add(new NotificationOutbox
        {
            TenantId = tenantId, OutletId = outletId, EventId = eventId, Template = purpose,
            Recipient = phone, DeviceId = device, Message = message,
            ConsentActorId = grant!.ActorUserId!.Value, ConsentedAt = grant.CreatedAt,
            ConsentRecordId = grant.Id, NextAttemptAt = now, UpdatedAt = now
        });
    }
    public static async Task<bool> StillAllowedAsync(AppDbContext db, NotificationOutbox row, CancellationToken ct)
    {
        // Explicit per-receipt consent has no reusable customer grant.
        if (row.ConsentRecordId is null) return row.Template == Receipt;
        Guid? customerId = row.Template switch
        {
            Receipt => await db.Transactions.AsNoTracking().Where(x => x.Id == row.EventId && x.OutletId == row.OutletId &&
                x.Status == TransactionStatuses.Paid).Select(x => x.CustomerId).SingleOrDefaultAsync(ct),
            Laundry => await db.LaundryWorkOrders.AsNoTracking().Where(x => x.Id == row.EventId && x.OutletId == row.OutletId &&
                x.Status == LaundryConstants.StatusReady).Select(x => (Guid?)x.CustomerId).SingleOrDefaultAsync(ct),
            _ => null
        };
        if (!customerId.HasValue) return false;
        var phone = Normalize(await db.Customers.AsNoTracking().Where(x => x.Id == customerId.Value)
            .Select(x => x.Hp).SingleOrDefaultAsync(ct));
        if (phone != row.Recipient) return false;
        var latest = await Latest(db, row.OutletId, customerId.Value, row.Template, ct);
        return latest?.Id == row.ConsentRecordId && Matches(latest, row.Recipient);
    }
}
