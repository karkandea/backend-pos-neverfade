using NeverfadePos.Api.Common;
namespace NeverfadePos.Api.Services.Salon;
internal static class SalonCommissionRules
{
    public static decimal Calculate(decimal paidServicePrice,decimal percent)
    {
        if(paidServicePrice<0 || percent<0 || percent>100 || decimal.Round(percent,2)!=percent)
            throw new TenantApiException(422,"SALON_COMMISSION_INVALID","Tarif atau dasar komisi tidak valid.");
        return decimal.Round(paidServicePrice*percent/100m,2,MidpointRounding.AwayFromZero);
    }
}
