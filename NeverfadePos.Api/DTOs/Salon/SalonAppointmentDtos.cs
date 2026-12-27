namespace NeverfadePos.Api.DTOs.Salon;
public sealed record SalonSlot(DateTime StartUtc,DateTime EndUtc,DateTime BlockedUntilUtc);
public sealed record SalonSlotView(string ConfigurationVersion,string TimeZone,decimal Price,List<SalonSlot> Slots);
public sealed record CreateSalonAppointment(Guid RequestId,Guid ProductId,Guid StaffId,Guid ChairId,Guid CustomerId,
    DateTimeOffset Start,string ConfigurationVersion,decimal ExpectedPrice);
public sealed record CancelSalonAppointment(string Reason);
public sealed record RescheduleSalonAppointment(Guid RequestId,Guid StaffId,Guid ChairId,DateTimeOffset Start,
    string ConfigurationVersion,decimal ExpectedPrice);
public sealed record JoinSalonWaitlist(Guid RequestId,Guid ProductId,Guid CustomerId);
