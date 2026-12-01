namespace NeverfadePos.Api.Services.Sales;

internal static class RegisterShiftPolicy
{
    public static bool Enabled(IConfiguration config, Guid tenantId) =>
        (config["RegisterShifts:EnabledTenantIds"] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(x => Guid.TryParse(x, out var id) && id == tenantId);
}
