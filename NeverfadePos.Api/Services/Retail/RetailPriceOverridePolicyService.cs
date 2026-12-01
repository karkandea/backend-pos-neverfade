using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.DTOs.Retail;

namespace NeverfadePos.Api.Services.Retail;

public interface IRetailPriceOverridePolicyService
{
    Task<RetailPriceOverridePolicyDto> GetAsync(CancellationToken ct = default);
    Task<RetailPriceOverridePolicyDto> UpdateAsync(UpdateRetailPriceOverridePolicyDto request, CancellationToken ct = default);
    Task ValidateAdjustmentAsync(decimal reference, decimal adjusted, string reason, string? note, CancellationToken ct = default);
}

public sealed class RetailPriceOverridePolicyService(AppDbContext db, CurrentUser user)
    : IRetailPriceOverridePolicyService
{
    private static readonly HashSet<string> AllowedRoles = ["owner", "admin"];

    public async Task<RetailPriceOverridePolicyDto> GetAsync(CancellationToken ct = default)
    {
        var settings = await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct);
        var enabled = settings?.RetailPriceOverrideEnabled ?? true;
        var roles = ParseRoles(settings?.RetailPriceOverrideAllowedRolesJson);
        var role = user.Role?.Trim().ToLowerInvariant() ?? "";
        return new RetailPriceOverridePolicyDto {
            Enabled = enabled, AllowedRoles = roles,
            CanOverride = enabled && roles.Contains(role, StringComparer.Ordinal)
        };
    }

    public async Task<RetailPriceOverridePolicyDto> UpdateAsync(UpdateRetailPriceOverridePolicyDto request, CancellationToken ct = default)
    {
        if (!string.Equals(user.Role, "owner", StringComparison.OrdinalIgnoreCase))
            throw new TenantApiException(403, "PRICE_OVERRIDE_POLICY_OWNER_ONLY", "Hanya owner yang dapat mengatur delegasi harga.");
        var roles = (request.AllowedRoles ?? []).Select(x => x?.Trim().ToLowerInvariant() ?? string.Empty)
            .Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(x => x).ToList();
        if (roles.Any(x => !AllowedRoles.Contains(x)))
            throw Invalid("PRICE_OVERRIDE_ROLES_INVALID", "Delegasi hanya dapat diberikan kepada owner atau admin.");
        if (!roles.Contains("owner", StringComparer.Ordinal)) roles.Add("owner");
        var settings = await db.Settings.FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Tenant settings are missing.");
        settings.RetailPriceOverrideEnabled = request.Enabled;
        settings.RetailPriceOverrideAllowedRolesJson = JsonSerializer.Serialize(roles);
        await db.SaveChangesAsync(ct);
        return await GetAsync(ct);
    }

    public async Task ValidateAdjustmentAsync(decimal reference, decimal adjusted, string reason, string? note, CancellationToken ct = default)
    {
        var policy = await GetAsync(ct);
        if (!policy.Enabled || !policy.CanOverride)
            throw new TenantApiException(403, "PRICE_OVERRIDE_NOT_ALLOWED", "Akun ini tidak memiliki delegasi untuk mengubah harga.");
        ValidateValues(reference, adjusted, reason, note);
    }

    public static void ValidateValues(decimal reference, decimal adjusted, string reason, string? note)
    {
        if (reference <= 0m || adjusted <= 0m || decimal.Round(adjusted, 2, MidpointRounding.AwayFromZero) != adjusted)
            throw Invalid("PRICE_ADJUSTMENT_AMOUNT_INVALID", "Harga acuan dan harga khusus harus lebih dari nol.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 200)
            throw Invalid("PRICE_ADJUSTMENT_REASON_REQUIRED", "Alasan perubahan harga wajib diisi (maksimal 200 karakter).");
        if ((note?.Trim().Length ?? 0) > 500)
            throw Invalid("PRICE_ADJUSTMENT_NOTE_INVALID", "Catatan internal maksimal 500 karakter.");
    }

    private static List<string> ParseRoles(string? json)
    {
        try
        {
            var roles = JsonSerializer.Deserialize<List<string>>(json ?? "[\"owner\"]") ?? ["owner"];
            var valid = roles.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToLowerInvariant())
                .Where(AllowedRoles.Contains).Distinct(StringComparer.Ordinal).ToList();
            if (!valid.Contains("owner", StringComparer.Ordinal)) valid.Add("owner");
            return valid;
        }
        catch (JsonException) { return ["owner"]; }
    }

    private static TenantApiException Invalid(string code, string message) =>
        new(StatusCodes.Status422UnprocessableEntity, code, message);
}
