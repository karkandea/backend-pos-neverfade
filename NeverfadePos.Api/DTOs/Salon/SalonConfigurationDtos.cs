namespace NeverfadePos.Api.DTOs.Salon;

public sealed record SalonServiceProfile(Guid ProductId, int DurationMinutes, int BufferMinutes, Guid[] StaffIds, decimal CommissionPercent=0m);
public sealed record SalonChair(Guid Id, string Code, bool Active);
public sealed record SalonConfiguration(SalonServiceProfile[] Services, SalonChair[] Chairs);
public sealed record SalonConfigurationUpdate(string Version, SalonConfiguration Configuration);
public sealed record SalonOption(Guid Id, string Name);
public sealed record SalonConfigurationView(string Version, string TimeZone, SalonConfiguration Configuration,
    List<SalonOption> AvailableServices, List<SalonOption> AvailableStaff);
