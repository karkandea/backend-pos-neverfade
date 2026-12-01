using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NeverfadePos.Api.Auth;
using NeverfadePos.Api.BusinessModes;
using NeverfadePos.Api.DTOs.Retail;
using NeverfadePos.Api.Services.Retail;
using NeverfadePos.Api.Services.Outlet;

namespace NeverfadePos.Api.Controllers;

[ApiController]
[Authorize(Roles = "owner,admin")]
[RequireCapability(TenantCapabilities.ReturnsExchanges)]
[Route("api/retail/returns")]
public sealed class RetailReturnsController(IRetailReturnService service, IOutletService outletService, IOutletExecutionScope outletScope) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<RetailReturnDto>>> GetByTransaction(
        [FromQuery] Guid transactionId,
        [FromHeader(Name = "X-Outlet-Id")] Guid? selectedOutletId,
        CancellationToken cancellationToken)
    {
        if (transactionId == Guid.Empty)
            return BadRequest(new { message = "transactionId wajib diisi." });

        var outlet = await outletService.ResolveAsync(selectedOutletId, cancellationToken);
        return Ok(await service.GetByTransactionAsync(transactionId, outlet.Id, cancellationToken));
    }
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<RetailReturnDto>> GetById(
        Guid id,
        [FromHeader(Name = "X-Outlet-Id")] Guid? selectedOutletId,
        CancellationToken cancellationToken)
    {
        var outlet = await outletService.ResolveAsync(selectedOutletId, cancellationToken);
        return Ok(await service.GetByIdAsync(id, outlet.Id, cancellationToken));
    }

    [HttpPost]
    public async Task<ActionResult<RetailReturnDto>> Create(
        CreateRetailReturnDto request,
        [FromHeader(Name = "X-Outlet-Id")] Guid? selectedOutletId,
        CancellationToken cancellationToken)
    {
        var outlet = await outletService.ResolveAsync(selectedOutletId, cancellationToken);
        using var scope = outletScope.Begin(outlet.Id);
        var result = await service.CreateAsync(request, outlet.Id, cancellationToken);
        return Ok(result);
    }
}
