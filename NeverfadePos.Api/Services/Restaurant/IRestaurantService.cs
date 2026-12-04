using NeverfadePos.Api.DTOs.Restaurant;

namespace NeverfadePos.Api.Services.Restaurant;

public interface IRestaurantService
{
    Task<IReadOnlyList<RestaurantTableDto>> GetTablesAsync(
        CancellationToken cancellationToken = default);

    Task<RestaurantTableDto> CreateTableAsync(
        UpsertRestaurantTableRequestDto request,
        CancellationToken cancellationToken = default);

    Task<RestaurantTableDto> UpdateTableAsync(
        Guid tableId,
        UpsertRestaurantTableRequestDto request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RestaurantOrderDto>> GetOpenOrdersAsync(
        CancellationToken cancellationToken = default);

    Task<RestaurantOrderDto> GetOrderAsync(
        Guid orderId,
        CancellationToken cancellationToken = default);

    Task<RestaurantOrderDto> OpenOrderAsync(
        OpenRestaurantOrderRequestDto request,
        CancellationToken cancellationToken = default);

    Task<RestaurantOrderDto> AddItemAsync(
        Guid orderId,
        AddRestaurantOrderItemRequestDto request,
        CancellationToken cancellationToken = default, long? expectedVersion = null);

    Task<RestaurantOrderDto> UpdateDraftItemAsync(
        Guid orderId,
        Guid itemId,
        UpdateRestaurantOrderItemRequestDto request,
        CancellationToken cancellationToken = default, long? expectedVersion = null);

    Task<RestaurantOrderDto> RemoveDraftItemAsync(
        Guid orderId,
        Guid itemId,
        CancellationToken cancellationToken = default, long? expectedVersion = null);

    Task<RestaurantOrderDto> SendToKitchenAsync(
        Guid orderId,
        CancellationToken cancellationToken = default, long? expectedVersion = null);

    Task<RestaurantOrderDto> CreateSplitAsync(Guid orderId, RestaurantSplitRequest request, CancellationToken cancellationToken = default);
    Task<RestaurantOrderDto> PrepareCheckAsync(Guid orderId, Guid checkId, PrepareRestaurantCheck request, CancellationToken cancellationToken = default);
    Task<RestaurantOrderDto> AbandonCheckAsync(Guid orderId, Guid checkId, AbandonRestaurantCheck request, CancellationToken cancellationToken = default);
    Task<RestaurantOrderDto> ResetSplitAsync(Guid orderId, RestaurantSplitReset request, CancellationToken cancellationToken = default);

    Task<RestaurantOrderDto> MoveTableAsync(Guid orderId, MoveRestaurantTableRequestDto request,
        CancellationToken cancellationToken = default);

    Task<RestaurantOrderDto> VoidItemAsync(Guid orderId, Guid itemId, VoidRestaurantItemRequestDto request,
        CancellationToken cancellationToken = default);

    Task<RestaurantOrderItemDto> AcknowledgeVoidAsync(Guid itemId, CancellationToken cancellationToken = default);

    Task<RestaurantOrderDto> CancelOrderAsync(
        Guid orderId,
        CancelRestaurantOrderRequestDto request,
        CancellationToken cancellationToken = default, long? expectedVersion = null);

    Task<RestaurantOrderDto> CloseOrderAsync(
        Guid orderId,
        CloseRestaurantOrderRequestDto request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<KitchenQueueOrderDto>> GetKitchenQueueAsync(
        CancellationToken cancellationToken = default, string? station = null);

    Task<RestaurantOrderItemDto> UpdateKitchenStatusAsync(
        Guid itemId,
        UpdateKitchenStatusRequestDto request,
        CancellationToken cancellationToken = default);
}
