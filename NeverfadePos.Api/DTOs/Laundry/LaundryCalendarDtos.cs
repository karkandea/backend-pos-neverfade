namespace NeverfadePos.Api.DTOs.Laundry;

public sealed record LaundryCalendarPolicy(int[] ServiceWeekdays, string Cutoff, string PromiseTime, Dictionary<int, Guid>? FeeProducts = null);
public sealed record LaundryCalendarView(string Version, string TimeZone, bool Configured, LaundryCalendarPolicy Policy);
public sealed record LaundryCalendarUpdate(string Version, LaundryCalendarPolicy Policy);
public sealed record LaundryPlanSnapshot(int ServiceDays, string Name, string TimeZone, string CalendarVersion,
    LaundryCalendarPolicy Policy, DateTime ReceivedAt, DateTime PromisedAt, Guid? FeeProductId = null, decimal Fee = 0m, string? FeeName = null);
