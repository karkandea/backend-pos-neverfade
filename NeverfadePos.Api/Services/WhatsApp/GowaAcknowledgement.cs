using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Services.WhatsApp;

internal static class GowaAcknowledgement
{
    public static bool ValidSignature(byte[] body, string signature, string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32 ||
            !signature.StartsWith("sha256=", StringComparison.Ordinal) || signature.Length != 71) return false;
        try
        {
            var supplied = Convert.FromHexString(signature[7..]);
            return CryptographicOperations.FixedTimeEquals(supplied,
                HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        }
        catch (FormatException) { return false; }
    }

    internal static string Key(Guid outletId, string device, string phone, string messageId) =>
        "WA_ACK_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { outletId, device, phone, messageId }))));

    public static async Task<bool> HasEvidenceAsync(AppDbContext db, NotificationOutbox row, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(row.ProviderMessageId)) return false;
        var key = Key(row.OutletId, row.DeviceId, row.Recipient, row.ProviderMessageId);
        return await db.TenantAuditEvents.AnyAsync(x => x.EventType == key, ct);
    }
}
