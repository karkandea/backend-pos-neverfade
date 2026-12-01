using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace NeverfadePos.Api.Services.WhatsApp;

public sealed class GowaClient(HttpClient http, IConfiguration config)
{
    public bool Configured => config.GetValue<bool>("Gowa:Enabled") &&
        Uri.TryCreate(config["Gowa:BaseUrl"], UriKind.Absolute, out var uri) &&
        (uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback)) &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) &&
        string.IsNullOrEmpty(uri.Fragment) &&
        !string.IsNullOrWhiteSpace(config["Gowa:Username"]) &&
        !string.IsNullOrWhiteSpace(config["Gowa:Password"]);

    private HttpRequestMessage Request(HttpMethod method, string path, string device)
    {
        if (!Configured) throw new InvalidOperationException("GOWA_NOT_CONFIGURED");
        var request = new HttpRequestMessage(method, new Uri(config["Gowa:BaseUrl"]!.TrimEnd('/') + "/" + path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(config["Gowa:Username"] + ":" + config["Gowa:Password"])));
        request.Headers.Add("X-Device-Id", device);
        return request;
    }

    public async Task<bool> ConnectedAsync(string device, CancellationToken ct)
    {
        if (!Configured) return false;
        using var request = Request(HttpMethod.Get, $"devices/{Uri.EscapeDataString(device)}/status", device);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return false;
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return json.RootElement.TryGetProperty("results", out var r) &&
            (!r.TryGetProperty("device_id", out var id) || id.ValueKind == JsonValueKind.String && id.GetString() == device) &&
            r.TryGetProperty("is_connected", out var connected) && connected.ValueKind == JsonValueKind.True &&
            r.TryGetProperty("is_logged_in", out var logged) && logged.ValueKind == JsonValueKind.True;
    }

    // A send without a confirmed provider message ID is ambiguous, never a safe retry.
    public async Task<string?> SendAsync(string device, string phone, string message, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, "send/message", device);
        request.Content = JsonContent.Create(new { phone, message });
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return null;
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = json.RootElement;
        if ((root.TryGetProperty("code", out var code) && (code.ValueKind != JsonValueKind.String || code.GetString() != "SUCCESS")) ||
            !root.TryGetProperty("results", out var result) ||
            !result.TryGetProperty("message_id", out var id) || id.ValueKind != JsonValueKind.String)
            return null;
        var value = id.GetString();
        return !string.IsNullOrWhiteSpace(value) && value.Length <= 220 ? value : null;
    }
}
