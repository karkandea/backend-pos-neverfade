using System.Text.Json;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Laundry;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Services.Laundry;
internal static class LaundryPickupRules
{
    public static bool Required(LaundryWorkOrder order) => LaundryQuality.Required(order) || order.DepositJson is not null;
    public static LaundryPickupReceipt? Read(string? json) => json is null ? null : JsonSerializer.Deserialize<LaundryPickupReceipt>(json);
    public static string Name(string? value)
    {
        var name=value?.Trim()??"";
        if(name.Length<2 || name.Length>100 || name.Any(char.IsControl))
            throw new TenantApiException(422,"LAUNDRY_PICKUP_NAME_INVALID","Nama pengambil wajib diisi (2–100 karakter).");
        return name;
    }
    public static string Relation(string? value)
    {
        if(value is not ("customer" or "representative"))
            throw new TenantApiException(422,"LAUNDRY_PICKUP_RELATION_INVALID","Pilih pelanggan atau perwakilan.");
        return value;
    }
    public static List<string> Codes(LaundryPickupRequest request, LaundryWorkOrder order)
    {
        var expected=LaundryBags.Read(order.BagsJson).Select(b=>b.Code).OrderBy(x=>x,StringComparer.Ordinal).ToList();
        if(request.BagCodes is null || request.BagCodes.Count>20 || request.BagCodes.Any(x=>string.IsNullOrWhiteSpace(x)))
            throw new TenantApiException(422,"LAUNDRY_PICKUP_BAGS_INVALID","Scan setiap label tas.");
        var actual=request.BagCodes.Select(x=>LaundryBags.Parse(x).Code).OrderBy(x=>x,StringComparer.Ordinal).ToList();
        if(!expected.SequenceEqual(actual))
            throw new TenantApiException(422,"LAUNDRY_PICKUP_BAGS_INVALID","Semua label tas harus cocok, tanpa duplikasi.");
        if(order.BagsJson is not null && expected.Count==0)
            throw new TenantApiException(409,"LAUNDRY_PICKUP_BAGS_INVALID","Data tas tidak konsisten.");
        return actual;
    }
    public static void Validate(LaundryWorkOrder order,LaundryPickupRequest request)
    {
        if(request.RequestId==Guid.Empty || !request.PhysicallyVerified)
            throw new TenantApiException(422,"LAUNDRY_PICKUP_INVALID","Konfirmasi pemeriksaan fisik dan identitas wajib.");
        if(order.Status!=LaundryConstants.StatusReady || order.PaymentStatus!=LaundryConstants.PaymentPaid ||
            !order.TransactionId.HasValue || LaundryDepositRules.Outstanding(order)!=0)
            throw new TenantApiException(409,"LAUNDRY_PICKUP_NOT_READY","Pesanan harus siap dan lunas.");
        if(LaundryQuality.Required(order) && LaundryQuality.Read(order.QualityCheckJson)?.Result!="passed")
            throw new TenantApiException(409,"LAUNDRY_QC_REQUIRED","QC harus lolos sebelum serah terima.");
        var full=LaundryDepositRules.ReadFullPayment(order.FullPaymentJson);
        if(full is not null && (full.ConfirmedAt is null || full.TransactionId!=order.TransactionId))
            throw new TenantApiException(409,"LAUNDRY_PICKUP_NOT_PAID","Pembayaran penuh belum direkonsiliasi.");
        var dp=LaundryDepositRules.Read(order.DepositJson);
        if(dp is not null && (dp.ConfirmedAt is null || dp.Settlement?.ConfirmedAt is null ||
            dp.Settlement.TransactionId!=order.TransactionId))
            throw new TenantApiException(409,"LAUNDRY_PICKUP_NOT_PAID","Rekonsiliasi DP dan pelunasan belum selesai.");
    }
}
