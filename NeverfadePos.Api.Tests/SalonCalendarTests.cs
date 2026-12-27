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
    [Fact]
    public void ScheduleChangeMustPreserveEntireBookedIntervalIncludingBuffer()
    {
        var booking=new SalonAppointment{StartUtc=Utc(2),EndUtc=Utc(2,30),BlockedUntilUtc=Utc(2,45)};
        Assert.True(SalonCalendarRules.FitsSchedule(booking,Zone,Weekly(),null));
        Assert.False(SalonCalendarRules.FitsSchedule(booking,Zone,Weekly(),new(){Type="leave"}));
        Assert.False(SalonCalendarRules.FitsSchedule(booking,Zone,Weekly(),new(){Type="changed_shift",StartTime=new(9,0),EndTime=new(9,30)}));
        Assert.True(SalonCalendarRules.FitsSchedule(booking,Zone,null,new(){Type="changed_shift",StartTime=new(9,0),EndTime=new(9,45)}));
        Assert.False(SalonCalendarRules.FitsSchedule(booking,Zone,null,null));
    }

    [Fact]
    public void RescheduledHistoryDoesNotOccupySlots()
    {
        var old=new SalonAppointment{Status="rescheduled",StartUtc=Utc(2),EndUtc=Utc(2,30),BlockedUntilUtc=Utc(2,45)};
        var replacement=new SalonAppointment{Status="booked",StartUtc=Utc(3),EndUtc=Utc(3,30),BlockedUntilUtc=Utc(3,45)};
        var slots=SalonCalendarRules.Slots(Day,Zone,Profile,Weekly(),null,Utc(0),[old,replacement]);
        Assert.Contains(slots,x=>x.StartUtc==Utc(2));
        Assert.DoesNotContain(slots,x=>x.StartUtc==Utc(3));
    }
    [Fact]
    public void UnfinishedServiceBlocksNewSlotsEvenAfterPlannedEnd()
    {
        var active=new SalonAppointment{Status="in_service",StartUtc=Utc(1),EndUtc=Utc(1,30),BlockedUntilUtc=Utc(1,45)};
        Assert.Empty(SalonCalendarRules.Slots(Day,Zone,Profile,Weekly(),null,Utc(2),[active]));
        active.Status="completed";
        Assert.NotEmpty(SalonCalendarRules.Slots(Day,Zone,Profile,Weekly(),null,Utc(2),[active]));
    }
}
