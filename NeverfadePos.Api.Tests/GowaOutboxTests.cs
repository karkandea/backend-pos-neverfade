using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.WhatsApp;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed class GowaOutboxTests
{
    [Fact]
    public async Task GowaContract_ScopesDevice_AndRequiresMessageId()
    {
        var handler = new StubHandler();
        using var http = new HttpClient(handler);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gowa:Enabled"] = "true", ["Gowa:BaseUrl"] = "https://gowa.example.test/",
            ["Gowa:Username"] = "test", ["Gowa:Password"] = "fixture"
        }).Build();
        var client = new GowaClient(http, config);
        Assert.True(await client.ConnectedAsync("device-fixture", default));
        Assert.Equal("message-fixture", await client.SendAsync("device-fixture", "628123456789", "QA receipt", default));
        handler.MissingId = true;
        Assert.Null(await client.SendAsync("device-fixture", "628123456789", "QA receipt", default));
    }

    [Fact]
    public void GowaRoute_RejectsSharedDevicesAndForeignTenant()
    {
        var tenant = Guid.NewGuid(); var outlet = Guid.NewGuid(); var second = Guid.NewGuid();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Gowa:Outlets:{outlet}:TenantId"] = tenant.ToString(),
            [$"Gowa:Outlets:{outlet}:DeviceId"] = "device-fixture"
        }).Build();
        Assert.Equal("device-fixture", GowaRoute.Device(config, tenant, outlet));
        Assert.Null(GowaRoute.Device(config, Guid.NewGuid(), outlet));
        config[$"Gowa:Outlets:{second}:DeviceId"] = "device-fixture";
        Assert.Null(GowaRoute.Device(config, tenant, outlet));
    }

    [Fact]
    public void OfflinePreflight_RetryIsBounded()
    {
        var row = new NotificationOutbox { Attempts = 1 };
        NotificationOutboxWorker.BeforeSendFailure(row, "DEVICE_OFFLINE");
        Assert.Equal("retry", row.State);
        Assert.True(row.NextAttemptAt > DateTime.UtcNow);
        row.Attempts = 5;
        NotificationOutboxWorker.BeforeSendFailure(row, "DEVICE_OFFLINE");
        Assert.Equal("failed", row.State);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public bool MissingId { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("device-fixture", Assert.Single(request.Headers.GetValues("X-Device-Id")));
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("/app/status", request.RequestUri!.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
                {
                    code = "SUCCESS", results = new { device_id = "device-fixture", is_connected = true, is_logged_in = true }
                }) };
            }
            Assert.Equal("/send/message", request.RequestUri!.AbsolutePath);
            var body = await request.Content!.ReadFromJsonAsync<System.Text.Json.JsonElement>(cancellationToken: ct);
            Assert.Equal("628123456789@s.whatsapp.net", body.GetProperty("phone").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                code = "SUCCESS", results = new { message_id = MissingId ? null : "message-fixture" }
            }) };
        }
    }
}
