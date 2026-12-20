using AutoMapper;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PrettyWoman.Application.Common.Extensions;
using PrettyWoman.Application.Common.Media;
using PrettyWoman.Application.Common.Models;
using PrettyWoman.Application.DTOs.Orders;
using PrettyWoman.Application.Exceptions;
using PrettyWoman.Application.Interfaces;
using PrettyWoman.Domain.Entities;
using PrettyWoman.Domain.Enums;

namespace PrettyWoman.Application.Services;

public class OrderService(IApplicationDbContext context, IMapper mapper, IMediaUrlResolver mediaUrlResolver) : IOrderService
{
    private readonly IApplicationDbContext _context = context;
    private readonly IMapper _mapper = mapper;

    public async Task UpdateCatalogPublicationAsync(int orderId, bool isPublishedInCatalog, CancellationToken cancellationToken)
    {
        if (!await _context.Orders.AnyAsync(order => order.Id == orderId, cancellationToken))
            throw new AppNotFoundException($"La orden con id '{orderId}' no existe.");

        var productIds = _context.ProductVariants
            .Where(variant => variant.OrderId == orderId)
            .Select(variant => variant.ProductId);
        var products = await _context.Products.Where(product => productIds.Contains(product.Id)
                && product.IsPublishedInCatalog != isPublishedInCatalog)
            .ToListAsync(cancellationToken);

        foreach (var product in products)
            product.IsPublishedInCatalog = isPublishedInCatalog;

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IEnumerable<OrderStatusDTO>> GetStatusesAsync()
    {
        return await _context.OrderStatuses
            .AsNoTracking()
            .OrderBy(status => status.Id)
            .Select(status => new OrderStatusDTO
            {
                Id = status.Id,
                Name = status.Name
            })
            .ToListAsync();
    }

    public async Task<int> CreateAsync(CreateOrderDTO createOrderDTO)
    {
        NormalizeOrderFields(createOrderDTO);
        await ValidateOrderRequestAsync(createOrderDTO);

        var nextProductCode = await GetNextProductCodeAsync();
        var createdProducts = await CreateProductsAsync(createOrderDTO, nextProductCode);
        var products = createdProducts.Products;
        var productVariants = products.SelectMany(detail => detail.ProductVariants).ToList();
        var exchangeRate = await GetOrderExchangeRateAsync();
        var totals = CalculateCosts(createdProducts.ProductCosts, createOrderDTO.PurchaseCurrencyId, exchangeRate, createOrderDTO.SupplierShippingCostUsd);

        var order = new Order
        {
            PurchaseDate = createOrderDTO.PurchaseDate.NormalizeToUtc() ?? DateTime.UtcNow,
            OrderStatusId = (int)OrderStatusCode.Pending,
            SupplierId = createOrderDTO.SupplierId,
            PurchaseCurrencyId = createOrderDTO.PurchaseCurrencyId,
            AmountUsd = totals.AmountUsd,
            ExchangeRate = exchangeRate,
            MerchandiseTotalNio = totals.MerchandiseTotalNio,
            ReceivedAmountNio = 0,
            SupplierShippingCostUsd = createOrderDTO.SupplierShippingCostUsd,
            WarehouseShippingCostUsd = 0,
            TotalCostNio = totals.TotalCostNio,
            Comments = createOrderDTO.Comments,
            ProductVariants = productVariants
        };

        await _context.Orders.AddAsync(order);
        if (order.TotalCostNio > 0)
        {
            await _context.FinancialMovements.AddAsync(CreateSupplierPaymentMovement(order));
        }

        await _context.SaveChangesAsync();

        return order.Id;
    }

    public async Task UpdateAsync(int id, UpdateOrderDTO updateOrderDTO)
    {
        NormalizeOrderFields(updateOrderDTO);
        await ValidateOrderRequestAsync(updateOrderDTO);

        var order = await _context.Orders
            .Include(order => order.ProductVariants)
                .ThenInclude(productVariant => productVariant.Product)
            .Include(order => order.PurchaseShortages)
            .FirstOrDefaultAsync(order => order.Id == id)
            ?? throw new AppNotFoundException($"La orden con id '{id}' no existe.");

        await EnsureOrderProductsCanBeReplacedAsync(order);

        var oldProductIds = order.ProductVariants
            .Select(productVariant => productVariant.ProductId)
            .Distinct()
            .ToList();

        var oldProducts = await _context.Products
            .Include(product => product.ProductImages)
                .ThenInclude(image => image.MediaAsset)
                    .ThenInclude(asset => asset!.Variants)
            .Include(product => product.ProductPresentations)
                .ThenInclude(presentation => presentation.ProductImages)
                    .ThenInclude(image => image.MediaAsset)
                        .ThenInclude(asset => asset!.Variants)
            .Where(product => oldProductIds.Contains(product.Id))
            .OrderBy(product => product.Code)
            .ToListAsync();

        var requestedProductIds = updateOrderDTO.Products
            .Where(product => product.Id.HasValue)
            .Select(product => product.Id!.Value)
            .ToHashSet();

        var invalidProductId = requestedProductIds.FirstOrDefault(productId => oldProducts.All(product => product.Id != productId));
        if (invalidProductId != 0)
        {
            throw new AppBadRequestException($"El producto con id '{invalidProductId}' no pertenece a la orden.");
        }

        var duplicateRequestedProductId = updateOrderDTO.Products
            .Where(product => product.Id.HasValue)
            .GroupBy(product => product.Id!.Value)
            .FirstOrDefault(group => group.Count() > 1)?.Key;

        if (duplicateRequestedProductId.HasValue)
        {
            throw new AppBadRequestException($"No puede enviar el producto con id '{duplicateRequestedProductId}' más de una vez.");
        }

        var requestedPresentationNamesByProduct = updateOrderDTO.Products
            .Where(product => product.Id.HasValue)
            .ToDictionary(
                product => product.Id!.Value,
                product => product.Presentations
                    .Select(presentation => presentation.Name?.ToUpperInvariant())
                    .ToHashSet());

        // Se determina antes de reconstruir las navegaciones qué presentaciones ya no
        // forman parte de la orden. Al eliminarse la presentación también se eliminan
        // sus imágenes por cascada.
        var obsoletePresentations = oldProducts
            .Where(product => requestedPresentationNamesByProduct.ContainsKey(product.Id))
            .SelectMany(product => product.ProductPresentations
                .Where(presentation =>
                    !requestedPresentationNamesByProduct[product.Id].Contains(presentation.NormalizedName)))
            .ToList();

        var productsToDelete = oldProducts
            .Where(product => !requestedProductIds.Contains(product.Id))
            .ToList();

        var imagesToDelete = productsToDelete
            .SelectMany(GetAllProductImages)
            .Concat(obsoletePresentations.SelectMany(presentation => presentation.ProductImages))
            .DistinctBy(image => image.Id)
            .ToList();

        var mediaAssetsToDelete = imagesToDelete
            .Select(image => image.MediaAsset)
            .OfType<MediaAsset>()
            .DistinctBy(asset => asset.Id)
            .ToList();

        await using var transaction = await _context.BeginTransactionAsync();
        MediaCleanupScheduler.Enqueue(_context, mediaAssetsToDelete);

        _context.ProductImages.RemoveRange(imagesToDelete);
        _context.MediaAssets.RemoveRange(mediaAssetsToDelete);
        _context.ProductVariants.RemoveRange(order.ProductVariants);
        _context.Products.RemoveRange(productsToDelete);
        await _context.SaveChangesAsync();

        var nextProductCode = await GetNextProductCodeAsync();
        var createdProducts = await CreateProductsAsync(updateOrderDTO, nextProductCode, oldProducts);
        var products = createdProducts.Products;
        _context.ProductPresentations.RemoveRange(obsoletePresentations);

        foreach (var obsoletePresentation in obsoletePresentations)
        {
            products.Single(product => product.Id == obsoletePresentation.ProductId)
                .ProductPresentations.Remove(obsoletePresentation);
        }

        var productVariants = products.SelectMany(detail => detail.ProductVariants).ToList();
        var exchangeRate = order.ExchangeRate;
        var totals = CalculateCosts(createdProducts.ProductCosts, updateOrderDTO.PurchaseCurrencyId, exchangeRate, updateOrderDTO.SupplierShippingCostUsd);

        order.PurchaseDate = updateOrderDTO.PurchaseDate.NormalizeToUtc() ?? order.PurchaseDate;
        order.SupplierId = updateOrderDTO.SupplierId;
        order.PurchaseCurrencyId = updateOrderDTO.PurchaseCurrencyId;
        order.AmountUsd = totals.AmountUsd;
        order.ExchangeRate = exchangeRate;
        order.MerchandiseTotalNio = totals.MerchandiseTotalNio;
        order.ReceivedAmountNio = 0;
        order.SupplierShippingCostUsd = updateOrderDTO.SupplierShippingCostUsd;
        order.TotalCostNio = totals.TotalCostNio;
        order.Comments = updateOrderDTO.Comments;
        order.ProductVariants = productVariants;

        await SyncSupplierPaymentMovementAsync(order);

        await _context.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    // Marcar el resto de la orden como faltantes y registrar la pérdida correspondiente. Esto solo se puede hacer si la orden no está cancelada, no está recibida y no tiene faltantes ya registrados.
    public async Task<OrderDTO> CloseShortagesAsync(int id, CloseOrderShortagesDTO closeShortagesDTO)
    {

        var order = await GetOrderForShortageUpdateAsync(id);
        if (order.OrderStatusId == (int)OrderStatusCode.Cancelled)
        {
            throw new AppBadRequestException("No se pueden cerrar faltantes de una orden cancelada.");
        }

        if (order.OrderStatusId == (int)OrderStatusCode.Received)
        {
            throw new AppBadRequestException("La orden ya fue recibida completamente.");
        }

        if (order.PurchaseShortages.Count != 0)
        {
            throw new AppBadRequestException("Los faltantes de la orden ya fueron cerrados.");
        }

        var productsWithPendingQuantity = order.ProductVariants
            .Where(productVariant => productVariant.ReceivedQuantity < productVariant.Quantity)
            .ToList();

        if (productsWithPendingQuantity.Count == 0)
        {
            throw new AppBadRequestException("La orden no tiene cantidades pendientes para registrar como faltantes.");
        }

        var shortageDate = closeShortagesDTO.ClosedAt.NormalizeToUtc() ?? DateTime.UtcNow;
        var shortages = new List<PurchaseShortage>();

        foreach (var productVariant in productsWithPendingQuantity)
        {
            var originalQuantity = productVariant.Quantity;
            var shortageQuantity = originalQuantity - productVariant.ReceivedQuantity;
            var originalMerchandiseTotalNio = productVariant.MerchandiseTotalCostNio;
            var lossAmountNio = Math.Round(originalMerchandiseTotalNio * shortageQuantity / originalQuantity, 2);

            shortages.Add(new PurchaseShortage
            {
                OrderId = order.Id,
                ProductId = productVariant.Id,
                Quantity = shortageQuantity,
                LossAmountNio = lossAmountNio,
                ShortageDate = shortageDate
            });

            productVariant.MerchandiseTotalCostNio = originalMerchandiseTotalNio - lossAmountNio;
            productVariant.TotalCostNio = productVariant.MerchandiseTotalCostNio + productVariant.AllocatedShippingCostNio;
            productVariant.Quantity = productVariant.ReceivedQuantity;
            productVariant.UnitCostNio = productVariant.Quantity == 0 ? 0 : Math.Round(productVariant.TotalCostNio / productVariant.Quantity, 6);
            productVariant.UnitCostUsd = order.ExchangeRate == 0 ? 0 : Math.Round(productVariant.UnitCostNio / order.ExchangeRate, 2);
        }

        order.MerchandiseTotalNio = order.ProductVariants.Sum(productVariant => productVariant.MerchandiseTotalCostNio);
        order.AmountUsd = order.ExchangeRate == 0 ? 0 : Math.Round(order.MerchandiseTotalNio / order.ExchangeRate, 2);
        order.ReceivedAmountNio = order.MerchandiseTotalNio;
        order.TotalCostNio = order.ProductVariants.Sum(productVariant => productVariant.TotalCostNio);
        order.OrderStatusId = shortages.Any(shortage => shortage.LossAmountNio > 0)
            ? (int)OrderStatusCode.PendingRefund
            : (int)OrderStatusCode.Received;
        await _context.PurchaseShortages.AddRangeAsync(shortages);
        await _context.SaveChangesAsync();

        return await GetByIdAsync(id);
    }

    public async Task<OrderDTO> ReopenShortagesAsync(int id)
    {
        var order = await GetOrderForShortageUpdateAsync(id);
        if (order.OrderStatusId != (int)OrderStatusCode.PendingRefund ||
            order.PurchaseShortages.Count == 0 ||
            order.SupplierRefund is not null ||
            order.SupplierRefundResolution.HasValue ||
            order.SupplierRefundDeclinedAt.HasValue)
        {
            throw new AppBadRequestException("Solo se pueden reabrir faltantes pendientes sin reembolso ni pérdida confirmada.");
        }

        var variants = order.ProductVariants.ToDictionary(variant => variant.Id);
        foreach (var shortage in order.PurchaseShortages)
        {
            var variant = variants[shortage.ProductId];
            variant.Quantity += shortage.Quantity;
            variant.MerchandiseTotalCostNio += shortage.LossAmountNio;
            variant.TotalCostNio = variant.MerchandiseTotalCostNio + variant.AllocatedShippingCostNio;
            variant.UnitCostNio = OrderReceiptService.CalculateUnitCostNio(variant);
            variant.UnitCostUsd = order.ExchangeRate == 0 ? 0 : Math.Round(variant.UnitCostNio / order.ExchangeRate, 2);
        }

        order.MerchandiseTotalNio = order.ProductVariants.Sum(variant => variant.MerchandiseTotalCostNio);
        order.TotalCostNio = order.ProductVariants.Sum(variant => variant.TotalCostNio);
        order.AmountUsd = order.ExchangeRate == 0 ? 0 : Math.Round(order.MerchandiseTotalNio / order.ExchangeRate, 2);
        order.ReceivedAmountNio = OrderReceiptService.CalculateReceivedAmountNio(order);
        order.OrderStatusId = order.ProductVariants.All(variant => variant.ReceivedQuantity >= variant.Quantity)
            ? (int)OrderStatusCode.Received
            : order.ProductVariants.Any(variant => variant.ReceivedQuantity > 0)
                ? (int)OrderStatusCode.PartiallyReceived
                : (int)OrderStatusCode.Pending;

        _context.PurchaseShortages.RemoveRange(order.PurchaseShortages.ToArray());
        await SaveSupplierRefundResolutionAsync();
        return await GetByIdAsync(id);
    }

    public async Task<OrderDTO> CreateSupplierRefundAsync(int id, CreateSupplierRefundDTO createSupplierRefundDTO)
    {
        createSupplierRefundDTO.Reference = createSupplierRefundDTO.Reference.NormalizeOptional();
        createSupplierRefundDTO.Comments = createSupplierRefundDTO.Comments.NormalizeOptional();

        var order = await GetOrderForShortageUpdateAsync(id);
        if (order.SupplierRefund is not null)
        {
            throw new AppBadRequestException("La orden ya tiene un reembolso de proveedor registrado.");
        }

        if (order.SupplierRefundDeclinedAt is not null)
        {
            throw new AppBadRequestException("La orden está marcada como no reembolsable por el proveedor.");
        }

        var totalShortageLossNio = order.PurchaseShortages.Sum(shortage => shortage.LossAmountNio);
        if (totalShortageLossNio == 0)
        {
            throw new AppBadRequestException("La orden no tiene faltantes registrados para reembolsar.");
        }

        if (createSupplierRefundDTO.AmountNio > totalShortageLossNio)
        {
            throw new AppBadRequestException("El reembolso no puede superar la pérdida total por faltantes de la orden.");
        }

        var refundedAt = createSupplierRefundDTO.RefundedAt.NormalizeToUtc() ?? DateTime.UtcNow;
        var movement = new FinancialMovement
        {
            Description = $"Reembolso de proveedor por orden #{order.Id}.",
            MovementDate = refundedAt,
            MovementDirectionId = (int)MovementDirectionOptions.In,
            FinancialMovementTypeId = (int)FinancialMovementTypeOption.SupplierRefund,
            OrderId = order.Id,
            Amount = createSupplierRefundDTO.AmountNio,
            ExchangeRate = order.ExchangeRate,
            Comments = createSupplierRefundDTO.Comments
        };
        var supplierRefund = new SupplierRefund
        {
            OrderId = order.Id,
            FinancialMovement = movement,
            AmountNio = createSupplierRefundDTO.AmountNio,
            RefundedAt = refundedAt,
            Reference = createSupplierRefundDTO.Reference,
            Comments = createSupplierRefundDTO.Comments
        };

        order.SupplierRefundResolution = SupplierRefundResolutionOption.Refunded;
        order.OrderStatusId = (int)OrderStatusCode.Received;
        await _context.SupplierRefunds.AddAsync(supplierRefund);
        await SaveSupplierRefundResolutionAsync();

        return await GetByIdAsync(id);
    }

    public async Task<OrderDTO> DeclineSupplierRefundAsync(int id, DeclineSupplierRefundDTO declineSupplierRefundDTO)
    {
        declineSupplierRefundDTO.Comments = declineSupplierRefundDTO.Comments.NormalizeOptional();

        var order = await GetOrderForShortageUpdateAsync(id);
        if (order.SupplierRefund is not null)
        {
            throw new AppBadRequestException("La orden ya tiene un reembolso de proveedor registrado.");
        }

        if (order.SupplierRefundDeclinedAt is not null)
        {
            throw new AppBadRequestException("La orden ya está marcada como no reembolsable por el proveedor.");
        }

        if (order.PurchaseShortages.Sum(shortage => shortage.LossAmountNio) == 0)
        {
            throw new AppBadRequestException("La orden no tiene pérdida por faltantes para marcar sin reembolso.");
        }

        order.SupplierRefundResolution = SupplierRefundResolutionOption.NotRefunded;
        order.SupplierRefundDeclinedAt = declineSupplierRefundDTO.DeclinedAt.NormalizeToUtc() ?? DateTime.UtcNow;
        order.SupplierRefundDeclineComments = declineSupplierRefundDTO.Comments;
        order.OrderStatusId = (int)OrderStatusCode.Received;
        await SaveSupplierRefundResolutionAsync();

        return await GetByIdAsync(id);
    }

    public async Task<IEnumerable<OrderTrackingNumberDTO>> AddTrackingNumbersAsync(int orderId, IEnumerable<CreateOrderTrackingNumberDTO> createTrackingDTOs)
    {
        await EnsureOrderExistsAsync(orderId);

        var trackingItems = createTrackingDTOs.ToList();
        if (trackingItems.Count == 0)
        {
            throw new AppBadRequestException("Debe enviar al menos un tracking.");
        }

        foreach (var trackingItem in trackingItems)
        {
            NormalizeTrackingFields(trackingItem);
            await EnsureShippingCompanyExistsAsync(trackingItem.ShippingCompanyId);
            await EnsureProductReceiptBelongsToOrderAsync(orderId, trackingItem.ProductReceiptId);
            await EnsureTrackingNumberIsUniqueAsync(trackingItem.TrackingNumber);
        }

        var duplicatedRequestTracking = trackingItems
            .GroupBy(item => item.TrackingNumber, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicatedRequestTracking != null)
        {
            throw new AppBadRequestException("No puede enviar números de tracking duplicados en la misma solicitud.");
        }

        var trackingNumbers = trackingItems
            .Select(trackingItem =>
            {
                var trackingNumber = _mapper.Map<OrderTrackingNumber>(trackingItem);
                trackingNumber.OrderId = orderId;
                return trackingNumber;
            })
            .ToList();

        await _context.OrderTrackingNumbers.AddRangeAsync(trackingNumbers);
        await _context.SaveChangesAsync();

        var createdTrackingNumbers = await _context.OrderTrackingNumbers
            .Include(tracking => tracking.ShippingCompany)
            .Where(tracking => trackingNumbers.Select(created => created.Id).Contains(tracking.Id))
            .OrderBy(tracking => tracking.Id)
            .ToListAsync();

        return _mapper.Map<List<OrderTrackingNumberDTO>>(createdTrackingNumbers);
    }

    public async Task<OrderTrackingNumberDTO> UpdateTrackingNumberAsync(int orderId, int trackingId, UpdateOrderTrackingNumberDTO updateTrackingDTO)
    {
        var trackingNumber = await _context.OrderTrackingNumbers
            .Include(tracking => tracking.ShippingCompany)
            .FirstOrDefaultAsync(tracking => tracking.Id == trackingId && tracking.OrderId == orderId)
            ?? throw new AppNotFoundException($"El tracking con id '{trackingId}' no existe para la orden '{orderId}'.");

        NormalizeTrackingFields(updateTrackingDTO);
        await EnsureShippingCompanyExistsAsync(updateTrackingDTO.ShippingCompanyId);
        await EnsureProductReceiptBelongsToOrderAsync(orderId, updateTrackingDTO.ProductReceiptId);
        await EnsureTrackingNumberIsUniqueAsync(updateTrackingDTO.TrackingNumber, trackingId);

        _mapper.Map(updateTrackingDTO, trackingNumber);

        await _context.SaveChangesAsync();

        trackingNumber = await _context.OrderTrackingNumbers
            .Include(tracking => tracking.ShippingCompany)
            .FirstAsync(tracking => tracking.Id == trackingId);

        return _mapper.Map<OrderTrackingNumberDTO>(trackingNumber);
    }

    public async Task DeleteTrackingNumberAsync(int orderId, int trackingId)
    {
        var trackingNumber = await _context.OrderTrackingNumbers
            .FirstOrDefaultAsync(tracking => tracking.Id == trackingId && tracking.OrderId == orderId)
            ?? throw new AppNotFoundException($"El tracking con id '{trackingId}' no existe para la orden '{orderId}'.");

        _context.OrderTrackingNumbers.Remove(trackingNumber);
        await _context.SaveChangesAsync();
    }

    public async Task<PaginatedResult<OrderSummaryDTO>> GetAllAsync(OrderQueryDTO query)
    {
        NormalizePagination(query);

        var ordersQuery = ApplyOrderFilters(_context.Orders
            .AsNoTracking()
            .AsQueryable(), query);

        var totalCount = await ordersQuery.CountAsync();
        var orders = await ordersQuery
            .OrderByDescending(order => order.PurchaseDate)
            .ThenByDescending(order => order.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(order => new OrderSummaryDTO
            {
                Id = order.Id,
                PurchaseDate = order.PurchaseDate,
                CreatedAt = order.CreatedAt,
                OrderStatusId = order.OrderStatusId,
                SupplierId = order.SupplierId,
                PurchaseCurrencyId = order.PurchaseCurrencyId,
                PurchaseCurrencyName = order.PurchaseCurrencyId == (int)PurchaseCurrencyOption.Usd ? "USD" : "NIO",
                AmountUsd = order.AmountUsd,
                MerchandiseTotalNio = order.MerchandiseTotalNio,
                ReceivedAmountNio = order.ReceivedAmountNio,
                SupplierShippingCostUsd = order.SupplierShippingCostUsd,
                WarehouseShippingCostUsd = order.WarehouseShippingCostUsd,
                TotalCostNio = order.TotalCostNio,
                Comments = order.Comments,
                ExchangeRate = order.ExchangeRate,
                OrderStatusName = order.OrderStatus != null ? order.OrderStatus.Name : null,
                SupplierName = order.Supplier != null ? order.Supplier.Name : null
            })
            .ToListAsync();

        return new PaginatedResult<OrderSummaryDTO>
        {
            Items = orders,
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = totalCount
        };
    }

    public async Task<OrderDTO> GetByIdAsync(int id)
    {
        var order = await _context.Orders
            .Include(order => order.Supplier)
            .Include(order => order.OrderStatus)
            .Include(order => order.ProductVariants)
                .ThenInclude(productVariant => productVariant.Product)
                    .ThenInclude(product => product!.Subcategory)
            .Include(order => order.ProductVariants)
                .ThenInclude(productVariant => productVariant.Size)
            .Include(order => order.ProductVariants)
                .ThenInclude(productVariant => productVariant.ProductPresentation)
            .Include(order => order.PurchaseShortages)
            .Include(order => order.SupplierRefund)
            .FirstOrDefaultAsync(order => order.Id == id)
            ?? throw new AppNotFoundException($"La orden con id '{id}' no existe.");

        var productIds = order.ProductVariants.Select(variant => variant.ProductId).Distinct().ToArray();
        var images = await _context.ProductImages.AsNoTracking()
            .Where(image => productIds.Contains(image.ProductId) && image.IsPrimary)
            .Select(image => new OrderImage(
                image.ProductId,
                image.ProductPresentationId,
                image.SortOrder,
                image.ProductPresentation != null ? image.ProductPresentation.SortOrder : 0,
                image.MediaAsset == null ? null : image.MediaAsset.Variants
                    .Where(variant => variant.Type == MediaVariantType.Web)
                    .Select(variant => variant.StorageKey)
                    .FirstOrDefault()))
            .ToListAsync();

        return MapOrderDto(order, images.ToLookup(image => image.ProductId));
    }

    public async Task<IEnumerable<OrderTrackingNumberDTO>> GetTrackingNumbersAsync(int orderId, bool? isReceived = null)
    {
        await EnsureOrderExistsAsync(orderId);

        var query = _context.OrderTrackingNumbers
            .Include(tracking => tracking.ShippingCompany)
            .Where(tracking => tracking.OrderId == orderId);

        if (isReceived.HasValue)
        {
            query = isReceived.Value
                ? query.Where(tracking => tracking.ProductReceiptId.HasValue)
                : query.Where(tracking => !tracking.ProductReceiptId.HasValue);
        }

        var trackingNumbers = await query
            .OrderBy(tracking => tracking.Id)
            .ToListAsync();

        return _mapper.Map<List<OrderTrackingNumberDTO>>(trackingNumbers);
    }

    public async Task<PaginatedResult<OrderTrackingNumberDTO>> GetAllTrackingNumbersAsync(OrderTrackingNumberQueryDTO query)
    {
        NormalizeTrackingNumberPagination(query);

        var trackingQuery = _context.OrderTrackingNumbers
            .AsNoTracking()
            .Include(tracking => tracking.Order)
                .ThenInclude(order => order!.Supplier)
            .Include(tracking => tracking.ShippingCompany)
            .AsQueryable();

        if (query.IsReceived.HasValue)
        {
            trackingQuery = query.IsReceived.Value
                ? trackingQuery.Where(tracking => tracking.ProductReceiptId.HasValue)
                : trackingQuery.Where(tracking => !tracking.ProductReceiptId.HasValue);
        }

        if (!string.IsNullOrWhiteSpace(query.TrackingNumber))
        {
            var trackingNumber = query.TrackingNumber.ToLower();
            trackingQuery = trackingQuery.Where(tracking => tracking.TrackingNumber.ToLower().Contains(trackingNumber));
        }

        if (query.ShippingCompanyId.HasValue)
        {
            trackingQuery = trackingQuery.Where(tracking => tracking.ShippingCompanyId == query.ShippingCompanyId.Value);
        }

        if (query.OrderStatusId.HasValue)
        {
            trackingQuery = trackingQuery.Where(tracking => tracking.Order != null &&
                tracking.Order.OrderStatusId == query.OrderStatusId.Value);
        }

        if (query.PurchaseDateFrom.HasValue)
        {
            var dateFrom = query.PurchaseDateFrom.NormalizeToUtc()!.Value;
            trackingQuery = trackingQuery.Where(tracking => tracking.Order != null &&
                tracking.Order.PurchaseDate >= dateFrom);
        }

        if (query.PurchaseDateTo.HasValue)
        {
            var dateTo = query.PurchaseDateTo.NormalizeToUtc()!.Value;
            trackingQuery = trackingQuery.Where(tracking => tracking.Order != null &&
                tracking.Order.PurchaseDate <= dateTo);
        }

        var totalCount = await trackingQuery.CountAsync();
        var offset = ((long)query.Page - 1) * query.PageSize;

        if (offset >= totalCount)
        {
            return new PaginatedResult<OrderTrackingNumberDTO>
            {
                Page = query.Page,
                PageSize = query.PageSize,
                TotalCount = totalCount
            };
        }

        var trackingNumbers = await trackingQuery
            .OrderByDescending(tracking => tracking.Order!.PurchaseDate)
            .ThenByDescending(tracking => tracking.Id)
            .Skip((int)offset)
            .Take(query.PageSize)
            .ToListAsync();

        return new PaginatedResult<OrderTrackingNumberDTO>
        {
            Items = _mapper.Map<List<OrderTrackingNumberDTO>>(trackingNumbers),
            Page = query.Page,
            PageSize = query.PageSize,
            TotalCount = totalCount
        };
    }

    private static IQueryable<Order> ApplyOrderFilters(IQueryable<Order> query, OrderQueryDTO filters)
    {
        if (filters.OrderStatusId.HasValue)
        {
            query = query.Where(order => order.OrderStatusId == filters.OrderStatusId.Value);
        }

        if (filters.SupplierId.HasValue)
        {
            query = query.Where(order => order.SupplierId == filters.SupplierId.Value);
        }

        if (filters.PurchaseDateFrom.HasValue)
        {
            var dateFrom = filters.PurchaseDateFrom.NormalizeToUtc()!.Value;
            query = query.Where(order => order.PurchaseDate >= dateFrom);
        }

        if (filters.PurchaseDateTo.HasValue)
        {
            var dateTo = filters.PurchaseDateTo.NormalizeToUtc()!.Value;
            query = query.Where(order => order.PurchaseDate <= dateTo);
        }

        return query;
    }

    private static void NormalizePagination(OrderQueryDTO query)
    {
        query.Page = Math.Max(query.Page, 1);
        query.PageSize = Math.Clamp(query.PageSize, 1, 100);
    }

    private static void NormalizeTrackingNumberPagination(OrderTrackingNumberQueryDTO query)
    {
        query.Page = Math.Max(query.Page, 1);
        query.PageSize = Math.Clamp(query.PageSize, 1, 100);
        query.TrackingNumber = query.TrackingNumber.NormalizeOptional();

        if (query.PurchaseDateFrom.HasValue && query.PurchaseDateTo.HasValue &&
            query.PurchaseDateFrom.NormalizeToUtc() > query.PurchaseDateTo.NormalizeToUtc())
        {
            throw new AppBadRequestException("La fecha inicial no puede ser mayor que la fecha final.");
        }
    }

    private async Task SyncSupplierPaymentMovementAsync(Order order)
    {
        var financialMovement = await _context.FinancialMovements
            .FirstOrDefaultAsync(movement =>
                movement.OrderId == order.Id &&
                movement.FinancialMovementTypeId == (int)FinancialMovementTypeOption.SupplierPayment);

        if (order.TotalCostNio <= 0)
        {
            if (financialMovement is not null)
            {
                _context.FinancialMovements.Remove(financialMovement);
            }

            return;
        }

        if (financialMovement is null)
        {
            await _context.FinancialMovements.AddAsync(CreateSupplierPaymentMovement(order));
            return;
        }

        financialMovement.MovementDate = order.PurchaseDate;
        financialMovement.Amount = order.TotalCostNio;
        financialMovement.ExchangeRate = order.ExchangeRate;
        financialMovement.Description = CreateSupplierPaymentDescription(order);
        financialMovement.Comments = order.Comments;
    }

    private static FinancialMovement CreateSupplierPaymentMovement(Order order)
    {
        return new FinancialMovement
        {
            Description = CreateSupplierPaymentDescription(order),
            MovementDate = order.PurchaseDate,
            MovementDirectionId = (int)MovementDirectionOptions.Out,
            FinancialMovementTypeId = (int)FinancialMovementTypeOption.SupplierPayment,
            Order = order,
            Amount = order.TotalCostNio,
            ExchangeRate = order.ExchangeRate,
            Comments = order.Comments
        };
    }

    private static string CreateSupplierPaymentDescription(Order order)
    {
        return order.Id == 0
            ? $"Pago a proveedor por compra. Proveedor #{order.SupplierId}."
            : $"Pago a proveedor por orden #{order.Id}.";
    }


    /// <summary>
    /// Checks if all foreign keys exists (supplierId, subcategoryId, sizeId, etc)
    /// </summary>
    private async Task ValidateOrderRequestAsync(CreateOrderDTO orderDTO)
    {
        await EnsureSupplierExistsAsync(orderDTO.SupplierId);


        var subcategoryIds = orderDTO.Products
            .Select(product => product.SubcategoryId)
            .Distinct()
            .ToList();

        var existingSubcategoryIds = await _context.Subcategories
            .Where(subcategory => subcategoryIds.Contains(subcategory.Id))
            .Select(subcategory => subcategory.Id)
            .ToListAsync();

        var missingSubcategoryId = subcategoryIds.FirstOrDefault(id => !existingSubcategoryIds.Contains(id));
        if (missingSubcategoryId != 0)
        {
            throw new AppNotFoundException($"La subcategoría con id '{missingSubcategoryId}' no existe.");
        }

        var sizeIds = orderDTO.Products
            .SelectMany(product => product.Presentations)
            .SelectMany(presentation => presentation.Sizes)
            .Select(variant => variant.SizeId)
            .Distinct()
            .ToList();

        var existingSizeIds = await _context.Sizes
            .Where(size => sizeIds.Contains(size.Id))
            .Select(size => size.Id)
            .ToListAsync();

        var missingSizeId = sizeIds.FirstOrDefault(id => !existingSizeIds.Contains(id));
        if (missingSizeId != 0)
        {
            throw new AppNotFoundException($"La talla con id '{missingSizeId}' no existe.");
        }

        foreach (var product in orderDTO.Products)
        {
            if (product.Presentations.Count == 0)
            {
                throw new AppBadRequestException("Cada producto debe tener al menos una presentación.");
            }

            if (product.Presentations.Count(presentation => presentation.Name is null) > 1)
            {
                throw new AppBadRequestException("No puede enviar más de una presentación sin nombre para el mismo producto.");
            }

            foreach (var presentation in product.Presentations)
            {
                if (presentation.SortOrder < 0)
                    throw new AppBadRequestException("El orden de las presentaciones no puede ser negativo.");

                if (presentation.Sizes.Count == 0)
                    throw new AppBadRequestException("Cada presentación debe tener al menos una talla.");
                if (presentation.Sizes.GroupBy(size => size.SizeId).Any(group => group.Count() > 1))
                    throw new AppBadRequestException("No puede enviar tallas duplicadas en la misma presentación.");
            }

            if (product.Presentations.Where(presentation => presentation.Name is not null)
                .GroupBy(presentation => presentation.Name!, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            {
                throw new AppBadRequestException("No puede enviar nombres de presentación duplicados para el mismo producto.");
            }
        }
    }

    private async Task<CreatedProducts> CreateProductsAsync(CreateOrderDTO orderDTO, int nextProductCode, List<Product>? reusableProducts = null)
    {
        // En una edición, esta copia contiene los productos que ya pertenecen a la orden
        // y permite reutilizarlos por Id. En una creación es null, por lo que todos los
        // productos se construyen como entidades nuevas.
        var reusableDetails = reusableProducts?.ToList();
        var products = new List<Product>();
        var productCosts = new List<ProductPurchaseCost>();

        var colors = orderDTO.Products.Count > 0
            ? await _context.Colors.Select(color => new { color.Name, color.Id }).ToListAsync()
            : [];
        var colorIdsByName = colors
            .GroupBy(color => color.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Id, StringComparer.OrdinalIgnoreCase);

        foreach (var productDTO in orderDTO.Products)
        {
            // Si el request trae el Id de un producto existente, se conserva su identidad
            // y sus relaciones (por ejemplo, imágenes); de lo contrario se creará uno nuevo.
            var product = reusableDetails is null
                ? null
                : TakeReusableProduct(productDTO, reusableDetails);

            // Se consideran todas las presentaciones existentes para poder reutilizar una
            // coincidencia aunque todavía no tenga imágenes.
            var existingPresentations = product?.ProductPresentations.ToList() ?? [];

            product ??= new Product
            {
                Code = nextProductCode++,
                SupplierProductCode = productDTO.SupplierProductCode,
                Name = productDTO.Name
            };

            product.SupplierProductCode = productDTO.SupplierProductCode;
            product.Name = productDTO.Name;
            product.SubcategoryId = productDTO.SubcategoryId;
            product.ProductVariants = [];

            var requestedPresentations = productDTO.Presentations
                .Select(presentationDTO =>
                {
                    var normalizedName = presentationDTO.Name?.ToUpperInvariant();
                    var presentation = existingPresentations
                        .FirstOrDefault(item => item.NormalizedName == normalizedName);

                    if (presentation is null)
                    {
                        presentation = new ProductPresentation
                        {
                            Product = product,
                            ColorId = presentationDTO.Name is { } name && colorIdsByName.TryGetValue(name, out var colorId)
                                ? colorId
                                : null
                        };
                    }

                    presentation.Name = presentationDTO.Name;
                    presentation.NormalizedName = normalizedName;
                    presentation.SortOrder = presentationDTO.SortOrder;
                    return presentation;
                })
                .ToList();

            var requestedPresentationIds = requestedPresentations
                .Where(presentation => presentation.Id != 0)
                .Select(presentation => presentation.Id)
                .ToHashSet();

            // Se mantienen temporalmente todas las presentaciones existentes para evitar
            // que EF las marque como huérfanas; las no reutilizadas se eliminan explícitamente
            // después de crear las nuevas variantes.
            product.ProductPresentations = requestedPresentations
                .Concat(existingPresentations.Where(presentation =>
                    !requestedPresentationIds.Contains(presentation.Id)))
                .ToList();

            foreach (var presentationDTO in productDTO.Presentations)
            {
                var presentation = product.ProductPresentations.Single(item => item.NormalizedName == presentationDTO.Name?.ToUpperInvariant());
                foreach (var size in presentationDTO.Sizes)
                {
                    var productVariant = new ProductVariant
                    {
                        Product = product,
                        SizeId = size.SizeId,
                        ProductPresentation = presentation,
                        Quantity = size.Quantity,
                        ReceivedQuantity = 0,
                        AvailableQuantity = 0,
                        ReservedQuantity = 0,
                        SalePrice = size.SalePrice
                    };
                    product.ProductVariants.Add(productVariant);
                    productCosts.Add(new ProductPurchaseCost(productVariant, size.UnitCost));
                }
            }

            products.Add(product);
        }

        return new CreatedProducts(products, productCosts);
    }

    private static Product? TakeReusableProduct(CreateOrderProductDTO productDTO, List<Product> reusableProducts)
    {
        if (!productDTO.Id.HasValue)
        {
            return null;
        }

        var reusableProduct = reusableProducts.FirstOrDefault(product =>
            product.Id == productDTO.Id.Value)
            ?? throw new AppBadRequestException($"El producto con id '{productDTO.Id.Value}' no pertenece a la orden.");

        reusableProducts.Remove(reusableProduct);

        return reusableProduct;
    }

    private static IEnumerable<ProductImage> GetAllProductImages(Product product)
    {
        return product.ProductImages
            .Concat(product.ProductPresentations.SelectMany(presentation => presentation.ProductImages));
    }

    private static OrderTotals CalculateCosts(List<ProductPurchaseCost> productCosts, int purchaseCurrencyId, decimal exchangeRate, decimal supplierShippingCostUsd)
    {
        var isUsdPurchase = purchaseCurrencyId == (int)PurchaseCurrencyOption.Usd;
        var merchandiseTotalInPurchaseCurrency = Math.Round(
            productCosts.Sum(item => item.ProductVariant.Quantity * item.UnitCostInPurchaseCurrency),
            2);
        var amountUsd = isUsdPurchase
            ? merchandiseTotalInPurchaseCurrency
            : Math.Round(merchandiseTotalInPurchaseCurrency / exchangeRate, 2);
        var merchandiseTotalNio = isUsdPurchase
            ? Math.Round(merchandiseTotalInPurchaseCurrency * exchangeRate, 2)
            : merchandiseTotalInPurchaseCurrency;
        var supplierShippingCostNio = Math.Round(supplierShippingCostUsd * exchangeRate, 2);

        var merchandiseCostNioByLine = productCosts
            .Select(item => CalculateLineMerchandiseCostNio(item, isUsdPurchase, exchangeRate))
            .ToList();

        // Distributes the extra (or missing) decimals when converting to nio
        var merchandiseAllocations = AllocateAmount(merchandiseTotalNio, merchandiseCostNioByLine);
        // Distributes the shipping cost using the cost as weight
        var shippingAllocations = AllocateAmount(supplierShippingCostNio, merchandiseCostNioByLine);

        for (var index = 0; index < productCosts.Count; index++)
        {
            var productVariant = productCosts[index].ProductVariant;
            productVariant.MerchandiseTotalCostNio = merchandiseAllocations[index];
            productVariant.AllocatedShippingCostNio = shippingAllocations[index];
            productVariant.TotalCostNio = productVariant.MerchandiseTotalCostNio + productVariant.AllocatedShippingCostNio;
            productVariant.UnitCostNio = Math.Round(productVariant.TotalCostNio / productVariant.Quantity, 6);
            productVariant.UnitCostUsd = exchangeRate == 0
                ? 0
                : Math.Round(productVariant.UnitCostNio / exchangeRate, 2);
        }

        return new OrderTotals(
            amountUsd,
            merchandiseTotalNio,
            merchandiseTotalNio + supplierShippingCostNio);
    }

    private static decimal CalculateLineMerchandiseCostNio(
        ProductPurchaseCost productCost,
        bool isUsdPurchase,
        decimal exchangeRate)
    {
        var productVariant = productCost.ProductVariant;

        if (isUsdPurchase)
        {
            return productVariant.Quantity * productCost.UnitCostInPurchaseCurrency * exchangeRate;
        }

        return productVariant.Quantity * productCost.UnitCostInPurchaseCurrency;
    }
    private static List<decimal> AllocateAmount(decimal total, List<decimal> weights)
    {
        if (total == 0)
        {
            return weights.Select(x => x * 0m).ToList();
        }

        var totalWeight = weights.Sum();
        var allocations = new List<decimal>();
        var assigned = 0m;

        for (var index = 0; index < weights.Count; index++)
        {
            if (index == weights.Count - 1)
            {
                allocations.Add(total - assigned);
                break;
            }

            var allocation = Math.Round(total * weights[index] / totalWeight, 2);
            allocations.Add(allocation);
            assigned += allocation;
        }

        return allocations;
    }

    private async Task<decimal> GetOrderExchangeRateAsync()
    {
        var exchangeRate = await _context.DollarExchangeRates
            .Where(rate => rate.Enabled)
            .OrderByDescending(rate => rate.StartDate)
            .Select(rate => (decimal?)rate.BankRate)
            .FirstOrDefaultAsync();

        return exchangeRate
            ?? throw new AppBadRequestException("Debe existir una tasa de cambio bancaria habilitada para registrar compras.");
    }

    /// <summary>
    /// Get next consecutive store code
    /// </summary>
    private async Task<int> GetNextProductCodeAsync()
    {
        var maxCode = await _context.Products
            .MaxAsync(product => (int?)product.Code) ?? 0;

        return maxCode + 1;
    }

    /// <summary>
    /// Checks if order already have received productVariants. If true, it can't be changed.
    /// </summary>
    private static async Task EnsureOrderProductsCanBeReplacedAsync(Order order)
    {
        if (order.PurchaseShortages.Count != 0 ||
            order.ProductVariants.Any(productVariant =>
                productVariant.ReceivedQuantity > 0 ||
                productVariant.AvailableQuantity > 0 ||
                productVariant.ReservedQuantity > 0))
        {
            throw new AppBadRequestException("No se puede modificar productos de una orden que ya tiene inventario recibido, reservado o faltantes cerrados.");
        }
    }

    private async Task<Order> GetOrderForShortageUpdateAsync(int id)
    {
        return await _context.Orders
            .Include(order => order.ProductVariants)
            .Include(order => order.PurchaseShortages)
            .Include(order => order.SupplierRefund)
            .FirstOrDefaultAsync(order => order.Id == id)
            ?? throw new AppNotFoundException($"La orden con id '{id}' no existe.");
    }

    private async Task SaveSupplierRefundResolutionAsync()
    {
        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppBadRequestException("El estado de reembolso de la orden fue resuelto por otra operación. Actualice la orden e intente nuevamente.");
        }
    }

    private OrderDTO MapOrderDto(Order order, ILookup<int, OrderImage> images)
    {
        var orderDto = _mapper.Map<OrderDTO>(order);
        orderDto.PurchaseCurrencyName = order.PurchaseCurrencyId == (int)PurchaseCurrencyOption.Usd ? "USD" : "NIO";
        orderDto.TotalShortageLossNio = order.PurchaseShortages.Sum(shortage => shortage.LossAmountNio);
        orderDto.TotalSupplierRefundNio = order.SupplierRefund?.AmountNio ?? 0;
        orderDto.NetShortageLossNio = orderDto.TotalShortageLossNio - orderDto.TotalSupplierRefundNio;
        var refundStatus = ResolveShortageRefundStatus(
            orderDto.TotalShortageLossNio,
            orderDto.TotalSupplierRefundNio,
            order.SupplierRefundDeclinedAt is not null);
        orderDto.PurchaseShortages = order.PurchaseShortages
            .OrderBy(shortage => shortage.Id)
            .Select(shortage => new PurchaseShortageDTO
            {
                Id = shortage.Id,
                ProductId = shortage.ProductId,
                Quantity = shortage.Quantity,
                LossAmountNio = shortage.LossAmountNio,
                ShortageDate = shortage.ShortageDate,
                RefundStatus = refundStatus
            })
            .ToList();
        if (order.SupplierRefund is not null)
        {
            orderDto.SupplierRefund = new SupplierRefundDTO
            {
                Id = order.SupplierRefund.Id,
                FinancialMovementId = order.SupplierRefund.FinancialMovementId,
                AmountNio = order.SupplierRefund.AmountNio,
                RefundedAt = order.SupplierRefund.RefundedAt,
                Reference = order.SupplierRefund.Reference,
                Comments = order.SupplierRefund.Comments
            };
        }

        orderDto.Products = order.ProductVariants
            .Where(productVariant => productVariant.Product != null)
            .GroupBy(productVariant => productVariant.Product!)
            .Select(group => new OrderProductDTO
            {
                Id = group.Key.Id,
                SupplierProductCode = group.Key.SupplierProductCode,
                Code = group.Key.Code,
                Name = group.Key.Name,
                PrimaryImageUrl = GetProductImageUrl(group.Key.Id, images),
                SubcategoryId = group.Key.SubcategoryId,
                SubcategoryName = group.Key.Subcategory?.Name,
                Presentations = group.GroupBy(productVariant => productVariant.ProductPresentation!)
                    .OrderBy(presentation => presentation.Key.SortOrder)
                    .Select(presentation => new OrderProductPresentationDTO
                    {
                        Id = presentation.Key.Id,
                        Name = presentation.Key.Name,
                        PrimaryImageUrl = GetPresentationImageUrl(group.Key.Id, presentation.Key.Id, images),
                        SortOrder = presentation.Key.SortOrder,
                        Sizes = presentation.OrderBy(item => item.Size != null ? item.Size.DisplayOrder : 0)
                            .Select(productVariant => new OrderProductVariantDTO
                            {
                                Id = productVariant.Id,
                                SizeId = productVariant.SizeId,
                                SizeName = productVariant.Size?.Name,
                                Quantity = productVariant.Quantity,
                                ReceivedQuantity = productVariant.ReceivedQuantity,
                                AvailableQuantity = productVariant.AvailableQuantity,
                                ReservedQuantity = productVariant.ReservedQuantity,
                                UnitCostUsd = productVariant.UnitCostUsd,
                                MerchandiseTotalCostNio = productVariant.MerchandiseTotalCostNio,
                                AllocatedShippingCostNio = productVariant.AllocatedShippingCostNio,
                                TotalCostNio = productVariant.TotalCostNio,
                                UnitCostNio = productVariant.UnitCostNio,
                                SalePrice = productVariant.SalePrice
                            }).ToList()
                    })
                    .ToList()
            })
            .OrderBy(product => product.Code)
            .ToList();

        return orderDto;
    }

    private sealed record OrderImage(int ProductId, int? PresentationId, int SortOrder, int PresentationSortOrder, string? StorageKey);

    private string? GetProductImageUrl(int productId, ILookup<int, OrderImage> images)
    {
        var productImages = images[productId];
        var image = productImages.Where(image => image.PresentationId is null).OrderBy(image => image.SortOrder).FirstOrDefault()
            ?? productImages.Where(image => image.PresentationId is not null)
                .OrderBy(image => image.PresentationSortOrder).ThenBy(image => image.SortOrder).FirstOrDefault();
        return image?.StorageKey is null ? null : mediaUrlResolver.GetPublicUrl(image.StorageKey);
    }

    private string? GetPresentationImageUrl(int productId, int presentationId, ILookup<int, OrderImage> images)
    {
        var productImages = images[productId];
        var image = productImages.Where(image => image.PresentationId == presentationId).OrderBy(image => image.SortOrder).FirstOrDefault()
            ?? productImages.Where(image => image.PresentationId is null).OrderBy(image => image.SortOrder).FirstOrDefault();
        return image?.StorageKey is null ? null : mediaUrlResolver.GetPublicUrl(image.StorageKey);
    }

    private static PurchaseShortageRefundStatusOption ResolveShortageRefundStatus(decimal totalLossNio, decimal refundedNio, bool refundDeclined)
    {
        if (refundDeclined)
        {
            return PurchaseShortageRefundStatusOption.NotRefunded;
        }

        if (refundedNio == 0 || totalLossNio == 0)
        {
            return PurchaseShortageRefundStatusOption.PendingRefund;
        }

        return refundedNio >= totalLossNio
            ? PurchaseShortageRefundStatusOption.Refunded
            : PurchaseShortageRefundStatusOption.PartiallyRefunded;
    }

    private async Task EnsureSupplierExistsAsync(int supplierId)
    {
        var exists = await _context.Suppliers.AnyAsync(supplier => supplier.Id == supplierId);

        if (!exists)
        {
            throw new AppNotFoundException($"El proveedor con id '{supplierId}' no existe.");
        }
    }

    private async Task EnsureOrderExistsAsync(int orderId)
    {
        var exists = await _context.Orders.AnyAsync(order => order.Id == orderId);

        if (!exists)
        {
            throw new AppNotFoundException($"La orden con id '{orderId}' no existe.");
        }
    }

    private async Task EnsureShippingCompanyExistsAsync(int shippingCompanyId)
    {
        var exists = await _context.ShippingCompanies.AnyAsync(shippingCompany => shippingCompany.Id == shippingCompanyId);

        if (!exists)
        {
            throw new AppNotFoundException($"La empresa de envío con id '{shippingCompanyId}' no existe.");
        }
    }

    private async Task EnsureProductReceiptBelongsToOrderAsync(int orderId, int? productReceiptId)
    {
        if (!productReceiptId.HasValue)
        {
            return;
        }

        var receipt = await _context.ProductReceipts
            .AsNoTracking()
            .FirstOrDefaultAsync(productReceipt => productReceipt.Id == productReceiptId.Value)
            ?? throw new AppNotFoundException($"La recepción de productos con id '{productReceiptId.Value}' no existe.");
        if (receipt.OrderId != orderId)
        {
            throw new AppBadRequestException($"La recepción de productos con id '{productReceiptId.Value}' no pertenece a la orden '{orderId}'.");
        }
    }

    private async Task EnsureTrackingNumberIsUniqueAsync(string trackingNumber, int? trackingId = null)
    {
        var exists = await _context.OrderTrackingNumbers.AnyAsync(tracking =>
            tracking.Id != trackingId &&
            tracking.TrackingNumber.ToLower() == trackingNumber.ToLower());

        if (exists)
        {
            throw new AppBadRequestException("Ya existe un tracking con ese número.");
        }
    }

    private static void NormalizeOrderFields(CreateOrderDTO orderDTO)
    {
        orderDTO.Comments = orderDTO.Comments.NormalizeOptional();
        orderDTO.Products ??= [];

        foreach (var product in orderDTO.Products)
        {
            product.SupplierProductCode = product.SupplierProductCode.NormalizeRequired("Código de proveedor");
            product.Name = product.Name.NormalizeRequired("Nombre");
            if (product.Name.EnumerateRunes().Count() > 200)
                throw new AppBadRequestException("El nombre del producto no puede superar los 200 caracteres.");

            product.Presentations ??= [];
            foreach (var presentation in product.Presentations)
            {
                presentation.Name = presentation.Name.NormalizeOptional();
                if (presentation.Name is not null && presentation.Name.EnumerateRunes().Count() > 50)
                    throw new AppBadRequestException("El nombre de la presentación no puede superar los 50 caracteres.");
                presentation.Sizes ??= [];
            }
        }
    }

    private static void NormalizeTrackingFields(CreateOrderTrackingNumberDTO trackingDTO)
    {
        trackingDTO.TrackingNumber = trackingDTO.TrackingNumber.NormalizeRequired("Número de tracking");
    }

    private sealed record CreatedProducts(
        List<Product> Products,
        List<ProductPurchaseCost> ProductCosts);

    private sealed record ProductPurchaseCost(
        ProductVariant ProductVariant,
        decimal UnitCostInPurchaseCurrency);

    private sealed record OrderTotals(
        decimal AmountUsd,
        decimal MerchandiseTotalNio,
        decimal TotalCostNio);
}
