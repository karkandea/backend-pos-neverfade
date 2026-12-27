using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Salon;

namespace NeverfadePos.Api.Services.Salon;
internal static class SalonConfigurationRules
{
    public static SalonConfiguration Read(string? json) =>
        json is null ? new([],[]) : JsonSerializer.Deserialize<SalonConfiguration>(json)!;
    public static string Version(string? json,string zone) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(zone+"|"+(json??"unconfigured"))));
    public static SalonConfiguration Normalize(SalonConfiguration input, HashSet<Guid> products, HashSet<Guid> staff)
    {
        if(input is null || input.Services is null || input.Chairs is null ||
            input.Services.Length>200 || input.Chairs.Length>100 ||
            input.Services.Any(x=>x is null) || input.Chairs.Any(x=>x is null) ||
            input.Services.Select(x=>x.ProductId).Distinct().Count()!=input.Services.Length ||
            input.Chairs.Select(x=>x.Id).Distinct().Count()!=input.Chairs.Length)
            throw Invalid();
        var profiles=input.Services.Select(x=>{
            if(!products.Contains(x.ProductId) || x.DurationMinutes is <5 or >480 ||
                x.BufferMinutes is <0 or >120 || x.CommissionPercent is <0m or >100m || decimal.Round(x.CommissionPercent,2)!=x.CommissionPercent || x.StaffIds is null ||
                x.StaffIds.Length>100 || x.StaffIds.Distinct().Count()!=x.StaffIds.Length ||
                x.StaffIds.Any(id=>!staff.Contains(id)))throw Invalid();
            return x with {StaffIds=x.StaffIds.OrderBy(id=>id).ToArray()};
        }).OrderBy(x=>x.ProductId).ToArray();
        var chairs=input.Chairs.Select(x=>{
            var code=x.Code?.Trim().ToUpperInvariant()??"";
            if(x.Id==Guid.Empty || code.Length is <1 or >30 ||
                code.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not ('-' or '_' or ' ')))throw Invalid();
            return x with {Code=code};
        }).OrderBy(x=>x.Code,StringComparer.Ordinal).ToArray();
        if(chairs.Select(x=>x.Code).Distinct().Count()!=chairs.Length)throw Invalid();
        return new(profiles,chairs);
    }
    private static TenantApiException Invalid()=>new(422,"SALON_CONFIG_INVALID","Jasa, durasi, buffer, staf atau kode kursi tidak valid.");
}
