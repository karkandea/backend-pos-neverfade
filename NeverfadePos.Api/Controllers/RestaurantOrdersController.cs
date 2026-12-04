using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.DTOs.Restaurant;
using NeverfadePos.Api.Services.Restaurant;

namespace NeverfadePos.Api.Controllers;

[ApiController]
[Authorize]
[RequireOutletScope]
[Route("api/restaurant/orders")]
[RequireCapability(TenantCapabilities.TableOrders)]
public sealed class RestaurantOrdersController(
    IRestaurantService restaurantService)
    : ControllerBase
{
    [HttpGet("open")]
    public async Task<ActionResult<IReadOnlyList<RestaurantOrderDto>>> GetOpen(
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.GetOpenOrdersAsync(cancellationToken));

    [HttpGet("{orderId:guid}")]
    public async Task<ActionResult<RestaurantOrderDto>> GetById(
        Guid orderId,
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.GetOrderAsync(orderId, cancellationToken));

    [HttpPost]
    public async Task<ActionResult<RestaurantOrderDto>> Open(
        OpenRestaurantOrderRequestDto request,
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.OpenOrderAsync(
            request,
            cancellationToken));

    [HttpPost("{orderId:guid}/items")]
    public async Task<ActionResult<RestaurantOrderDto>> AddItem(
        Guid orderId,
        AddRestaurantOrderItemRequestDto request,
        [FromHeader(Name = "X-Order-Version")] long? expectedVersion,
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.AddItemAsync(
            orderId,
            request,
            cancellationToken, expectedVersion));

    [HttpPut("{orderId:guid}/items/{itemId:guid}")]
    public async Task<ActionResult<RestaurantOrderDto>> UpdateItem(
        Guid orderId,
        Guid itemId,
        UpdateRestaurantOrderItemRequestDto request,
        [FromHeader(Name = "X-Order-Version")] long? expectedVersion,
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.UpdateDraftItemAsync(
            orderId,
            itemId,
            request,
            cancellationToken, expectedVersion));

    [HttpDelete("{orderId:guid}/items/{itemId:guid}")]
    public async Task<ActionResult<RestaurantOrderDto>> RemoveItem(
        Guid orderId,
        Guid itemId,
        [FromHeader(Name = "X-Order-Version")] long? expectedVersion,
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.RemoveDraftItemAsync(
            orderId,
            itemId,
            cancellationToken, expectedVersion));

    [HttpPost("{orderId:guid}/send-to-kitchen")]
    public async Task<ActionResult<RestaurantOrderDto>> SendToKitchen(
        Guid orderId,
        [FromHeader(Name = "X-Order-Version")] long? expectedVersion,
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.SendToKitchenAsync(
            orderId,
            cancellationToken, expectedVersion));

    [HttpPost("{orderId:guid}/split")]
    [Authorize(Roles = "owner,admin,kasir")]
    public async Task<ActionResult<RestaurantOrderDto>> CreateSplit(Guid orderId,
        RestaurantSplitRequest request, CancellationToken cancellationToken) =>
        request.DiscountRate != 0
            ? BadRequest(new { code = "RESTAURANT_SPLIT_DISCOUNT_FORBIDDEN", message = "Gunakan pembagian dengan otorisasi diskon." })
            : Ok(await restaurantService.CreateSplitAsync(orderId, request, cancellationToken));

    [HttpPost("{orderId:guid}/split/discounted")]
    [Authorize(Roles = "owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<ActionResult<RestaurantOrderDto>> CreateDiscountedSplit(Guid orderId,
        RestaurantSplitRequest request, CancellationToken cancellationToken) =>
        Ok(await restaurantService.CreateSplitAsync(orderId, request, cancellationToken));

    [HttpPost("{orderId:guid}/split/{checkId:guid}/prepare")]
    [Authorize(Roles = "owner,admin,kasir")]
    public async Task<ActionResult<RestaurantOrderDto>> PrepareCheck(Guid orderId, Guid checkId,
        PrepareRestaurantCheck request, CancellationToken cancellationToken) =>
        Ok(await restaurantService.PrepareCheckAsync(orderId, checkId, request, cancellationToken));

    [HttpPost("{orderId:guid}/split/{checkId:guid}/abandon")]
    [Authorize(Roles = "owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<ActionResult<RestaurantOrderDto>> AbandonCheck(Guid orderId, Guid checkId,
        AbandonRestaurantCheck request, CancellationToken cancellationToken) =>
        Ok(await restaurantService.AbandonCheckAsync(orderId, checkId, request, cancellationToken));

    [HttpPost("{orderId:guid}/split/reset")]
    [Authorize(Roles = "owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<ActionResult<RestaurantOrderDto>> ResetSplit(Guid orderId,
        RestaurantSplitReset request, CancellationToken cancellationToken) =>
        Ok(await restaurantService.ResetSplitAsync(orderId, request, cancellationToken));

    [HttpPost("{orderId:guid}/move-table")]
    [Authorize(Roles = "owner,admin,kasir")]
    public async Task<ActionResult<RestaurantOrderDto>> MoveTable(Guid orderId,
        MoveRestaurantTableRequestDto request, CancellationToken cancellationToken) =>
        Ok(await restaurantService.MoveTableAsync(orderId, request, cancellationToken));

    [HttpPost("{orderId:guid}/items/{itemId:guid}/void")]
    [Authorize(Roles = "owner,admin")]
    [RequireRecentSharedDeviceReauth]
    public async Task<ActionResult<RestaurantOrderDto>> VoidItem(Guid orderId, Guid itemId,
        VoidRestaurantItemRequestDto request, CancellationToken cancellationToken) =>
        Ok(await restaurantService.VoidItemAsync(orderId, itemId, request, cancellationToken));

    [HttpPost("{orderId:guid}/cancel")]
    [Authorize(Roles = "owner,admin")]
    public async Task<ActionResult<RestaurantOrderDto>> Cancel(
        Guid orderId,
        CancelRestaurantOrderRequestDto request,
        [FromHeader(Name = "X-Order-Version")] long? expectedVersion,
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.CancelOrderAsync(
            orderId,
            request,
            cancellationToken, expectedVersion));

    [HttpPost("{orderId:guid}/close")]
    public async Task<ActionResult<RestaurantOrderDto>> Close(
        Guid orderId,
        CloseRestaurantOrderRequestDto request,
        CancellationToken cancellationToken) =>
        Ok(await restaurantService.CloseOrderAsync(
            orderId,
            request,
            cancellationToken));
}
