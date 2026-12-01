using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using NeverfadePos.Api.Common;

namespace NeverfadePos.Api.Payments.Midtrans;

public sealed class MidtransSandboxOptions
{
    public string ServerKey { get; set; } = "";
    public string NotificationSigningKey { get; set; } = "";
    public string PreviousNotificationSigningKey { get; set; } = "";
    public string MerchantId { get; set; } = "";
}

public sealed record MidtransSnapSession(string OrderId, string Token, string RedirectUrl, decimal Amount);
public sealed record MidtransVerifiedStatus(string OrderId, string TransactionId, decimal Amount,
    string Currency, string PaymentType, string State, string? FraudStatus, string MerchantId)
{
    // S3 initial scope is QRIS; capture/card and refunds require separate reconciliation.
    public bool IsPaid => State == "settlement" && PaymentType == "qris" &&
        (FraudStatus is null or "" or "accept");
}

public sealed class MidtransNotification
{
    [JsonPropertyName("order_id")] public string OrderId { get; set; } = "";
    [JsonPropertyName("status_code")] public string StatusCode { get; set; } = "";
    [JsonPropertyName("gross_amount")] public string GrossAmount { get; set; } = "";
    [JsonPropertyName("signature_key")] public string SignatureKey { get; set; } = "";
}

public interface IMidtransSandboxProvider
{
    Task<MidtransSnapSession> CreateAsync(string orderId, decimal amount, CancellationToken ct = default);
    Task<MidtransVerifiedStatus?> GetStatusAsync(string orderId, CancellationToken ct = default);
    bool VerifyNotification(MidtransNotification notification);
}

public sealed class MidtransSandboxProvider(HttpClient client, IOptions<MidtransSandboxOptions> options)
    : IMidtransSandboxProvider
{
    private const string SnapHost = "https://app.sandbox.midtrans.com";
    private const string ApiHost = "https://api.sandbox.midtrans.com";

    private string Key()
    {
        var key = options.Value.ServerKey;
        if (string.IsNullOrWhiteSpace(key) || !key.StartsWith("SB-Mid-server-", StringComparison.Ordinal))
            throw new PaymentApiException(503, "MIDTRANS_SANDBOX_NOT_CONFIGURED", "Midtrans sandbox belum dikonfigurasi.");
        return key;
    }

    private static bool ValidOrder(string? value) => value is { Length: 35 } &&
        value.StartsWith("nf-", StringComparison.Ordinal) &&
        Guid.TryParseExact(value[3..], "N", out _);

    private static void EnsureOrder(string orderId)
    {
        if (!ValidOrder(orderId))
            throw new PaymentApiException(400, "MIDTRANS_ORDER_INVALID", "Order Midtrans tidak valid.");
    }

    private HttpRequestMessage Request(HttpMethod method, string url)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(Key() + ":")));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return req;
    }

    public async Task<MidtransSnapSession> CreateAsync(string orderId, decimal amount, CancellationToken ct = default)
    {
        EnsureOrder(orderId);
        if (amount <= 0 || amount != decimal.Truncate(amount) || amount > int.MaxValue)
            throw new PaymentApiException(422, "MIDTRANS_AMOUNT_INVALID", "Nominal pembayaran harus Rupiah bulat dan positif.");
        using var req = Request(HttpMethod.Post, SnapHost + "/snap/v1/transactions");
        req.Content = JsonContent.Create(new
        {
            transaction_details = new { order_id = orderId, gross_amount = amount },
            enabled_payments = new[] { "other_qris" },
            expiry = new { unit = "minutes", duration = 10 },
            page_expiry = new { unit = "minutes", duration = 10 }
        });
        using var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            throw new PaymentApiException(502, "MIDTRANS_CREATE_UNCONFIRMED", "Snap belum terkonfirmasi. Jangan membuat order baru.");
        using var json = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var token = Field(json.RootElement, "token");
        var redirect = Field(json.RootElement, "redirect_url");
        if (token.Length is < 1 or > 100 || !Uri.TryCreate(redirect, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host != "app.sandbox.midtrans.com" ||
            !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) || !uri.AbsolutePath.StartsWith("/snap/", StringComparison.Ordinal))
            throw new PaymentApiException(502, "MIDTRANS_RESPONSE_INVALID", "Respons Snap tidak valid.");
        return new(orderId, token, redirect, amount);
    }

    public async Task<MidtransVerifiedStatus?> GetStatusAsync(string orderId, CancellationToken ct = default)
    {
        EnsureOrder(orderId);
        using var req = Request(HttpMethod.Get, ApiHost + "/v2/" + Uri.EscapeDataString(orderId) + "/status");
        using var res = await client.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null; // no known transaction, not proof of cancellation
        if (!res.IsSuccessStatusCode)
            throw new PaymentApiException(502, "MIDTRANS_STATUS_UNAVAILABLE", "Status Midtrans belum dapat diverifikasi.");
        using var json = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = json.RootElement;
        if (Field(root, "status_code") == "404") return null;
        var id = Field(root, "order_id");
        var transactionId = Field(root, "transaction_id");
        var currency = Field(root, "currency");
        var merchantId = Field(root, "merchant_id");
        var configuredMerchant = options.Value.MerchantId;
        if (id != orderId || transactionId.Length is < 1 or > 100 || currency != "IDR" ||
            string.IsNullOrWhiteSpace(configuredMerchant) || merchantId != configuredMerchant ||
            !decimal.TryParse(Field(root, "gross_amount"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            throw new PaymentApiException(502, "MIDTRANS_STATUS_MISMATCH", "Identitas, merchant atau nominal Midtrans tidak sesuai.");
        return new(id, transactionId, amount, currency, Field(root, "payment_type"),
            Field(root, "transaction_status"), Field(root, "fraud_status"), merchantId);
    }

    public bool VerifyNotification(MidtransNotification notification)
    {
        if (!ValidOrder(notification.OrderId) || notification.StatusCode is not { Length: 3 } ||
            !notification.StatusCode.All(char.IsAsciiDigit) || notification.GrossAmount is not { Length: > 0 and <= 32 } ||
            notification.SignatureKey is not { Length: 128 }) return false;
        // Midtrans now issues a dedicated Signature Secret Key for notifications.
        // During rotation, accept the current key and the previous key to handle retries
        // of notifications originally signed before the rotation. Never use the API Server Key.
        try
        {
            var supplied = Convert.FromHexString(notification.SignatureKey);
            var signingKeys = new[]
            {
                options.Value.NotificationSigningKey,
                options.Value.PreviousNotificationSigningKey
            };
            var valid = false;
            foreach (var signingKey in signingKeys)
            {
                if (string.IsNullOrWhiteSpace(signingKey)) continue;
                var expected = SHA512.HashData(Encoding.UTF8.GetBytes(
                    notification.OrderId + notification.StatusCode + notification.GrossAmount + signingKey));
                valid |= CryptographicOperations.FixedTimeEquals(supplied, expected);
            }
            return valid;
        }
        catch (FormatException) { return false; }
    }

    private static string Field(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
}
