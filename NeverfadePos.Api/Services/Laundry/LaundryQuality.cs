using System.Text.Json;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Laundry;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Services.Laundry;
internal static class LaundryQuality
{
    public static bool Required(LaundryWorkOrder order) => order.ServicePlanJson is not null || order.BagsJson is not null || order.QualityCheckJson is not null;
    public static LaundryQualityCheck? Read(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<LaundryQualityCheck>(json);

    public static string NormalizeReason(string? reason) => reason?.Trim() ?? "";
    public static void Validate(LaundryQualityRequest request, string next, string status, int revision)
    {
        var reason = NormalizeReason(request.Reason);
        if (request.RequestId == Guid.Empty || request.Result is not ("passed" or "failed") ||
            reason.Length > 500 || request.Result == "failed" && reason.Length < 3 ||
            request.Result == "passed" && next != LaundryConstants.StatusReady ||
            request.Result == "failed" && next != LaundryConstants.StatusInProgress)
            throw new TenantApiException(422, "LAUNDRY_QC_INVALID", "Hasil QC tidak valid; alasan gagal wajib diisi.");
        if (status != LaundryConstants.StatusInProgress || request.ExpectedRevision != revision)
            throw new TenantApiException(409, "LAUNDRY_QC_STALE", "Pekerjaan atau hasil QC berubah. Muat ulang.");
    }
}
