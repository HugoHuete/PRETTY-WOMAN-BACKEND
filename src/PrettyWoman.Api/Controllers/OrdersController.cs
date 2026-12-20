using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PrettyWoman.Application.Common.Models;
using PrettyWoman.Application.Common.Security;
using PrettyWoman.Application.DTOs.Orders;
using PrettyWoman.Application.DTOs.Products;
using PrettyWoman.Application.Interfaces;

namespace PrettyWoman.Api.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
[Authorize(Policy = AppPolicies.RequireAdminRole)]
public class OrdersController(IOrderService orderService) : ControllerBase
{
    private readonly IOrderService _orderService = orderService;

    [HttpPatch("{orderId:int}/catalog-publication")]
    public async Task<IActionResult> UpdateCatalogPublication(int orderId, UpdateCatalogPublicationDTO request,
        CancellationToken cancellationToken)
    {
        await _orderService.UpdateCatalogPublicationAsync(orderId, request.IsPublishedInCatalog, cancellationToken);
        return NoContent();
    }

    [HttpGet]
    public async Task<ActionResult<PaginatedResult<OrderSummaryDTO>>> GetAll([FromQuery] OrderQueryDTO query)
    {
        var orders = await _orderService.GetAllAsync(query);
        return Ok(orders);
    }

    [HttpGet("statuses")]
    public async Task<ActionResult<IEnumerable<OrderStatusDTO>>> GetStatuses()
    {
        var statuses = await _orderService.GetStatusesAsync();
        return Ok(statuses);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<OrderDTO>> GetById(int id)
    {
        var order = await _orderService.GetByIdAsync(id);
        return Ok(order);
    }

    [HttpGet("{id:int}/tracking-numbers")]
    public async Task<ActionResult<IEnumerable<OrderTrackingNumberDTO>>> GetTrackingNumbers(int id, [FromQuery] bool? isReceived)
    {
        var trackingNumbers = await _orderService.GetTrackingNumbersAsync(id, isReceived);
        return Ok(trackingNumbers);
    }

    [HttpPost]
    public async Task<ActionResult<int>> Create([FromBody] CreateOrderDTO createOrderDTO)
    {
        var id = await _orderService.CreateAsync(createOrderDTO);
        return CreatedAtAction(nameof(GetById), new { id }, id);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateOrderDTO updateOrderDTO)
    {
        await _orderService.UpdateAsync(id, updateOrderDTO);
        return NoContent();
    }

    [HttpPost("{id:int}/shortages/close")]
    public async Task<ActionResult<OrderDTO>> CloseShortages(int id, [FromBody] CloseOrderShortagesDTO closeShortagesDTO)
    {
        var order = await _orderService.CloseShortagesAsync(id, closeShortagesDTO);
        return Ok(order);
    }

    [HttpPost("{id:int}/shortages/reopen")]
    public async Task<ActionResult<OrderDTO>> ReopenShortages(int id)
    {
        var order = await _orderService.ReopenShortagesAsync(id);
        return Ok(order);
    }

    [HttpPost("{id:int}/supplier-refund")]
    public async Task<ActionResult<OrderDTO>> CreateSupplierRefund(int id, [FromBody] CreateSupplierRefundDTO createSupplierRefundDTO)
    {
        var order = await _orderService.CreateSupplierRefundAsync(id, createSupplierRefundDTO);
        return Ok(order);
    }

    [HttpPost("{id:int}/supplier-refund/decline")]
    public async Task<ActionResult<OrderDTO>> DeclineSupplierRefund(int id, [FromBody] DeclineSupplierRefundDTO declineSupplierRefundDTO)
    {
        var order = await _orderService.DeclineSupplierRefundAsync(id, declineSupplierRefundDTO);
        return Ok(order);
    }

    [HttpPost("{id:int}/tracking-numbers")]
    public async Task<ActionResult<IEnumerable<OrderTrackingNumberDTO>>> AddTrackingNumbers(
        int id,
        [FromBody] IEnumerable<CreateOrderTrackingNumberDTO> createTrackingDTOs)
    {
        var trackingNumbers = await _orderService.AddTrackingNumbersAsync(id, createTrackingDTOs);
        return Ok(trackingNumbers);
    }

    [HttpPut("{id:int}/tracking-numbers/{trackingId:int}")]
    public async Task<ActionResult<OrderTrackingNumberDTO>> UpdateTrackingNumber(
        int id,
        int trackingId,
        [FromBody] UpdateOrderTrackingNumberDTO updateTrackingDTO)
    {
        var trackingNumber = await _orderService.UpdateTrackingNumberAsync(id, trackingId, updateTrackingDTO);
        return Ok(trackingNumber);
    }

    [HttpDelete("{id:int}/tracking-numbers/{trackingId:int}")]
    public async Task<IActionResult> DeleteTrackingNumber(int id, int trackingId)
    {
        await _orderService.DeleteTrackingNumberAsync(id, trackingId);
        return NoContent();
    }
}
