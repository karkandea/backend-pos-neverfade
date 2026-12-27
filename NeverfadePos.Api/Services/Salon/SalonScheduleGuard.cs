using Microsoft.EntityFrameworkCore;
using NeverfadePos.Api.Common;
using NeverfadePos.Api.Data;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Services.Salon;

internal static class SalonScheduleGuard
{
    private static readonly TimeZoneInfo Zone=TimeZoneInfo.FindSystemTimeZoneById(
        OperatingSystem.IsWindows()?"SE Asia Standard Time":"Asia/Jakarta");

    // Caller must hold the same tenant transaction lock as booking and reschedule.
    public static async Task EnsureCompatibleAsync(AppDbContext db,Guid tenantId,Guid staffId,
        IReadOnlyCollection<EmployeeWeeklySchedule>? proposedWeekly,
        DateOnly? exceptionDate,EmployeeScheduleException? proposedException,CancellationToken ct)
    {
        var now=DateTime.UtcNow;
        var bookings=await db.SalonAppointments.AsNoTracking()
            .Where(x=>x.TenantId==tenantId && x.StaffId==staffId && (x.Status=="in_service" || x.Status=="booked" && x.BlockedUntilUtc>now))
            .ToListAsync(ct);
        if(bookings.Count==0)return;
        var weekly=proposedWeekly??await db.EmployeeWeeklySchedules.AsNoTracking()
            .Where(x=>x.TenantId==tenantId && x.KaryawanId==staffId).ToListAsync(ct);
        var exceptions=await db.EmployeeScheduleExceptions.AsNoTracking()
            .Where(x=>x.TenantId==tenantId && x.KaryawanId==staffId).ToListAsync(ct);
        foreach(var booking in bookings)
        {
            var date=DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(booking.StartUtc,DateTimeKind.Utc),Zone));
            if(exceptionDate.HasValue && date!=exceptionDate.Value)continue;
            var day=weekly.SingleOrDefault(x=>x.DayOfWeek==(int)date.DayOfWeek);
            var exception=exceptionDate.HasValue?proposedException:exceptions.SingleOrDefault(x=>x.Date==date);
            if(!SalonCalendarRules.FitsSchedule(booking,Zone,day,exception))
                throw new TenantApiException(409,"SALON_STAFF_SCHEDULE_CONFLICT",
                    "Jadwal bertabrakan dengan booking aktif. Jadwal ulang atau batalkan booking terlebih dahulu.");
        }
    }

    public static async Task EnsureNoActiveBookingsAsync(AppDbContext db,Guid tenantId,Guid staffId,CancellationToken ct)
    {
        var now=DateTime.UtcNow;
        if(await db.SalonAppointments.AsNoTracking().AnyAsync(x=>x.TenantId==tenantId &&
            x.StaffId==staffId && (x.Status=="in_service" || x.Status=="booked" && x.BlockedUntilUtc>now),ct))
            throw new TenantApiException(409,"SALON_STAFF_SCHEDULE_CONFLICT",
                "Karyawan masih memiliki booking aktif. Selesaikan atau jadwal ulang terlebih dahulu.");
    }
}
