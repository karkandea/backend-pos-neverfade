using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.DTOs.Laundry;

namespace NeverfadePos.Api.Services.Laundry;

internal static class LaundryCalendar
{
    // Example policy from U06. Never saved automatically.
    public static LaundryCalendarPolicy Example() => new([1,2,3,4,5,6], "15:00", "17:00");
    public static LaundryCalendarPolicy Normalize(LaundryCalendarPolicy policy)
    {
        if (policy is null || policy.ServiceWeekdays is null || policy.ServiceWeekdays.Length is < 1 or > 7 ||
            policy.ServiceWeekdays.Any(d => d < 0 || d > 6) ||
            policy.ServiceWeekdays.Distinct().Count() != policy.ServiceWeekdays.Length ||
            !TimeOnly.TryParseExact(policy.Cutoff, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var cutoff) ||
            !TimeOnly.TryParseExact(policy.PromiseTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var promise))
            throw new TenantApiException(422, "LAUNDRY_CALENDAR_INVALID", "Hari layanan, cutoff dan jam janji wajib valid.");
        var fees = policy.FeeProducts ?? new Dictionary<int, Guid>();
        if (fees.Any(x => x.Key < 1 || x.Key > 3 || x.Value == Guid.Empty))
            throw new TenantApiException(422, "LAUNDRY_FEE_INVALID", "Layanan biaya paket tidak valid.");
        return new(policy.ServiceWeekdays.OrderBy(x=>x).ToArray(), cutoff.ToString("HH:mm"), promise.ToString("HH:mm"),
            fees.OrderBy(x=>x.Key).ToDictionary(x=>x.Key,x=>x.Value));
    }

    public static LaundryCalendarView Read(string? json, string zone)
    {
        var policy = json is null ? Example() : Normalize(JsonSerializer.Deserialize<LaundryCalendarPolicy>(json)!);
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(zone + "|" + (json ?? "unconfigured"))));
        return new(version, zone, json is not null, policy);
    }

    public static LaundryPlanSnapshot Preview(LaundryCalendarView calendar, int days, DateTime nowUtc)
    {
        if (!calendar.Configured || days is < 1 or > 3)
            throw new TenantApiException(422, "LAUNDRY_PLAN_INVALID", "Aktifkan kalender dan pilih paket 1, 2 atau 3 hari layanan.");
        var zone = TimeZoneInfo.FindSystemTimeZoneById(calendar.TimeZone);
        var now = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
        var date = DateOnly.FromDateTime(now);
        var policy = calendar.Policy;
        var cutoff = TimeOnly.ParseExact(policy.Cutoff, "HH:mm", CultureInfo.InvariantCulture);
        var promise = TimeOnly.ParseExact(policy.PromiseTime, "HH:mm", CultureInfo.InvariantCulture);
        bool Works(DateOnly d) => policy.ServiceWeekdays.Contains((int)d.DayOfWeek);
        DateOnly Next(DateOnly d) { do { d = d.AddDays(1); } while (!Works(d)); return d; }
        if (!Works(date) || TimeOnly.FromDateTime(now) > cutoff) date = Next(date);
        for (var i=0; i<days; i++) date = Next(date);
        var local = date.ToDateTime(promise, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
            throw new TenantApiException(422, "LAUNDRY_PROMISE_TIME_INVALID", "Jam janji tidak unik pada zona waktu outlet. Hubungi admin.");
        return new(days, days == 1 ? "Express 1 hari" : $"Reguler {days} hari",
            calendar.TimeZone, calendar.Version, policy, nowUtc, TimeZoneInfo.ConvertTimeToUtc(local, zone));
    }
}
