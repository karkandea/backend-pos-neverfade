using NeverfadePos.Api.DTOs.Salon;
using NeverfadePos.Api.Entities;
using NeverfadePos.Api.Services.Salon;
using Xunit;
namespace NeverfadePos.Api.Tests;

public sealed class SalonCalendarTests
{
    private static readonly DateOnly Day=new(2026,12,10);
    private static readonly TimeZoneInfo Zone=TimeZoneInfo.FindSystemTimeZoneById("Asia/Jakarta");
    private static readonly SalonServiceProfile Profile=new(Guid.NewGuid(),30,15,[Guid.NewGuid()]);
    private static EmployeeWeeklySchedule Weekly()=>new(){DayOfWeek=(int)Day.DayOfWeek,IsWorkingDay=true,StartTime=new(9,0),EndTime=new(12,0)};
    private static DateTime Utc(int hour,int min=0)=>new(2026,12,10,hour,min,0,DateTimeKind.Utc);

    [Fact]
    public void BufferConsumesTimeAndAdjacentSlotsCanTouch()
    {
        var busy=new SalonAppointment{StartUtc=Utc(2),EndUtc=Utc(2,30),BlockedUntilUtc=Utc(2,45)};
        var slots=SalonCalendarRules.Slots(Day,Zone,Profile,Weekly(),null,Utc(0),[busy]);
        Assert.Equal(Utc(2,45),slots[0].StartUtc);
        Assert.Equal(Utc(3,15),slots[0].EndUtc);
        Assert.Equal(Utc(3,30),slots[0].BlockedUntilUtc);
        Assert.All(slots,x=>Assert.True(x.BlockedUntilUtc<=Utc(5)));
        Assert.False(SalonCalendarRules.Overlaps(Utc(2),Utc(2,45),Utc(2,45),Utc(3,30)));
    }

    [Fact]
    public void LeaveOverridesWeeklyAndChangedShiftOverridesHours()
    {
        Assert.Empty(SalonCalendarRules.Slots(Day,Zone,Profile,Weekly(),new(){Type="leave"},Utc(0),[]));
        var slots=SalonCalendarRules.Slots(Day,Zone,Profile,Weekly(),new(){Type="changed_shift",StartTime=new(10,0),EndTime=new(11,0)},Utc(0),[]);
        Assert.Equal(Utc(3),slots[0].StartUtc);
        Assert.All(slots,x=>Assert.True(x.BlockedUntilUtc<=Utc(4)));
    }

    [Fact]
    public void PastSlotsAndNoScheduleAreUnavailable()
    {
        Assert.Empty(SalonCalendarRules.Slots(Day,Zone,Profile,null,null,Utc(0),[]));
        var slots=SalonCalendarRules.Slots(Day,Zone,Profile,Weekly(),null,Utc(2,1),[]);
        Assert.Equal(Utc(2,15),slots[0].StartUtc);
    }
}
