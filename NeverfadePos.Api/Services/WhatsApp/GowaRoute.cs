namespace NeverfadePos.Api.Services.WhatsApp;

internal static class GowaRoute
{
    // Configuration is supplied by ops, never by the browser. One outlet/device
    // must be assigned exclusively before cutover. No cross-provider fallback.
    public static bool Selected(IConfiguration config, Guid tenantId, Guid outletId) =>
        Guid.TryParse(config[$"Gowa:Outlets:{outletId}:TenantId"], out var configured) && configured == tenantId;
    public static string? Device(IConfiguration config, Guid tenantId, Guid outletId)
    {
        if (!Selected(config, tenantId, outletId)) return null;
        var device = config[$"Gowa:Outlets:{outletId}:DeviceId"]?.Trim();
        if (string.IsNullOrWhiteSpace(device) || device.Length > 220 || device.Any(char.IsControl)) return null;
        var duplicate = config.GetSection("Gowa:Outlets").GetChildren().Count(x =>
            string.Equals(x["DeviceId"]?.Trim(), device, StringComparison.Ordinal));
        return duplicate == 1 ? device : null;
    }
}
