using System.Text.Json;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Restaurant;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Services.Restaurant;

internal static class RestaurantSplitRules
{
    public static RestaurantSplitPlan? Read(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<RestaurantSplitPlan>(json);

    public static void EnsureNotSplit(RestaurantOrder order)
    {
        if (order.SplitPlanJson is not null)
            throw new TenantApiException(409, "RESTAURANT_SPLIT_ACTIVE",
                "Tagihan sudah dibagi. Batalkan pembagian yang belum dibayar sebelum mengubah item atau membayar penuh.");
    }

    public static RestaurantSplitPlan Create(RestaurantOrder order, RestaurantSplitRequest request, Guid actor)
    {
        if (request.RequestId == Guid.Empty || request.Checks is null || request.Checks.Count is < 2 or > 12)
            throw Invalid("Buat 2 sampai 12 tagihan.");
        var items = order.Items.Where(i => i.KitchenStatus != RestaurantConstants.KitchenCancelled).ToDictionary(i => i.Id);
        if (items.Count == 0 || items.Count > 200 || items.Values.Any(i => i.KitchenStatus == RestaurantConstants.KitchenDraft))
            throw Invalid("Kirim semua item aktif ke dapur sebelum membagi tagihan (maksimal 200 baris).");
        var remaining = items.ToDictionary(x => x.Key, x => x.Value.Qty);
        var checks = new List<RestaurantCheck>();
        foreach (var input in request.Checks)
        {
            if (input is null || input.Count == 0 || input.Count > items.Count ||
                input.Any(x => x is null) || input.Select(x => x.ItemId).Distinct().Count() != input.Count)
                throw Invalid("Setiap tagihan harus berisi item unik dan tidak boleh kosong.");
            var lines = new List<RestaurantCheckLine>();
            foreach (var allocation in input)
            {
                if (!items.TryGetValue(allocation.ItemId, out var item) ||
                    allocation.Quantity <= 0 || allocation.Quantity > remaining[allocation.ItemId])
                    throw Invalid("Jumlah alokasi melebihi sisa item atau item tidak tersedia.");
                remaining[item.Id] -= allocation.Quantity;
                lines.Add(new(item.Id, item.ProductId, item.Nama, allocation.Quantity, item.HargaJual,
                    Money(item.HargaJual * allocation.Quantity)));
            }
            checks.Add(new(Guid.NewGuid(), checks.Count + 1, lines, Money(lines.Sum(x => x.Subtotal))));
        }
        if (remaining.Values.Any(x => x != 0)) throw Invalid("Semua jumlah item harus dialokasikan tepat satu kali.");
        var subtotal = Money(checks.Sum(x => x.Subtotal));
        if (subtotal != Money(items.Values.Sum(x => x.HargaJual * x.Qty)))
            throw Invalid("Total tagihan tidak sama dengan subtotal pesanan.");
        return new(Guid.NewGuid(), request.RequestId, actor, request.ExpectedVersion, DateTime.UtcNow, checks, subtotal);
    }

    public static bool Matches(RestaurantSplitPlan plan, RestaurantSplitRequest request, Guid actor)
    {
        if (plan.CreatedBy != actor || plan.RequestId != request.RequestId ||
            plan.ExpectedVersion != request.ExpectedVersion || request.Checks is null || plan.Checks.Count != request.Checks.Count) return false;
        return plan.Checks.Zip(request.Checks).All(pair => pair.Second is not null &&
            pair.First.Lines.Count == pair.Second.Count && pair.Second.All(x => x is not null) &&
            pair.Second.Select(x => x.ItemId).Distinct().Count() == pair.Second.Count &&
            pair.Second.All(x => pair.First.Lines.Any(y => y.ItemId == x.ItemId && y.Quantity == x.Quantity)));
    }

    private static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
    private static TenantApiException Invalid(string message) => new(422, "RESTAURANT_SPLIT_INVALID", message);
}
