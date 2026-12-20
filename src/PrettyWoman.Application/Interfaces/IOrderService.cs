using PrettyWoman.Application.Common.Models;
using PrettyWoman.Application.DTOs.Orders;

namespace PrettyWoman.Application.Interfaces;

public interface IOrderService
{
    Task UpdateCatalogPublicationAsync(int orderId, bool isPublishedInCatalog, CancellationToken cancellationToken);
    Task<OrderDTO> GetByIdAsync(int id);
    Task<PaginatedResult<OrderSummaryDTO>> GetAllAsync(OrderQueryDTO query);
    Task<IEnumerable<OrderStatusDTO>> GetStatusesAsync();
    Task<IEnumerable<OrderTrackingNumberDTO>> GetTrackingNumbersAsync(int orderId, bool? isReceived = null);
    Task<PaginatedResult<OrderTrackingNumberDTO>> GetAllTrackingNumbersAsync(OrderTrackingNumberQueryDTO query);
    Task<int> CreateAsync(CreateOrderDTO createOrderDTO);
    Task UpdateAsync(int id, UpdateOrderDTO updateOrderDTO);
    Task<OrderDTO> CloseShortagesAsync(int id, CloseOrderShortagesDTO closeShortagesDTO);
    Task<OrderDTO> ReopenShortagesAsync(int id);
    Task<OrderDTO> CreateSupplierRefundAsync(int id, CreateSupplierRefundDTO createSupplierRefundDTO);
    Task<OrderDTO> DeclineSupplierRefundAsync(int id, DeclineSupplierRefundDTO declineSupplierRefundDTO);
    Task<IEnumerable<OrderTrackingNumberDTO>> AddTrackingNumbersAsync(int orderId, IEnumerable<CreateOrderTrackingNumberDTO> createTrackingDTOs);
    Task<OrderTrackingNumberDTO> UpdateTrackingNumberAsync(int orderId, int trackingId, UpdateOrderTrackingNumberDTO updateTrackingDTO);
    Task DeleteTrackingNumberAsync(int orderId, int trackingId);
}
