using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Sales;
using NeverfadePos.Api.Services.WhatsApp;

namespace NeverfadePos.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/webhooks/gowa/{outletId:guid}")]
public sealed class GowaAcknowledgementController(AppDbContext db, IConfiguration config,
    IServiceProvider services) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(32768)]
    public async Task<IActionResult> Receive(Guid outletId, CancellationToken ct)
    {
        if (!config.GetValue<bool>("Gowa:WebhookEnabled") || !config.GetValue<bool>("Gowa:Enabled") ||
            !Guid.TryParse(config[$"Gowa:Outlets:{outletId}:TenantId"], out var tenantId))
            return NotFound();
        var device = GowaRoute.Device(config, tenantId, outletId);
        if (device is null) return NotFound();
        var secret = config[$"Gowa:Outlets:{outletId}:WebhookSecret"];
        if (Request.ContentLength is > 32768) return StatusCode(413);
        using var stream = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await Request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (stream.Length + read > 32768) return StatusCode(413);
            await stream.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        var bytes = stream.ToArray();
        if (!GowaAcknowledgement.ValidSignature(bytes, Request.Headers["X-Hub-Signature-256"].ToString(), secret))
            return Unauthorized();
        JsonDocument document;
        try { document = JsonDocument.Parse(bytes); }
        catch (JsonException) { return BadRequest(); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Read(root, "event") != "message.ack") return Ok();
            // Named slots are distinct from the WhatsApp account JID.
            var session = Read(root, "session_id");
            if ((session ?? Read(root, "device_id")) != device) return Ok();
            if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object ||
                Read(payload, "receipt_type") is not ("delivered" or "read")) return Ok();
            var chat = Read(payload, "chat_id");
            if (chat is null || !chat.EndsWith("@s.whatsapp.net", StringComparison.Ordinal) ||
                Read(payload, "from") != chat) return Ok();
            var phone = chat[..^"@s.whatsapp.net".Length];
            if (NotificationConsent.Normalize(phone) != phone) return Ok();
            if (!payload.TryGetProperty("ids", out var ids) || ids.ValueKind != JsonValueKind.Array ||
                ids.GetArrayLength() is < 1 or > 100) return BadRequest();
            var messageIds = ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!).Where(x => x.Length is > 0 and <= 220).Distinct().ToList();
            if (messageIds.Count == 0) return Ok();

            // Resolve the internal trusted scope only after the signed route has been validated.
            using var tenant = services.GetRequiredService<ITrustedTenantExecutionScope>()
                .Begin(tenantId, "GOWA_SIGNED_ACK");
            if (!await db.Outlets.AsNoTracking().AnyAsync(x => x.Id == outletId && x.Active, ct)) return NotFound();
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            await TenantStockLock.AcquireAsync(db, tenantId, ct);
            var rows = await db.NotificationOutbox.Where(x => x.OutletId == outletId && x.DeviceId == device &&
                x.Recipient == phone && (x.State == "accepted" || x.State == "delivered") &&
                x.ProviderMessageId != null && messageIds.Contains(x.ProviderMessageId)).ToListAsync(ct);
            // Acknowledgements may arrive before HTTP submit returns. Persist only while a matching recipient has an active claim.
            var sending = await db.NotificationOutbox.AnyAsync(x => x.OutletId == outletId &&
                x.DeviceId == device && x.Recipient == phone && x.State == "sending", ct);
            var confirmed = rows.Select(x => x.ProviderMessageId!).ToHashSet(StringComparer.Ordinal);
            foreach (var id in messageIds.Where(x => sending || confirmed.Contains(x)))
            {
                var key = GowaAcknowledgement.Key(outletId, device, phone, id);
                if (!await db.TenantAuditEvents.AnyAsync(x => x.EventType == key, ct))
                    db.TenantAuditEvents.Add(new TenantAuditEvent { TenantId = tenantId, EventType = key,
                        Metadata = "{\"source\":\"gowa_signed_ack\"}" });
            }
            foreach (var row in rows.Where(x => x.State == "accepted"))
            {
                row.State = "delivered"; row.UpdatedAt = DateTime.UtcNow; row.ErrorCode = null;
            }
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return Ok();
        }
    }

    private static string? Read(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
