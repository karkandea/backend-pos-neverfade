using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Services.Restaurant;

internal sealed record RestaurantRefundAttempt(Guid TransactionId, Guid RequestId, Guid ActorId, Guid ShiftId,
    decimal Amount, string Reason, string State, string? ResolutionReason = null);

internal static class RestaurantRefundAttempts
{
    private const string Prefix = "RESTAURANT_REFUND_ATTEMPT_";
    public static string Key(Guid transactionId) => Prefix + transactionId.ToString("N");

    public static async Task<RestaurantRefundAttempt?> Latest(AppDbContext db, Guid transactionId, CancellationToken ct)
    {
        var row = await db.TenantAuditEvents.AsNoTracking().Where(x => x.EventType == Key(transactionId))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        return row is null ? null : JsonSerializer.Deserialize<RestaurantRefundAttempt>(row.Metadata!);
    }

    public static async Task<bool> HasPending(AppDbContext db, Guid shiftId, CancellationToken ct)
    {
        var reference = shiftId.ToString();
        var rows = await db.TenantAuditEvents.AsNoTracking()
            .Where(x => x.EventType.StartsWith(Prefix) && x.Metadata != null && x.Metadata.Contains(reference))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).ToListAsync(ct);
        return rows.GroupBy(x => x.EventType).Select(g => JsonSerializer.Deserialize<RestaurantRefundAttempt>(g.First().Metadata!))
            .Any(x => x is not null && x.ShiftId == shiftId && x.State == "pending");
    }

    public static void Append(AppDbContext db, Guid tenantId, Guid actorId, RestaurantRefundAttempt attempt) =>
        db.TenantAuditEvents.Add(new TenantAuditEvent { TenantId = tenantId, ActorUserId = actorId,
            EventType = Key(attempt.TransactionId), Metadata = JsonSerializer.Serialize(attempt) });
}
