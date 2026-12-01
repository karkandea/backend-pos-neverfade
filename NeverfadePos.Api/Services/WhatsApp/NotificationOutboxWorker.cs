using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Sales;

namespace NeverfadePos.Api.Services.WhatsApp;

public sealed class NotificationOutboxWorker(IServiceScopeFactory scopes, IConfiguration config,
    ILogger<NotificationOutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            if (!config.GetValue<bool>("Gowa:Enabled") || !config.GetValue<bool>("Gowa:WorkerEnabled")) continue;
            try { await Cycle(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception) { logger.LogWarning("GOWA outbox cycle failed; no message details logged."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task Cycle(CancellationToken ct)
    {
        List<Guid> tenants;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            tenants = await db.Tenants.AsNoTracking().Where(x => x.Status == "active" && x.Mode == "live").Select(x => x.Id).ToListAsync(ct);
        }
        foreach (var tenantId in tenants)
        {
            for (var batch = 0; batch < 10; batch++)
            {
                using var scope = scopes.CreateScope();
                using var tenant = scope.ServiceProvider.GetRequiredService<ITrustedTenantExecutionScope>()
                    .Begin(tenantId, "NOTIFICATION_OUTBOX");
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var client = scope.ServiceProvider.GetRequiredService<GowaClient>();
                NotificationOutbox? row;
                await using (var tx = await db.Database.BeginTransactionAsync(ct))
                {
                    await TenantStockLock.AcquireAsync(db, tenantId, ct);
                    var now = DateTime.UtcNow;
                    var expired = await db.NotificationOutbox.Where(x => x.State == "sending" &&
                        x.UpdatedAt < now.AddMinutes(-5)).Take(50).ToListAsync(ct);
                    foreach (var stale in expired)
                    { stale.State = "unknown"; stale.ErrorCode = "CLAIM_EXPIRED"; stale.UpdatedAt = now; }
                    row = await db.NotificationOutbox.Where(x => (x.State == "queued" || x.State == "retry") &&
                        x.NextAttemptAt <= now).OrderBy(x => x.NextAttemptAt).ThenBy(x => x.Id).FirstOrDefaultAsync(ct);
                    if (row is not null)
                    { row.State = "sending"; row.Attempts++; row.UpdatedAt = now; }
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                }
                if (row is null) break;
                var dispatchStarted = false;
                try
                {
                    var active = await db.Outlets.AsNoTracking().AnyAsync(x => x.Id == row.OutletId && x.Active, ct);
                    var live = await db.Tenants.AsNoTracking().AnyAsync(x =>
                        x.Id == tenantId && x.Status == "active" && x.Mode == "live", ct);
                    var device = GowaRoute.Device(config, tenantId, row.OutletId);
                    if (row.CreatedAt < DateTime.UtcNow.AddDays(-2))
                    {
                        row.State = "failed"; row.ErrorCode = "MESSAGE_EXPIRED";
                    }
                    else if (!active || !live || device != row.DeviceId || !client.Configured)
                        BeforeSendFailure(row, "ROUTE_UNAVAILABLE");
                    else if (!await client.ConnectedAsync(device!, ct))
                        BeforeSendFailure(row, "DEVICE_OFFLINE");
                    else if (!await NotificationConsent.StillAllowedAsync(db, row, ct))
                    {
                        row.State = "failed"; row.ErrorCode = "CONSENT_REVOKED_OR_EVENT_STALE";
                    }
                    else
                    {
                        dispatchStarted = true;
                        var id = await client.SendAsync(device!, row.Recipient, row.Message, ct);
                        row.ProviderMessageId = id;
                        row.State = id is null ? "unknown" : "accepted";
                        row.ErrorCode = id is null ? "SUBMIT_UNCONFIRMED" : null;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    if (dispatchStarted) { row.State = "unknown"; row.ErrorCode = "SUBMIT_UNCONFIRMED"; }
                    else BeforeSendFailure(row, "PREFLIGHT_FAILED");
                }
                var outcome = (row.State, row.ErrorCode, row.ProviderMessageId, row.NextAttemptAt, row.Attempts);
                await using (var finalTx = await db.Database.BeginTransactionAsync(ct))
                {
                    await TenantStockLock.AcquireAsync(db, tenantId, ct);
                    await db.Entry(row).ReloadAsync(ct);
                    if (row.Attempts == outcome.Attempts && (row.State == "sending" ||
                        row.State == "unknown" && outcome.State == "accepted"))
                    {
                        row.State = outcome.State; row.ErrorCode = outcome.ErrorCode;
                        row.ProviderMessageId = outcome.ProviderMessageId; row.NextAttemptAt = outcome.NextAttemptAt;
                        if (row.State == "accepted" && await GowaAcknowledgement.HasEvidenceAsync(db, row, ct))
                            row.State = "delivered";
                        // A recovered expired claim is never retried on an ambiguous outcome.
                        row.UpdatedAt = DateTime.UtcNow;
                        await db.SaveChangesAsync(ct);
                    }
                    await finalTx.CommitAsync(ct);
                }
            }
        }
    }
    internal static void BeforeSendFailure(NotificationOutbox row, string code)
    {
        row.State = row.Attempts >= 5 ? "failed" : "retry";
        row.ErrorCode = code;
        row.NextAttemptAt = DateTime.UtcNow.AddSeconds(Math.Min(900, 30 * Math.Pow(2, Math.Min(row.Attempts, 5))));
    }
}
