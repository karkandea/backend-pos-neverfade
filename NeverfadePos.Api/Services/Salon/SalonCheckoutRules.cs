using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Salon;
namespace NeverfadePos.Api.Services.Salon;
internal static class SalonCheckoutRules
{
    public static SalonCheckoutAttempt? Read(string? json)=>json is null?null:JsonSerializer.Deserialize<SalonCheckoutAttempt>(json);
    public static bool Enabled(IConfiguration config,Guid tenantId)=>config.GetValue<bool>("SalonCheckout:Ready") &&
        (config["SalonCheckout:EnabledTenantIds"]??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .Any(x=>Guid.TryParse(x,out var id)&&id==tenantId);
    public static decimal Change(decimal total,decimal cash)
    {
        if(total<=0 || total>1000000000000m || decimal.Round(total,2)!=total || cash<total || cash>1000000000000m || decimal.Round(cash,2)!=cash)
            throw new TenantApiException(422,"SALON_CHECKOUT_AMOUNT_INVALID","Nominal tunai tidak valid atau tidak mencukupi.");
        return cash-total;
    }
    public static async Task<bool> HasPendingAsync(AppDbContext db,Guid shiftId,CancellationToken ct)
    {
        var rows=await db.SalonAppointments.AsNoTracking().Where(x=>x.CheckoutJson!=null && x.TransactionId==null)
            .Select(x=>x.CheckoutJson).ToListAsync(ct);
        return rows.Any(x=>Read(x) is {ConfirmedAt:null} a && a.ShiftId==shiftId);
    }
}
