using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.DTOs.Restaurant;
using NeverfadePos.Api.Services.Restaurant;

namespace NeverfadePos.Api.Controllers;

[ApiController]
[Authorize(Roles = "owner,admin,kasir")]
[RequireOutletScope]
[Route("api/restaurant/kitchen")]
[RequireCapability(TenantCapabilities.KitchenQueue)]
public sealed class KitchenQueueController(
    IRestaurantService restaurantService)
    : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<KitchenQueueOrderDto>>> GetQueue(
        [FromQuery] string? station, CancellationToken cancellationToken) =>
        Ok(await restaurantService.GetKitchenQueueAsync(cancellationToken, station));

    [HttpPost("items/{itemId:guid}/acknowledge-void")]
    [Authorize(Roles = "owner,admin")]
    public async Task<ActionResult<RestaurantOrderItemDto>> AcknowledgeVoid(Guid itemId, CancellationToken cancellationToken) =>
        Ok(await restaurantService.AcknowledgeVoidAsync(itemId, cancellationToken));

    [HttpPost("items/{itemId:guid}/status")]
    public async Task<ActionResult<RestaurantOrderItemDto>> UpdateStatus(
        Guid itemId,
        UpdateKitchenStatusRequestDto request,
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.UpdateKitchenStatusAsync(
            itemId,
            request,
            cancellationToken));
}
