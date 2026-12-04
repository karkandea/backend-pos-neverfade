using NeverfadePos.Api.DTOs.Laundry;
using NeverfadePos.Api.Services.Laundry;
using NeverfadePos.Api.Common;
using Xunit;

namespace NeverfadePos.Api.Tests;

public sealed class LaundryCalendarTests
{
    [Theory]
    [InlineData(1, 8)]
    [InlineData(2, 9)]
    [InlineData(3, 10)]
    public void SaturdayAfterCutoff_StartMonday_PromiseNextServiceDays(int days, int dueDay)
    {
        var calendar = new LaundryCalendarView("fixture", "Asia/Jakarta", true, LaundryCalendar.Example());
        var plan = LaundryCalendar.Preview(calendar, days, new DateTime(2026,12,5,9,0,0,DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026,12,dueDay,10,0,0,DateTimeKind.Utc), plan.PromisedAt);
        Assert.Equal(days, plan.ServiceDays);
    }

    [Fact]
    public void CalendarRequiresExplicitConfiguration()
    {
        Assert.Throws<TenantApiException>(() => LaundryCalendar.Preview(LaundryCalendar.Read(null,"Asia/Jakarta"),1,
            new DateTime(2026,12,5,9,0,0,DateTimeKind.Utc)));
        Assert.Throws<TenantApiException>(() => LaundryCalendar.Normalize(new([], "15:00", "17:00")));
    }

    [Fact]
    public void SaturdayBeforeCutoff_PromiseMonday()
    {
        var calendar = new LaundryCalendarView("fixture","Asia/Jakarta",true,LaundryCalendar.Example());
        var plan = LaundryCalendar.Preview(calendar,1,new DateTime(2026,12,5,7,0,0,DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026,12,7,10,0,0,DateTimeKind.Utc),plan.PromisedAt);
    }
}
