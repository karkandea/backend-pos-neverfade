namespace NeverfadePos.Api.DTOs.Restaurant;

public sealed record RestaurantModifierOption(Guid Id, string Label, decimal Price);
public sealed record RestaurantModifierGroup(Guid Id, string Name, int Min, int Max, List<RestaurantModifierOption> Options);
public sealed record RestaurantModifierCatalog(string Version, List<RestaurantModifierGroup> Groups);
public sealed record RestaurantModifierSnapshot(Guid OptionId, string Group, string Label, decimal Price);
public sealed record RestaurantModifierUpdate(string Version, List<RestaurantModifierGroup> Groups);
