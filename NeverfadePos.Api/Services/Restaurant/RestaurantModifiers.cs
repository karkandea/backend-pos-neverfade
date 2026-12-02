using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Restaurant;

namespace NeverfadePos.Api.Services.Restaurant;

internal static class RestaurantModifiers
{
    public static RestaurantModifierCatalog Read(string? json)
    {
        var groups = json is null ? new List<RestaurantModifierGroup>() :
            JsonSerializer.Deserialize<List<RestaurantModifierGroup>>(json) ?? [];
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json ?? "[]"))), groups);
    }

    public static string Normalize(List<RestaurantModifierGroup> groups)
    {
        if (groups is null || groups.Count > 6) throw Invalid("Maksimal 6 grup modifier.");
        var ids = new HashSet<Guid>();
        var normalized = new List<RestaurantModifierGroup>();
        foreach (var group in groups)
        {
            if (group is null || group.Id == Guid.Empty || !ids.Add(group.Id) ||
                !ValidLabel(group.Name) || group.Options is null ||
                group.Options.Count is < 1 or > 12 || group.Min < 0 ||
                group.Max < 1 || group.Min > group.Max || group.Max > group.Options.Count)
                throw Invalid("Grup modifier tidak valid.");
            var options = new List<RestaurantModifierOption>();
            foreach (var option in group.Options)
            {
                if (option is null || option.Id == Guid.Empty || !ids.Add(option.Id) ||
                    !ValidLabel(option.Label) || option.Price < 0 || option.Price > 100000000m ||
                    decimal.Round(option.Price, 2) != option.Price)
                    throw Invalid("Pilihan atau harga modifier tidak valid.");
                options.Add(option with { Label = option.Label.Trim() });
            }
            normalized.Add(group with { Name = group.Name.Trim(), Options = options });
        }
        if (normalized.Sum(x => x.Max) > 12) throw Invalid("Maksimal 12 pilihan per item.");
        return JsonSerializer.Serialize(normalized);
    }

    public static List<RestaurantModifierSnapshot> Select(string? json, List<Guid> ids, string? version)
    {
        var catalog = Read(json);
        if (ids is null || ids.Count > 12 || ids.Distinct().Count() != ids.Count)
            throw Invalid("Pilihan modifier duplikat atau tidak valid.");
        if ((catalog.Groups.Count > 0 || ids.Count > 0) && version != catalog.Version)
            throw new TenantApiException(409, "RESTAURANT_MODIFIER_STALE", "Pilihan menu berubah. Muat ulang modifier.");
        var selected = new List<RestaurantModifierSnapshot>();
        foreach (var group in catalog.Groups)
        {
            var options = group.Options.Where(o => ids.Contains(o.Id)).ToList();
            if (options.Count < group.Min || options.Count > group.Max)
                throw Invalid($"Pilih {group.Min}–{group.Max} opsi untuk {group.Name}.");
            selected.AddRange(options.Select(o => new RestaurantModifierSnapshot(o.Id, group.Name, o.Label, o.Price)));
        }
        if (selected.Count != ids.Count) throw Invalid("Pilihan modifier tidak tersedia untuk produk ini.");
        return selected;
    }

    public static List<RestaurantModifierSnapshot> Snapshot(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<List<RestaurantModifierSnapshot>>(json) ?? [];

    private static bool ValidLabel(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= 40 && !text.Any(char.IsControl);
    private static TenantApiException Invalid(string message) => new(422, "RESTAURANT_MODIFIER_INVALID", message);
}
