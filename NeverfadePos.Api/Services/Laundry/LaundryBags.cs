using System.Text.Json;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Laundry;

namespace NeverfadePos.Api.Services.Laundry;

internal static class LaundryBags
{
    public static List<LaundryBagDto> Read(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<List<LaundryBagDto>>(json) ?? [];

    public static List<LaundryBagDto> Create(Guid orderId, int count)
    {
        if (orderId == Guid.Empty || count is < 1 or > 20)
            throw new TenantApiException(422, "LAUNDRY_BAG_INVALID", "Jumlah tas harus 1–20.");
        return Enumerable.Range(1, count)
            .Select(n => new LaundryBagDto($"LDB-{orderId:N}-{n:D2}".ToUpperInvariant(), n)).ToList();
    }

    public static (Guid OrderId, string Code) Parse(string input)
    {
        var code = input.Trim().ToUpperInvariant();
        var parts = code.Split('-');
        if (parts.Length != 3 || parts[0] != "LDB" || !Guid.TryParseExact(parts[1], "N", out var id) ||
            parts[2].Length != 2 || !int.TryParse(parts[2], out var n) || n is < 1 or > 20 ||
            code != $"LDB-{id:N}-{n:D2}".ToUpperInvariant())
            throw new TenantApiException(422, "LAUNDRY_BAG_INVALID", "Kode tas tidak valid.");
        return (id, code);
    }

    public static string NormalizeRack(string? rack)
    {
        var result = rack?.Trim().ToUpperInvariant() ?? "";
        if (result.Length > 30 || result.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or ' ')))
            throw new TenantApiException(422, "LAUNDRY_RACK_INVALID", "Kode rak maksimal 30 karakter huruf/angka, spasi, - atau _.");
        return result;
    }
}
