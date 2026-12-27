using NeverfadePos.Api.DTOs.Salon;
using NeverfadePos.Api.Services.Attendance;
using NeverfadePos.Api.Entities;
namespace NeverfadePos.Api.Services.Salon;

internal static class SalonCalendarRules
{
    public static bool Overlaps(DateTime start,DateTime end,DateTime otherStart,DateTime otherEnd) =>
        start<otherEnd && otherStart<end;

    // The existing employee schedule module uses WIB. Fail closed for other time zones until
    // employee scheduling supports outlet time zones.
    public static bool SupportedZone(string zone) => zone is "Asia/Jakarta" or "SE Asia Standard Time";

    public static bool FitsSchedule(SalonAppointment booking,TimeZoneInfo zone,
        EmployeeWeeklySchedule? weekly,EmployeeScheduleException? exception)
    {
        var schedule=AttendanceStatusRules.ResolveSchedule(weekly,exception);
        if(!schedule.IsScheduled || schedule.StartTime is not TimeOnly from ||
            schedule.EndTime is not TimeOnly to || to<=from) return false;
        var start=TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(booking.StartUtc,DateTimeKind.Utc),zone);
        var end=TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(booking.BlockedUntilUtc,DateTimeKind.Utc),zone);
        return start.Date==end.Date && end>start &&
            TimeOnly.FromDateTime(start)>=from && TimeOnly.FromDateTime(end)<=to;
    }

    public static List<SalonSlot> Slots(DateOnly date,TimeZoneInfo zone,SalonServiceProfile profile,
        EmployeeWeeklySchedule? weekly,EmployeeScheduleException? exception,DateTime nowUtc,
        IEnumerable<SalonAppointment> occupied)
    {
        var schedule=AttendanceStatusRules.ResolveSchedule(weekly,exception);
        if(!schedule.IsScheduled || schedule.StartTime is not TimeOnly from || schedule.EndTime is not TimeOnly to || to<=from)
            return [];
        var start=date.ToDateTime(from,DateTimeKind.Unspecified);
        var end=date.ToDateTime(to,DateTimeKind.Unspecified);
        var duration=profile.DurationMinutes;
        var block=duration+profile.BufferMinutes;
        if(duration<5 || duration>480 || profile.BufferMinutes<0 || profile.BufferMinutes>120)return [];
        var rows=occupied.ToArray();
        var slots=new List<SalonSlot>();
        // Align starts to quarter-hour wall-clock boundaries, not browser time zone.
        var midnight=date.ToDateTime(TimeOnly.MinValue);
        var minutes=(int)Math.Ceiling((start-midnight).TotalMinutes/15)*15;
        for(var local=midnight.AddMinutes(minutes);local.AddMinutes(block)<=end;local=local.AddMinutes(15))
        {
            var serviceEnd=local.AddMinutes(duration);
            var blocked=local.AddMinutes(block);
            if(new[]{local,serviceEnd,blocked}.Any(t=>zone.IsInvalidTime(t)||zone.IsAmbiguousTime(t)))continue;
            var utc=TimeZoneInfo.ConvertTimeToUtc(local,zone);
            var serviceUtc=TimeZoneInfo.ConvertTimeToUtc(serviceEnd,zone);
            var blockedUtc=TimeZoneInfo.ConvertTimeToUtc(blocked,zone);
            if(utc<nowUtc || rows.Any(x=>x.Status=="in_service" || (x.Status=="booked" || x.Status=="completed") && Overlaps(utc,blockedUtc,x.StartUtc,x.BlockedUntilUtc)))continue;
            slots.Add(new(utc,serviceUtc,blockedUtc));
        }
        return slots;
    }
}
