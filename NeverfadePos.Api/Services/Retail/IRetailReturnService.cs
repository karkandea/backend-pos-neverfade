using NeverfadePos.Api.DTOs.Retail;

namespace NeverfadePos.Api.Services.Retail;

public interface IRetailReturnService
{
    Task<List<RetailReturnDto>> GetByTransactionAsync(
        Guid transactionId,
        Guid outletId,
        CancellationToken cancellationToken = default);

    Task<RetailReturnDto> GetByIdAsync(
        Guid id,
        Guid outletId,
        CancellationToken cancellationToken = default);

    Task<RetailReturnDto> CreateAsync(
        CreateRetailReturnDto request,
        Guid outletId,
        CancellationToken cancellationToken = default);
}
