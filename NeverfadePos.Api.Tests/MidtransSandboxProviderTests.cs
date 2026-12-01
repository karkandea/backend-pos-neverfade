using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Payments.Midtrans;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed class MidtransSandboxProviderTests
{
    private const string Order = "nf-0123456789abcdef0123456789abcdef";
    private const string Key = "SB-Mid-server-fixture-not-real";
    private const string Merchant = "fixture-merchant";
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request);
    }
    private static MidtransSandboxProvider Provider(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond,
        string key = Key, string notificationKey = "", string previousNotificationKey = "") =>
        new(new HttpClient(new Handler(respond)), Options.Create(new MidtransSandboxOptions
        {
            ServerKey = key, MerchantId = Merchant, NotificationSigningKey = notificationKey,
            PreviousNotificationSigningKey = previousNotificationKey
        }));
    private static Task<HttpResponseMessage> Reply(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    private static string Status(string order = Order, string merchant = Merchant, string state = "settlement",
        string fraud = "accept", string type = "qris", string currency = "IDR") =>
        JsonSerializer.Serialize(new { status_code = "200", order_id = order, merchant_id = merchant,
            transaction_id = "fixture-trx", gross_amount = "75000.00", transaction_status = state,
            payment_type = type, fraud_status = fraud, currency });

    [Fact]
    public async Task CreateUsesSandboxAndQrisOnly()
    {
        var provider = Provider(async request =>
        {
            Assert.Equal("https://app.sandbox.midtrans.com/snap/v1/transactions", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
            Assert.Equal(Key + ":", Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization.Parameter!)));
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var details = body.RootElement.GetProperty("transaction_details");
            Assert.Equal(Order, details.GetProperty("order_id").GetString());
            Assert.Equal(75000m, details.GetProperty("gross_amount").GetDecimal());
            Assert.Equal("other_qris", Assert.Single(body.RootElement.GetProperty("enabled_payments").EnumerateArray()).GetString());
            Assert.Equal(10, body.RootElement.GetProperty("page_expiry").GetProperty("duration").GetInt32());
            return await Reply("""{"token":"fixture-token","redirect_url":"https://app.sandbox.midtrans.com/snap/v3/redirection/fixture-token"}""", HttpStatusCode.Created);
        });
        var session = await provider.CreateAsync(Order, 75000);
        Assert.Equal(Order, session.OrderId);
        Assert.Equal(75000, session.Amount);
    }

    [Fact]
    public async Task RejectsProductionKeyAndNonIntegerAmountWithoutSending()
    {
        var provider = Provider(_ => throw new InvalidOperationException("must not send"), "Mid-server-fixture");
        await Assert.ThrowsAsync<PaymentApiException>(() => provider.CreateAsync(Order, 75000));
        await Assert.ThrowsAsync<PaymentApiException>(() => provider.CreateAsync(Order, 75000.25m));
        await Assert.ThrowsAsync<PaymentApiException>(() => provider.GetStatusAsync("../wrong"));
    }

    [Theory]
    [InlineData("https://app.midtrans.com/snap/v3/redirection/token")]
    [InlineData("https://app.sandbox.midtrans.com.evil.example/snap/token")]
    [InlineData("https://app.sandbox.midtrans.com:8443/snap/token")]
    public async Task RejectsUnsafeRedirect(string redirect)
    {
        var provider = Provider(_ => Reply(JsonSerializer.Serialize(new { token = "fixture", redirect_url = redirect })));
        await Assert.ThrowsAsync<PaymentApiException>(() => provider.CreateAsync(Order, 75000));
    }

    [Theory]
    [InlineData("settlement", "accept", "qris", true)]
    [InlineData("settlement", "deny", "qris", false)]
    [InlineData("pending", "accept", "qris", false)]
    [InlineData("capture", "accept", "credit_card", false)]
    [InlineData("refund", "accept", "qris", false)]
    public async Task SettlementRequiresAuthoritativeQrisStatus(string state, string fraud, string type, bool paid)
    {
        var provider = Provider(request =>
        {
            Assert.Equal("https://api.sandbox.midtrans.com/v2/" + Order + "/status", request.RequestUri!.AbsoluteUri);
            return Reply(Status(state: state, fraud: fraud, type: type));
        });
        var status = await provider.GetStatusAsync(Order);
        Assert.NotNull(status);
        Assert.Equal(paid, status.IsPaid);
        Assert.Equal(75000m, status.Amount);
    }

    [Fact]
    public async Task StatusRejectsWrongMerchantCurrencyAndOrder()
    {
        foreach (var payload in new[] { Status(merchant: "other"), Status(currency: "USD"), Status(order: "other") })
            await Assert.ThrowsAsync<PaymentApiException>(() => Provider(_ => Reply(payload)).GetStatusAsync(Order));
    }

    [Fact]
    public async Task NotFoundDoesNotClaimTerminalFailure()
    {
        Assert.Null(await Provider(_ => Reply("""{"status_code":"404"}""", HttpStatusCode.NotFound)).GetStatusAsync(Order));
    }

    [Fact]
    public void RejectsNotificationsWhenDedicatedSignatureSecretIsMissing()
    {
        var provider = Provider(_ => throw new InvalidOperationException());
        var notification = new MidtransNotification
        {
            OrderId = Order, StatusCode = "200", GrossAmount = "75000.00",
            SignatureKey = new string('0', 128)
        };
        Assert.False(provider.VerifyNotification(notification));
    }

    [Fact]
    public void AcceptsCurrentAndPreviousSignatureSecretsDuringRotation()
    {
        const string currentKey = "fixture-current-signing-key";
        const string previousKey = "fixture-previous-signing-key";
        var provider = Provider(_ => throw new InvalidOperationException(),
            notificationKey: currentKey, previousNotificationKey: previousKey);
        var notification = new MidtransNotification { OrderId = Order, StatusCode = "200", GrossAmount = "75000.00" };

        notification.SignatureKey = Convert.ToHexString(SHA512.HashData(
            Encoding.UTF8.GetBytes(Order + "200" + "75000.00" + currentKey)));
        Assert.True(provider.VerifyNotification(notification));

        notification.SignatureKey = Convert.ToHexString(SHA512.HashData(
            Encoding.UTF8.GetBytes(Order + "200" + "75000.00" + previousKey)));
        Assert.True(provider.VerifyNotification(notification));

        notification.GrossAmount = "75000";
        Assert.False(provider.VerifyNotification(notification));
        notification.SignatureKey = new string('Z', 128);
        Assert.False(provider.VerifyNotification(notification));
    }
}
